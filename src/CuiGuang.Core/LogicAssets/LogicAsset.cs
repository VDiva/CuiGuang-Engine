using System.Text.Json;
using System.Text.Json.Serialization;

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
        using var stream = File.OpenRead(path);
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

public sealed record BlueprintNode(bool Source, double X, double Y, VisualLogicComponent Data);
public sealed record BlueprintEdge(int Source, int Sink, bool Enabled);
public readonly record struct BlueprintLayout(int Source, int Sink, double X, double Y, double U, double V);

public sealed class BlueprintAsset : LogicAsset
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
        foreach (var edge in Edges)
            Require(edge != null && (uint)edge.Source < Nodes.Count && (uint)edge.Sink < Nodes.Count &&
                Nodes[edge.Source].Source && !Nodes[edge.Sink].Source, "蓝图连线必须从事件指向有效动作。");
    }

    public List<VisualLogicComponent> Compile()
    {
        Validate();
        var result = new List<VisualLogicComponent>();
        foreach (var edge in Edges)
        {
            var a = Nodes[edge.Source]; var b = Nodes[edge.Sink];
            result.Add(new VisualLogicComponent
            {
                Enabled = edge.Enabled, Event = a.Data.Event, Key = a.Data.Key, Interval = a.Data.Interval,
                Action = b.Data.Action, Target = b.Data.Target,
                GraphLayout = JsonSerializer.Serialize(new BlueprintLayout(edge.Source, edge.Sink, a.X, a.Y, b.X, b.Y))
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
        int moving = -1, jump = -1;
        if (this is StateMachineAsset state) (moving, jump) = (state.MovingClip, state.JumpClip);
        int count = animator.Clips.Length;
        Require(count == 0 || (Clip < count && moving < count && jump < count), $"目标模型只有 {count} 段动画，序号从 0 开始。");
        animator.Clip = Clip;
        animator.Speed = Speed;
        animator.Loop = Loop;
        animator.FadeSeconds = FadeSeconds;
        if (this is StateMachineAsset) (animator.MovingClip, animator.JumpClip) = (moving, jump);
    }
}

public sealed class StateMachineAsset : ClipAsset
{
    public int MovingClip { get; set; } = -1;
    public int JumpClip { get; set; } = -1;

    public override void Validate()
    {
        base.Validate();
        Require(MovingClip >= -1 && JumpClip >= -1, "移动和腾空序号可设为 -1 来停用状态。");
    }
}
