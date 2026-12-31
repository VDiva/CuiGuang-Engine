namespace FrameWork;

/// <summary>One game-thread scheduler for all timers. A callback can safely replace its own key.</summary>
public static class Timer
{
    static readonly Dictionary<string,TimeData> keyed = [];
    static readonly List<TimeData> scheduled = [];

    internal static void Tick(float delta, float unscaledDelta)
    {
        if (scheduled.Count == 0) return;
        // New timers, even zero-delay callbacks scheduled from another callback, wait for the next tick.
        int end = scheduled.Count;
        for (int i = 0; i < end && i < scheduled.Count; i++)
            scheduled[i].Advance(delta, unscaledDelta);
        scheduled.RemoveAll(static t => !t.IsRunning);
    }
    internal static void Clear()
    {
        foreach (var timer in scheduled) timer.Cancel();
        keyed.Clear();
        scheduled.Clear();
    }
    internal static void Unregister(TimeData timer)
    {
        if (timer.Key is { } key && keyed.GetValueOrDefault(key) == timer) keyed.Remove(key);
    }

    static TimeData Schedule(float delay, int count, Action callback, bool real, string? key = null,
        float duration = -1)
    {
        ArgumentNullException.ThrowIfNull(callback);
        if (!float.IsFinite(delay) || !float.IsFinite(duration)) throw new ArgumentOutOfRangeException(nameof(delay));
        var timer = new TimeData(Math.Max(0,delay), count, duration, callback, real, key);
        if (key != null) CancelKey(key);
        if (count == 0) timer.Cancel();
        else
        {
            scheduled.Add(timer);
            if (key != null) keyed[key] = timer;
        }
        return timer;
    }

    public static TimeData DelayCall(float time, Action call, bool ignoreTimeScale = false) =>
        Schedule(time, 1, call, ignoreTimeScale);
    public static TimeData IntervalCall(float time, Action call, bool ignoreTimeScale = false) =>
        Schedule(time, -1, call, ignoreTimeScale);
    public static TimeData IntervalCallAsCount(float intervalTime, int count, Action call, bool ignoreTimeScale = false) =>
        Schedule(intervalTime, Math.Max(count,0), call, ignoreTimeScale);
    public static TimeData IntervalCallAsTime(float time, float intervalTime, Action call, bool ignoreTimeScale = false) =>
        Schedule(intervalTime, -1, call, ignoreTimeScale, duration:time);
    public static void DestroyTimer(TimeData? timeData) => timeData?.Cancel();
    public static void CancelAllKeyedTimers()
    {
        foreach (var timer in keyed.Values.ToArray()) timer.Cancel();
    }
    public static bool CancelKey(string key, bool invokeOldCallback = false)
    {
        if (!keyed.Remove(key,out var timer)) return false;
        timer.Cancel(invokeOldCallback);
        return true;
    }
    public static void AddTimeAsReset(string key, float time, Action end, bool ignoreTimeScale = false) =>
        Schedule(time, 1, end, ignoreTimeScale, key);
    public static void AddTimeAsCount(string key, float time, int count, Action call, bool ignoreTimeScale = false) =>
        Schedule(time, Math.Max(0,count), call, ignoreTimeScale, key);
    public static void AddTimeAsCall(string key, float time, Action end, bool ignoreTimeScale = false)
    {
        CancelKey(key,true);
        AddTimeAsReset(key,time,end,ignoreTimeScale);
    }
    public static void AddTimeAsAdd(string key, float time, Action start, Action end, bool ignoreTimeScale = false)
    {
        AddTimeAsCall(key,time,end,ignoreTimeScale);
        start();
    }
}

public sealed class TimeData
{
    readonly bool real;
    readonly float interval, duration;
    int remaining;
    double elapsed, next;
    Action? callback;
    internal string? Key { get; }
    public bool IsRunning => callback != null;

    internal TimeData(float delay, int count, float limit, Action action, bool unscaled, string? key)
    {
        next = interval = delay;
        remaining = count;
        duration = limit;
        real = unscaled;
        callback = action;
        Key = key;
    }
    public void Call() => callback?.Invoke();

    internal void Cancel(bool invoke = false)
    {
        var action = callback;
        callback = null;
        Timer.Unregister(this);
        if (invoke && action != null) Invoke(action);
    }

    static void Invoke(Action action)
    {
        try { action(); }
        catch (Exception error) { CuiGuang.Debug.Log(error.GetBaseException().Message); }
    }

    internal void Advance(float delta, float unscaled)
    {
        if (callback == null || (!real && delta <= 0)) return;
        elapsed += real ? unscaled : delta;
        if (elapsed + 1e-7 < next) return;
        if (duration >= 0 && next > duration + 1e-7) { Cancel(); return; }
        var action = callback;
        next = elapsed + interval;
        if ((remaining > 0 && --remaining == 0) || (duration >= 0 && elapsed + 1e-7 >= duration)) Cancel();
        Invoke(action);
    }
}
