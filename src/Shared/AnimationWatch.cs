using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using CuiGuang.Core;

namespace CuiGuang.Editor;

// The only request is an opaque actor id (empty for the picker). Scene objects
// stay on the game thread. The pipe worker serializes detached snapshots only.
internal static class AnimationWatch
{
    const PipeOptions Options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
    const int MaxBytes = 2 * 1024 * 1024;
    internal static readonly Guid BehaviorPicker = new("28749b90-7568-49b8-8b51-b35048ebcb07");
    internal sealed record BehaviorFrame(RigPoint Position,RigPoint Forward,float Sight,float ViewAngle,float Hearing,
        float Reach,RigPoint? Target,RigPoint? Destination,RigPoint[] Path,string Reason,string Name,BehaviorAgent.Visit[] Trace);
    internal sealed record Snapshot(Guid Id, string Name, int State, float Time, bool Blending,
        int Edge, int From, Dictionary<string, float>? Values,BehaviorFrame? Behavior=null);

    internal static Snapshot? CaptureBehavior(Guid id,GameObject actor,bool details)
    {
        if (!actor.ActiveInHierarchy || actor.Get<LogicAssetsComponent>() is not { Agent:{} agent } logic) return null;
        string name=actor.Name.Length>120 ? actor.Name[..120] : actor.Name;
        if (!details) return new(id,name,-1,0,false,-1,-1,null);
        var board=logic.Values.Where(x=>float.IsFinite(x.Value) && x.Key.Length<=256).Take(256).ToDictionary();
        return new(id,name,-1,0,false,-1,-1,board,new(new(actor.WorldPosition),new(agent.Forward),agent.Sight,
            agent.ViewAngle,agent.Hearing,agent.Reach,agent.LastKnownPosition is {} target ? new(target) : null,
            agent.Destination is {} goal ? new(goal) : null,agent.Path.Take(256).Select(p=>new RigPoint(p)).ToArray(),
            agent.Reason,agent.LastTarget,agent.Trace.Take(512).ToArray()));
    }

    static string Endpoint(string project)
    {
        using var process = Process.GetCurrentProcess();
        string key = Path.TrimEndingDirectorySeparator(Path.GetFullPath(project)).ToUpperInvariant();
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(key)));
        return $"CuiGuang.Animation.1.{process.SessionId}.{hash}";
    }

    internal static async Task<Snapshot[]> ReadAsync(string project, Guid actor, CancellationToken stop)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(1800);
        var token = timeout.Token;
        using var pipe = new NamedPipeClientStream(".", Endpoint(project), PipeDirection.InOut, Options,
            TokenImpersonationLevel.Identification);
        await pipe.ConnectAsync(450, token).ConfigureAwait(false);
        await pipe.WriteAsync(actor.ToByteArray(), token).ConfigureAwait(false);
        byte[] header = new byte[4];
        await pipe.ReadExactlyAsync(header, token).ConfigureAwait(false);
        int count = BitConverter.ToInt32(header);
        if (count is <= 0 or > MaxBytes) throw new InvalidDataException("无效动画快照。");
        byte[] data = new byte[count];
        await pipe.ReadExactlyAsync(data, token).ConfigureAwait(false);
        await pipe.WriteAsync(header.AsMemory(0, 1), token).ConfigureAwait(false);
        return JsonSerializer.Deserialize<Snapshot[]>(data) ?? [];
    }

    internal static Server? Start(string project)
    {
        if (string.IsNullOrWhiteSpace(project)) return null;
        try { return new Server(Endpoint(project)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            CuiGuang.Debug.Log($"动画观察不可用  ·  {e.Message}");
            return null;
        }
    }

    internal sealed class Server : IDisposable
    {
        sealed class Key { public readonly Guid Id = Guid.NewGuid(); }
        sealed record Request(Guid Id, TaskCompletionSource<Snapshot[]> Reply);
        readonly ConditionalWeakTable<GameObject, Key> identities = new();
        readonly Dictionary<Guid, WeakReference<GameObject>> picker = [];
        readonly ConditionalWeakTable<GameObject, Key> aiIdentities = new();
        readonly Dictionary<Guid, WeakReference<GameObject>> aiPicker = [];
        readonly NamedPipeServerStream pipe;
        readonly CancellationTokenSource shutdown = new();
        Request? pending;

        internal Server(string name)
        {
            pipe = new(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, Options | PipeOptions.FirstPipeInstance);
            var token = shutdown.Token;
            _ = Task.Run(() => Listen(token));
        }

        async Task Listen(CancellationToken stop)
        {
            byte[] query = new byte[16];
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    await pipe.WaitForConnectionAsync(stop);
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    timeout.CancelAfter(1500);
                    var token = timeout.Token;
                    try
                    {
                        await pipe.ReadExactlyAsync(query, token);
                        var request = new Request(new Guid(query), new(TaskCreationOptions.RunContinuationsAsynchronously));
                        Volatile.Write(ref pending, request);
                        var results = await request.Reply.Task.WaitAsync(token);
                        var data = JsonSerializer.SerializeToUtf8Bytes(results);
                        if (data.Length > MaxBytes) continue;
                        await pipe.WriteAsync(BitConverter.GetBytes(data.Length), token);
                        await pipe.WriteAsync(data, token);
                        // Disconnect discards unread bytes. Wait for the client to finish.
                        await pipe.ReadExactlyAsync(query.AsMemory(0, 1), token);
                    }
                    catch (Exception e) when (e is IOException or OperationCanceledException or ArgumentException) { }
                    finally
                    {
                        Interlocked.Exchange(ref pending, null);
                        if (!stop.IsCancellationRequested) pipe.Disconnect();
                    }
                }
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or InvalidOperationException) { }
        }

        // Called by the bridge on the viewport thread, including paused frames.
        internal void Pump(PlaySession session)
        {
            if (Volatile.Read(ref pending) == null || Interlocked.Exchange(ref pending, null) is not { } request) return;
            try
            {
                // Only a picker request enumerates components in the scene.
                // A removed actor must not be kept alive by an open graph.
                if (request.Id == BehaviorPicker)
                {
                    var agents=new List<Snapshot>();
                    aiPicker.Clear();
                    foreach(var actor in session.Scene.Objects)
                    {
                        if (actor.Get<LogicAssetsComponent>()?.Agent==null) continue;
                        var key=aiIdentities.GetValue(actor,static _=>new()).Id;
                        if (CaptureBehavior(key,actor,false) is not {} brief) continue;
                        aiPicker[key]=new(actor);
                        agents.Add(brief);
                        if (agents.Count==2048) break;
                    }
                    request.Reply.TrySetResult(agents.ToArray());
                    return;
                }
                if (aiPicker.TryGetValue(request.Id,out var watched))
                {
                    if (watched.TryGetTarget(out var ai) && session.Scene.Objects.Contains(ai) &&
                        CaptureBehavior(request.Id,ai,true) is {} snapshot)
                        request.Reply.TrySetResult([snapshot]);
                    else request.Reply.TrySetResult([]);
                    return;
                }
                if (request.Id != Guid.Empty)
                {
                    if (picker.TryGetValue(request.Id, out var reference) && reference.TryGetTarget(out var target) &&
                        session.Scene.Objects.Contains(target) && target.Get<AnimatorComponent>() is { State: >= 0 } current)
                        request.Reply.TrySetResult([Capture(request.Id, target, current, true)]);
                    else request.Reply.TrySetResult([]);
                    return;
                }
                var results = new List<Snapshot>();
                picker.Clear();
                foreach (var actor in session.Scene.Objects)
                {
                    if (actor.Get<AnimatorComponent>() is not { State: >= 0 } animator) continue;
                    var id = identities.GetValue(actor, static _ => new()).Id;
                    picker[id] = new(actor);
                    results.Add(Capture(id, actor, animator, false));
                    if (results.Count == 2048) break;
                }
                request.Reply.TrySetResult(results.ToArray());
            }
            catch (Exception) { request.Reply.TrySetResult([]); }
        }

        static Snapshot Capture(Guid id, GameObject actor, AnimatorComponent animator, bool includeValues)
        {
            string name = string.IsNullOrWhiteSpace(actor.Name) ? "未命名角色" : actor.Name;
            if (name.Length > 120) name = name[..120];
            int edge = animator.LastTransition;
            int from = animator.Transitions is { } transitions && (uint)edge < transitions.Length &&
                transitions[edge] is { } transition && transition.To == animator.State ? transition.From : -2;
            return new(id, name, animator.State, animator.NormalizedTime, animator.Blending, edge, from,
                includeValues ? Parameters(animator) : null);
        }

        static Dictionary<string, float> Parameters(AnimatorComponent animator)
        {
            var result = new Dictionary<string, float>();
            void Include(string key)
            {
                if (key is { Length: > 0 and <= 256 } && result.Count < 256)
                    result.TryAdd(key, animator.GetFloat(key));
            }
            if (animator.StateBlends != null) foreach (var tree in animator.StateBlends.Values) Include(tree.Parameter);
            if (animator.StateBlends2D != null)
                foreach (var tree in animator.StateBlends2D.Values) { Include(tree.ParameterX); Include(tree.ParameterY); }
            if (animator.Transitions != null)
                foreach (var edge in animator.Transitions)
                    for (int i = 0; i < edge.RuleCount; i++)
                        if (edge.Rule(i) is { Condition: not AnimationCondition.Trigger } rule) Include(rule.Parameter);
            return result;
        }

        public void Dispose()
        {
            shutdown.Cancel();
            pipe.Dispose();
            shutdown.Dispose();
        }
    }
}
