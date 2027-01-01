using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

abstract partial class MaterialWorkspace : CreativePanel
{
    protected const string Pane = Bg, Bar = Header, CanvasColor = "#171717", Blue = Accent;
    protected readonly MaterialPreview preview;
    protected readonly ScrollViewer details;
    protected readonly TextBlock context = Text("", Soft, 11.5);
    protected readonly StackPanel panelTools = Row();
    readonly Dictionary<string, bool> expanded = [];

    protected MaterialWorkspace(string title, string guidance, int resolution)
        : base(title, "material", guidance, customLayout: true)
    {
        Stage.Background = B(Edge);
        Stage.Margin = new(4, 4, 4, 0);
        // The host already shows the asset type and name.
        var toolbar = Docked(null, panelTools, Tools).Margin(8);
        Children.Add(Below(Box(toolbar, Pane, 38), Stage));
        preview = new(resolution);
        preview.SurfaceShown += ShowPreview;
        RenderOptions.SetBitmapScalingMode(preview, BitmapScalingMode.HighQuality);
        details = Scroll(Inspector.Margin(0, 0, 0, 10));
        details.Background = B(Pane);
    }

    protected static GridSplitter Splitter(GridResizeDirection direction)
    {
        var divider = new GridSplitter
        {
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
            ResizeDirection = direction, ResizeBehavior = GridResizeBehavior.PreviousAndNext, Background = B(Edge)
        };
        divider.MouseEnter += (_, _) => divider.Background = B(FocusBlue);
        divider.MouseLeave += (_, _) => divider.Background = B(Edge);
        return divider;
    }

    protected static Border PanelBar(string icon, string title, UIElement? actions = null, UIElement? info = null) =>
        Box(Docked(Row(Icon(icon, Blue), Text(title, Fg, 12.5, true).Margin(7, 0, 12)),
            actions, info ?? new Border()).Margin(11, 0, 6), Bar, 33);

    protected DockPanel DetailsPane() => Below(PanelBar("sliders", "细节", null, context), details);

    partial void InitializeEnginePreview(Grid host, StackPanel buttons);
    partial void ShowEnginePreview(MaterialAsset source, MaterialSlot? slot);
    void ShowPreview(MaterialAsset source, MaterialSlot? slot) => ShowEnginePreview(source, slot);

    protected DockPanel PreviewPane()
    {
        var sphere = Btn(Row(Icon("sphere", Fg, 14), Text("球体", Fg, 12).Margin(5, 0, 0)), "拖动旋转材质球",
            () => { if (preview.IsFlat) preview.ToggleSurface(); });
        string[] names = ["底色平面", "底色 RGB", "透明度 Alpha", "切线法线", "环境遮蔽 AO", "粗糙度", "金属度", "原始 ORM", "自发光"];
        string[] shortNames = ["平面", "RGB", "透明", "法线", "AO", "粗糙", "金属", "ORM", "发光"];
        var plane = Btn("通道 ▾", "查看烘焙结果的各个通道，动态节点按 0 秒显示", () => { });
        plane.Click += (_, _) => Menu(plane, names.Select((name, i) =>
            (name, preview.IsFlat && (int)preview.Channel == i ? "当前" : "", (Action)(() => preview.Inspect((SurfaceChannel)i))))
            .Concat(new[] { 1, 2, 3, 5 }.Select(n => ($"平铺检查  {n} × {n}", n == preview.Repeat ? "当前" : "",
                (Action)(() => preview.InspectTiling(n))))).ToArray());
        sphere.Height = plane.Height = 23;
        void UpdateMode()
        {
            Highlight(sphere, !preview.IsFlat);
            Highlight(plane, preview.IsFlat);
            plane.Content = (preview.IsFlat ? shortNames[(int)preview.Channel] : "通道") + " ▾";
        }
        preview.SurfaceChanged += UpdateMode;
        UpdateMode();
        var buttons = Row(sphere, plane);
        var host = new Grid();
        host.Children.Add(new Viewbox { Child = preview, Stretch = Stretch.Uniform }.Margin(3, 3));
        InitializeEnginePreview(host, buttons);
        return Below(PanelBar("material", "预览", Box(buttons, Dark, 23, 4)), Box(host, "#202328"));
    }

    protected StackPanel Group(string name, bool open = true)
    {
        var fields = new StackPanel { Margin = new(12, 5, 12, 8) };
        var button = new Button { BorderThickness = new(0) };
        button.Click += (_, _) => { expanded[name] = !expanded.GetValueOrDefault(name, open); Refresh(); };
        button.HorizontalContentAlignment = HorizontalAlignment.Left;
        button.Background = B(Header);
        button.Height = 26;
        void Refresh()
        {
            bool show = expanded.GetValueOrDefault(name, open);
            button.Content = Row(Icon(show ? "down" : "right", Soft, 13), Text(name, Fg, 12, true).Margin(6));
            fields.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }
        Refresh();
        Inspector.Children.Add(button.Margin(0, 2, 0, 0));
        Inspector.Children.Add(fields);
        return fields;
    }

    protected static void Property(StackPanel group, string caption, FrameworkElement field, UIElement? action = null)
    {
        var name = Text(caption, Soft, 12);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.ToolTip = caption;
        name.Width = 80;
        group.Children.Add(Docked(name, action, field).Margin(0, 2));
    }
}
