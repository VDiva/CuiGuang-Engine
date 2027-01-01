using CuiGuang.Runtime;
using System.Runtime.CompilerServices;
using Mode = CuiGuang.Core.LoadSceneMode;
using Manager = CuiGuang.Core.SceneManager;

namespace CuiGuang.Core;

public sealed partial class PlaySession
{
    internal SceneSession? Scenes { get; private set; }
    internal void SceneEdited(bool reset, HashSet<GameObject> removed, GameObject[]? added = null)
    {
        if (removed.Count != 0) physics.Forget(removed);
        if (reset)
        {
            Score = 0;
            CompletionTime = null;
            RestartRequested = Paused = false;
            Goal = Scene.Objects.Where(o => o.ActiveInHierarchy).Sum(o => o.Get<PickupComponent>()?.Points ?? 0);
        }
        else if (removed.Count != 0 || added != null)
        {
            static int Points(GameObject obj) => obj.ActiveInHierarchy ? obj.Get<PickupComponent>()?.Points ?? 0 : 0;
            Goal += (added?.Sum(Points) ?? 0) - removed.Sum(Points);
            if (!Won) CompletionTime = null;
        }
        NotifyUIChanged();
        if (SceneChanged != null)
            foreach (Action callback in SceneChanged.GetInvocationList())
                try { callback(); } catch (Exception error) { Debug.Log(error.GetBaseException().Message); }
    }
}

// Serialized work stays on the game thread. Only CGS file decoding runs on a worker.
internal sealed class SceneSession
{
    internal sealed record Entry(string Name, string Path, string? File, string Id);
    internal sealed class Loaded(SceneSession host, Scene scene, Entry entry, int index)
    {
        static int next;
        public readonly SceneSession Host = host;
        public readonly int Index = index, Handle = Interlocked.Increment(ref next);
        public readonly string Name = entry.Name, Path = entry.Path;
        public bool LoadedNow = true, Shadows = scene.Shadows;
        public float Intensity = scene.SunIntensity;
    }

    sealed record Request(SceneLoadOperation Operation, int Index, Mode Mode, Task<Scene>? Decode, Loaded? Remove);
    readonly Queue<Request> queue = [];
    readonly ConditionalWeakTable<GameObject,Loaded> assigned = new();
    readonly PlaySession session;
    readonly string? root;
    readonly Entry startup;
    Entry[]? catalog;
    internal readonly List<Loaded> LoadedScenes = [];
    internal Loaded Active { get; private set; }
    internal Loaded Persistent { get; }
    Scene WorldData => session.Scene;
    bool notified, stopped;

    internal SceneSession(PlaySession session, string? projectRoot)
    {
        this.session = session;
        root = string.IsNullOrWhiteSpace(projectRoot) ? null : Path.GetFullPath(projectRoot);
        var data = session.Scene;
        string path = "";
        if (root != null && data.SourcePath is { } source)
        {
            string relative = Path.GetRelativePath(root,source).Replace('\\','/');
            if (relative.StartsWith("Assets/",StringComparison.OrdinalIgnoreCase)) path = relative;
            else if (relative.Equals("Game.cgs",StringComparison.OrdinalIgnoreCase))
            {
                string metadata = Path.Combine(root,"Game.scene");
                if (GameFiles.Exists(metadata) && GameFiles.Length(metadata) < 4096 &&
                    (GameFiles.IsPacked(metadata) || !File.GetAttributes(metadata).HasFlag(FileAttributes.ReparsePoint)))
                    path = GameFiles.ReadAllText(metadata);
            }
        }
        string name = path.Length > 0 ? Path.GetFileNameWithoutExtension(path) : data.Name;
        startup = new(name,path,null,"");
        LoadedScenes.Add(Active = new(this,data,startup,0));
        Persistent = new(this,data,new Entry("Persistent","",null,""),-1);
    }

    internal Entry[] Catalog => catalog ??= BuildCatalog();
    Entry[] BuildCatalog()
    {
        var files = root == null ? [] : RuntimeAssets.SceneFiles(root).ToList();
        var first = files.FirstOrDefault(e => Equal(e.Relative,startup.Path));
        if (first == null && startup.Path.Length == 0)
        {
            var matching = files.Where(e => Equal(Path.GetFileNameWithoutExtension(e.Relative),startup.Name)).Take(2).ToArray();
            if (matching.Length == 1) first = matching[0];
        }
        if (first != null) files.Remove(first);
        var launch = startup with { File = first?.FullName, Path = first?.Relative ?? startup.Path, Id = first?.Id ?? "" };
        if (root != null && WorldData.SourcePath is { } source && Equal(Path.Combine(root,"Game.cgs"),source))
            launch = launch with { File = source };
        return [launch, ..files.Select(e => new Entry(Path.GetFileNameWithoutExtension(e.Relative), e.Relative, e.FullName, e.Id))];
    }

    static bool Equal(string a,string b) => StringComparer.OrdinalIgnoreCase.Equals(a,b);
    static string Key(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("场景名不能为空");
        var key = name.Replace('\\','/');
        if (key.Contains(':') || key.Split('/').Any(p => p is "" or "." or ".."))
            throw new ArgumentException("场景名称必须是项目内的相对路径。");
        return key.EndsWith(".cgs",StringComparison.OrdinalIgnoreCase)
            ? Path.ChangeExtension(key,null) : key;
    }
    static bool Matches(string key,string name,string path)
    {
        if (Equal(key,name)) return true;
        if (path.Length == 0) return false;
        var relative = Path.ChangeExtension(path,null);
        return Equal(key,relative) || Equal("Assets/"+key,relative);
    }
    internal int Find(string name)
    {
        var key = Key(name);
        int found = -1;
        for (int i=0; i<Catalog.Length; i++)
        {
            var e = Catalog[i];
            if (!Matches(key,e.Name,e.Path) && !Equal(key,e.Id)) continue;
            if (found >= 0) throw new InvalidDataException($"场景重名，请使用完整路径 · {name}");
            found = i;
        }
        return found >= 0 ? found : throw new FileNotFoundException("场景不存在 · " + name);
    }
    internal Loaded? FindLoaded(string name)
    {
        var key = Key(name);
        return LoadedScenes.FirstOrDefault(e => Matches(key,e.Name,e.Path));
    }
    internal SceneLoadOperation Load(int index, Mode mode, bool async)
    {
        if (stopped || (uint)index >= Catalog.Length || mode is not (Mode.Single or Mode.Additive))
            throw new ArgumentOutOfRangeException(nameof(index));
        var path = Catalog[index].File ?? throw new FileNotFoundException("请先保存启动场景。");
        var operation = new SceneLoadOperation();
        Scene Read()
        {
            using var stream = GameFiles.OpenRead(path);
            var data = SceneFile.Read(stream, operation.ReadProgress, root);
            data.SourcePath = path;
            return data;
        }
        var task = async ? Task.Run(Read) : Task.FromResult(Read());
        queue.Enqueue(new(operation,index,mode,task,null));
        if (mode == Mode.Single) session.Windows?.HideAll();
        return operation;
    }
    internal SceneLoadOperation Unload(Loaded? target)
    {
        if (target == Persistent) throw new InvalidOperationException("常驻场景随游戏会话结束，不能单独卸载。");
        if (stopped || target == null || !LoadedScenes.Contains(target) || LoadedScenes.Count <= 1)
            throw new InvalidOperationException("不能卸载最后一个场景或未加载的场景。");
        var operation = new SceneLoadOperation();
        queue.Enqueue(new(operation,-1,Mode.Additive,null,target));
        return operation;
    }
    internal void Initial()
    {
        if (notified) return;
        notified = true;
        Manager.NotifyLoaded(Active,Mode.Single);
    }
    internal void Tick()
    {
        if (!queue.TryPeek(out var request) || request.Decode is { IsCompleted:false }) return;
        if (!request.Operation.Cancelled && !request.Operation.allowSceneActivation && request.Decode is { IsCompletedSuccessfully:true }) return;
        queue.Dequeue();
        try
        {
            if (request.Operation.Cancelled)
            {
                _ = request.Decode?.Exception;
                request.Operation.Finish(new OperationCanceledException("场景加载已取消。"));
                return;
            }
            if (request.Remove is { } old)
            {
                if (LoadedScenes.Count <= 1 || !LoadedScenes.Contains(old)) throw new InvalidOperationException("场景已卸载或是最后一个场景。");
                if (old == Active) Select(LoadedScenes.First(s => s != old));
                var removed = Remove([old]);
                session.SceneEdited(false,removed);
            }
            else Activate(request.Decode!.GetAwaiter().GetResult(),request.Index,request.Mode);
            request.Operation.Finish(null);
        }
        catch (Exception error)
        {
            Debug.Log(error.GetBaseException().Message);
            request.Operation.Finish(error);
        }
    }

    internal Loaded Owner(GameObject obj)
    {
        while (obj.Parent != null) obj = obj.Parent;
        if (obj.Persistent) return Persistent;
        return assigned.TryGetValue(obj,out var found) && found.LoadedNow ? found : Active;
    }
    internal GameObject[] Roots(Loaded scene) => WorldData.Objects.Where(o => o.Parent == null && Owner(o) == scene)
        .ToArray();

    void Switch(Loaded next)
    {
        var current = Active;
        current.Intensity = WorldData.SunIntensity;
        current.Shadows = WorldData.Shadows;
        Active = next;
        WorldData.Name = next.Name;
        WorldData.SourcePath = Catalog[next.Index].File;
        WorldData.Shadows = next.Shadows;
        WorldData.SunIntensity = next.Intensity;
    }

    internal bool Select(Loaded? next)
    {
        if (next == null || !LoadedScenes.Contains(next)) return false;
        if (Active == next) return true;
        var before = Active;
        // Remember the scene a root came from. Once it unloads, a persistent
        // root can return to whichever scene is active when persistence ends.
        foreach (var obj in WorldData.Objects)
            if (obj.Parent == null && (!assigned.TryGetValue(obj,out var origin) || !origin.LoadedNow && !obj.Persistent))
                assigned.AddOrUpdate(obj,Active);
        Switch(next);
        session.SceneEdited(false,[]);
        Manager.NotifyActive(before,next);
        return true;
    }

    HashSet<GameObject> Remove(Loaded[] unloading)
    {
        var networkRoots = session.Network is { Active:true, KeepAliveOnSceneLoad:true } network
            ? network.RetainedSceneRoots(actor => unloading.Contains(Owner(actor))) : null;
        var removed = new HashSet<GameObject>();
        foreach (var obj in WorldData.Objects)
        {
            var root = obj;
            while (root.Parent != null) root = root.Parent;
            if (root.Persistent)
            {
                if (obj == root) assigned.TryAdd(root,Active);
                continue;
            }
            if (!unloading.Contains(Owner(root))) continue;
            if (networkRoots?.Contains(root) == true) assigned.Remove(obj);
            else removed.Add(obj);
        }
        if (networkRoots != null) session.Network.ForgetSceneRoom(removed);
        session.Scripts.DetachScene(removed);
        WorldData.Objects.RemoveAll(removed.Contains);
        WorldData.NotifyStructureChanged();
        foreach (var old in unloading)
        {
            old.LoadedNow = false;
            LoadedScenes.Remove(old);
            Manager.NotifyUnloaded(old);
        }
        return removed;
    }

    void Activate(Scene data,int index,Mode mode)
    {
        var next = new Loaded(this,data,Catalog[index],index);
        var before = Active;
        if (mode == Mode.Single && session.Network is not { Active:true, KeepAliveOnSceneLoad:true }) session.Network.Reset();
        var removed = mode == Mode.Single ? Remove(LoadedScenes.ToArray()) : [];
        var nodes = data.Objects.ToArray();
        if (WorldData.Objects.Count != 0) ScriptReferences.Remap(nodes);
        foreach (var node in nodes) assigned.Add(node,next);
        WorldData.Objects.AddRange(nodes);
        WorldData.NotifyStructureChanged();
        LoadedScenes.Add(next);
        if (mode == Mode.Single) Switch(next);
        session.SceneEdited(mode == Mode.Single,removed,nodes);
        data.Start();
        session.Scripts.AttachScene(nodes);
        if (mode == Mode.Single) Manager.NotifyActive(before,next);
        Manager.NotifyLoaded(next,mode);
        session.Scripts.StartReady();
        if (mode == Mode.Single) session.Network.Configure();
        foreach (var obj in nodes)
            if (obj.ActiveInHierarchy && obj.Get<AudioSourceComponent>() is { PlayOnStart:true } audio)
                session.PlayAudio?.Invoke(audio);
    }

    internal void RemoveListeners(ScriptLibrary library)
    {
        foreach (var request in queue) request.Operation.RemoveListeners(library);
    }

    internal void Stop()
    {
        stopped = true;
        while (queue.TryDequeue(out var request))
        {
            if (request.Decode != null) _ = request.Decode.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            request.Operation.Finish(new OperationCanceledException("预览已停止。"));
        }
        foreach (var item in LoadedScenes) item.LoadedNow = false;
        Persistent.LoadedNow = false;
        LoadedScenes.Clear();
        Manager.Reset();
    }
}
