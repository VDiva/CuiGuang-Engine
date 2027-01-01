using System.Text.Json;
using System.Text.Json.Serialization;
using CuiGuang.Runtime;

namespace CuiGuang.Core;

// Only allow explicitly registered, strongly typed documents. Editor history may contain
// incomplete edits, but nothing gets written to disk or applied without validation.
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$logic")]
[JsonDerivedType(typeof(BlueprintAsset), ".cgbp")]
[JsonDerivedType(typeof(ClipAsset), ".cgclip")]
[JsonDerivedType(typeof(StateMachineAsset), ".cgstate")]
[JsonDerivedType(typeof(BehaviorAsset), ".cgbt")]
[JsonDerivedType(typeof(BlackboardAsset), ".cgbb")]
[JsonDerivedType(typeof(DialogueAsset), ".cgdialogue")]
[JsonDerivedType(typeof(QuestAsset), ".cgquest")]
[JsonDerivedType(typeof(SkillAsset), ".cgskill")]
[JsonDerivedType(typeof(TableAsset), ".cgtable")]
public abstract class LogicAsset
{
    public static LogicAsset Create(string extension) => extension.ToLowerInvariant() switch
    {
        ".cgbp" => new BlueprintAsset
        {
            Nodes = [new(true, 0, 0, new()), new(false, 452, 0, new() { Action = GameAction.AddScore })],
            Edges = [new(0, 1, true)]
        },
        ".cgclip" => new ClipAsset(),
        ".cgstate" => new StateMachineAsset(),
        ".cgbt" => new BehaviorAsset(),
        ".cgbb" => new BlackboardAsset(),
        ".cgdialogue" => new DialogueAsset(),
        ".cgquest" => new QuestAsset(),
        ".cgskill" => new SkillAsset(),
        ".cgtable" => new TableAsset(),
        _ => throw new InvalidDataException("未知的逻辑资源类型。")
    };

    public static LogicAsset Load(string path)
    {
        using var stream = GameFiles.OpenRead(path);
        try
        {
            var asset = JsonSerializer.Deserialize<LogicAsset>(stream) ?? throw new InvalidDataException("逻辑资源为空。");
            asset.CheckPath(path);
            return asset;
        }
        catch (Exception error) when (error is JsonException or NotSupportedException or NullReferenceException or ArgumentNullException)
        {
            throw new InvalidDataException("逻辑资源格式无效，缺少必要字段或类型不匹配。", error);
        }
    }

    public void Save(string path, bool overwrite = true)
    {
        CheckPath(path);
        ProjectDatabase.Write<LogicAsset>(path, this, overwrite);
    }

    void CheckPath(string path)
    {
        Require(Create(Path.GetExtension(path)).GetType() == GetType(), "文件类型与扩展名不匹配。");
        Validate();
    }

    public abstract void Validate();

    protected static void Require(bool valid, string message)
    {
        if (!valid) throw new InvalidDataException(message);
    }

    protected static void Unique(IEnumerable<string> names, string label)
    {
        var seen = new HashSet<string>();
        foreach (var id in names)
            Require(!string.IsNullOrWhiteSpace(id) && id.Trim() == id && seen.Add(id), label + "不能为空、重复或带首尾空格。");
    }
}

public sealed record BlueprintNode(bool Source, double X, double Y, VisualLogicComponent Data)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public FlowNode? Flow { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool Collapsed { get; init; }
}
public sealed record BlueprintEdge(int Source, int Sink, bool Enabled)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public FlowPin Output { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public FlowPin Input { get; init; }
}
public readonly record struct BlueprintLayout(int Source, int Sink, double X, double Y, double U, double V)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool FoldSource {get; init;}
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool FoldSink {get; init;}
}

public sealed partial class BlueprintAsset : LogicAsset
{
    public List<BlueprintNode> Nodes { get; set; } = [];
    public List<BlueprintEdge> Edges { get; set; } = [];

    public override void Validate()
    {
        foreach (var node in Nodes)
        {
            Require(node?.Data != null && double.IsFinite(node.X + node.Y), "蓝图节点数据无效。");
            var data = node!.Data;
            Require(Enum.IsDefined(data.Event) && Enum.IsDefined(data.Action) && data.Target != null, "未知的事件或动作。");
            if (!node.Source) continue;
            if (data.Event == EventKind.Timer)
                Require(float.IsFinite(data.Interval) && data.Interval >= .02f, "定时事件的间隔不能小于 0.02 秒。");
            if (data.Event == EventKind.KeyPress)
                Require(!string.IsNullOrWhiteSpace(data.Key), "请为按键事件设置监听键。");
        }
        ValidateFlow();
    }

    public List<VisualLogicComponent> Compile()
    {
        Validate();
        if (UsesFlow) return CompileFlow();
        var result = new List<VisualLogicComponent>();
        foreach (var edge in Edges)
        {
            var a = Nodes[edge.Source]; var b = Nodes[edge.Sink];
            result.Add(new VisualLogicComponent
            {
                Enabled = edge.Enabled, Event = a.Data.Event, Key = a.Data.Key, Interval = a.Data.Interval,
                Action = b.Data.Action, Target = b.Data.Target,
                GraphLayout = JsonSerializer.Serialize(new BlueprintLayout(edge.Source, edge.Sink, a.X, a.Y, b.X, b.Y)
                    { FoldSource=a.Collapsed, FoldSink=b.Collapsed })
            });
        }
        return result;
    }
}

public class ClipAsset : LogicAsset
{
    public int Clip { get; set; }
    public float Speed { get; set; } = 1;
    public bool Loop { get; set; } = true;
    public float FadeSeconds { get; set; } = .16f;

    public override void Validate()
    {
        Require(Clip >= 0, "动画序号从 0 开始。");
        Require(Speed is >= -100 and <= 100, "播放速度范围为 -100 至 100。");
        Require(float.IsFinite(FadeSeconds) && FadeSeconds >= 0, "过渡时间不能为负数。");
    }

    public void Apply(AnimatorComponent animator)
    {
        Validate();
        int count = animator.Clips.Length;
        Require(count == 0 || Clip < count, $"目标模型只有 {count} 段动画，序号从 0 开始。");
        if (this is StateMachineAsset state)
        {
            // Validate every reference before changing any property on the live animator.
            state.ValidateTarget(animator);
            animator.MovingClip = state.MovingClip;
            animator.JumpClip = state.JumpClip;
            animator.Transitions = state.Transitions.Count == 0 ? null : state.Transitions.Select(t => t.Copy()).ToArray();
            animator.StateBlends = state.StateBlends.Count == 0 ? null :
                state.StateBlends.ToDictionary(x => x.Key, x => x.Value.Clone());
            animator.Markers = state.Markers.Count == 0 ? null : state.Markers.ToArray();
            animator.ClearActions();
            animator.Tracks = state.Tracks?.Copy();
            animator.StateSettings = state.StateSettings.Count == 0 ? null : state.StateSettings.ToDictionary();
            animator.StateBlends2D = state.StateBlends2D.Count == 0 ? null :
                state.StateBlends2D.ToDictionary(x => x.Key, x => x.Value.Clone());
            // A legacy controller without a layer field preserves component-authored layers.
            if (state.Layers != null)
            {
                animator.Layers.Clear();
                animator.Layers.AddRange(state.Layers.Select(layer => layer.Clone()));
            }
        }
        animator.Clip = Clip;
        animator.Speed = Speed;
        animator.Loop = Loop;
        animator.FadeSeconds = FadeSeconds;
    }
}

public sealed class StateMachineAsset : ClipAsset
{
    public int MovingClip { get; set; } = -1;
    public int JumpClip { get; set; } = -1;
    // Clip indices are state IDs. Nodes additionally preserve disconnected states and their layout.
    public List<AnimationStateNode> Nodes { get; set; } = [];
    public List<ClipTransition> Transitions { get; set; } = [];
    public List<ClipMarker> Markers { get; set; } = [];
    public Dictionary<int, BlendTree1D> StateBlends { get; set; } = [];
    public Dictionary<int, BlendTree2D> StateBlends2D { get; set; } = [];
    public Dictionary<int, StatePlayback> StateSettings { get; set; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<AnimationLayer>? Layers { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AnimationTracks? Tracks { get; set; }

    public void CopyControllerFrom(AnimatorComponent source)
    {
        (MovingClip, JumpClip) = (source.MovingClip, source.JumpClip);
        Transitions = source.Transitions?.Select(t => t.Copy()).ToList() ?? [];
        Markers = source.Markers?.ToList() ?? [];
        StateBlends = source.StateBlends?.ToDictionary(x => x.Key, x => x.Value.Clone()) ?? [];
        StateBlends2D = source.StateBlends2D?.ToDictionary(x => x.Key, x => x.Value.Clone()) ?? [];
        StateSettings = source.StateSettings?.ToDictionary() ?? [];
        Layers = source.Layers.Count == 0 ? null : source.Layers.Select(layer => layer.Clone()).ToList();
        Tracks = source.Tracks?.Copy();
    }

    public IEnumerable<int> ReferencedClips() =>
        new[] { Clip, MovingClip, JumpClip }.Concat(Nodes.Select(n => n.Clip))
            .Concat(Transitions.SelectMany(t => new[] { t.From, t.To })).Concat(Markers.Select(m => m.Clip))
            .Concat(StateBlends.Keys).Concat(StateBlends2D.Keys).Concat(StateSettings.Keys).Where(i => i >= 0).Distinct();

    internal void ValidateTarget(AnimatorComponent animator)
    {
        Tracks?.Validate(animator);
        int count = animator.Clips.Length;
        if (count == 0) return;
        Require(ReferencedClips().All(i => i < count), $"目标模型只有 {count} 段动画，序号从 0 开始。");
        foreach (var (id, blend) in StateBlends)
            Require(blend.Nodes.All(n => (uint)n.Clip < count), $"状态 {id} 的混合样本超出目标模型的 {count} 个片段。");
        foreach (var (id, blend) in StateBlends2D)
            Require(blend.Nodes.All(n => (uint)n.Clip < count), $"状态 {id} 的二维样本超出目标模型的 {count} 个片段。");
        if (Layers != null)
            foreach (var layer in Layers)
            {
                Require((uint)layer.Clip < count, $"分层动画超出目标模型的 {count} 个片段。");
                if (animator.Data.Length == 0) continue;
                if (!string.IsNullOrEmpty(layer.RootBoneMask))
                    Require(animator.HasBone(layer.RootBoneMask), $"找不到分支骨骼 {layer.RootBoneMask}。");
                if (layer.BoneMask != null)
                    foreach (var name in layer.BoneMask) Require(animator.HasBone(name), $"找不到遮罩骨骼 {name}。");
            }
        foreach (var marker in Markers)
            Require(marker.Time <= animator.ClipDuration(marker.Clip),
                $"事件 {marker.Function} 的时间超出片段 {marker.Clip} 的时长。");
    }

    public override void Validate()
    {
        base.Validate();
        Tracks?.Validate();
        Require(MovingClip >= -1 && JumpClip >= -1, "移动和腾空序号可设为 -1 来停用状态。");
        if (Nodes == null || Transitions == null || Markers == null || StateBlends == null ||
            StateBlends2D == null || StateSettings == null)
            throw new InvalidDataException("状态、过渡、混合空间和事件列表不能为空值。");
        var seen = new HashSet<int>();
        foreach (var node in Nodes)
            Require(node != null && node.Clip >= 0 && seen.Add(node.Clip) && node.X is >= 0 and <= 100000 &&
                node.Y is >= 0 and <= 100000, "状态片段不能重复，节点位置必须有效。");
        foreach (var t in Transitions)
        {
            Require(t != null && t.From >= -1 && t.To >= 0 && t.From != t.To && Enum.IsDefined(t.Condition),
                "过渡需要不同的起点和终点，起点可选任意状态。");
            Require(float.IsFinite(t!.Fade) && t.Fade >= 0, "请输入非负的过渡时间。");
            Require(t.ExitTime == null || t.ExitTime is >= 0 and <= 1, "退出时间应为 0 至 1 的播放进度。");
            Require(!t.ExitOnly || t.ExitTime.HasValue, "仅按时间切换时需要退出时间。");
            for (int i = 0; i < t.RuleCount; i++)
            {
                var rule = t.Rule(i);
                Require(!string.IsNullOrWhiteSpace(rule.Parameter) && rule.Parameter == rule.Parameter.Trim(),
                    "请填写条件参数名，并去掉首尾空格。");
                Require(Enum.IsDefined(rule.Condition) && float.IsFinite(rule.Threshold), "过渡条件或阈值无效。");
            }
        }
        foreach (var (id, blend) in StateBlends)
        {
            Require(id >= 0 && blend is { Nodes.Length: >= 2 }, "每个混合空间至少需要两个样本。");
            Require(!string.IsNullOrWhiteSpace(blend!.Parameter) && blend.Parameter == blend.Parameter.Trim()
                && float.IsFinite(blend.Value), $"请填写状态 {id} 的混合参数名，并去掉首尾空格。");
            var thresholds = new HashSet<float>();
            foreach (var node in blend.Nodes)
                Require(node != null && node.Clip >= 0 && float.IsFinite(node.Threshold) && thresholds.Add(node.Threshold),
                    $"状态 {id} 的混合样本需要有效的片段和互不重复的阈值。");
        }
        foreach (var (id, blend) in StateBlends2D)
        {
            Require(id >= 0 && !StateBlends.ContainsKey(id) && blend is { Nodes.Length: >= 3 },
                "二维混合空间至少需要三个样本，且同一状态只可使用一种混合空间。");
            Unique([blend!.ParameterX, blend.ParameterY], $"状态 {id} 的横纵轴参数");
            var positions = new HashSet<(float, float)>();
            foreach (var node in blend.Nodes)
                Require(node != null && node.Clip >= 0 && float.IsFinite(node.X) && float.IsFinite(node.Y) && positions.Add((node.X, node.Y)),
                    $"状态 {id} 的二维样本需要有效片段与互不重复的坐标。");
        }
        foreach (var (id, setting) in StateSettings)
            Require(id >= 0 && setting is { Speed: >= -100 and <= 100 }, "状态播放速度应在 -100 至 100 之间。");
        if (Layers != null)
            foreach (var layer in Layers)
                Require(layer is { Clip: >= 0, Weight: >= 0 and <= 1, Speed: >= -100 and <= 100, Time: >= 0 } &&
                    float.IsFinite(layer.Time) && (layer.RootBoneMask == null || !string.IsNullOrWhiteSpace(layer.RootBoneMask)) &&
                    (layer.BoneMask == null || !layer.BoneMask.Any(string.IsNullOrWhiteSpace)),
                    "分层需有效片段、0 到 1 的权重、有效速度、起始秒数和骨骼名。");
        foreach (var m in Markers)
            Require(m != null && m.Clip >= 0 && m.Time >= 0 && float.IsFinite(m.Time) &&
                !string.IsNullOrWhiteSpace(m.Function) && m.Function == m.Function.Trim(),
                "请填写有效的事件片段、秒数和脚本方法名。");
    }
}

public sealed record AnimationStateNode(int Clip, double X, double Y);
