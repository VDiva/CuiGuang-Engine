namespace CuiGuang;

/// <summary>A single playback clock for serial, concurrent and overlapping tweens.</summary>
public sealed class Sequence : Tween
{
    readonly record struct Entry(double Start, Tween? Child, Action? Callback);
    readonly List<Entry> entries = [];
    readonly List<double> boundaries = [];
    double lastInsert, playhead = -1;

    internal Sequence(TweenRunner runner) : base(runner, Ease.Linear) => runner.Add(this);

    public Sequence Append(Tween tween) => InsertAt(Length, tween);
    public Sequence Join(Tween tween) => InsertAt(lastInsert, tween);
    public Sequence Insert(float atPosition, Tween tween) => InsertAt(Seconds(atPosition), tween);
    public Sequence AppendCallback(Action callback) => CallbackAt(Length, callback);
    public Sequence InsertCallback(float atPosition, Action callback) => CallbackAt(Seconds(atPosition), callback);

    public Sequence AppendInterval(float interval)
    {
        RequireEditable();
        double seconds = Seconds(interval);
        lastInsert = Length;
        Length += seconds;
        return this;
    }

    Sequence InsertAt(double at, Tween tween)
    {
        RequireEditable();
        ArgumentNullException.ThrowIfNull(tween);
        tween.RequireEditable();
        if (tween == this || tween.Runner != Runner || tween.Loops < 0)
            throw new InvalidOperationException("子补间必须属于同一会话，且不能是自身或无限循环。");
        tween.Parent = this;
        lastInsert = at;
        double start = at + tween.Delay;
        Add(new(start, tween, null), start + tween.Total);
        return this;
    }

    Sequence CallbackAt(double at, Action callback)
    {
        RequireEditable();
        ArgumentNullException.ThrowIfNull(callback);
        lastInsert = at;
        Add(new(at, null, callback), at);
        return this;
    }

    void Add(Entry entry, double end)
    {
        int index = entries.Count;
        while (index > 0 && entries[index - 1].Start > entry.Start) index--;
        entries.Insert(index, entry);
        Mark(entry.Start);
        Mark(end);
        Length = Math.Max(Length, end);
    }

    void Mark(double time)
    {
        int i = boundaries.BinarySearch(time);
        if (i < 0) boundaries.Insert(~i, time);
    }

    internal override void Render(float progress)
    {
        double time = Math.Clamp(progress, 0, 1) * Length;
        // Visit crossed boundaries in order, even if one frame spans multiple clips.
        // This also captures starts and runs callbacks at their authored times.
        bool forward = time >= playhead;
        int index = boundaries.BinarySearch(playhead);
        index = forward ? (index < 0 ? ~index : index + 1) : (index < 0 ? ~index - 1 : index - 1);
        while ((uint)index < boundaries.Count)
        {
            double point = boundaries[index];
            if (forward ? point > time : point < time)
            {
                if (Near(point, time)) time = point;
                break;
            }
            MoveTo(point, forward);
            if (!IsActive()) return;
            index += forward ? 1 : -1;
        }
        if (time != playhead) MoveTo(time, forward);
    }

    void MoveTo(double time, bool forward)
    {
        playhead = time;
        for (int i = 0; i < entries.Count && IsActive(); i++)
        {
            var entry = entries[forward ? i : entries.Count - 1 - i];
            if (entry.Child is { } tween)
            {
                if (time >= entry.Start && time <= entry.Start + tween.Total)
                    tween.Seek(time - entry.Start);
            }
            else if (forward && entry.Start == time) entry.Callback!();
        }
        // In reverse a marker can precede an overlapping clip in the list.
        // Sample those clips first so its callback sees the pose at the marker.
        if (!forward)
            for (int i = entries.Count - 1; i >= 0 && IsActive(); i--)
                if (entries[i].Start == time) entries[i].Callback?.Invoke();
    }

    internal override void Restore()
    {
        // Undo the latest write first when consecutive tweens share a property.
        for (int i = entries.Count - 1; i >= 0; i--) entries[i].Child?.ResetPosition();
        playhead = -1;
    }

    internal override bool Matches(object key)
    {
        if (base.Matches(key)) return true;
        foreach (var entry in entries)
            if (entry.Child?.Matches(key) == true) return true;
        return false;
    }

    internal override bool Valid(TweenRunner runner)
    {
        if (!base.Valid(runner)) return false;
        foreach (var entry in entries)
            if (entry.Child?.Valid(runner) == false) return false;
        return true;
    }

    internal override void Release(bool notify)
    {
        if (!IsActive()) return;
        base.Release(notify);
        foreach (var entry in entries) entry.Child?.Release(notify);
    }
}
