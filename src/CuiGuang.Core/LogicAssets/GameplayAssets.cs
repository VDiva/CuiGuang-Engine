using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using CuiGuang.Gameplay;

namespace CuiGuang.Core;

public sealed class NumericEntry
{
    public string Key { get; set; } = "Alert";
    public float Value { get; set; } = 1;
}

public sealed class BlackboardAsset : LogicAsset
{
    public List<NumericEntry> Entries { get; set; } = [new(), new() { Key = "Count", Value = 0 }];

    public override void Validate()
    {
        Require(Entries.All(e => e != null && float.IsFinite(e.Value)), "黑板初始值必须是有限数字。");
        Unique(Entries.Select(e => e.Key), "黑板键名");
    }
}

public enum BehaviorOp { Selector, Sequence, AtLeast, Set, Add, Act,
    See, Hear, InRange, Chase, ReturnHome, Patrol, Investigate, Stop }

public sealed class BehaviorStep
{
    public BehaviorOp Op { get; set; } = BehaviorOp.AtLeast;
    public string Key { get; set; } = "Alert";
    public float Value { get; set; } = 1;
    public GameAction Action { get; set; } = GameAction.Jump;
    public string Target { get; set; } = "";
    public List<BehaviorStep> Children { get; set; } = [];
}

public sealed partial class BehaviorAsset : LogicAsset
{
    public float Interval { get; set; } = 1;
    public float ViewAngle { get; set; } = 110;
    public float EyeHeight { get; set; } = .8f;
    public float MemorySeconds { get; set; } = 2;
    public int ObstacleLayers { get; set; } = -1;
    public BehaviorStep Root { get; set; } = new()
    {
        Op = BehaviorOp.Sequence, Children = [new(), new() { Op = BehaviorOp.Add, Key = "Count" }]
    };

    public override void Validate()
    {
        Require(float.IsFinite(Interval) && Interval >= .02f, "行为树的执行间隔至少为 0.02 秒。");
        Require(ViewAngle is >= 0 and <= 360 && EyeHeight is >= -100 and <= 100 && MemorySeconds is >= 0 and <= 3600,
            "视野角为 0 至 360 度，视点偏移为 -100 至 100 米，记忆时长为 0 至 3600 秒。");
        Visit(Root, 1);
        static void Visit(BehaviorStep step, int depth)
        {
            Require(depth <= 20 && Enum.IsDefined(step.Op), "行为树层级不得超过 20，节点类型必须有效。");
            if (step.Op is BehaviorOp.Sequence or BehaviorOp.Selector)
            {
                Require(step.Children.Count > 0, "组合节点至少需要一个子节点。");
                foreach (var child in step.Children) Visit(child, depth + 1);
                return;
            }
            Require(step.Children.Count == 0, "条件和动作不能包含子节点。");
            if (step.Op == BehaviorOp.Act)
                Require(Enum.IsDefined(step.Action) && step.Action != GameAction.None && step.Target != null, "请选择有效的引擎动作。");
            else if (step.Op >= BehaviorOp.See)
            {
                Require(step.Value is >= 0 and <= 100000 && step.Target != null, "感知距离或移动速度必须为非负数字。");
                if (step.Op is BehaviorOp.See or BehaviorOp.InRange or BehaviorOp.Patrol)
                    Require(!string.IsNullOrWhiteSpace(step.Target), "请填写目标对象名或巡逻点。");
            }
            else Require(!string.IsNullOrWhiteSpace(step.Key) && step.Key.Trim() == step.Key && float.IsFinite(step.Value),
                "请填写有效的黑板键名和数值。");
        }
    }

    public BehaviorNode<Dictionary<string, float>> Compile(Action<GameAction, string> execute) => Compile(execute,null);

    internal BehaviorNode<Dictionary<string, float>> Compile(Action<GameAction, string> execute, BehaviorAgent? agent)
    {
        if (agent==null) Validate(); // A runtime agent validates the asset before indexing it.
        int ordinal=0;
        return Build(Root);
        BehaviorNode<Dictionary<string, float>> Build(BehaviorStep node)
        {
            int id=++ordinal;
            BehaviorNode<Dictionary<string,float>> tick=CompileNode(node);
            if (agent==null) return tick;
            return values =>
            {
                var result=tick(values);
                agent.Record(id,node.Op,result);
                return result;
            };
        }
        BehaviorNode<Dictionary<string, float>> CompileNode(BehaviorStep node) => node.Op switch
        {
            BehaviorOp.Selector => BehaviorTree<Dictionary<string, float>>.Selector(node.Children.Select(Build).ToArray()),
            BehaviorOp.Sequence => BehaviorTree<Dictionary<string, float>>.Sequence(node.Children.Select(Build).ToArray()),
            BehaviorOp.AtLeast => BehaviorTree<Dictionary<string, float>>.Condition(b => b.TryGetValue(node.Key, out var n) && n >= node.Value),
            BehaviorOp.Act => _ => { execute(node.Action, node.Target); return NodeResult.Success; },
            >= BehaviorOp.See => _ => agent?.Evaluate(node) ?? NodeResult.Failure,
            _ => b =>
            {
                float result = node.Op == BehaviorOp.Add ? b.GetValueOrDefault(node.Key) + node.Value : node.Value;
                if (!float.IsFinite(result)) return NodeResult.Failure;
                b[node.Key] = result;
                return NodeResult.Success;
            }
        };
    }
}

public sealed class ChoiceAsset
{
    public string Text { get; set; } = "再见";
    public string Next { get; set; } = "";
}

public sealed class LineAsset
{
    public string Id { get; set; } = "start";
    public string Text { get; set; } = "你好，旅行者。";
    public List<ChoiceAsset> Choices { get; set; } = [new()];
}

public sealed class DialogueAsset : LogicAsset
{
    public List<LineAsset> Lines { get; set; } =
    [
        new() { Choices = [new() { Text = "这里是哪？", Next = "town" }, new()] },
        new() { Id = "town", Text = "这里是清河镇。" }
    ];

    public override void Validate()
    {
        Require(Lines.Count > 0, "对话需要一个起始节点。");
        Unique(Lines.Select(line => line.Id), "对话节点标识");
        var ids = Lines.Select(line => line.Id).ToHashSet();
        foreach (var line in Lines)
        {
            Require(!string.IsNullOrWhiteSpace(line.Text), "请填写对话内容。");
            Unique(line.Choices.Select(c => c.Text), "同一节点的选项文字");
            foreach (var choice in line.Choices)
                Require(choice.Next == "" || ids.Contains(choice.Next), "找不到对话目标 " + choice.Next);
        }
    }

    public Dialogue Begin()
    {
        Validate();
        var dialogue = new Dialogue(Lines.Select(line => new DialogueLine(line.Id, line.Text,
            line.Choices.Select(c => new DialogueChoice(c.Text, c.Next == "" ? null : c.Next)).ToArray())));
        dialogue.Start(Lines[0].Id);
        return dialogue;
    }
}

public sealed class CountEntry
{
    public string Id { get; set; } = "collect";
    public int Count { get; set; } = 3;
}

public sealed class QuestAsset : LogicAsset
{
    public string Id { get; set; } = "gather";
    public List<CountEntry> Goals { get; set; } = [new()];
    public List<CountEntry> Rewards { get; set; } = [new() { Id = "coin", Count = 10 }];

    public override void Validate()
    {
        Require(!string.IsNullOrWhiteSpace(Id) && Goals.Count > 0, "请填写任务标识并添加至少一个目标。");
        Unique(Goals.Select(g => g.Id), "任务事件");
        Unique(Rewards.Select(g => g.Id), "物品标识");
        Require(Goals.Concat(Rewards).All(g => g.Count > 0), "目标数量、奖励数量都必须为正整数。");
    }

    public Quest Build(QuestState? state = null)
    {
        Validate();
        return new Quest(Id, Goals.Select(g => new Objective(g.Id, g.Count)), Rewards.Select(r => new ItemStack(r.Id, r.Count)), state);
    }
}

public sealed class BuffAsset
{
    public string Id { get; set; } = "boost";
    public float Duration { get; set; } = 3;
    public int Attack { get; set; } = 2;
    public int Defense { get; set; }
    internal Buff Build() => new(Id, Duration, Attack, Defense);
}

public sealed class SkillAsset : LogicAsset
{
    public string Id { get; set; } = "strike";
    public float Cooldown { get; set; } = 2;
    public int Power { get; set; } = 10;
    public BuffAsset? Self { get; set; }
    public BuffAsset? Target { get; set; }

    public override void Validate()
    {
        Require(!string.IsNullOrWhiteSpace(Id), "请填写技能标识。");
        Require(float.IsFinite(Cooldown) && Cooldown >= 0 && Power >= 0, "技能冷却和威力不得为负数。");
        foreach (var buff in new[] { Self, Target })
            if (buff != null) Require(Combatant.Valid(buff.Build()) && buff.Attack != int.MinValue && buff.Defense != int.MinValue,
                "请填写效果标识，持续时间必须大于 0，攻防变化需要整数。");
    }

    public Skill Build()
    {
        Validate();
        return new Skill(Id, Cooldown, Power, Self?.Build(), Target?.Build());
    }
}

public enum CellKind { Text, Number, Flag }
public sealed class TableColumn
{
    public string Name { get; set; } = "Name";
    public CellKind Kind { get; set; }
}

public sealed class TableRow
{
    public string Id { get; set; } = "potion";
    public List<string> Cells { get; set; } = [];
}

public sealed class TableAsset : LogicAsset
{
    public List<TableColumn> Columns { get; set; } = [new(), new() { Name = "Price", Kind = CellKind.Number }];
    public List<TableRow> Rows { get; set; } = [new() { Cells = ["回复药", "15"] }];

    public override void Validate()
    {
        Require(Columns.Count > 0 && Columns.All(c => Enum.IsDefined(c.Kind)), "至少需要一列有效数据。");
        Unique(Columns.Select(c => c.Name), "列名");
        Unique(Rows.Select(r => r.Id), "行标识");
        foreach (var row in Rows)
        {
            Require(row.Cells.Count == Columns.Count, "数据行的长度和列数不符。");
            for (int i = 0; i < Columns.Count; ++i)
                Require(Valid(Columns[i].Kind, row.Cells[i]), $"请检查 {row.Id} / {Columns[i].Name} 的值是否符合列类型。");
        }
    }

    public static bool Valid(CellKind kind, string value) => kind switch
    {
        CellKind.Number => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n),
        CellKind.Flag => bool.TryParse(value, out _),
        _ => value != null
    };

    public string? Lookup(string id, string column)
    {
        int index = Columns.FindIndex(c => c.Name == column);
        return index < 0 ? null : Rows.Find(r => r.Id == id)?.Cells[index];
    }
}

/// <summary>Inline snapshots keep scene and packaged player behavior independent of editor files.</summary>
public sealed class LogicAssetsComponent : GameComponent
{
    [JsonInclude] public BehaviorAsset? Behavior;
    [JsonInclude] public BlackboardAsset? Blackboard;
    [JsonInclude] public DialogueAsset? Dialogue;
    [JsonInclude] public QuestAsset? Quest;
    [JsonInclude] public SkillAsset? Skill;
    [JsonInclude] public TableAsset? Table;
    [JsonIgnore] public Dictionary<string, float> Values { get; } = [];
    [JsonIgnore] public Dialogue? Conversation { get; private set; }
    [JsonIgnore] public Quest? Mission { get; private set; }
    [JsonIgnore] public Skill? Ability { get; private set; }
    [JsonIgnore] public BehaviorAgent? Agent { get; private set; }

    BehaviorNode<Dictionary<string, float>>? tree;
    float elapsed;

    public override Component Clone() =>
        JsonSerializer.Deserialize<LogicAssetsComponent>(JsonSerializer.SerializeToUtf8Bytes(this))!;

    public override void Start(GameObject owner)
    {
        Values.Clear();
        if (Blackboard != null)
            foreach (var entry in Blackboard.Entries) Values[entry.Key] = entry.Value;
        Conversation = Dialogue?.Begin();
        Mission = Quest?.Build();
        Ability = Skill?.Build();
        elapsed = 0;
        Agent=Behavior==null ? null : new BehaviorAgent(owner,Behavior,Values);
        tree = Behavior?.Compile((action, target) => PlaySession.Current?.Act(action, target, owner),Agent);
    }

    public override void Update(GameObject owner, float dt)
    {
        if (tree == null || Behavior == null) return;
        elapsed += dt;
        if (elapsed >= Behavior.Interval)
        {
            elapsed %= Behavior.Interval;
            Agent!.BeginTick();
            tree(Values);
        }
        Agent?.Move(dt);
    }
}
