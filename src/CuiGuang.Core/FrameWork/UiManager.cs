using System.Reflection;
using CuiGuang.Core;

namespace FrameWork;

public enum MessageType { NetMessage = 1, UiMessage, Animation, Game }
public enum UiMessageType { Show, Hide, Remove }

/// <summary>Per-session window cache. Pending opens coalesce and hide/remove invalidate them.</summary>
public static class UiManager
{
    sealed class Window(UiActor actor, UiModeAttribute mode)
    {
        public readonly UiActor Actor = actor;
        public readonly UiModeAttribute Mode = mode;
        public readonly TaskCompletionSource<UiActor?> Opened = new();
        public TimeData? Timeout;
        public bool Visible;
    }

    static readonly Dictionary<Type, Window> windows = [];
    static readonly Dictionary<int,Type> indices = [];
    static readonly Dictionary<GameObject, int> layers = [];
    static readonly List<Type> order = [];
    static UiActor? root;
    public static UiActor? Root => root;
    static UnityEngine.Camera? camera;
    static bool paused;
    static int nextIndex;
    static bool listening;
    public static float DefaultAutoDestroyDelaySeconds = 60f;
    public static event Action<string>? OnUiOpened;
    public static event Action<bool>? OnGameplayPauseChanged;
    public static Func<string, Task>? TipsHandler;
    public static Func<string, float, Task>? UiFxHandler;
    public static Task ShowTips(string tips) => TipsHandler?.Invoke(tips)
        ?? throw new InvalidOperationException("尚未设置 TipsHandler。");
    public static Task ShowUiFx(string name, float time) => UiFxHandler?.Invoke(name,time)
        ?? throw new InvalidOperationException("尚未设置 UiFxHandler。");

    public static void Init()
    {
        if (listening) return;
        foreach (var action in new[] { UiMessageType.Show, UiMessageType.Hide, UiMessageType.Remove })
            EventMrg.Subscribe<int>(MessageType.UiMessage, action, id =>
            {
                if (id == -1)
                {
                    foreach (var slot in windows.Values.ToArray())
                        if (!slot.Actor.Disposed) slot.Actor.Dispatch(action,id);
                }
                else if (indices.TryGetValue(id,out var type) && windows.TryGetValue(type,out var slot))
                    slot.Actor.Dispatch(action,id);
            });
        listening = true;
    }

    public static void Init(UiActor uiRoot)
    {
        ArgumentNullException.ThrowIfNull(uiRoot);
        Init();
        if (root == uiRoot) return;
        RemoveAllUi();
        root?.Dispose();
        root = uiRoot;
    }
    public static Task InitAsync(UiActor uiRoot) { Init(uiRoot); return uiRoot.Initialization; }
    internal static bool IsRoot(Actor actor) => root == actor;
    public static UiActor? GetUiByType(Type type) => windows.GetValueOrDefault(type)?.Actor;
    public static UnityEngine.Transform GetTransform(UiModeAttribute mode) => GetTransform(mode.Mode);
    public static UnityEngine.Transform GetTransform(Mode mode)
    {
        if (root is not { isInit:true }) throw new InvalidOperationException("请等待 UiManager.InitAsync 完成。");
        if (root.transform.Find(mode.ToString()) is { } layer) return layer;
        var node = new UnityEngine.GameObject(mode.ToString());
        node.transform.SetParent(root.transform, false);
        return node.transform;
    }
    public static UnityEngine.Camera? GetCamera()
    {
        if (root is not { isInit:true }) return null;
        if (camera) return camera;
        var obj = root.GetGameObject();
        camera = obj.GetComponentInChildren<UnityEngine.Camera>(true);
        // CGS only allows render cameras at scene level. Converted UI prefabs keep their
        // local camera transform as a child, without creating a second rendering pass.
        if (camera == null && obj.transform.Find("Camera") is { } marker)
            camera = new UnityEngine.Camera { Host = marker.gameObject };
        return camera;
    }

    public static T? GetUi<T>() where T : UiActor => windows.GetValueOrDefault(typeof(T))?.Actor is T { isInit: true } ui ? ui : null;
    public static bool IsOpenUi<T>() where T : UiActor => GetUi<T>() != null;
    public static bool IsShowUi<T>() where T : UiActor => windows.GetValueOrDefault(typeof(T))?.Visible == true;
    public static bool IsCanPlay() => !paused;
    public static async Task<T?> OpenUi<T>(object[]? objs = null) where T : UiActor =>
        (T?)await OpenUi(typeof(T), objs);
    public static Task<UiActor?> OpenUi(int index, object[]? objs = null) =>
        indices.TryGetValue(index,out var type) ? OpenUi(type,objs) : Task.FromResult<UiActor?>(null);

    public static Task<UiActor?> OpenUi(Type type, object[]? objects = null)
    {
        if (windows.TryGetValue(type, out var window))
        {
            if (!window.Opened.Task.IsCompleted) return window.Opened.Task;
            return Task.FromResult(Show(window, objects));
        }
        if (type.IsAbstract || !typeof(UiActor).IsAssignableFrom(type))
            throw new ArgumentException("需要可实例化的 UiActor。", nameof(type));
        var mode = type.GetCustomAttribute<UiModeAttribute>() ?? new UiModeAttribute(Mode.Normal);
        var parent = root == null ? null : GetTransform(mode);
        var ctor = type.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            null, [typeof(UnityEngine.Transform)], null);
        var ui = (UiActor)(ctor?.Invoke([parent]) ?? Activator.CreateInstance(type, nonPublic:true))!;
        ui.Parent = parent;
        ui.SetIndex(nextIndex++);
        indices.Add(ui.GetIndex(),type);
        window = new Window(ui,mode);
        windows.Add(type,window);
        ui.Finished = _ =>
        {
            if (windows.GetValueOrDefault(type) == window)
                window.Opened.TrySetResult(Show(window, objects));
        };
        return window.Opened.Task;
    }

    static UiActor? Show(Window window, object[]? args)
    {
        var ui = window.Actor;
        try
        {
            Timer.DestroyTimer(window.Timeout);
            window.Timeout = null;
            var type = ui.GetType();
            window.Visible = true;
            order.Remove(type);
            order.Add(type);
            ui.GetGameObject().SetActive(true);
            ui.SyncActive();
            ui.Open(args ?? []);
            if (ui.Disposed || !window.Visible) return null;
            ui.OpenAnim();
            RefreshLayers();
            OnUiOpened?.Invoke(type.Name);
            return ui;
        }
        catch (Exception ex)
        {
            CuiGuang.Debug.Log(ex.GetBaseException().Message);
            ui.Dispose();
            return null;
        }
    }

    static void RefreshLayers()
    {
        layers.Clear();
        bool hasNormal = false;
        for (var i = 0; i < order.Count; i++)
        {
            var slot = windows[order[i]];
            layers[slot.Actor.GetGameObject().Raw] = (int)slot.Mode.Mode * (order.Count + 1) + i + 1;
            hasNormal |= slot.Mode.Mode == Mode.Normal;
        }
        FrameworkLauncher.UiVersion++;
        if (hasNormal == paused) return;
        paused = hasNormal;
        try { OnGameplayPauseChanged?.Invoke(paused); }
        catch (Exception ex) { CuiGuang.Debug.Log(ex.Message); }
    }

    public static int GetLayer(GameObject owner)
    {
        for (GameObject? obj = owner; obj != null; obj = obj.Parent)
            if (layers.TryGetValue(obj, out var value)) return value;
        return 0;
    }

    public static T? HideUi<T>() where T : UiActor => (T?)HideUi(typeof(T));
    public static void HideUi(int index)
    {
        if (indices.TryGetValue(index,out var type)) HideUi(type);
    }
    public static UiActor? HideUi(Type type)
    {
        if (!windows.TryGetValue(type,out var slot)) return null;
        var ui = slot.Actor;
        if (!slot.Opened.Task.IsCompleted) { ui.Dispose(); return null; }
        if (!slot.Visible) return ui;
        order.Remove(type);
        slot.Visible = false;
        ui.GetGameObject().SetActive(false);
        try { ui.SyncActive(); ui.OnClose(); }
        catch (Exception ex) { CuiGuang.Debug.Log(ex.Message); }
        RefreshLayers();
        if (!ui.Disposed && !slot.Visible && !slot.Mode.Permanent)
        {
            var delay = slot.Mode.AutoDestroyDelaySeconds;
            if (delay < 0) delay = DefaultAutoDestroyDelaySeconds;
            if (delay <= 0) ui.Dispose();
            else slot.Timeout = Timer.DelayCall(delay, ui.Dispose, true);
        }
        return ui;
    }

    internal static void Forget(UiActor actor)
    {
        if (root == actor) { root = null; camera = null; }
        var type = actor.GetType();
        if (!windows.TryGetValue(type,out var slot) || slot.Actor != actor) return;
        windows.Remove(type);
        indices.Remove(actor.GetIndex());
        Timer.DestroyTimer(slot.Timeout);
        order.Remove(type);
        RefreshLayers();
        slot.Opened.TrySetResult(null);
    }

    public static void HideAllUi() { foreach (var type in windows.Keys.ToArray()) HideUi(type); }
    public static void RemoveAllUi() { foreach (var type in windows.Keys.ToArray()) RemoveUi(type); }
    public static void RemoveUi<T>() where T : UiActor => RemoveUi(typeof(T));
    public static void RemoveUi(int index)
    {
        if (indices.TryGetValue(index,out var type)) RemoveUi(type);
    }
    public static void RemoveUi(Type type) => windows.GetValueOrDefault(type)?.Actor.Dispose();
    public static void Back() { if (order.Count > 0) HideUi(order[^1]); }

    internal static void Reset()
    {
        OnUiOpened = null;
        OnGameplayPauseChanged = null;
        TipsHandler = null;
        UiFxHandler = null;
        RemoveAllUi();
        root?.Dispose();
        root = null;
        indices.Clear();
        nextIndex = 0;
        listening = false;
        paused = false;
        DefaultAutoDestroyDelaySeconds = 60;
    }
}
