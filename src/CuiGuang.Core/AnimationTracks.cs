using System.Numerics;
using System.Text.Json.Serialization;

namespace CuiGuang.Core;

// All times below are fractions, so a reimport with a new duration preserves the edit.
public sealed record FootSync(string Group, float Left, float Right)
{
    internal static float Wrap(float t) => t - MathF.Floor(t);
    internal bool Valid => !string.IsNullOrWhiteSpace(Group) && Left is >= 0 and < 1 && Right is >= 0 and < 1 &&
        Wrap(Right-Left) is > .0001f and < .9999f;

    // Preserve the interval and fractional distance between two contacts, including
    // the interval that straddles the boundary between the end and start of a clip.
    public float MapTo(FootSync target, float phase)
    {
        if (Group != target.Group || !Valid || !target.Valid) return phase;
        float d = Wrap(phase-Left), a = Wrap(Right-Left), b = Wrap(target.Right-target.Left);
        return Wrap(target.Left + (d <= a ? d / a * b : b + (d-a) / (1-a) * (1-b)));
    }
}

public readonly record struct RigPoint(float X, float Y, float Z)
{
    public RigPoint(Vector3 v) : this(v.X, v.Y, v.Z) {}
    public Vector3 Position() => new(X,Y,Z);
}
public sealed record BonePin(string Bone, RigPoint Target, RigPoint Pole, float Weight = 1);
public sealed record NotifyWindow(float Start, float End, string Enter, string Exit, string Tick = "");
public sealed class MontageSection
{
    public string Name { get; set; } = "动作";
    public int Clip { get; set; }
    public float Start { get; set; }
    public float End { get; set; } = 1;
    public float Speed { get; set; } = 1;
    public bool Loop { get; set; }
    public List<NotifyWindow> Windows { get; set; } = [];
    internal MontageSection Copy() => new() { Name=Name, Clip=Clip, Start=Start, End=End, Speed=Speed, Loop=Loop, Windows=[..Windows] };
}

public sealed class AnimationMontage
{
    public string Name { get; set; } = "新动作";
    public string Slot { get; set; } = "全身";
    public string RootBone { get; set; } = "";
    public float FadeIn { get; set; } = .08f;
    public float FadeOut { get; set; } = .12f;
    public List<MontageSection> Sections { get; set; } = [];
    internal AnimationMontage Copy() => new() { Name=Name, Slot=Slot, RootBone=RootBone, FadeIn=FadeIn,
        FadeOut=FadeOut, Sections=Sections.Select(s => s.Copy()).ToList() };
}

public sealed class AnimationTracks
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public RigDynamics? Dynamics {get;set;}
    public Dictionary<int,FootSync> Feet { get; set; } = [];
    public List<BonePin> Pins { get; set; } = [];
    public List<AnimationMontage> Montages { get; set; } = [];
    public Dictionary<int,List<NotifyWindow>> Windows { get; set; } = [];
    public AnimationTracks Copy() => new()
    {
        Dynamics=Dynamics?.Copy(),Feet=Feet.ToDictionary(), Pins=[..Pins], Montages=Montages.Select(m=>m.Copy()).ToList(),
        Windows=Windows.ToDictionary(k=>k.Key, k=>k.Value.ToList())
    };

    internal void Validate(AnimatorComponent? target = null)
    {
        Dynamics?.Validate(target);
        int n = target?.Clips.Length ?? 0;
        static bool Name(string? name) => !string.IsNullOrWhiteSpace(name) && name == name.Trim();
        bool Clip(int clip) => clip >= 0 && (n == 0 || clip < n);
        bool Bone(string? name) => Name(name) && (target == null || target.Data.Length == 0 || target.HasBone(name!));
        static void CheckWindows(List<NotifyWindow>? windows)
        {
            if (windows == null || windows.Any(w => w == null || !(w.Start >= 0 && w.Start < w.End && w.End <= 1) ||
                !Name(w.Enter) || !Name(w.Exit) || w.Tick != "" && !Name(w.Tick)))
                throw new InvalidDataException("区间通知的起止进度需满足 0 ≤ 开始 < 结束 ≤ 1，并填写进入与退出方法。");
        }
        if (Feet == null || Pins == null || Montages == null || Windows == null)
            throw new InvalidDataException("动画轨道数据不完整。");
        foreach (var (clip, sync) in Feet)
            if (!Clip(clip) || sync == null || !sync.Valid || !Name(sync.Group))
                throw new InvalidDataException($"片段 {clip} 请设置同步组和两个不同的落脚进度（0 至 1，不含 1）。");
        foreach (var (clip, spans) in Windows)
        {
            if (!Clip(clip)) throw new InvalidDataException($"区间通知引用了无效片段 {clip}。");
            CheckWindows(spans);
        }
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pin in Pins)
            if (pin == null || !Bone(pin.Bone) || !names.Add(pin.Bone) || pin.Weight is not (>= 0 and <= 1) ||
                !float.IsFinite(pin.Target.Position().LengthSquared()) || !float.IsFinite(pin.Pole.Position().LengthSquared()) ||
                target is { Data.Length: > 0 } && !target.CanPin(pin.Bone))
                throw new InvalidDataException($"IK 目标 {pin?.Bone} 需要两级父骨骼、有效坐标和 0 到 1 的权重，且不能重复。");
        names.Clear();
        foreach (var action in Montages)
        {
            if (action == null || !Name(action.Name) || !names.Add(action.Name) || !Name(action.Slot) ||
                action.RootBone != "" && !Bone(action.RootBone) || action.FadeIn is not (>= 0 and <= 60) ||
                action.FadeOut is not (>= 0 and <= 60) || action.Sections is not {Count: > 0})
                throw new InvalidDataException($"蒙太奇 {action?.Name} 需要唯一名称、插槽、有效分支骨骼和至少一段动作，淡入淡出为 0 至 60 秒。");
            var sections = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var step in action.Sections)
            {
                if (step == null || !Name(step.Name) || !sections.Add(step.Name) || !Clip(step.Clip) ||
                    !(step.Start >= 0 && step.Start < step.End && step.End <= 1 && step.Speed is > 0 and <= 100))
                    throw new InvalidDataException($"蒙太奇 {action.Name} 的段名不能重复，请检查片段、正向倍速及起止进度。");
                CheckWindows(step.Windows);
            }
        }
    }
}

public readonly record struct MontageStatus(string Name,string Slot,string Section,float Progress,float Weight,bool FadingOut);

public sealed partial class AnimatorComponent
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public AnimationTracks? Tracks {get;set;}

    [JsonIgnore] internal bool PreviewOnly { get; set; }
    internal Vector3 RootPosition() => rootMotionNode is int i && (uint)i < frameNodeWorld.Length ?
        frameNodeWorld[i].Translation : Vector3.Zero;
    internal bool CanPin(string name)
    {
        var rig = Source.Rig.Value;
        return rig.NodesByName.TryGetValue(name, out int node) && rig.Parents[node] >= 0 && rig.Parents[rig.Parents[node]] >= 0;
    }

    public float SynchronizedPhase(int from, int to, float phase)
    {
        if (from != to && Tracks is {} tracks && tracks.Feet.TryGetValue(from,out var a) &&
            tracks.Feet.TryGetValue(to,out var b)) return a.MapTo(b,phase);
        return phase;
    }

    internal float TransitionPhase(int next, float fallback)
    {
        if (State >= 0 && State != next && Tracks is {} tracks && tracks.Feet.TryGetValue(State,out var a) &&
            tracks.Feet.TryGetValue(next,out var b) && a.Group == b.Group && a.Valid && b.Valid)
            return a.MapTo(b,NormalizedTime);
        return fallback;
    }

    // Sample the unmodified imported trajectory without advancing the actor or firing events.
    internal Vector3[] Trajectory(int clip, string? bone, int samples = 65)
    {
        if (root == null || (uint)clip >= root.Clips.Length || samples is < 2 or > 1024) return [];
        int node = rootMotionNode ?? 0;
        if (!string.IsNullOrEmpty(bone) && !root.NodesByName.TryGetValue(bone,out node)) return [];
        if ((uint)node >= frameNodeWorld.Length) return [];
        var result = new Vector3[samples];
        var sequence = root.Clips[clip];
        for (int i = 0; i < samples; i++)
        {
            float at = sequence.Duration * i / (samples-1);
            var locals = sequence.Sample(at);
            var pose = locals[node];
            for (int parent=root.Parents[node]; parent>=0; parent=root.Parents[parent]) pose *= locals[parent];
            result[i] = pose.Translation;
        }
        return result;
    }
}
