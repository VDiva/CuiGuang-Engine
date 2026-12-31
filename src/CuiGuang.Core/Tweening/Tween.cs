using CuiGuang.Core;

namespace CuiGuang;

public enum LoopType { Restart, Yoyo }

public abstract class Tween
{
    internal TweenRunner? Runner;
    internal Sequence? Parent;
    internal object? Target, Id;
    internal GameObject? Link;
    internal bool Independent, Playing = true, AutoKill = true;
    internal double Length, Delay;
    internal int Loops = 1;
    internal LoopType LoopType;
    internal Ease Ease;
    internal AnimationCurve? Curve;
    internal Action? Started, Updated, StepCompleted, Completed, Killed;
    bool locked, started, complete, evaluating;
    double clock, elapsed;
    long cycle;

    internal Tween(TweenRunner runner, Ease ease) => (Runner, Ease) = (runner, ease);
    internal double Total => Loops < 0 ? double.PositiveInfinity : Length * Loops;
    internal bool Root => Runner != null && Parent == null;
    internal static double Seconds(float value) => float.IsFinite(value) && value >= 0
        ? value : throw new ArgumentOutOfRangeException(nameof(value), "时间必须是非负有限秒数。");
    internal void RequireEditable()
    {
        if (!Root || locked) throw new InvalidOperationException("只能在补间开始或加入序列之前配置时间和目标。");
    }

    public bool IsActive() => Runner != null;
    public bool IsPlaying() => IsActive() && !complete && (Parent?.IsPlaying() ?? Playing);
    public bool IsComplete() => complete;
    public float Duration(bool includeLoops = true) => (float)(includeLoops ? Total : Length);
    public float Elapsed() => (float)elapsed;
    public WaitUntil WaitForCompletion() => new(() => !IsActive() || complete);

    public void Kill(bool complete = false)
    {
        if (!Root) return;
        if (complete) Complete();
        Release(true);
    }

    public void Complete()
    {
        if (Root && !complete && !evaluating && Loops > 0) Advance(Delay + Total);
    }

    public void Rewind() => Reset(false);
    public void Restart() => Reset(true);

    void Reset(bool play)
    {
        if (!Root || evaluating) return;
        Playing = play;
        evaluating = true;
        try { ResetPosition(); }
        catch (Exception error) { Fail(error); }
        finally { evaluating = false; }
    }

    internal void ResetPosition()
    {
        clock = elapsed = cycle = 0;
        complete = false;
        if (started) Restore();
        started = false;
    }

    internal virtual void Release(bool notify)
    {
        if (!IsActive()) return;
        Runner = null;
        Playing = false;
        if (notify)
            try { Killed?.Invoke(); }
            catch (Exception error) { Debug.Log(ScriptRuntime.FormatError(error)); }
    }

    internal virtual bool Matches(object key) => ReferenceEquals(Target, key) || Equals(Id, key);
    internal virtual bool Valid(TweenRunner runner) => runner.Contains(Target) && runner.Contains(Link);
    internal abstract void Render(float progress);
    internal abstract void Restore();

    void Fail(Exception error)
    {
        Release(true);
        Debug.Log("补间已停止 · " + ScriptRuntime.FormatError(error));
    }

    internal void Tick(float dt)
    {
        if (dt > 0 && IsPlaying()) Advance(clock + dt);
    }

    void Advance(double next)
    {
        locked = evaluating = true;
        try
        {
            clock = next;
            if (next < Delay && !Near(next, Delay)) return;
            Seek(Math.Max(0, next - Delay));
            if (complete && AutoKill) Release(true);
        }
        catch (Exception error) { Fail(error); }
        finally { evaluating = false; }
    }

    // Frame deltas and authored times are floats. Snap accumulated time at a boundary.
    internal static bool Near(double a, double b) => Math.Abs(a - b) <= Math.Max(Math.Abs(a), Math.Abs(b)) * 1e-7;

    // The root clock and a parent sequence both supply absolute time after the delay.
    internal void Seek(double time)
    {
        if (Length == 0 && Loops < 0) throw new InvalidOperationException("无限循环需要正时长。");
        double position = Length == 0 ? Loops : time / Length;
        double nearest = Math.Round(position);
        if (Math.Abs(position - nearest) < 1e-6) position = nearest;
        if (Loops > 0) position = Math.Min(Loops, position);
        double next = position * Length;
        if (started && elapsed == next) return;
        bool forward = !started || next > elapsed;
        if (!started)
        {
            started = true;
            Started?.Invoke();
            if (!IsActive()) return;
        }

        // At an exact boundary show the end of the previous lap until time advances.
        long lap = Math.Max(0, checked((long)Math.Ceiling(position)) - 1);
        if (this is Sequence || StepCompleted != null)
        {
            // Avoid unbounded callback dispatch for pathological durations.
            if (Math.Abs(lap - cycle) > 100_000) throw new InvalidOperationException("单帧跨越的补间循环过多。");
            while (cycle != lap)
            {
                if (forward)
                {
                    double boundary = (cycle + 1) * Length;
                    if (elapsed < boundary || Length == 0)
                    {
                        elapsed = boundary;
                        Sample(1);
                        if (!IsActive()) return;
                        StepCompleted?.Invoke();
                    }
                    if (!IsActive()) return;
                    if (LoopType == LoopType.Restart && this is Sequence) Restore();
                    if (!IsActive()) return;
                    cycle++;
                }
                else
                {
                    Sample(0);
                    if (!IsActive()) return;
                    cycle--;
                }
            }
        }
        cycle = lap;
        elapsed = next;
        double fraction = position - lap;
        Sample((float)fraction);
        if (!IsActive()) return;
        Updated?.Invoke();
        if (IsActive() && forward && fraction == 1) StepCompleted?.Invoke();
        if (!IsActive()) return;
        complete = Loops > 0 && position == Loops;
        if (complete) Completed?.Invoke();
    }

    void Sample(float t)
    {
        if (LoopType == LoopType.Yoyo && (cycle & 1) != 0) t = 1 - t;
        Render(Curve?.At(t, t) ?? Easing.Evaluate(Ease, t));
    }
}

/// <summary>Fluent configuration retains the concrete type for sequence composition.</summary>
public static class TweenSettings
{
    public static T SetEase<T>(this T tween, Ease ease) where T : Tween
    {
        tween.RequireEditable();
        tween.Ease = ease;
        tween.Curve = null;
        return tween;
    }

    public static T SetEase<T>(this T tween, AnimationCurve curve) where T : Tween
    {
        tween.RequireEditable();
        tween.Curve = curve ?? throw new ArgumentNullException(nameof(curve));
        return tween;
    }

    public static T SetDelay<T>(this T tween, float delay) where T : Tween
    {
        tween.RequireEditable();
        tween.Delay = Tween.Seconds(delay);
        return tween;
    }

    public static T SetLoops<T>(this T tween, int loops, LoopType loopType = LoopType.Restart) where T : Tween
    {
        tween.RequireEditable();
        if (loops is 0 or < -1 || loops == -1 && tween.Length == 0 && tween is Tweener)
            throw new ArgumentOutOfRangeException(nameof(loops));
        tween.Loops = loops;
        tween.LoopType = loopType;
        return tween;
    }

    public static T SetTarget<T>(this T tween, object target) where T : Tween
    {
        tween.RequireEditable();
        tween.Target = TweenRunner.Key(target);
        return tween;
    }

    public static T SetLink<T>(this T tween, GameObject owner) where T : Tween
    {
        tween.RequireEditable();
        tween.Link = owner ?? throw new ArgumentNullException(nameof(owner));
        return tween;
    }

    public static T SetId<T>(this T tween, object id) where T : Tween { tween.Id = id; return tween; }
    public static T SetUpdate<T>(this T tween, bool isIndependentUpdate) where T : Tween { tween.Independent = isIndependentUpdate; return tween; }
    public static T SetAutoKill<T>(this T tween, bool autoKill) where T : Tween { tween.AutoKill = autoKill; return tween; }
    public static T OnStart<T>(this T tween, Action callback) where T : Tween { tween.Started = callback; return tween; }
    public static T OnUpdate<T>(this T tween, Action callback) where T : Tween { tween.Updated = callback; return tween; }
    public static T OnStepComplete<T>(this T tween, Action callback) where T : Tween { tween.StepCompleted = callback; return tween; }
    public static T OnComplete<T>(this T tween, Action callback) where T : Tween { tween.Completed = callback; return tween; }
    public static T OnKill<T>(this T tween, Action callback) where T : Tween { tween.Killed = callback; return tween; }
    public static T Pause<T>(this T tween) where T : Tween { if (tween.Root) tween.Playing = false; return tween; }
    public static T Play<T>(this T tween) where T : Tween { if (tween.Root) tween.Playing = true; return tween; }
}
