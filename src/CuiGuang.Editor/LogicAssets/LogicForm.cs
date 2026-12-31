using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using CuiGuang.Core;
using CuiGuang.Gameplay;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

sealed partial class LogicForm
{
    const string Blue = "#86CCEE", Green = "#8ED6AE";
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    readonly LogicHistory history = new();
    readonly StackPanel sheet = new() { MinWidth = 530, MaxWidth = 1080 };
    readonly TextBlock hint = Text("", Soft, 12);
    readonly Border preview = new() { Background = B("#1F3036") };
    string[] clips;
    readonly BlackboardAsset? blackboard;
    LogicAsset data;

    public LogicForm(LogicAsset asset, GameObject? owner)
    {
        data = asset;
        var animator = asset is ClipAsset ? owner?.Get<AnimatorComponent>() : null;
        clips = animator?.Clips ?? [];
        if (asset is StateMachineAsset)
        {
            controller = new StateView(this, animator);
            if (animator is { Data.Length: > 0 }) controller.UseModel(owner!);
        }
        blackboard = owner?.Get<LogicAssetsComponent>()?.Blackboard;
        Render();
        history.Start(() => data, restored => { data = restored; Render(); });
    }

    public EditorPage Page(Action<LogicAsset>? apply = null)
    {
        FrameworkElement FormPage()
        {
            var bar = Box(Docked(null, Btn(Caption("play", "检查与试运行", Green), "在独立样例中检查，不会修改场景", Preview).Margin(10),
                hint.Margin(16)), Header, 42);
            var scroll = Scroll(sheet.Margin(12));
            scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            return Below(bar, Below(preview, scroll));
        }
        return history.Page(controller?.Build() ?? FormPage(), (asset, path) =>
        {
            if (path.Length == 0) apply!(asset);
            else asset.Save(path);
        }, controller == null ? null : controller.Dispose);
    }

    static string Unique(string prefix, IEnumerable<string> ids)
    {
        var used = ids.ToHashSet();
        for (int i = 1; ; i++)
            if (!used.Contains(prefix + i)) return prefix + i;
    }

    void Change(Action edit)
    {
        edit();
        history.Changed();
        Render();
    }

    Button Plus(string title, Action add) => Btn(Caption("plus", title, Blue), title, () => Change(add));

    FrameworkElement Controls<T>(List<T> items, T item, bool keepOne = false, Action<int>? removing = null)
    {
        int i = items.IndexOf(item);
        void Swap(int offset) => Change(() => (items[i], items[i + offset]) = (items[i + offset], items[i]));
        var up = Btn("↑", "上移", () => Swap(-1), 27);
        var down = Btn("↓", "下移", () => Swap(1), 27);
        var remove = Tool("trash", "删除", () => Change(() => { removing?.Invoke(i); items.RemoveAt(i); }), 29);
        up.IsEnabled = i > 0;
        down.IsEnabled = i + 1 < items.Count;
        remove.IsEnabled = !keepOne || items.Count > 1;
        return Row(up, down, remove);
    }

    static FrameworkElement Label(string name, FrameworkElement field, double width = 102)
    {
        var text = Text(name, Soft);
        text.Width = width;
        return Docked(text, null, field).Margin(6, 4);
    }

    TextBox Input(string value, Action<string> set, double width = double.NaN)
    {
        var field = new TextBox { Text = value, Width = width, Height = 30 };
        field.TextChanged += (_, _) =>
        {
            set(field.Text);
            history.Changed(field);
            preview.Child = null;
            controller?.FieldChanged();
        };
        return field;
    }

    TextBox Integer(int value, Action<int> set, double width = 96) =>
        Input(value == int.MinValue ? "" : value.ToString(Inv), s =>
            set(int.TryParse(s, NumberStyles.Integer, Inv, out int n) ? n : int.MinValue), width);

    TextBox Number(float value, Action<float> set, double width = 96) =>
        Input(float.IsFinite(value) ? value.ToString(Inv) : "", s =>
            set(float.TryParse(s, NumberStyles.Float, Inv, out float n) && float.IsFinite(n) ? n : float.NaN), width);

    Button Pick<T>(string caption, IEnumerable<T> values, Func<T, string> describe, Action<T> set)
    {
        var button = Btn(Row(Text(caption, Blue), Icon("down", Soft).Margin(7)), caption, () => { });
        button.Click += (_, _) => Menu(button, values.Select(v => (describe(v), "", (Action)(() => Change(() => set(v))))).ToArray());
        return button;
    }

    StackPanel Section(string title, string icon, FrameworkElement? tools = null)
    {
        var panel = new StackPanel();
        var header = Box(Docked(Caption(icon, title, Fg).Margin(13), tools?.Margin(6), new Grid()), "#343A43", 40, 4);
        sheet.Children.Add(Box(Below(header, panel.Margin(10, 9)), Header, corner: 5).Margin(0, 6));
        return panel;
    }

    void Render()
    {
        preview.Child = null;
        sheet.Children.Clear();
        switch (data)
        {
            case StateMachineAsset: controller!.Refresh(); break;
            case ClipAsset clip: Animation(clip); break;
            case BehaviorAsset tree: Behavior(tree); break;
            case BlackboardAsset board: Blackboard(board); break;
            case DialogueAsset story: Conversation(story); break;
            case QuestAsset quest: Mission(quest); break;
            case SkillAsset skill: Ability(skill); break;
            case TableAsset table: Sheet(table); break;
        }
    }

    void Animation(ClipAsset clip)
    {
        hint.Text = "序号从 0 开始。应用时保留模型和已有的移动、腾空动画。";
        var panel = Section("动画序列", "play");
        var row = Row(Integer(clip.Clip, i => clip.Clip = i), Text("  →  ", Muted), Text("模型内片段", Soft, 12));
        if (clips.Length != 0)
        {
            string display = (uint)clip.Clip < clips.Length ? clips[clip.Clip] : "选择动画";
            row.Children.Add(Pick(display, Enumerable.Range(0, clips.Length), i => clips[i], i => clip.Clip = i).Margin(12));
        }
        panel.Children.Add(Label("播放序号", row));
        if (clips.Length == 0) panel.Children.Add(Text("选中含动画的模型后打开资源，可从片段列表选择。", Muted).Margin(6, 8));
        var options = Section("播放设置", "clock");
        options.Children.Add(Label("播放倍速", Row(Number(clip.Speed, f => clip.Speed = f), Text("负值倒放，0 停止", Muted).Margin(14))));
        options.Children.Add(Label("过渡时长", Row(Number(clip.FadeSeconds, f => clip.FadeSeconds = f), Text("秒", Muted).Margin(14))));
        options.Children.Add(Label("结束时", Row(Pick(clip.Loop ? "循环" : "单次播放", new[] { true, false }, b => b ? "循环" : "单次播放", b => clip.Loop = b))));
    }

    void Blackboard(BlackboardAsset board)
    {
        hint.Text = "同一对象上的行为树读写这些数值。每次运行都从初始值开始。";
        var list = board.Entries;
        var panel = Section("黑板变量", "list", Plus("添加变量", () => list.Add(new() { Key = Unique("Key", list.Select(v => v.Key)) })));
        foreach (var e in list)
            panel.Children.Add(Docked(null, Row(Label("初始值", Number(e.Value, f => e.Value = f), 60), Controls(list, e)),
                Label("键名", Input(e.Key, s => e.Key = s), 60)));
    }

    void Mission(QuestAsset asset)
    {
        hint.Text = "接受任务后上报事件。所有目标达成时，可向背包领取一次奖励。";
        Section("任务", "tree").Children.Add(Label("任务标识", Input(asset.Id, s => asset.Id = s)));
        void ListSection(string title, string label, List<CountEntry> list, string prefix)
        {
            var panel = Section(title, "list", Plus("添加" + label, () =>
                list.Add(new() { Id = Unique(prefix, list.Select(v => v.Id)), Count = 1 })));
            foreach (var e in list)
                panel.Children.Add(Docked(null, Row(Label("数量", Integer(e.Count, n => e.Count = n), 50), Controls(list, e, list == asset.Goals)),
                    Label(label + "标识", Input(e.Id, s => e.Id = s))));
        }
        ListSection("完成目标", "事件", asset.Goals, "goal");
        ListSection("交付奖励", "物品", asset.Rewards, "reward");
    }

    void Ability(SkillAsset asset)
    {
        hint.Text = "先结算攻击和技能威力，再施加持续效果。同名效果会刷新时长。";
        var skill = Section("主动技能", "target");
        skill.Children.Add(Label("技能标识", Input(asset.Id, s => asset.Id = s)));
        skill.Children.Add(Row(Label("威力", Integer(asset.Power, n => asset.Power = n)), Label("冷却（秒）", Number(asset.Cooldown, f => asset.Cooldown = f))));
        void Effect(string title, BuffAsset? buff, Action<BuffAsset?> set)
        {
            var group = Section(title, "clock", buff == null ? Plus("添加效果", () => set(new())) :
                Tool("trash", "移除效果", () => Change(() => set(null))));
            if (buff == null) { group.Children.Add(Text("无", Muted).Margin(6)); return; }
            group.Children.Add(Label("效果标识", Input(buff.Id, s => buff.Id = s)));
            group.Children.Add(Label("时长（秒）", Row(Number(buff.Duration, f => buff.Duration = f))));
            group.Children.Add(Row(Label("攻击变化", Integer(buff.Attack, n => buff.Attack = n)),
                Label("防御变化", Integer(buff.Defense, n => buff.Defense = n))));
        }
        Effect("施法者效果", asset.Self, b => asset.Self = b);
        Effect("目标效果", asset.Target, b => asset.Target = b);
    }

    public static void Check()
    {
        foreach (var ext in new[] { ".cgclip", ".cgstate", ".cgbt", ".cgbb", ".cgdialogue", ".cgquest", ".cgskill", ".cgtable" })
        {
            var sample = new LogicForm(LogicAsset.Create(ext), null);
            using var editor = sample.Page();
            sample.Preview();
            if (sample.preview.Child == null || editor.Dirty()) throw new InvalidOperationException("试运行失败 " + ext);
        }
        CheckStateGraph();
        var form = new LogicForm(new SkillAsset(), null);
        using var page = form.Page();
        var original = (SkillAsset)form.data;
        var field = form.Input(original.Id, s => original.Id = s);
        field.Text = "test";
        field.Text = "test2";
        if (!page.Dirty()) throw new InvalidOperationException("未记录资源编辑。");
        page.Undo!();
        if (page.Dirty() || ((SkillAsset)form.data).Id != "strike") throw new InvalidOperationException("资源撤销失败。");
        page.Redo!();
        if (!page.Dirty() || ((SkillAsset)form.data).Id != "test2") throw new InvalidOperationException("资源重做失败。");
    }
}
