using System.Collections;
using System.Numerics;
using CuiGuang.Core;

namespace CuiGuang;

// These values are scoped to the current game thread, also used by the preview.
public static class Time
{
    public static float deltaTime { get; internal set; }
    public static float time { get; internal set; }
    public const float fixedDeltaTime = 1f / 60;
}
public static class Input
{
    static HashSet<string> keys = new(StringComparer.OrdinalIgnoreCase);
    static HashSet<string> down = new(StringComparer.OrdinalIgnoreCase);
    static HashSet<string> up = new(StringComparer.OrdinalIgnoreCase);
    public static Vector2 MousePosition { get; private set; }
    public static void Sample(IEnumerable<string> current, Vector2 mouse = default)
    {
        up.Clear(); down.Clear();
        foreach (var key in keys) up.Add(key);
        foreach (var key in current)
        {
            up.Remove(key);
            if (keys.Add(key)) down.Add(key);
        }
        keys.ExceptWith(up);
        MousePosition = mouse;
    }
    public static bool GetKey(string name) => keys.Contains(name);
    public static bool GetKeyDown(string name) => down.Contains(name);
    public static bool GetKeyUp(string name) => up.Contains(name);
    public static float GetAxis(string name) => name switch
    {
        "Horizontal" => (GetKey("D") || GetKey("Right") ? 1 : 0) - (GetKey("A") || GetKey("Left") ? 1 : 0),
        "Vertical" => (GetKey("W") || GetKey("Up") ? 1 : 0) - (GetKey("S") || GetKey("Down") ? 1 : 0),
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
    public Vector3 position { get => owner.WorldPosition; set => owner.WorldPosition = value; }
    public Vector3 localPosition { get => owner.Position; set => owner.Position = value; }
    public Vector3 eulerAngles { get => owner.Rotation; set => owner.Rotation = value; }
    public Vector3 localScale { get => owner.Scale; set => owner.Scale = value; }
    public void Translate(Vector3 movement) => owner.WorldPosition += movement;
    public void Rotate(Vector3 angles) => owner.Rotation += angles;
}

public sealed record WaitForSeconds(float Seconds);

public abstract class Behaviour
{
    public GameObject gameObject { get; private set; } = null!;
    public Transform transform { get; private set; } = null!;
    public Scene scene { get; private set; } = null!;
    readonly List<(IEnumerator routine, float delay)> jobs = [];
    public void StartCoroutine(IEnumerator routine) => jobs.Add((routine, 0));
    public void StopAllCoroutines() => jobs.Clear();
    public T? GetComponent<T>() where T : Component => gameObject.Get<T>();
    public GameObject? Find(string name) => scene.Objects.FirstOrDefault(o => o.Name == name);
    internal void Bind(Scene world, GameObject owner)
    {
        scene = world; gameObject = owner; transform = new Transform(owner);
    }
    internal void StepJobs()
    {
        for (int i = jobs.Count - 1; i >= 0 && i < jobs.Count; --i)
        {
            var (routine, wait) = jobs[i];
            wait -= Time.deltaTime;
            if (wait > 0) { jobs[i] = (routine, wait); continue; }
            bool running = routine.MoveNext();
            if (i >= jobs.Count || jobs[i].routine != routine) continue;
            if (!running) jobs.RemoveAt(i);
            else jobs[i] = (routine, routine.Current is WaitForSeconds w ? w.Seconds : 0);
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
