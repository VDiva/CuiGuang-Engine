using System.Reflection;
using CuiGuang.Runtime;

namespace CuiGuang.Core;

/// <summary>Only template reads run off-thread. Scene mutation, hooks and completion run on the game thread.</summary>
internal sealed class UiSession(PlaySession game)
{
    sealed class Window(Type type, UiModeAttribute mode)
    {
        public readonly Type Type = type;
        public readonly UiModeAttribute Mode = mode;
        public UiActor? Actor;
        public Task<object?>? Load;
        public TaskCompletionSource<UiActor?>? Opening;
        public object[]? Arguments;
        public WeakReference<object>? Template;
        public int Order;
        public bool Enabled;
        public float Remaining = -1;
    }

    readonly Dictionary<Type, Window> windows = [];
    readonly Dictionary<int, Type> indices = [];
    readonly Dictionary<GameObject, Window> visible = [];
    readonly List<Window> stack = [], snapshot = [];
    readonly Dictionary<UiLayer, Transform> layers = [];
    int nextIndex, modalOrder, structureVersion;
    bool paused, clearing;
    UiActor? rootActor;
    Task<object?>? rootLoad;
    TaskCompletionSource? rootReady;
    internal GameObject? Root { get; private set; }
    internal float DefaultDelay = 60;
    internal bool AutoUnload = true;
    internal Action<string>? Opened;
    internal Action<bool>? PauseChanged;
    internal Func<string, Task>? Tips;
    internal Func<string, float, Task>? Fx;

    static async Task<object?> Read(string path)
    {
        // Type-specific resolution keeps an unrelated file with the same short name out of the lookup.
        if (await Resources.LoadAsync<PrefabAsset>(path).ConfigureAwait(false) is { } prefab) return prefab;
        return await Resources.LoadAsync<HudAsset>(path).ConfigureAwait(false);
    }

    // Closing a window abandons its wait, not the shared Resources read.
    static void Abandon(Task<object?>? load)
    {
        if (load != null && !load.IsCompletedSuccessfully)
            _ = load.ContinueWith(static task => _ = task.Exception, TaskContinuationOptions.OnlyOnFaulted);
    }

    GameObject Instantiate(object? asset, string name, GameObject? parent)
    {
        if (asset is PrefabAsset prefab) return prefab.Instantiate(game.Scene, parent);
        if (asset is not HudAsset hud) throw new FileNotFoundException($"找不到唯一的 UI 预制体或界面资源 · {name}");
        var obj = new GameObject(name) { Parent = parent };
        hud.Apply(obj);
        game.Scene.AddObject(obj);
        return obj;
    }

    internal void EnsureRoot()
    {
        if (rootLoad != null) throw new InvalidOperationException("请等待 UiManager.InitAsync 完成。");
        CheckRoot();
        if (Root != null) return;
        Root = new GameObject("UiRoot") { Persistent = true };
        game.Scene.AddObject(Root);
    }

    void CheckRoot()
    {
        if (Root != null && structureVersion != game.Scene.StructureVersion && !game.Scene.Objects.Contains(Root))
            Clear();
    }

    internal Task InitAsync(UiActor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);
        CheckRoot();
        if (actor == rootActor) return rootReady!.Task;
        if (actor.gameObject != null || clearing) throw new InvalidOperationException("请传入新的 UI 根节点。");
        Clear();
        rootActor = actor;
        rootReady = new();
        var type = actor.GetType();
        rootLoad = Read(type.GetCustomAttribute<UiModeAttribute>()?.Asset ?? type.Name);
        return rootReady.Task;
    }

    void FinishRoot(Task<object?> load)
    {
        var actor = rootActor!;
        var ready = rootReady!;
        rootLoad = null;
        try
        {
            Root = Instantiate(load.GetAwaiter().GetResult(), actor.GetType().Name, null);
            Root.Persistent = Root.Enabled = true;
            actor.Bind(Root, -1);
            actor.BindControls();
            game.Scripts.AttachTree(Root);
            if (actor != rootActor) return;
            actor.Awake();
            if (actor != rootActor) return;
            actor.OnEnable();
            if (actor != rootActor) return;
            actor.Start();
            ready.TrySetResult();
        }
        catch (Exception error)
        {
            Debug.Log(ScriptRuntime.FormatError(error));
            ready.TrySetException(error);
            if (actor == rootActor) Clear();
        }
    }

    internal Transform Layer(UiLayer layer)
    {
        if (!Enum.IsDefined(layer)) throw new ArgumentOutOfRangeException(nameof(layer));
        EnsureRoot();
        if (layers.TryGetValue(layer, out var cached) && cached.Owner.Parent == Root &&
            game.Scene.Objects.Contains(cached.Owner)) return cached;
        var name = layer.ToString();
        var node = Root!.Children.FirstOrDefault(child => child.Name == name);
        if (node == null)
        {
            node = new GameObject(name) { Parent = Root };
            // A plain group preserves a prefab's own root canvas. Under a supplied canvas,
            // stretch the group so that child anchors use its entire reference rectangle.
            if (Root.Get<RectTransformComponent>() != null)
                node.Add(new RectTransformComponent { AnchorMin = new(0), AnchorMax = new(1), SizeDelta = new(0) });
            game.Scene.AddObject(node);
        }
        return layers[layer] = new(node);
    }

    internal Type? TypeAt(int index) => indices.GetValueOrDefault(index);
    internal UiActor? Get(Type type)
    {
        if (windows.GetValueOrDefault(type)?.Actor is not { } actor) return null;
        if (structureVersion == game.Scene.StructureVersion || game.Scene.Objects.Contains(actor.gameObject)) return actor;
        Remove(type);
        return null;
    }

    internal Task<UiActor?> Open(Type type, object[]? args)
    {
        if (type == null || type.IsAbstract || type.ContainsGenericParameters || !typeof(UiActor).IsAssignableFrom(type))
            throw new ArgumentException("需要可实例化的 UiActor 类型。", nameof(type));
        if (clearing) return Task.FromResult<UiActor?>(null);
        CheckRoot();
        var actor = Get(type);
        if (!windows.TryGetValue(type, out var window))
        {
            var mode = type.GetCustomAttribute<UiModeAttribute>() ?? new(UiLayer.Normal);
            windows.Add(type, window = new(type, mode));
            window.Load = Read(mode.Asset ?? type.Name);
        }
        if (window.Opening != null) return window.Opening.Task;
        var request = window.Opening = new();
        window.Arguments = args;
        window.Remaining = -1;
        if (actor != null) Show(window);
        return request.Task;
    }

    void Show(Window window)
    {
        var request = window.Opening!;
        var type = window.Type;
        var args = window.Arguments;
        window.Arguments = null;
        try
        {
            var actor = window.Actor;
            bool first = actor == null;
            if (actor == null)
            {
                var asset = window.Load!.GetAwaiter().GetResult();
                window.Load = null;
                if (asset == null) throw new FileNotFoundException($"找不到唯一的 UI 资源 · {window.Mode.Asset ?? type.Name}");
                actor = (UiActor)Activator.CreateInstance(type, nonPublic: true)!;
                if (window.Opening != request) return;
                var node = Instantiate(asset, type.Name, Layer(window.Mode.Mode).Owner);
                window.Template = new(asset);
                actor.Bind(node, nextIndex++);
                window.Actor = actor;
                indices.Add(actor.Index, type);
                node.Enabled = false;
                actor.BindControls();
                game.Scripts.AttachTree(node);
                if (window.Opening != request) return;
                actor.Awake();
                if (window.Opening != request) return;
            }
            var owner = actor.gameObject;
            actor.ResetAnimation();
            if (!window.Enabled || !owner.Enabled)
            {
                owner.Enabled = true;
                game.Scripts.RefreshTree(owner);
                if (window.Opening != request) return;
                window.Enabled = true;
                actor.OnEnable();
                if (window.Opening != request) return;
            }
            if (first) actor.Start();
            if (window.Opening != request) return;
            actor.Open(args ?? []);
            if (window.Opening != request) return;
            actor.OpenAnim();
            if (window.Opening != request) return;
            if (!owner.ActiveInHierarchy || !game.Scene.Objects.Contains(owner))
                throw new InvalidOperationException($"窗口在打开时被停用或销毁 · {type.Name}");

            stack.Remove(window);
            stack.Add(window);
            visible[owner] = window;
            RefreshOrder();
            if (window.Opening != request) return;
            window.Opening = null;
            request.TrySetResult(actor);
            Safe(() => Opened?.Invoke(type.Name));
        }
        catch (Exception error)
        {
            Debug.Log($"{type.Name} · {ScriptRuntime.FormatError(error)}");
            if (window.Opening == request) Remove(type);
        }
    }

    static void Safe(Action callback)
    {
        try { callback(); }
        catch (Exception error) { Debug.Log(ScriptRuntime.FormatError(error)); }
    }

    Window? FindWindow(GameObject owner)
    {
        if (visible.Count > 0)
            for (var node = owner; node != null; node = node.Parent)
                if (visible.TryGetValue(node, out var window)) return window;
        return null;
    }

    internal int OrderOf(GameObject owner) => FindWindow(owner)?.Order ?? 0;
    internal bool Allows(GameObject owner)
    {
        var window = FindWindow(owner);
        return (window?.Order ?? 0) >= modalOrder && window?.Actor?.Closing != true;
    }

    // The framework allows one normal window (the main screen). When closing
    // a specific window the caller needs to know if any normal window remains.
    internal bool CanPlay(UiActor? closing)
    {
        int allowed = closing == null ? 1 : 0;
        foreach (var window in stack)
            if (window.Mode.Mode == UiLayer.Normal && window.Actor != closing && --allowed < 0) return false;
        return true;
    }

    void RefreshOrder()
    {
        modalOrder = 0;
        for (int i = 0; i < stack.Count; i++)
        {
            var window = stack[i];
            window.Order = (int)window.Mode.Mode * (stack.Count + 1) + i + 1;
            if (window.Mode.Modal) modalOrder = Math.Max(modalOrder, window.Order);
        }
        UiInput.ClearInvalidFocus(game);
        bool pause = stack.Exists(static window => window.Mode.Mode == UiLayer.Normal);
        if (paused == pause) return;
        paused = pause;
        Safe(() => PauseChanged?.Invoke(pause));
    }

    internal void Back()
    {
        if (stack.Count != 0) Hide(stack[^1].Type);
    }

    internal UiActor? Hide(Type type)
    {
        if (!windows.TryGetValue(type, out var window)) return null;
        if (window.Opening != null && window.Order == 0) { Remove(type); return null; }
        var actor = window.Actor!;
        if (window.Order == 0) return actor;
        var request = window.Opening;
        window.Opening = null;
        Deactivate(window);
        request?.TrySetResult(null);
        // OnClose may have reopened the window or replaced it with another instance.
        if (window.Order == 0 && windows.GetValueOrDefault(type) == window && !window.Mode.Permanent)
        {
            float delay = window.Mode.AutoDestroyDelaySeconds;
            if (delay < 0) delay = DefaultDelay;
            if (delay == 0) Remove(type, AutoUnload);
            else if (float.IsFinite(delay)) window.Remaining = delay;
        }
        return actor;
    }

    void Deactivate(Window window)
    {
        var actor = window.Actor!;
        var owner = actor.gameObject;
        bool wasVisible = visible.Remove(owner);
        stack.Remove(window);
        window.Order = 0;
        actor.ResetAnimation();
        if (wasVisible) Safe(actor.OnClose);
        // OnClose can remove this instance or open it again.
        if (window.Order == 0 && window.Enabled)
        {
            window.Enabled = false;
            owner.Enabled = false;
            Safe(actor.OnDisable);
            game.Scripts.RefreshTree(owner);
        }
        RefreshOrder();
    }

    internal void Remove(Type type, bool unload = false)
    {
        if (!windows.Remove(type, out var window)) return;
        Abandon(window.Load);
        var request = window.Opening;
        window.Opening = null;
        if (window.Actor is { } actor)
        {
            indices.Remove(actor.Index);
            if (window.Order != 0 || window.Enabled) Deactivate(window);
            Safe(actor.OnDestroy);
            DestroyTree(actor.gameObject);
            if (unload && window.Template!.TryGetTarget(out var template) &&
                !windows.Values.Any(other => other.Template?.TryGetTarget(out var t) == true && t == template))
                Resources.UnloadAsset(template);
        }
        request?.TrySetResult(null);
    }

    void DestroyTree(GameObject root)
    {
        if (!game.Scene.RemoveTree(root)) return;
        var removed = game.Scene.DescendantsOf(root).ToHashSet();
        removed.Add(root);
        game.Scripts.DetachScene(removed, compact: false);
    }

    internal void HideAll()
    {
        foreach (var type in windows.Keys.ToArray()) Hide(type);
    }

    internal void RemoveAll(bool unload)
    {
        foreach (var type in windows.Keys.ToArray()) Remove(type, unload);
    }

    internal void Clear()
    {
        if (clearing) return;
        clearing = true;
        try
        {
            RemoveAll(false);
            if (Root != null)
            {
                if (rootActor != null)
                {
                    Safe(rootActor.OnDisable);
                    Safe(rootActor.OnDestroy);
                }
                DestroyTree(Root);
            }
            layers.Clear();
            Root = null;
            rootActor = null;
            Abandon(rootLoad);
            rootLoad = null;
            rootReady?.TrySetCanceled();
            rootReady = null;
        }
        finally { clearing = false; }
    }

    internal void Tick(float dt)
    {
        CheckRoot();
        if (rootLoad != null)
        {
            if (!rootLoad.IsCompleted) return;
            FinishRoot(rootLoad);
            if (rootLoad != null) return;
        }
        // Callbacks may open, remove or replace entries while this frame is being processed.
        bool changed = structureVersion != game.Scene.StructureVersion;
        structureVersion = game.Scene.StructureVersion;
        if (windows.Count == 0) return;
        snapshot.AddRange(windows.Values);
        foreach (var window in snapshot)
        {
            if (windows.GetValueOrDefault(window.Type) != window) continue;
            if (window.Load is { } load)
            {
                if (load.IsCompleted) Show(window);
                continue;
            }
            var actor = window.Actor!;
            if (changed && !game.Scene.Objects.Contains(actor.gameObject)) Remove(window.Type);
            else if (window.Order > 0)
            {
                if (!actor.gameObject.ActiveInHierarchy) Hide(window.Type);
                else actor.Transition.Tick(dt);
            }
            else if (window.Remaining > 0 && (window.Remaining -= dt) <= 0)
                Remove(window.Type, AutoUnload);
        }
        snapshot.Clear();
    }
}
