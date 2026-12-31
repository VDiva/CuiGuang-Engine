using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

partial class Studio
{
    void OpenTimeline()
    {
        var owner = lockedObject ?? selected;
        ShowInlinePage(".cgtimeline", owner, "时间轴与运镜", () =>
            new TimelinePanel(scene, owner, camera, renderer.IsSoftware).Page(ApplyDraft));
    }

    void OpenHudDesigner()
    {
        var owner = lockedObject ?? selected;
        ShowInlinePage(".cgui", owner, "游戏界面", () => new HudPanel(scene, owner, renderer).Page(ApplyDraft));
    }

    void OpenMaterialGraph()
    {
        var owner = lockedObject ?? selected;
        if (owner.Meshes.Count == 0) { Log("请先选择带有网格的对象，再打开节点材质。"); return; }
        var extension = project?.Find(owner.MaterialId)?.Extension == ".cgmi" ? ".cgmi" : ".cgmat";
        ShowInlinePage(extension, owner, "节点材质", () => new GraphPanel(owner).Page(ApplyDraft));
    }

    void ApplyDraft(Action change)
    {
        Remember();
        change();
        RefreshAll();
    }

    void CreateCreativeAsset(string path)
    {
        switch (System.IO.Path.GetExtension(path).ToLowerInvariant())
        {
            case ".cgmat": MaterialAsset.Create().Save(path); break;
            case ".cgmi": new MaterialInstanceAsset().Save(path); break;
            case ".cgworld": new WorldAsset(WorldPlan.Generate(73)).Save(path); break;
            case ".cgtimeline": new TimelineAsset(new TimelineComponent()).Save(path); break;
            case ".cgui": new HudAsset([new HudComponent()]).Save(path); break;
            default: throw new InvalidOperationException("未知的创作资源类型。");
        }
    }

    EditorPage EditCreativeAsset(ProjectAsset item)
    {
        return item.Extension switch
        {
            ".cgmat" => new GraphPanel(MaterialAsset.Load(item.Path), item.Name).Page(),
            ".cgmi" => new InstancePanel(MaterialInstanceAsset.Load(item.Path), project).Page(),
            ".cgworld" => WorldPage(item.Name, WorldAsset.Load(item.Path)),
            ".cgtimeline" => new TimelinePanel(scene, selected, camera, renderer.IsSoftware, TimelineAsset.Load(item.Path)).Page(),
            ".cgui" => new HudPanel(scene, selected, renderer, HudAsset.Load(item.Path)).Page(),
            _ => throw new InvalidOperationException("未知的创作资源类型。")
        };
    }

    GameObject ApplyCreativeAsset(ProjectAsset item, GameObject target)
    {
        switch (item.Extension)
        {
            case ".cgworld": return WorldAsset.Load(item.Path).Apply(scene, target);
            case ".cgtimeline":
                var animation = TimelineAsset.Load(item.Path);
                animation.Prepare(scene, target)();
                if (animation.Subject == null) return MainCamera;
                break;
            case ".cgui": HudAsset.Load(item.Path).Apply(target); break;
            case ".cgmat":
            case ".cgmi":
                if (target.Meshes.Count == 0) throw new InvalidOperationException("请先选择带有网格的对象。");
                var surface = item.Extension == ".cgmat" ? MaterialAsset.Load(item.Path)
                    : MaterialInstanceAsset.Load(item.Path).Resolve(project);
                surface.Apply(target, item.Id);
                break;
            default: throw new InvalidOperationException("未知的创作资源类型。");
        }
        return target;
    }

    void CheckCreativeTools()
    {
        // Only operate on a separate scene. Tests exercise the same WPF panels and apply callbacks as the menus.
        var sample = World.Create(false);
        var target = World.Primitive("立方体");
        sample.Objects.Add(target);
        foreach (var (suffix, factory) in new (string, Func<CreativePanel>)[]
        {
            (".cgtimeline", () => new TimelinePanel(sample, target, camera, renderer.IsSoftware)),
            (".cgmat", () => new GraphPanel(target)),
            (".cgui", () => new HudPanel(sample, target, renderer)),
            (".cgmi", () => new InstancePanel(new(), null))
        })
        {
            var panel = factory();
            using var page = panel.Page(change => change());
            panel.Measure(new Size(1120, 700)); panel.Arrange(new Rect(0, 0, 1120, 700)); panel.UpdateLayout();
            if (page.Dirty()) throw new InvalidOperationException("打开文档时出现多余修改。");
            panel.Exercise();
            if (!page.Dirty()) throw new InvalidOperationException(panel.Title + " 缺少修改标记。");
            if (suffix != ".cgmi") page.Save("");
            string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N") + suffix);
            try
            {
                page.Save(path);
                if (page.Dirty()) throw new InvalidOperationException(panel.Title + " 保存标记错误。");
                page.Undo!();
                if (!page.Dirty()) throw new InvalidOperationException(panel.Title + " 撤销错误。");
                page.Redo!();
                if (page.Dirty()) throw new InvalidOperationException(panel.Title + " 重做错误。");
                using var reopened = EditCreativeAsset(new("", path, false, 0, 0));
                reopened.Save(path);
            }
            finally { System.IO.File.Delete(path); }
        }
        if (target.Get<TimelineComponent>()?.Tracks.Count != 9 ||
            target.Get<MaterialGraphComponent>()?.Graphs.Count != 1 ||
            target.MaterialSlots[0].Albedo?.Valid != true || target.Get<HudComponent>()?.Kind != HudKind.Button)
            throw new InvalidOperationException("创作面板未写回场景。");
        if (sample.Clone().Objects[^1].Get<TimelineComponent>()?.Tracks.Count != 9)
            throw new InvalidOperationException("时间轴副本不完整。");
    }
}

/// <summary>Document history contains only editable source, never scene objects or texture buffers.</summary>
abstract class CreativePanel : DockPanel, IDisposable
{
    public string Title { get; }
    protected const string Cyan = "#56D7C5", Ink = "#16191F", Slate = "#343B46";
    protected readonly StackPanel Tools = Row(), Inspector = new();
    protected readonly Grid Stage = new() { Background = B(Ink), ClipToBounds = true };
    protected readonly TextBlock Hint = Text("", Soft, 11.5);
    protected readonly TextBlock Document = Text("", Fg, 13, true);
    protected readonly string Guidance;
    static readonly JsonSerializerOptions Json = new() { IncludeFields = true };
    readonly List<string> past = [], future = [];
    string? currentSource, savedSource;
    TextBox? input;
    string? beforeInput;

    protected CreativePanel(string title, string icon, string guidance, bool customInspector = false)
    {
        Title = title; Guidance = guidance;
        var header = Box(Docked(Row(Caption(icon, title, Accent), Line()), null, Document).Margin(16), Header, 45);
        SetDock(header, Dock.Top); Children.Add(header);
        var footer = Box(Hint.Margin(14), "#1D2026", 33);
        SetDock(footer, Dock.Bottom); Children.Add(footer);
        if (!customInspector)
        {
            var side = Box(Scroll(Inspector.Margin(13, 6)), "#252931");
            side.Width = 242;
            SetDock(side, Dock.Right); Children.Add(side);
        }
        var toolbar = new ScrollViewer { Content = Tools.Margin(10), HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Children.Add(Below(Box(toolbar, "#20242C", 48), Stage));
        Status();
    }

    protected static string Pack<T>(T value) => JsonSerializer.Serialize(value, Json);
    protected static T Unpack<T>(string value) => JsonSerializer.Deserialize<T>(value, Json)!;
    protected abstract string Snapshot();
    protected abstract void Restore(string state);
    protected abstract void SaveFile(string path);
    public virtual Action Prepare() => throw new InvalidOperationException("此文档需要保存为资源。");
    public abstract void Exercise();
    public virtual void Dispose() { }

    public EditorPage Page(Action<Action>? apply = null)
    {
        savedSource = currentSource = Snapshot();
        bool Dirty() => currentSource != savedSource || input != null && input.Text != beforeInput;
        void Save(string path)
        {
            CommitInput();
            if (path.Length != 0) SaveFile(path);
            else if (apply != null) apply(Prepare());
            else throw new InvalidOperationException("请指定资源保存路径。");
            savedSource = currentSource = Snapshot();
        }
        return new(this, Dirty, Save, Dispose, () => History(past, future), () => History(future, past));
    }

    protected void Checkpoint()
    {
        if (currentSource == null) return;
        string next = Snapshot();
        if (currentSource == next) return;
        if (past.Count >= 64) past.RemoveAt(0);
        past.Add(currentSource);
        future.Clear();
        currentSource = next;
    }

    void CommitInput()
    {
        if (input != null) Keyboard.ClearFocus();
        Checkpoint();
    }

    void History(List<string> source, List<string> destination)
    {
        CommitInput();
        if (source.Count == 0) return;
        destination.Add(currentSource!);
        currentSource = source[^1];
        source.RemoveAt(source.Count - 1);
        Restore(currentSource);
    }

    protected void Status(string? caption = null)
    {
        Hint.Text = caption ?? Guidance; Hint.Foreground = B(Soft);
        Hint.ToolTip = Hint.Text;
    }
    public void Error(string message)
    {
        Hint.Text = message; Hint.Foreground = B("#FFA584"); Hint.ToolTip = message;
    }
    protected static void At(Canvas canvas, FrameworkElement el, double x, double y)
    {
        Canvas.SetLeft(el, x); Canvas.SetTop(el, y); canvas.Children.Add(el);
    }
    protected static void Stroke(Canvas c, double x1, double y1, double x2, double y2, string color, double width = 1)
        => c.Children.Add(new Line { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, Stroke = B(color),
            StrokeThickness = width, IsHitTestVisible = false });

    protected static void GridLines(Canvas c, double step = 24)
    {
        for (double x = 0; x <= c.Width; x += step) Stroke(c, x, 0, x, c.Height, "#222831");
        for (double y = 0; y <= c.Height; y += step) Stroke(c, 0, y, c.Width, y, "#222831");
    }

    protected void Section(string title) => Inspector.Children.Add(Text(title, Cyan, 12, true).Margin(0, 13, 0, 6));
    protected void Field(string caption, FrameworkElement input)
    {
        var label = Text(caption, Soft, 11.8); label.Width = 72;
        Inspector.Children.Add(Docked(label, null, input).Margin(0, 3));
    }

    protected static string F(float n) => n.ToString("0.###", CultureInfo.InvariantCulture);
    protected TextBox Entry(string value, Action<string> accept)
    {
        var box = new TextBox { Text = value };
        box.GotKeyboardFocus += (_, _) => { input = box; beforeInput = box.Text; box.SelectAll(); };
        box.LostKeyboardFocus += (_, _) =>
        {
            if (input != box) return;
            input = null;
            if (beforeInput != box.Text) { accept(box.Text); Checkpoint(); }
        };
        box.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Keyboard.ClearFocus(); } };
        return box;
    }
    protected TextBox Number(float value, Action<float> accept, float min = -1000000, float max = 1000000)
    {
        TextBox? field = null;
        field = Entry(F(value), text =>
        {
            if (float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float n) && float.IsFinite(n))
            {
                value = Math.Clamp(n, min, max);
                field!.Text = F(value); accept(value);
            }
            else field!.Text = F(value);
        });
        return field;
    }

    protected Button Choice(string[] items, int index, Action<int> accept, double width = double.NaN)
    {
        var button = Btn("", "", () => { }, width);
        void SetLabel(int i)
        {
            button.Content = Docked(null, Icon("down", Soft, 14), Text(i >= 0 && i < items.Length ? items[i] : "请选择", Fg, 11.8));
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        }
        SetLabel(index); button.Background = B(Slate);
        button.Click += (_, _) => Menu(button, items.Select((label, i) =>
            (label, "", (Action)(() => { SetLabel(i); accept(i); Checkpoint(); }))).ToArray());
        return button;
    }

    protected static SolidColorBrush ColorBrush(string text)
    {
        if (text.StartsWith('#') && text.Length is 7 or 9 && uint.TryParse(text.AsSpan(1), NumberStyles.HexNumber,
            CultureInfo.InvariantCulture, out var rgb))
            return new(Color.FromArgb(text.Length == 7 ? (byte)255 : (byte)(rgb >> 24), (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        return new(Colors.White);
    }

    protected static string Hex(Vector4 color) => "#" + string.Concat(Enumerable.Range(0, 3)
        .Select(i => ((byte)MathF.Round(Math.Clamp(color[i], 0, 1) * 255)).ToString("X2")));

    protected static Vector4? ParseColor(string text, float alpha)
    {
        string rgb = text.Trim().TrimStart('#');
        return rgb.Length == 6 && uint.TryParse(rgb, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint value)
            ? new((value >> 16) / 255f, (value >> 8 & 255) / 255f, (value & 255) / 255f, alpha) : null;
    }

    protected Button Toggle(string text, bool active, Action<bool> changed)
    {
        var button = Btn("", "", () => { });
        void Redraw()
        {
            button.Content = Row(Icon(active ? "check" : "plus", active ? Cyan : Muted, 14), Text(text, active ? Fg : Soft, 12).Margin(6));
            button.Background = B(active ? "#263E40" : Slate);
        }
        button.Click += (_, _) => { active = !active; Redraw(); changed(active); Checkpoint(); };
        Redraw(); return button;
    }
}
