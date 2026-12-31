namespace CuiGuang.Core;

/// <summary>Window operations run on the game thread and belong to the active play session.</summary>
public static class UiManager
{
    static UiSession? Current => PlaySession.Current?.Windows;
    static UiSession State => PlaySession.Current is { } game
        ? game.Windows ??= new(game) : throw new InvalidOperationException("请先启动 PlaySession。");

    public static float DefaultAutoDestroyDelaySeconds
    {
        get => Current?.DefaultDelay ?? 60;
        set => State.DefaultDelay = value;
    }
    public static bool AutoUnloadMemoryOnAutoDestroy
    {
        get => Current?.AutoUnload ?? true;
        set => State.AutoUnload = value;
    }
    public static event Action<string> OnUiOpened
    {
        add => State.Opened += value;
        remove { if (Current is { } state) state.Opened -= value; }
    }
    public static event Action<bool> OnGameplayPauseChanged
    {
        add => State.PauseChanged += value;
        remove { if (Current is { } state) state.PauseChanged -= value; }
    }
    public static Func<string, Task>? TipsHandler
    {
        get => Current?.Tips;
        set => State.Tips = value;
    }
    public static Func<string, float, Task>? UiFxHandler
    {
        get => Current?.Fx;
        set => State.Fx = value;
    }
    public static Task ShowTips(string tips) => TipsHandler?.Invoke(tips)
        ?? throw new InvalidOperationException("请先设置 UiManager.TipsHandler。");
    public static Task ShowUiFx(string name, float seconds) => UiFxHandler?.Invoke(name, seconds)
        ?? throw new InvalidOperationException("请先设置 UiManager.UiFxHandler。");

    public static GameObject? Root => Current?.Root;
    public static void Init() => State.EnsureRoot();
    public static Task InitAsync(UiActor root) => State.InitAsync(root);
    public static Transform GetTransform(UiLayer layer) => State.Layer(layer);
    public static Transform GetTransform(UiModeAttribute mode) => GetTransform(mode.Mode);
    public static GameObject? GetCamera() => Root is { } root
        ? PlaySession.Current!.Scene.DescendantsOf(root).Prepend(root).FirstOrDefault(UiLayout.HasCamera) : null;

    /// <summary>First load completes during Step. Overlapping opens use the first request's arguments.</summary>
    public static async Task<T?> OpenUi<T>(object[]? objs = null) where T : UiActor =>
        (T?)await OpenUi(typeof(T), objs);
    public static Task<UiActor?> OpenUi(Type type, object[]? objects = null) => State.Open(type, objects);
    public static Task<UiActor?> OpenUi(int index, object[]? objs = null) =>
        Current?.TypeAt(index) is { } type ? OpenUi(type, objs) : Task.FromResult<UiActor?>(null);

    public static UiActor? GetUiByType(Type type) => Current?.Get(type);
    public static T? GetUi<T>() where T : UiActor => (T?)GetUiByType(typeof(T));
    public static bool IsOpenUi<T>() where T : UiActor => GetUi<T>() != null;
    public static bool IsShowUi<T>() where T : UiActor => GetUi<T>()?.gameObject.ActiveInHierarchy == true;
    public static bool IsCanPlay(UiActor? closingUi = null) => Current?.CanPlay(closingUi) ?? true;
    public static int GetLayer(GameObject owner) => Current?.OrderOf(owner) ?? 0;

    public static T? HideUi<T>() where T : UiActor => (T?)HideUi(typeof(T));
    public static UiActor? HideUi(Type type) => Current?.Hide(type);
    public static void HideUi(int index) { if (Current?.TypeAt(index) is { } type) HideUi(type); }
    public static void RemoveUi<T>() where T : UiActor => RemoveUi(typeof(T));
    public static void RemoveUi(Type type) => Current?.Remove(type);
    public static void RemoveUi(int index) { if (Current?.TypeAt(index) is { } type) RemoveUi(type); }
    public static void Back() => Current?.Back();
    public static void HideAllUi() => Current?.HideAll();
    public static void RemoveAllUi(bool unloadMemory = false) => Current?.RemoveAll(unloadMemory);
}
