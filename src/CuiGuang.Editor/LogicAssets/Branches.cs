using System.IO;
using System.Windows;
using System.Windows.Controls;
using CuiGuang.Core;
using CuiGuang.Gameplay;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

sealed partial class LogicForm
{
    static string OpName(BehaviorOp op) => op switch
    {
        BehaviorOp.Sequence => "顺序执行", BehaviorOp.Selector => "优先选择",
        BehaviorOp.See => "看见目标", BehaviorOp.Hear => "听见声音", BehaviorOp.InRange => "攻击范围",
        BehaviorOp.Chase => "追击目标", BehaviorOp.ReturnHome => "警戒后归位", BehaviorOp.Patrol => "巡逻",
        BehaviorOp.Investigate => "调查记忆位置", BehaviorOp.Stop => "停止移动",
        BehaviorOp.AtLeast => "条件 ≥", BehaviorOp.Add => "累加", BehaviorOp.Set => "赋值", _ => "执行动作"
    };
    static string ActionName(GameAction action) => action switch
    {
        GameAction.AddScore => "得分 +1", GameAction.Jump => "跳跃", GameAction.PlaySound => "播放音频",
        GameAction.PlayVideo => "播放视频", GameAction.PauseVideo => "暂停视频",
        GameAction.ResumeVideo => "继续视频", GameAction.StopVideo => "停止视频",
        GameAction.Pause => "切换暂停", GameAction.Restart => "重开", GameAction.ToggleObject => "切换显隐",
        _ => "无动作"
    };

    void Behavior(BehaviorAsset asset)
    {
        hint.Text = "自上向下运行。顺序执行遇失败停止，优先选择遇成功停止。变量来自同一对象的黑板。";
        var observe=Btn(Caption("target","观察场景",Green),"查看运行中的对象、感知范围、路径和黑板",()=>{});
        observe.Click+=(_,_)=>ChooseBehavior(observe);
        var demo=Btn("载入守卫模板","用追击、调查、返回、巡逻树替换当前草稿，可撤销",()=>
            Change(()=>data=BehaviorAsset.Guard()));
        var panel = Section("行为树", "tree",Row(demo,observe));
        panel.Children.Add(Row(Label("间隔（秒）", Number(asset.Interval, f => asset.Interval = f)),
            Label("视野角", Number(asset.ViewAngle,f=>asset.ViewAngle=f),52),
            Label("眼高偏移",Number(asset.EyeHeight,f=>asset.EyeHeight=f),66)));
        panel.Children.Add(Row(Label("记忆（秒）",Number(asset.MemorySeconds,f=>asset.MemorySeconds=f)),
            Label("遮挡层掩码",Integer(asset.ObstacleLayers,f=>asset.ObstacleLayers=f),85)));
        string note="巡逻点用逗号分隔。追击留空使用上次感知对象。脚本调用 ReportNoise 发出声音。";
        panel.Children.Add(Text(note,Muted,11.5).Margin(8,4));
        int order=0;
        panel.Children.Add(Branch(asset.Root, null, 1));
        FrameworkElement Branch(BehaviorStep step, List<BehaviorStep>? siblings, int depth)
        {
            bool composite = step.Op is BehaviorOp.Sequence or BehaviorOp.Selector;
            var body = new StackPanel();
            var allowed = Enum.GetValues<BehaviorOp>().Where(op =>
                (step.Children.Count == 0 || op is BehaviorOp.Sequence or BehaviorOp.Selector) &&
                (depth < 20 || op is not (BehaviorOp.Sequence or BehaviorOp.Selector)));
            var head = Row(Text($"#{++order}", Muted).Margin(6),
                Pick(OpName(step.Op), allowed, OpName, op => step.Op = op), Line());
            if (composite)
            {
                var add = Btn(Caption("plus", "子节点", Green), "向末尾添加子节点", () => { });
                add.Click += (_, _) => Menu(add, Enum.GetValues<BehaviorOp>()
                    .Where(op => depth < 19 || op is not (BehaviorOp.Sequence or BehaviorOp.Selector))
                    .Select(op => (OpName(op), "", (Action)(() => Change(() => step.Children.Add(new() { Op = op }))))).ToArray());
                head.Children.Add(add);
                head.Children.Add(Text($"{step.Children.Count} 项", Muted, 11).Margin(7));
            }
            else if (step.Op == BehaviorOp.Act)
            {
                head.Children.Add(Pick(ActionName(step.Action), Enum.GetValues<GameAction>().Where(a => a != GameAction.None),
                    ActionName, a => step.Action = a));
                if (step.Action.UsesTarget())
                    head.Children.Add(Label("目标（空为自身）", Input(step.Target, s => step.Target = s, 135), 113));
            }
            else if (step.Op>=BehaviorOp.See)
            {
                if(step.Op is BehaviorOp.See or BehaviorOp.Chase or BehaviorOp.Hear or BehaviorOp.InRange or BehaviorOp.Patrol)
                    head.Children.Add(Label(step.Op==BehaviorOp.Patrol ? "巡逻点" : "目标",
                        Input(step.Target,s=>step.Target=s,step.Op==BehaviorOp.Patrol ? 175 : 105),50));
                if(step.Op!=BehaviorOp.Stop)
                    head.Children.Add(Label(step.Op is BehaviorOp.See or BehaviorOp.Hear or BehaviorOp.InRange ? "米" : "米/秒",
                        Number(step.Value,f=>step.Value=f,60),45));
            }
            else
            {
                head.Children.Add(Label("键", Input(step.Key, s => step.Key = s, 120), 25));
                head.Children.Add(Label(step.Op == BehaviorOp.Add ? "+=" : step.Op == BehaviorOp.Set ? "=" : "≥",
                    Number(step.Value, v => step.Value = v), 27));
            }
            body.Children.Add(Docked(null, siblings == null ? null : Controls(siblings, step), head));
            foreach (var child in step.Children) body.Children.Add(Branch(child, step.Children, depth + 1).Margin(12, 2, 0));
            var card = Box(body.Margin(6, 5), depth % 2 == 0 ? "#282E37" : "#20252D", corner: 3);
            card.BorderBrush = B(composite ? Blue : Green);
            card.BorderThickness = new(2, 0, 0, 0);
            return card;
        }
    }

    void Conversation(DialogueAsset asset)
    {
        hint.Text = "第一段是入口。使用箭头调整顺序，每个选项可跳至另一段或结束对话。";
        var lines = asset.Lines;
        var targets = new Dictionary<ChoiceAsset, Action>();
        var tools = Plus("添加对话段", () => lines.Add(new() { Id = Unique("line", lines.Select(l => l.Id)) }));
        sheet.Children.Add(Row(tools, Text($"{lines.Count} 段", Muted).Margin(8)));
        foreach (var line in lines)
        {
            var actions = Row(Plus("添加选项", () =>
                line.Choices.Add(new() { Text = Unique("选项", line.Choices.Select(c => c.Text)) })),
                Controls(lines, line, true, _ =>
                {
                    foreach (var choice in lines.SelectMany(l => l.Choices))
                        if (choice.Next == line.Id) choice.Next = "";
                }));
            var block = Section(line == lines[0] ? "入口" : "对话段 " + (lines.IndexOf(line) + 1), "tree", actions);
            var incoming = lines.SelectMany(l => l.Choices).Where(c => c.Next == line.Id && c.Next != "").ToArray();
            var id = Input(line.Id, s =>
            {
                line.Id = s;
                foreach (var c in incoming) c.Next = s;
                foreach (var update in targets.Values) update();
            });
            block.Children.Add(Label("段落标识", id));
            var words = Input(line.Text, s => line.Text = s);
            words.AcceptsReturn = true;
            words.TextWrapping = TextWrapping.Wrap;
            words.Height = 62;
            words.VerticalContentAlignment = VerticalAlignment.Top;
            words.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            block.Children.Add(Label("对白", words));
            foreach (var option in line.Choices)
            {
                string Destination(string id) => id == "" ? "结束对话" : id;
                var jump = Pick(Destination(option.Next), lines.Select(l => l.Id).Prepend(""), Destination, s => option.Next = s);
                jump.Width = 144;
                targets[option] = () => jump.Content = Row(Text(Destination(option.Next), Blue), Icon("down", Soft).Margin(7));
                block.Children.Add(Docked(null, Row(Text("→", Blue).Margin(9), jump, Controls(line.Choices, option)),
                    Label("选项", Input(option.Text, s => option.Text = s))));
            }
        }
    }

    void Sheet(TableAsset table)
    {
        hint.Text = "行标识与列名须唯一。数值使用小数点，布尔值填写 true 或 false。红色标记表示类型不匹配。";
        var columns = table.Columns; var rows = table.Rows;
        static string Default(CellKind kind) => kind switch { CellKind.Number => "0", CellKind.Flag => "false", _ => "" };
        static string KindName(CellKind kind) => kind switch { CellKind.Number => "数值", CellKind.Flag => "布尔", _ => "文本" };
        var tools = Row(Plus("添加列", () =>
        {
            columns.Add(new() { Name = Unique("Field", columns.Select(c => c.Name)) });
            foreach (var row in rows) row.Cells.Add("");
        }), Plus("添加行", () => rows.Add(new()
        {
            Id = Unique("Row", rows.Select(r => r.Id)), Cells = columns.Select(c => Default(c.Kind)).ToList()
        })));
        var panel = Section($"数据表    {rows.Count} 行  ×  {columns.Count} 列", "grid", tools);
        var headings = Row();
        var label = Text("行标识", Green);
        label.Width = 142;
        headings.Children.Add(label.Margin(3));
        foreach (var column in columns)
        {
            var name = Input(column.Name, s => column.Name = s, 162);
            var remove = Tool("trash", "删除整列", () => Change(() =>
            {
                int index = columns.IndexOf(column);
                columns.Remove(column);
                foreach (var row in rows) row.Cells.RemoveAt(index);
            }));
            remove.IsEnabled = columns.Count > 1;
            var type = Pick(KindName(column.Kind), Enum.GetValues<CellKind>(), KindName, kind => column.Kind = kind);
            headings.Children.Add(Below(name, Row(type, remove)).Margin(3, 5));
        }
        var grid = new StackPanel();
        grid.Children.Add(headings);
        foreach (var row in rows)
        {
            var record = Row(Input(row.Id, s => row.Id = s, 142).Margin(3, 2));
            foreach (var column in columns)
            {
                int i = columns.IndexOf(column);
                var field = Input(row.Cells[i], s => row.Cells[i] = s, 162);
                void Color() => field.Foreground = B(TableAsset.Valid(column.Kind, field.Text) ? Fg : "#FF9387");
                field.TextChanged += (_, _) => Color();
                Color();
                record.Children.Add(field.Margin(3, 2));
            }
            record.Children.Add(Controls(rows, row));
            grid.Children.Add(record);
        }
        panel.Children.Add(new ScrollViewer { Content = grid, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto });
    }

    void Preview()
    {
        void Show(string text, params UIElement[] actions)
        {
            var caption = Text(text, Green);
            caption.TextWrapping = TextWrapping.Wrap;
            var wrap = new WrapPanel();
            foreach (var action in actions) wrap.Children.Add(action);
            preview.Child = Docked(null, Tool("close", "结束试运行", () => preview.Child = null),
                Below(caption.Margin(8, 4), wrap)).Margin(14, 6);
        }
        try
        {
            data.Validate();
            switch (data)
            {
                case DialogueAsset story:
                    var dialogue = story.Begin();
                    void Visit()
                    {
                        if (dialogue.Current == null) { Show("对话已结束。"); return; }
                        Show(dialogue.Current.TextKey, dialogue.Choices.Select(c =>
                            Btn(c.TextKey, c.Next ?? "结束", () => { dialogue.Choose(c.TextKey); Visit(); })).ToArray());
                    }
                    Visit();
                    break;
                case BehaviorAsset tree:
                    var values = (blackboard ?? new BlackboardAsset()).Entries.ToDictionary(e => e.Key, e => e.Value);
                    string boardName = blackboard == null ? "示例黑板" : "对象黑板副本";
                    var log = new List<string>();
                    var tick = tree.Compile((action, target) => log.Add(ActionName(action) + " " + target));
                    void Step()
                    {
                        log.Clear();
                        var result = tick(values);
                        string summary = string.Join("   ", values.Select(p => p.Key + " = " + p.Value.ToString(Inv)));
                        Show($"{boardName}    {summary}    ·    {(result == NodeResult.Success ? "成功" : "失败")}    {string.Join(" → ", log)}",
                            Btn("下一次", "继续执行一次，保留当前黑板", Step));
                    }
                    Step();
                    break;
                case SkillAsset skill:
                    var caster = new Combatant(new(100, 10, 0));
                    var enemy = new Combatant(new(100, 0, 3));
                    caster.TryCast(skill.Build(), enemy, out int damage);
                    Show($"攻击 10 对防御 3    ·    本次伤害 {damage}    ·    敌方生命 {enemy.Health} / 100    ·    技能冷却 {caster.Cooldown(skill.Id):0.##} 秒");
                    break;
                case QuestAsset quest:
                    var active = quest.Build();
                    active.Accept();
                    void Progress()
                    {
                        string summary = string.Join("    ", quest.Goals.Select(g => $"{g.Id}   {active.Progress(g.Id)} / {g.Count}"));
                        if (active.Stage == QuestStage.Ready) Show("已达成交付条件    ·    " + summary);
                        else Show("模拟任务    ·    " + summary, quest.Goals.Select(g =>
                            Btn(g.Id + "  +1", "上报事件", () => { active.Report(g.Id); Progress(); })).ToArray());
                    }
                    Progress();
                    break;
                case BlackboardAsset board:
                    Show("初始黑板    ·    " + string.Join("    ", board.Entries.Select(e => $"{e.Key} = {e.Value}")));
                    break;
                case TableAsset table:
                    Show($"通过类型、行标识与列名检查    ·    {table.Rows.Count} 行    {table.Columns.Count} 列");
                    break;
                case StateMachineAsset machine:
                    PreviewStateGraph(machine);
                    break;
                case ClipAsset clip:
                    if (clips.Length == 0) Show("配置有效。选择带动画的模型后重新打开，可检查序号范围。");
                    else
                    {
                        int[] indices = [clip.Clip];
                        Show(indices.Any(i => i >= clips.Length) ? $"片段序号超出范围，当前模型可选 0 到 {clips.Length - 1}。" :
                            "使用片段    ·    " + string.Join("    /    ", indices.Where(i => i >= 0).Select(i => clips[i])));
                    }
                    break;
            }
        }
        catch (InvalidDataException error)
        {
            preview.Child = Text(error.Message, Accent).Margin(16, 10);
        }
    }
}
