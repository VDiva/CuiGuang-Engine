using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using CuiGuang.Core;

namespace CuiGuang.Editor;

internal static partial class BlueprintWatch
{
    const PipeOptions Options=PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
    sealed record Request(Guid Client,Guid Actor,string Signature,string Command,Breakpoint[] Points);
    sealed record Response(Actor[]? Actors=null,Frame? Frame=null,string? Error=null);

    // The WPF document and local play session both use the main dispatcher.
    internal static Runtime Local {get;}=new();
    internal static Func<Scene?>? LocalScene {get;set;}
    static string Endpoint(string root)
    {
        using var process=Process.GetCurrentProcess();
        string folder=Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)).ToUpperInvariant();
        string name=Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(folder)));
        return $"CuiGuang.Blueprints.1.{process.SessionId}.{name}";
    }
    static async Task<T> Receive<T>(PipeStream pipe,int limit,CancellationToken cancel)
    {
        var head=new byte[4];
        await pipe.ReadExactlyAsync(head,cancel).ConfigureAwait(false);
        int count=BitConverter.ToInt32(head);
        if(count<=0 || count>limit) throw new InvalidDataException("蓝图数据包大小无效。");
        var payload=new byte[count];
        await pipe.ReadExactlyAsync(payload,cancel).ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(payload) ?? throw new InvalidDataException("蓝图数据为空。");
    }

    static async Task Write<T>(PipeStream pipe,T value,CancellationToken cancel)
    {
        var payload=JsonSerializer.SerializeToUtf8Bytes(value);
        await pipe.WriteAsync(BitConverter.GetBytes(payload.Length),cancel).ConfigureAwait(false);
        await pipe.WriteAsync(payload,cancel).ConfigureAwait(false);
    }

    static async Task<Response> Exchange(string? project,Request req,CancellationToken stop)
    {
        if(string.IsNullOrWhiteSpace(project)) throw new InvalidOperationException("请打开对应项目。");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(2200);
        var token=timeout.Token;
        using var pipe=new NamedPipeClientStream(".",Endpoint(project),PipeDirection.InOut,Options,TokenImpersonationLevel.Identification);
        await pipe.ConnectAsync(450,token).ConfigureAwait(false);
        await Write(pipe,req,token).ConfigureAwait(false);
        var reply=await Receive<Response>(pipe,2*1024*1024,token).ConfigureAwait(false);
        await pipe.WriteAsync(new byte[]{1},token).ConfigureAwait(false);
        if(!string.IsNullOrEmpty(reply.Error)) throw new InvalidOperationException(reply.Error);
        return reply;
    }

    internal static async Task<Actor[]> ListAsync(string? projectRoot,CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        var local=LocalScene?.Invoke() is {} scene ? Local.List(scene) : [];
        if(string.IsNullOrWhiteSpace(projectRoot))return local;
        try
        {
            var response=await Exchange(projectRoot,new(default,default,"","list",[]),stop);
            return [..(response.Actors??[]).Select(a=>a with {Remote=true}),..local];
        }
        catch(Exception e) when (!stop.IsCancellationRequested && e is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException)
        { return local; }
    }

    internal static async Task<Frame> SendAsync(string? projectRoot,Guid client,Guid actor,string signature,
        string command,Breakpoint[] points,CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        if(Local.Knows(actor) && LocalScene?.Invoke() is {} scene)
            return Local.Handle(scene,client,actor,signature,command,points);
        var response=await Exchange(projectRoot,new(client,actor,signature,command,points),stop);
        return response.Frame ?? throw new InvalidDataException("场景未返回调试状态。");
    }

    internal static Server? Start(string root,Runtime runtime)
    {
        if(string.IsNullOrWhiteSpace(root)) return null;
        try { return new Server(Endpoint(root),runtime); }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException)
        { CuiGuang.Debug.Log("蓝图调试未启用 · "+e.Message); return null; }
    }

    // A transport thread only moves data. Every scene operation, including resume
    // and timeout recovery, is performed by the owner of the viewport.
    internal sealed class Server : IDisposable
    {
        sealed record Pending(Request Query,TaskCompletionSource<Response> Result,CancellationToken Token);
        readonly NamedPipeServerStream pipe;
        readonly Runtime runtime;
        readonly CancellationTokenSource shutdown=new();
        Pending? next;
        internal Server(string name,Runtime runtime)
        {
            this.runtime=runtime;
            pipe=new(name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,Options|PipeOptions.FirstPipeInstance);
            var stop=shutdown.Token;
            _=Task.Run(()=>Listen(stop));
        }

        async Task Listen(CancellationToken stop)
        {
            try
            {
                while(!stop.IsCancellationRequested)
                {
                    await pipe.WaitForConnectionAsync(stop);
                    using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop);
                    timeout.CancelAfter(1800);
                    var token=timeout.Token;
                    try
                    {
                        var query=await Receive<Request>(pipe,384*1024,token);
                        var item=new Pending(query,new(TaskCreationOptions.RunContinuationsAsynchronously),token);
                        Volatile.Write(ref next,item);
                        var response=await item.Result.Task.WaitAsync(token);
                        await Write(pipe,response,token);
                        await pipe.ReadExactlyAsync(new byte[1],token);
                    }
                    catch(Exception e) when(e is IOException or OperationCanceledException or InvalidDataException or JsonException) {}
                    finally
                    {
                        Interlocked.Exchange(ref next,null);
                        if(!stop.IsCancellationRequested) pipe.Disconnect();
                    }
                }
            }
            catch(Exception e) when(e is IOException or InvalidOperationException or OperationCanceledException) {}
        }

        internal void Pump(Scene scene)
        {
            runtime.Tick(Environment.TickCount64);
            if(Volatile.Read(ref next)==null || Interlocked.Exchange(ref next,null) is not {} item || item.Token.IsCancellationRequested) return;
            try
            {
                var q=item.Query;
                var response=q.Command=="list" ? new Response(Actors:runtime.List(scene))
                    : new Response(Frame:runtime.Handle(scene,q.Client,q.Actor,q.Signature,q.Command,q.Points));
                item.Result.TrySetResult(response);
            }
            catch(Exception e){item.Result.TrySetResult(new(Error:e.GetBaseException().Message));}
        }

        public void Dispose()
        {
            shutdown.Cancel(); pipe.Dispose(); shutdown.Dispose();
        }
    }
}
