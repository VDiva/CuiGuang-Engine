using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CuiGuang.Core;
using CuiGuang.Rendering;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

sealed class HudPanel : CreativePanel
{
    static readonly string[] Kinds = ["文本", "按钮", "进度条"];
    static readonly string[] Actions = ["无动作", "重新开始", "暂停或继续", "加分", "切换对象", "跳跃", "播放音效",
        "播放视频", "暂停视频", "继续视频", "停止视频"];
    static readonly (int Width, int Height)[] Sizes = [(1050, 591), (960, 720), (540, 960), (1600, 900)];
    sealed record Item(GameObject Owner, HudComponent Draft);
    sealed record Layer(int OwnerIndex, HudComponent Draft);
    readonly List<Item> items = [];
    readonly List<GameObject> owners = [];
    readonly Dictionary<GameObject, string> saved = [];
    readonly Canvas screen = new() { Width = 1050, Height = 591, Background = B("#1F2834"), ClipToBounds = true };
    readonly Scene scene;
    readonly GameObject owner;
    readonly Renderer renderer;
    readonly TextBlock selection = Text("", Cyan, 11.5);
    Item? current;
    Border? moving;
    Point grip;
    bool snap, won, guides = true;

    public HudPanel(Scene source, GameObject selected, Renderer renderer, HudAsset? file = null)
        : base("游戏界面", "game", "拖动界面元素定位  ·  按住 Shift 临时启用网格吸附  ·  切换画幅检查不同分辨率")
    {
        owner = file == null ? selected : new GameObject("界面资源");
        scene = file == null ? source : source.Clone();
        this.renderer = renderer;
        owners.Add(owner);
        if (file == null)
        {
            foreach (var obj in scene.Objects)
            foreach (var spec in obj.Components.OfType<HudComponent>())
            {
                if (!owners.Contains(obj)) owners.Add(obj);
                items.Add(new(obj, (HudComponent)spec.Clone()));
            }
            foreach (var obj in owners) saved[obj] = Pack(obj.Components.OfType<HudComponent>());
        }
        else foreach (var spec in file.Elements) items.Add(new(owner, (HudComponent)spec.Clone()));
        current = items.FirstOrDefault(i => i.Owner == owner) ?? items.FirstOrDefault();
        Document.Text = file == null ? "新增元素将挂载到   " + owner.Name : "游戏界面    /    场景预览";
        Tools.Children.Add(Choice(["16∶9   标准", "4∶3   平板", "9∶16   竖屏", "1600 × 900"], 0, SetSize, 112));
        Tools.Children.Add(Line());
        for (int i = 0; i < Kinds.Length; i++)
        {
            var kind = (HudKind)i;
            Tools.Children.Add(Btn("+ " + Kinds[i], "", () => Add(kind)));
        }
        Tools.Children.Add(Line());
        Tools.Children.Add(Toggle("吸附", false, b => snap = b).Margin(2));
        Tools.Children.Add(Toggle("参考线", true, b => { guides = b; Draw(); }).Margin(2));
        Tools.Children.Add(Toggle("通关", false, b => { won = b; Draw(); }).Margin(2));
        Stage.Children.Add(new Viewbox { Child = screen, Stretch = Stretch.Uniform, Margin = new(18, 12, 18, 36) });
        selection.VerticalAlignment = VerticalAlignment.Bottom;
        Stage.Children.Add(selection.Margin(18, 10));
        screen.MouseMove += Drag;
        screen.MouseLeftButtonUp += (_, _) => screen.ReleaseMouseCapture();
        screen.LostMouseCapture += (_, _) => { moving = null; Checkpoint(); Refresh(); };
        Loaded += (_, _) => SetSize(Array.IndexOf(Sizes, ((int)screen.Width, (int)screen.Height)));
        Refresh();
    }

    void SetSize(int index)
    {
        (screen.Width, screen.Height) = Sizes[index];
        try
        {
            var lens = new FlyCamera(); lens.Match(scene.Objects.Single(o => o.Source == World.Camera));
            var sun = scene.Objects.Single(o => o.Source == World.Light);
            int w = (int)screen.Width, h = (int)screen.Height;
            var frame = new RenderFrame(w, h, lens.View, lens.Projection((float)w / h), lens.Position, World.Sun(sun),
                sun.ActiveInHierarchy ? scene.SunIntensity : 0, 0, scene.Shadows, false, false, null);
            var pixels = renderer.Render(scene, frame);
            screen.Background = new ImageBrush(BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, w * 4));
        }
        catch (Exception e)
        {
            screen.Background = B("#1F2834"); Error("游戏画面预览失败  ·  " + e.Message);
        }
        Draw();
    }

    void Add(HudKind kind, HudComponent? copy = null)
    {
        var spec = copy == null ? new HudComponent
        {
            Kind = kind,
            Text = kind switch { HudKind.Button => "暂停 / 继续", HudKind.Progress => "收集", _ => "得分  {score} / {goal}" },
            X = 5, Y = 5 + items.Count % 7 * 11, Click = kind == HudKind.Button ? GameAction.Pause : GameAction.None
        } : (HudComponent)copy.Clone();
        if (copy != null) { spec.X = Math.Min(spec.X + 3, 85); spec.Y = Math.Min(spec.Y + 6, 90); }
        current = new Item(owner, spec);
        items.Add(current); Checkpoint(); Refresh();
    }

    void Remove()
    {
        if (current == null) return;
        items.Remove(current); current = items.LastOrDefault();
        Checkpoint(); Refresh();
    }

    void Position(Border control, HudComponent spec)
    {
        Canvas.SetLeft(control, Math.Clamp(spec.X, 0, 100) * screen.Width / 100);
        Canvas.SetTop(control, Math.Clamp(spec.Y, 0, 100) * screen.Height / 100);
    }

    void Drag(object sender, MouseEventArgs e)
    {
        if (moving == null || current == null) return;
        Point p = e.GetPosition(screen);
        var spec = current.Draft;
        static float Axis(double x, double extent, double control, bool snap)
        {
            double v = x * 100 / extent;
            if (snap) v = Math.Round(v / 2) * 2;
            return (float)Math.Clamp(v, 0, Math.Max(0, (extent - control) * 100 / extent));
        }
        bool grid = snap || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        spec.X = Axis(p.X - grip.X, screen.Width, moving.ActualWidth, grid);
        spec.Y = Axis(p.Y - grip.Y, screen.Height, moving.ActualHeight, grid);
        Position(moving, spec); Readout();
    }

    void Readout()
    {
        selection.Text = current == null ? "使用上方按钮添加第一项" :
            $"{current.Owner.Name}    /    {Kinds[(int)current.Draft.Kind]}      X  {current.Draft.X:0.##}%     Y  {current.Draft.Y:0.##}%";
    }

    void Draw()
    {
        Readout(); screen.Children.Clear();
        if (guides)
        {
            foreach (double t in new[] { .05, .5, .95 })
            {
                Stroke(screen, t * screen.Width, 0, t * screen.Width, screen.Height, "#8556D7C5");
                Stroke(screen, 0, t * screen.Height, screen.Width, t * screen.Height, "#8556D7C5");
            }
        }
        int goal = scene.Objects.Where(o => o.ActiveInHierarchy).Sum(o => o.Get<PickupComponent>()?.Points ?? 0);
        foreach (var item in items)
        {
            var spec = item.Draft;
            bool active = spec.Enabled && item.Owner.ActiveInHierarchy && (!spec.OnlyOnWin || won);
            if (!active && item != current) continue;
            var caption = spec.Text.Replace("{score}", won ? goal.ToString() : "0").Replace("{goal}", goal.ToString())
                .Replace("{time}", "12.6").Replace("{state}", "运行");
            if (spec.Kind == HudKind.Progress) caption += "   " + new string(won && goal > 0 ? '▰' : '▱', 12);
            var label = new TextBlock { Text = caption, FontWeight = FontWeights.SemiBold,
                FontSize = Math.Clamp(spec.FontSize * Math.Min(1, screen.Width / 1050), 10, 140), Margin = new(12, 5, 12, 6),
                Foreground = ColorBrush(spec.Color) };
            var box = Box(label, spec.Kind == HudKind.Button ? "#F52E4A60" : "#CE101C2B", double.NaN, 5);
            box.BorderBrush = item == current ? B(Cyan) : ColorBrush(spec.Color);
            box.BorderThickness = item == current ? new(3, 1, 1, 1) : new(3, 0, 0, 0);
            box.Cursor = Cursors.SizeAll; box.Opacity = active ? 1 : .56;
            Position(box, spec); screen.Children.Add(box);
            box.MouseLeftButtonDown += (_, e) =>
            {
                current = item; grip = e.GetPosition(box);
                if (screen.CaptureMouse()) moving = box;
                e.Handled = true;
                box.BorderBrush = B(Cyan);
                SetZIndex(box, 1); Readout();
            };
        }
    }

    void Refresh()
    {
        Status();
        Draw();
        Inspector.Children.Clear();
        Section($"界面层    /    {items.Count}");
        var layers = new StackPanel();
        foreach (var item in items)
        {
            var label = Text($"{Kinds[(int)item.Draft.Kind]}   ·   {item.Draft.Text}", item == current ? Cyan : Fg, 11.8);
            var row = Btn(label, item.Owner.Name + "  /  " + item.Draft.Text, () => { current = item; Refresh(); });
            row.Background = B(item == current ? "#33444F" : Header);
            row.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            layers.Children.Add(row.Margin(0, 1));
        }
        var list = Scroll(layers); list.MaxHeight = 110; Inspector.Children.Add(list);
        if (current == null)
        {
            Inspector.Children.Add(Text("先从上方添加文本、按钮或进度条", Soft, 11.5).Margin(0, 8));
            return;
        }
        var spec = current.Draft;
        Section("属性    /    " + current.Owner.Name);
        Field("类型", Choice(Kinds, (int)spec.Kind, i => { spec.Kind = (HudKind)i; Refresh(); }));
        Field("文案", Entry(spec.Text, s => { spec.Text = s; Refresh(); }));
        Inspector.Children.Add(Text("{score}  {goal}  {time}  {state}", Muted, 11).Margin(0, 4));
        Field("横向 %", Number(spec.X, v => { spec.X = v; Draw(); }, 0, 100));
        Field("纵向 %", Number(spec.Y, v => { spec.Y = v; Draw(); }, 0, 100));
        Field("字号", Number(spec.FontSize, v => { spec.FontSize = v; Draw(); }, 10, 140));
        Field("颜色", Entry(spec.Color, s =>
        {
            if (s.Length is 7 or 9 && s[0] == '#' && uint.TryParse(s.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _))
            { spec.Color = s; Draw(); Status(); }
            else { Refresh(); Error("颜色格式应为 #RRGGBB 或 #AARRGGBB。"); }
        }));
        if (spec.Kind == HudKind.Button)
        {
            Field("点击动作", Choice(Actions, (int)spec.Click, i => { spec.Click = (GameAction)i; Draw(); }));
            Field("目标名称", Entry(spec.Target, s => spec.Target = s.Trim()));
        }
        Inspector.Children.Add(Toggle("已启用", spec.Enabled, v => { spec.Enabled = v; Draw(); }).Margin(0, 3));
        Inspector.Children.Add(Toggle("仅通关时显示", spec.OnlyOnWin, v => { spec.OnlyOnWin = v; Draw(); }).Margin(0, 3));
        Inspector.Children.Add(Row(Btn("复制元素", "", () => Add(spec.Kind, spec)), Btn("删除", "", Remove)).Margin(0, 6));
    }

    protected override string Snapshot() => Pack(items.Select(i => new Layer(owners.IndexOf(i.Owner), i.Draft)));
    protected override void Restore(string state)
    {
        int index = current == null ? 0 : items.IndexOf(current);
        items.Clear();
        foreach (var layer in Unpack<Layer[]>(state)) items.Add(new(owners[layer.OwnerIndex], layer.Draft));
        current = items.Count == 0 ? null : items[Math.Min(index, items.Count - 1)];
        Refresh();
    }

    protected override void SaveFile(string path) => new HudAsset(items.Select(i => i.Draft).ToList()).Save(path);

    public override Action Prepare()
    {
        var pending = new Dictionary<GameObject, HudAsset>();
        foreach (var obj in owners)
        {
            var elements = items.Where(i => i.Owner == obj).Select(i => i.Draft).ToList();
            if (saved[obj] == Pack(elements)) continue;
            if (!scene.Objects.Contains(obj) || saved[obj] != Pack(obj.Components.OfType<HudComponent>()))
                throw new InvalidOperationException($"「{obj.Name}」的界面已更改，建议另存为资源。");
            pending[obj] = new(elements);
        }
        foreach (var item in items)
        {
            if (!pending.ContainsKey(item.Owner)) continue;
            var spec = item.Draft;
            if (spec.Kind == HudKind.Button && spec.Click.UsesTarget() &&
                !string.IsNullOrWhiteSpace(spec.Target) && !scene.Objects.Any(o => o.Name == spec.Target))
                throw new InvalidOperationException($"按钮「{spec.Text}」的目标「{spec.Target}」不存在。");
        }
        return () =>
        {
            foreach (var (obj, hud) in pending)
            {
                hud.Apply(obj);
                saved[obj] = Pack(hud.Elements);
            }
        };
    }

    public override void Exercise()
    {
        Add(HudKind.Progress); Remove(); Add(HudKind.Button);
        Add(HudKind.Label);
        current!.Draft.Text = "用时  {time} s";
        current.Draft.X = 75; current.Draft.Y = 5;
        Checkpoint(); Refresh();
        if (screen.Children.OfType<Border>().Count() != 2 || owner.Get<HudComponent>() != null)
            throw new InvalidOperationException("游戏界面草稿测试失败。");
    }
}
