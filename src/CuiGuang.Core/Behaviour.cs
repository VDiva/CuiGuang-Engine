using System.Collections;
using System.Numerics;
using CuiGuang.Core;

namespace CuiGuang;

// These values are scoped to the current game thread, also used by the preview.
public static class Time
{
    public static float deltaTime { get; internal set; }
    public static float time { get; internal set; }
    public static int frameCount { get; internal set; }
    public static float unscaledTime { get; internal set; }
    public static float unscaledDeltaTime { get; internal set; }
    public static float timeScale { get; set; } = 1;
    public const float fixedDeltaTime = 1f / 60;
}
public static partial class Input
{
    static HashSet<string> keys = new(StringComparer.OrdinalIgnoreCase);
    static HashSet<string> down = new(StringComparer.OrdinalIgnoreCase);
    static HashSet<string> up = new(StringComparer.OrdinalIgnoreCase);
    static readonly PadButtons[] padButtonsPrev = new PadButtons[4];
    static readonly PadButtons[] padButtonsCurr = new PadButtons[4];
    static readonly PadButtons[] padButtonsDown = new PadButtons[4];
    static readonly PadButtons[] padButtonsUp = new PadButtons[4];
    static Vector2 previousMouse, pendingScroll;
    static bool hasMouseSample, cursorLocked;

    public static Vector2 MousePosition { get; private set; }
    public static Vector2 MouseDelta { get; private set; }
    public static Vector2 MouseScrollDelta { get; private set; }
    public static event Action<bool>? CursorLockChanged;
    internal static void RemoveListeners(ScriptLibrary library) => CursorLockChanged = library.Detach(CursorLockChanged);
    public static bool CursorLocked
    {
        get => cursorLocked;
        set
        {
            if (cursorLocked == value) return;
            cursorLocked = value;
            CursorLockChanged?.Invoke(value);
        }
    }

    // Update an event callback's cursor without consuming key transitions for the next tick.
    public static void PointerMoved(Vector2 pixel) => MousePosition = pixel;
    public static void AddMouseDelta(Vector2 delta) => MouseDelta += delta;
    public static void PointerScrolled(Vector2 delta) => pendingScroll += delta;
    public static void PointerScrolled(float vertical) => pendingScroll.Y += vertical;

    internal static void ResetPointerState()
    {
        hasMouseSample = false;
        previousMouse = default;
        MouseDelta = default;
        MouseScrollDelta = default;
        pendingScroll = default;
        Array.Clear(padButtonsPrev);
        Array.Clear(padButtonsCurr);
        Array.Clear(padButtonsDown);
        Array.Clear(padButtonsUp);
        CursorLocked = false;
    }

    public static void Sample(IEnumerable<string> current, Vector2 mouse = default)
    {
        Span<GamepadState> devices = stackalloc GamepadState[4];
        int n = XInput.Poll(devices);
        Sample(current, mouse, devices[..n]);
    }
    /// <summary>Explicit device snapshots isolate replay and simulation from live controllers.</summary>
    public static void Sample(IEnumerable<string> current, Vector2 mouse, ReadOnlySpan<GamepadState> devices)
    {
        up.Clear(); down.Clear();
        foreach (var key in keys) up.Add(key);
        foreach (var key in current) Hold(key);
        Array.Copy(padButtonsCurr, padButtonsPrev, 4);
        Array.Clear(padButtonsCurr);
        ApplyGamepads(devices);
        for (int i = 0; i < padCount; i++)
            padButtonsCurr[pads[i].Slot] = pads[i].Buttons;
        for (int slot = 0; slot < 4; slot++)
        {
            padButtonsDown[slot] = padButtonsCurr[slot] & ~padButtonsPrev[slot];
            padButtonsUp[slot] = padButtonsPrev[slot] & ~padButtonsCurr[slot];
        }
        keys.ExceptWith(up);
        PlaySession.Current?.Controls?.Sample();
        MouseDelta = hasMouseSample ? mouse - previousMouse : Vector2.Zero;
        previousMouse = mouse;
        hasMouseSample = true;
        MousePosition = mouse;
        MouseScrollDelta = pendingScroll;
        pendingScroll = Vector2.Zero;
    }

    public static void Sample(IEnumerable<string> current, Vector2 mouse, Vector2 scrollDelta, ReadOnlySpan<GamepadState> devices)
    {
        pendingScroll += scrollDelta;
        Sample(current, mouse, devices);
    }

    public static int GamepadCount => padCount;
    public static bool IsGamepadConnected(int slot) => TryGetGamepad(slot, out _);
    public static bool TryGetGamepad(int slot, out GamepadState state)
    {
        if ((uint)slot < 4)
        {
            for (int i = 0; i < padCount; i++)
                if (pads[i].Slot == slot) { state = pads[i]; return true; }
        }
        state = default;
        return false;
    }
    public static Vector2 GetGamepadLeftStick(int slot)
    {
        if (!TryGetGamepad(slot, out var pad)) return Vector2.Zero;
        var left = Stick(pad.LeftX, pad.LeftY, 7849);
        int dx = ((pad.Buttons & PadButtons.Right) != 0 ? 1 : 0) - ((pad.Buttons & PadButtons.Left) != 0 ? 1 : 0);
        int dy = ((pad.Buttons & PadButtons.Up) != 0 ? 1 : 0) - ((pad.Buttons & PadButtons.Down) != 0 ? 1 : 0);
        return dx != 0 || dy != 0 ? new Vector2(dx, dy) : left;
    }
    public static Vector2 GetGamepadRightStick(int slot) =>
        TryGetGamepad(slot, out var pad) ? Stick(pad.RightX, pad.RightY, 8689) : Vector2.Zero;
    public static float GetGamepadLeftTrigger(int slot) =>
        TryGetGamepad(slot, out var pad) ? Trigger(pad.LeftTrigger) : 0f;
    public static float GetGamepadRightTrigger(int slot) =>
        TryGetGamepad(slot, out var pad) ? Trigger(pad.RightTrigger) : 0f;
    public static bool GetGamepadButton(int slot, PadButtons button) =>
        (uint)slot < 4 && (padButtonsCurr[slot] & button) != 0;
    public static bool GetGamepadButtonDown(int slot, PadButtons button) =>
        (uint)slot < 4 && (padButtonsDown[slot] & button) != 0;
    public static bool GetGamepadButtonUp(int slot, PadButtons button) =>
        (uint)slot < 4 && (padButtonsUp[slot] & button) != 0;

    public static bool anyKey => keys.Count != 0;
    public static bool anyKeyDown => down.Count != 0;
    public static bool GetKey(string name) => keys.Contains(name);
    public static string[] PressedKeys() => keys.ToArray();
    public static bool GetKeyDown(string name) => down.Contains(name);
    public static bool GetKeyUp(string name) => up.Contains(name);
    public static float GetAxis(string name) => name switch
    {
        "Horizontal" => Axis(GetButton("MoveRight"), GetButton("MoveLeft"), move.X),
        "Vertical" => Axis(GetButton("MoveForward"), GetButton("MoveBack"), move.Y),
        "LookHorizontal" or "RightStickX" => look.X,
        "LookVertical" or "RightStickY" => look.Y,
        "LeftTrigger" => leftTrigger,
        "RightTrigger" => rightTrigger,
        "Mouse X" => MouseDelta.X,
        "Mouse Y" => MouseDelta.Y,
        "Mouse ScrollWheel" => MouseScrollDelta.Y,
        _ => 0
    };
}

public static class Debug
{
    public static Action<string>? Sink { get; set; }
    public static void Log(object? value) => Sink?.Invoke(value?.ToString() ?? "null");
}

public sealed class Transform(GameObject owner)
{
    public GameObject Owner => owner;
    static Matrix4x4 Matrix(GameObject node) => node.Get<RectTransformComponent>() != null
        ? UiView.ScriptTransform(node) : node.World;
    public Vector3 position
    {
        get => Matrix(owner).Translation;
        set
        {
            if (owner.Get<RectTransformComponent>() == null) { owner.WorldPosition = value; return; }
            if (owner.Parent == null) { localPosition = value; return; }
            if (!Matrix4x4.Invert(Matrix(owner.Parent), out var inverse))
                throw new InvalidOperationException("无法将世界坐标转换到父级空间。");
            localPosition = Vector3.Transform(value, inverse);
        }
    }

    static Vector2 AnchorOffset(GameObject owner, RectTransformComponent rect)
    {
        if (owner.Parent?.Get<RectTransformComponent>() is not {} parent) return default;
        var root = owner.Parent;
        while (root.Parent?.Get<RectTransformComponent>() != null) root = root.Parent;
        var canvas = root.Get<CanvasComponent>();
        var viewport = canvas == null ? Vector2.Zero :
            canvas.Viewport == default ? canvas.ReferenceResolution : canvas.Viewport;
        var box = UiLayout.Resolve(owner.Parent, viewport.X, viewport.Y).Box;
        return new Vector2(box.Width, box.Height) / box.Scale *
            (rect.AnchorMin + rect.Pivot * (rect.AnchorMax - rect.AnchorMin) - parent.Pivot);
    }

    public Vector3 localPosition
    {
        get
        {
            if (owner.Get<RectTransformComponent>() is not {} rect || UiLayout.IsWorldRoot(owner)) return owner.Position;
            if (owner.Parent?.Get<RectTransformComponent>() == null && owner.Get<CanvasComponent>() != null)
                return owner.Parent != null && Matrix4x4.Invert(owner.Parent.World, out var inverse)
                    ? Vector3.Transform(position, inverse) : position;
            return new Vector3(AnchorOffset(owner, rect) + rect.AnchoredPosition, owner.Position.Z);
        }
        set
        {
            if (owner.Get<RectTransformComponent>() is {} rect && !UiLayout.IsWorldRoot(owner))
                rect.AnchoredPosition = new Vector2(value.X, value.Y) - AnchorOffset(owner, rect);
            owner.Position = value;
        }
    }
    public Vector3 eulerAngles { get => owner.Rotation; set => owner.Rotation = value; }
    public Quaternion localRotation { get => owner.LocalRotation; set => owner.LocalRotation = value; }
    public Quaternion rotation { get => owner.WorldRotation; set => owner.WorldRotation = value; }
    public Vector3 localScale { get => owner.Scale; set => owner.Scale = value; }
    public void Translate(Vector3 movement) => position += movement;
    public void Rotate(Vector3 angles) => owner.Rotation += angles;
}

public record WaitForSeconds(float Seconds);

public abstract class Behaviour
{
    public GameObject gameObject { get; private set; } = null!;
    public Transform transform { get; private set; } = null!;
    public Scene scene { get; private set; } = null!;
    internal ScriptComponent? Spec;
    internal ScriptRuntime? Runtime;
    internal bool Destroyed;
    readonly List<Coroutine> jobs = [];
    internal bool HasJobs => jobs.Count != 0;
    long jobPass;
    public Coroutine StartCoroutine(IEnumerator routine) => StartJob(routine);
    internal Coroutine StartJob(IEnumerator routine)
    {
        ArgumentNullException.ThrowIfNull(routine);
        var job = new Coroutine(routine) { LastPass = jobPass };
        if (Destroyed) throw new InvalidOperationException("行为已销毁");
        jobs.Add(job);
        if (jobs.Count == 1) Runtime?.MarkJobs(Spec!);
        try { job.Advance(); }
        finally { if (job.Done) jobs.Remove(job); }
        return job;
    }
    public void StopCoroutine(Coroutine job)
    {
        if (jobs.Remove(job)) job.Cancel();
    }
    public void StopCoroutine(IEnumerator routine)
    {
        var job = jobs.Find(j=>ReferenceEquals(j.Root,routine));
        if (job != null) StopCoroutine(job);
    }
    public void StopAllCoroutines()
    {
        while (jobs.Count > 0) StopCoroutine(jobs[^1]);
    }
    public T? GetComponent<T>() where T : class => gameObject.GetComponent<T>();
    public T[] GetComponents<T>() where T : class => gameObject.GetComponents<T>();
    public T? AddComponent<T>() where T : class => gameObject.AddComponent<T>();
    public void Destroy(GameObject target, float delay = 0) => Runtime?.ScheduleDestroy(target, delay);
    public void Destroy(Component target, float delay = 0) => Runtime?.ScheduleDestroy(target, delay);
    public void Destroy(Behaviour target, float delay = 0)
    {
        if (target.Spec is { } spec) Destroy(spec, delay);
    }
    public GameObject Instantiate(PrefabAsset prefab, GameObject? parent = null)
    {
        var instance = prefab.Instantiate(scene, parent);
        Runtime?.AttachTree(instance);
        return instance;
    }
    public GameObject Instantiate(GameObject template)
    {
        var copy = scene.DuplicateTree(template);
        Runtime?.AttachTree(copy);
        return copy;
    }
    public GameObject? Find(string name) => scene.Objects.FirstOrDefault(o => o.Name == name);
    internal void Bind(Scene world, GameObject owner, ScriptComponent spec, ScriptRuntime runtime)
    {
        Spec = spec; Runtime = runtime;
        scene = world; gameObject = owner; transform = new Transform(owner);
    }
    internal void StepJobs(string phase)
    {
        if (jobs.Count == 0) return;
        long pass = ++jobPass;
        for (int i = jobs.Count - 1; i >= 0; --i)
        {
            if (i >= jobs.Count) continue;
            var job = jobs[i];
            // Cancelling a sibling can shift this coroutine into the next slot.
            if (job.LastPass == pass) continue;
            job.LastPass = pass;
            try { if (job.Ready(phase)) job.Advance(); }
            catch (Exception ex) { StopCoroutine(job); Debug.Log(ScriptRuntime.FormatError(ex)); }
            if (job.Done) jobs.Remove(job);
        }
    }
}

// Project plug-ins are opt-in and live in the same reloadable assembly as behaviours.
public interface IGamePlugin
{
    void OnLoad(Scene scene);
    void OnFrame(float deltaTime);
    void OnUnload();
}
