using System.Diagnostics.CodeAnalysis;
using CuiGuang.Core;
using ObjectView = UnityEngine.GameObject;

namespace FrameWork;

/// <summary>Only registered local assets can be loaded. All aliases for one typed entry share one cache slot.</summary>
public static partial class ABMrg
{
    sealed class Slot(AssetIndex.Entry entry, Type type)
    {
        public readonly Lazy<object> Data = new(() =>
        {
            if (entry.ScriptType != null)
                return UnityEngine.Resources.ReadScriptAsset(entry,type)
                    ?? throw new InvalidDataException($"无法创建配置资源 {entry.Relative}  ·  {entry.ScriptType}");
            var view = type == typeof(UnityEngine.Object) ? entry.UnityType! : type;
            var value = entry.Read(view);
            if (view != typeof(ObjectView)) return value;
            var prefab = (PrefabAsset)value;
            var wrapper = ObjectView.Wrap(prefab.Root);
            wrapper.Template = prefab;
            return wrapper;
        });
        public readonly bool NeedsGameThread = entry.ScriptType != null || type == typeof(ObjectView) || type == typeof(UnityEngine.Object);
        public int References;
    }

    static readonly object gate = new();
    static AssetIndex? index;
    static readonly Dictionary<(AssetIndex.Entry, Type), Slot> cache = [];
    static readonly HashSet<GameObject> instances = [];
    static readonly Dictionary<GameObject,(Type Type, string Name, Slot Slot)> actorTemplates = [];
    public static bool IsInitialized => index != null;
    // A classic editor preview can reuse the same script assembly across play sessions.
    public static long IndexVersion { get; private set; }
    public static IReadOnlyList<AssetAddress> Addresses => index?.Addresses() ?? [];
    public static Task Init() => IsInitialized ? Task.CompletedTask :
        Task.FromException(new InvalidOperationException("请先启动 PlaySession 或 FrameworkLauncher。"));

    internal static void Reset(AssetIndex? next)
    {
        ResetScenes();
        lock (gate)
        {
            cache.Clear();
            index = next;
            IndexVersion++;
        }
        instances.Clear();
        actorTemplates.Clear();
    }

    static Slot Retain(Type type, string name)
    {
        lock (gate)
        {
            var source = index ?? throw new InvalidOperationException("框架尚未启动。");
            var entry = source.Find(type, name, true)!;
            if (!cache.TryGetValue((entry,type), out var slot))
                cache.Add((entry,type), slot = new(entry, type));
            slot.References++;
            return slot;
        }
    }

    static Slot? Lookup(Type type, string name) => index?.Find(type,name) is { } entry
        ? cache.GetValueOrDefault((entry,type)) : null;

    public static bool HasAsset<T>(string name) => index?.Find(typeof(T), name) != null;
    public static int GetRefCount<T>(string name)
    {
        lock (gate) return Lookup(typeof(T),name)?.References ?? 0;
    }
    public static bool TryGetLoaded<T>(string name, [MaybeNullWhen(false)] out T asset)
    {
        lock (gate)
        {
            if (Lookup(typeof(T),name) is { Data.IsValueCreated: true } slot)
            {
                asset = (T)slot.Data.Value;
                return true;
            }
            asset = default;
            return false;
        }
    }

    // Match the original return value. Only the release that evicts the asset returns true.
    static bool Release(Type type, string name, bool force, Slot? expected = null)
    {
        lock (gate)
        {
            if (index?.Find(type,name) is not { } entry || !cache.TryGetValue((entry,type), out var slot) ||
                (expected != null && expected != slot)) return false;
            if (!force && --slot.References > 0) return false;
            return cache.Remove((entry,type));
        }
    }
    public static bool ReleaseAsset<T>(string name, bool force = false) => Release(typeof(T),name,force);

    /// <summary>Open an independent read-only cursor, without retaining a cached asset.
    /// Dispose the stream or transfer ownership to the video player.</summary>
    public static Stream LoadStream(string name)
    {
        AssetIndex source;
        lock (gate) source = index ?? throw new InvalidOperationException("框架尚未启动。");
        return source.OpenStream(name);
    }

    public static T Load<T>(string name)
    {
        var slot = Retain(typeof(T),name);
        try { return (T)slot.Data.Value; }
        catch { Release(typeof(T),name,false,slot); throw; }
    }

    static async Task<(T,Slot)> AcquireAsync<T>(string name, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var slot = Retain(typeof(T),name);
        try
        {
            // Decode managed asset data off the UI thread. Unity-compatible object views
            // are created only on the game thread.
            if (!slot.NeedsGameThread && !slot.Data.IsValueCreated)
                await Task.Run(() => slot.Data.Value, token);
            token.ThrowIfCancellationRequested();
            lock (gate)
                if (Lookup(typeof(T),name) != slot) throw new OperationCanceledException("资源已释放或游戏已停止。");
            return ((T)slot.Data.Value, slot);
        }
        catch { Release(typeof(T),name,false,slot); throw; }
    }

    public static async Task<T> LoadAsync<T>(string name, CancellationToken cancellationToken = default) =>
        (await AcquireAsync<T>(name,cancellationToken)).Item1;

    public static async Task PreloadAsync<T>(IEnumerable<string> names, CancellationToken cancellationToken = default)
    {
        var held = new List<(string,Slot)>();
        var source = index;
        try
        {
            foreach (var name in names)
            {
                if (source != index) throw new OperationCanceledException("场景已更换。");
                var (_, slot) = await AcquireAsync<T>(name,cancellationToken);
                held.Add((name,slot));
            }
        }
        catch
        {
            foreach (var (name,slot) in held) Release(typeof(T),name,false,slot);
            throw;
        }
    }

    static ObjectView Add(Scene scene, GameObject root, bool deferEnable = false)
    {
        if (deferEnable) root.Enabled = false;
        instances.Add(root);
        if (PlaySession.Current is { } game && game.Scene == scene) game.Scripts.AttachTree(root);
        FrameworkLauncher.UiVersion++;
        return ObjectView.Wrap(root);
    }

    public static async Task<ObjectView> InstantiateAsync(string name, UnityEngine.Transform? parent = null,
        CancellationToken cancellationToken = default)
    {
        var scene = FrameworkLauncher.Scene;
        var (asset,slot) = await AcquireAsync<PrefabAsset>(name,cancellationToken);
        try
        {
            if (!FrameworkLauncher.IsRunning || FrameworkLauncher.Scene != scene)
                throw new OperationCanceledException("场景已更换。");
            return Add(scene, asset.Instantiate(scene, parent?.gameObject.Raw));
        }
        finally { Release(typeof(PrefabAsset),name,false,slot); }
    }

    internal static ObjectView Spawn(ActorInfoAttribute info, GameObject? parent, bool ui)
    {
        var scene = FrameworkLauncher.Scene;
        var name = info.PrefabName;
        var relative = info.PackName + "/" + name;
        if (HasAsset<PrefabAsset>(relative + ".prefab")) name = relative + ".prefab";
        else if (ui && HasAsset<HudAsset>(relative + ".cgui")) name = relative + ".cgui";
        bool hud = ui && !HasAsset<PrefabAsset>(name) && HasAsset<HudAsset>(name);
        var type = hud ? typeof(HudAsset) : typeof(PrefabAsset);
        var slot = Retain(type,name);
        try
        {
            GameObject root;
            if (hud)
            {
                if (parent != null && !scene.Objects.Contains(parent)) throw new InvalidOperationException("找不到 UI 根节点。");
                root = new GameObject(Path.GetFileNameWithoutExtension(name)) { Parent = parent };
                ((HudAsset)slot.Data.Value).Apply(root);
                scene.Objects.Add(root);
            }
            else root = ((PrefabAsset)slot.Data.Value).Instantiate(scene,parent);
            // Siblings share deserialization and mesh buffers while any actor is alive.
            actorTemplates.Add(root,(type,name,slot));
            return Add(scene,root,true);
        }
        catch { Release(type,name,false,slot); throw; }
    }

    static bool ForgetInstance(GameObject root)
    {
        if (!instances.Remove(root)) return false;
        if (actorTemplates.Remove(root,out var held)) Release(held.Type,held.Name,false,held.Slot);
        return true;
    }

    public static void ReleaseInstantiate(ObjectView instance)
    {
        if (instance == null || !ForgetInstance(instance.Raw)) return;
        var scene = FrameworkLauncher.Scene;
        foreach (var child in scene.DescendantsOf(instance.Raw))
        {
            ForgetInstance(child);
            ObjectView.Wrap(child).Removed = true;
        }
        instance.Raw.Enabled = false;
        instance.Removed = true;
        scene.RemoveTree(instance.Raw);
        FrameworkLauncher.UiVersion++;
    }

    internal static void RemoveInstances(Scene scene)
    {
        foreach (var root in instances.ToArray()) ReleaseInstantiate(ObjectView.Wrap(root));
        instances.Clear();
    }
    internal static void ForgetScene(HashSet<GameObject> removed)
    {
        foreach (var obj in removed) ForgetInstance(obj);
    }
}
