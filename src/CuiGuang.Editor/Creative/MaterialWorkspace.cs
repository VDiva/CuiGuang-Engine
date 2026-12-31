using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

abstract class MaterialWorkspace : CreativePanel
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

    protected DockPanel PreviewPane()
    {
        var sphere = Btn(Row(Icon("sphere", Fg, 14), Text("球体", Fg, 12).Margin(5, 0, 0)), "拖动旋转材质球",
            () => { if (preview.IsFlat) preview.ToggleSurface(); });
        var plane = Btn(Row(Icon("grid", Fg, 14), Text("平面", Fg, 12).Margin(5, 0, 0)), "查看平铺和偏移后的底色",
            () => { if (!preview.IsFlat) preview.ToggleSurface(); });
        sphere.Height = plane.Height = 23;
        void UpdateMode()
        {
            Highlight(sphere, !preview.IsFlat);
            Highlight(plane, preview.IsFlat);
        }
        preview.SurfaceChanged += UpdateMode;
        UpdateMode();
        return Below(PanelBar("material", "预览", Box(Row(sphere, plane), Dark, 23, 4)),
            Box(new Viewbox { Child = preview, Stretch = Stretch.Uniform }.Margin(3, 3), "#202328"));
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
        name.Width = 80;
        group.Children.Add(Docked(name, action, field).Margin(0, 2));
    }
}
