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
    public static Vector2 MousePosition { get; private set; }
    // Update an event callback's cursor without consuming key transitions for the next tick.
    public static void PointerMoved(Vector2 pixel) => MousePosition = pixel;
    public static void Sample(IEnumerable<string> current, Vector2 mouse = default)
    {
        Span<GamepadState> devices=stackalloc GamepadState[4];
        int n=XInput.Poll(devices);
        Sample(current,mouse,devices[..n]);
    }
    /// <summary>Explicit device snapshots isolate replay and simulation from live controllers.</summary>
    public static void Sample(IEnumerable<string> current, Vector2 mouse, ReadOnlySpan<GamepadState> devices)
    {
        up.Clear(); down.Clear();
        foreach (var key in keys) up.Add(key);
        foreach (var key in current) Hold(key);
        ApplyGamepads(devices);
        keys.ExceptWith(up);
        MousePosition = mouse;
    }
    public static bool anyKey => keys.Count != 0;
    public static bool anyKeyDown => down.Count != 0;
    public static bool GetKey(string name) => keys.Contains(name);
    public static string[] PressedKeys() => keys.ToArray();
    public static bool GetKeyDown(string name) => down.Contains(name);
    public static bool GetKeyUp(string name) => up.Contains(name);
    public static float GetAxis(string name) => name switch
    {
        "Horizontal" => Axis(GetKey("D") || GetKey("Right"),GetKey("A") || GetKey("Left"),move.X),
        "Vertical" => Axis(GetKey("W") || GetKey("Up"),GetKey("S") || GetKey("Down"),move.Y),
        "LookHorizontal" or "RightStickX" => look.X,
        "LookVertical" or "RightStickY" => look.Y,
        "LeftTrigger" => leftTrigger,
        "RightTrigger" => rightTrigger,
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
    internal GameObject Owner => owner;
    UnityEngine.Transform? Rect => owner.Get<RectTransformComponent>() == null ? null : UnityEngine.GameObject.Wrap(owner).transform;
    public Vector3 position
    {
        get => Rect is {} rect ? (Vector3)rect.position : owner.WorldPosition;
        set { if (Rect is {} rect) rect.position = value; else owner.WorldPosition = value; }
    }
    public Vector3 localPosition
    {
        get => Rect is {} rect ? (Vector3)rect.localPosition : owner.Position;
        set { if (Rect is {} rect) rect.localPosition = value; else owner.Position = value; }
    }
    public Vector3 eulerAngles { get => owner.Rotation; set => owner.Rotation = value; }
    public Vector3 localScale { get => owner.Scale; set => owner.Scale = value; }
    public void Translate(Vector3 movement) => position += movement;
    public void Rotate(Vector3 angles) => owner.Rotation += angles;
}

public record WaitForSeconds(float Seconds);

public abstract class Behaviour : UnityEngine.Object
{
    public GameObject gameObject { get; private set; } = null!;
    public Transform transform { get; private set; } = null!;
    public Scene scene { get; private set; } = null!;
    internal ScriptComponent? Spec;
    internal ScriptRuntime? Runtime;
    internal bool Destroyed;
    readonly List<UnityEngine.Coroutine> jobs = [];
    public void StartCoroutine(IEnumerator routine) => StartJob(routine);
    internal UnityEngine.Coroutine StartJob(IEnumerator routine)
    {
        ArgumentNullException.ThrowIfNull(routine);
        var job = new UnityEngine.Coroutine(routine);
        if (Destroyed) throw new InvalidOperationException("行为已销毁");
        jobs.Add(job);
        try { job.Advance(); }
        finally { if (job.Done) jobs.Remove(job); }
        return job;
    }
    public void StopCoroutine(UnityEngine.Coroutine job)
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
    public T? GetComponent<T>() where T : Component => gameObject.Get<T>();
    public GameObject? Find(string name) => scene.Objects.FirstOrDefault(o => o.Name == name);
    internal void Bind(Scene world, GameObject owner, ScriptComponent spec, ScriptRuntime runtime)
    {
        Spec = spec; Runtime = runtime;
        scene = world; gameObject = owner; transform = new Transform(owner);
    }
    internal void StepJobs(string phase)
    {
        for (int i = jobs.Count - 1; i >= 0; --i)
        {
            if (i >= jobs.Count) continue;
            var job = jobs[i];
            try { if (job.Ready(phase)) job.Advance(); }
            catch { StopCoroutine(job); throw; }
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
