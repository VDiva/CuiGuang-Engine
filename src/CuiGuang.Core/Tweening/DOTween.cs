using System.Numerics;
using CuiGuang.Core;
using CuiGuang.Mathematics;

namespace CuiGuang;

/// <summary>Game-thread tweens owned by the current play session.</summary>
public static class DOTween
{
    static TweenRunner Runner => PlaySession.Current?.Tweens ??
        throw new InvalidOperationException("请在游戏运行时创建补间。");

    public static Sequence Sequence() => new(Runner);

    public static Tweener To(Func<float> getter, Action<float> setter, float endValue, float duration) =>
        new ValueTween<float>(Runner, getter, setter, endValue, duration, float.Lerp, (a, b) => a + b);

    public static Tweener To(Func<Vector2> getter, Action<Vector2> setter, Vector2 endValue, float duration) =>
        new ValueTween<Vector2>(Runner, getter, setter, endValue, duration, Vector2.Lerp, (a, b) => a + b);

    public static Tweener To(Func<Vector3> getter, Action<Vector3> setter, Vector3 endValue, float duration) =>
        new ValueTween<Vector3>(Runner, getter, setter, endValue, duration, Vector3.Lerp, (a, b) => a + b);

    public static Tweener To(Func<Vector4> getter, Action<Vector4> setter, Vector4 endValue, float duration) =>
        new ValueTween<Vector4>(Runner, getter, setter, endValue, duration, Vector4.Lerp, (a, b) => a + b);

    public static Tweener To(Func<Quaternion> getter, Action<Quaternion> setter, Quaternion endValue, float duration) =>
        new ValueTween<Quaternion>(Runner, getter, setter, GameObject.NormalizeOrIdentity(endValue), duration,
            Quaternion.Slerp, (a, b) => GameObject.NormalizeOrIdentity(a * b));

    public static Tweener To(Func<Color> getter, Action<Color> setter, Color endValue, float duration) =>
        new ValueTween<Color>(Runner, getter, setter, endValue, duration,
            (a, b, t) => a * (1 - t) + b * t, (a, b) => a + b);

    public static int TotalActiveTweens() => PlaySession.Current?.Tweens.Count() ?? 0;
    public static bool IsTweening(object targetOrId) => PlaySession.Current?.Tweens.Count(targetOrId) > 0;
    public static int Pause(object targetOrId) => Runner.Apply(targetOrId, t => t.Pause());
    public static int Play(object targetOrId) => Runner.Apply(targetOrId, t => t.Play());
    public static int Restart(object targetOrId) => Runner.Apply(targetOrId, t => t.Restart());
    public static int Complete(object targetOrId) => Runner.Apply(targetOrId, t => t.Complete());
    public static int Kill(object targetOrId, bool complete = false) => Runner.Apply(targetOrId, t => t.Kill(complete));
    public static int KillAll(bool complete = false) => Runner.ApplyAll(t => t.Kill(complete));
    public static int PauseAll() => Runner.ApplyAll(t => t.Pause());
    public static int PlayAll() => Runner.ApplyAll(t => t.Play());

    public static int DOKill(this Transform target, bool complete = false) => Kill(target, complete);
    public static int DOKill(this Component target, bool complete = false) => Kill(target, complete);
    public static int DOKill(this GameObject target, bool complete = false) => Kill(target, complete);
    public static int DOPause(this Transform target) => Pause(target);
    public static int DOPause(this Component target) => Pause(target);
    public static int DOPlay(this Transform target) => Play(target);
    public static int DOPlay(this Component target) => Play(target);
    public static int DOComplete(this Transform target) => Complete(target);
    public static int DOComplete(this Component target) => Complete(target);
}

public abstract class Tweener : Tween
{
    internal bool Relative;

    internal Tweener(TweenRunner runner, float duration) : base(runner, Ease.OutQuad) =>
        Length = Seconds(duration);

    public Tweener SetRelative(bool isRelative = true)
    {
        RequireEditable();
        Relative = isRelative;
        return this;
    }
}

internal sealed class ValueTween<T> : Tweener where T : struct
{
    readonly Func<T> read;
    readonly Action<T> write;
    readonly Func<T, T, float, T> interpolate;
    readonly Func<T, T, T> add;
    T start, end;
    bool captured;

    internal ValueTween(TweenRunner runner, Func<T> getter, Action<T> setter, T endValue, float duration,
        Func<T, T, float, T> interpolate, Func<T, T, T> add) : base(runner, duration)
    {
        read = getter ?? throw new ArgumentNullException(nameof(getter));
        write = setter ?? throw new ArgumentNullException(nameof(setter));
        end = endValue;
        this.interpolate = interpolate;
        this.add = add;
        runner.Add(this);
    }

    internal override void Render(float progress)
    {
        // Read on first use: earlier sequence entries and delayed changes define our start.
        if (!captured)
        {
            start = read();
            if (Relative) end = add(start, end);
            captured = true;
        }
        write(progress == 1 ? end : progress == 0 ? start : interpolate(start, end, progress));
    }

    internal override void Restore()
    {
        if (captured) write(start);
    }
}
