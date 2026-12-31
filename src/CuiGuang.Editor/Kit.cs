using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using PathShape = System.Windows.Shapes.Path;

namespace CuiGuang.Editor;

// All vector symbols use the same 24-unit grid, including inspector and viewport actions.
static class Kit
{
    public const string Bg = "#242424", Dark = "#141414", Header = "#303030", Edge = "#0E0E0E",
        Accent = "#82BEFF", Fg = "#E6E6E6", Soft = "#BDBDBD", Muted = "#999999", Active = "#204E7A",
        FocusBlue = "#2F80D7", SelectedGold = "#FFC15A";
    static readonly Dictionary<string, Brush> Brushes = new();
    public static Brush B(string color)
    {
        // In StudioBridge the inspector and modal settings use separate dispatchers.
        lock (Brushes)
        {
            if (!Brushes.TryGetValue(color, out var b))
            {
                b = (Brush)new BrushConverter().ConvertFromString(color)!;
                b.Freeze(); Brushes[color] = b;
            }
            return b;
        }
    }

    static readonly Dictionary<string, string> Icons = new()
    {
        ["cube"] = "M12,2 L22,7.5 22,17 12,22 2,17 2,7.5 Z M2,7.5 L12,13 22,7.5 M12,13 V22 M7,5 L17,10",
        ["scene"] = "M12,2 L22,7.5 12,13 2,7.5 Z M2,12 L12,17.5 22,12 M2,16.5 L12,22 22,16.5",
        ["tree"] = "M3,3H10V9H3Z M7,9V19H13 M7,13H13 M13,10H21V15H13Z M13,17H21V22H13Z",
        ["states"] = "M2,3H10V9H2Z M14,15H22V21H14Z M10,6H17Q19,6 19,8V12 M16,10L19,13 22,10 M14,18H7Q5,18 5,16V13",
        ["list"] = "M9,5H21 M9,12H21 M9,19H21 M3,5H5 M3,12H5 M3,19H5",
        ["eye"] = "M1,12Q12,-3 23,12 Q12,27 1,12Z M15,12A3,3 0 1 0 9,12A3,3 0 1 0 15,12",
        ["hide"] = "M2,2L22,22 M3,9L1,12Q8,21 15,19 M9,5Q16,3 23,12L20,15",
        ["sun"] = "M17,12 A5,5 0 1 0 7,12 A5,5 0 1 0 17,12 M12,1V4 M12,20V23 M1,12H4 M20,12H23 M4,4L6,6 M18,18L20,20 M4,20L6,18 M18,6L20,4",
        ["camera"] = "M3,5H14Q16,5 16,7V17Q16,19 14,19H3Q2,19 2,17V7Q2,5 3,5Z M16,10L22,6V18L16,14",
        ["target"] = "M18,12A6,6 0 1 0 6,12A6,6 0 1 0 18,12 M12,1V7 M12,17V23 M1,12H7 M17,12H23",
        ["plus"] = "M12,4V20 M4,12H20",
        ["search"] = "M16,10A6,6 0 1 0 4,10A6,6 0 1 0 16,10 M15,15L21,21",
        ["down"] = "M5,9L12,16 19,9",
        ["right"] = "M9,5L16,12 9,19",
        ["save"] = "M3,3H17L21,7V21H3Z M8,3V9H16V3 M8,21V14H16V21",
        ["folder"] = "M2,6Q2,4 4,4H10L12.5,7H20Q22,7 22,9V18Q22,20 20,20H4Q2,20 2,18Z M2,10H22",
        ["import"] = "M12,2V15 M7,10L12,15 17,10 M3,15V21H21V15",
        ["hand"] = "M5,13V6C5,4 8,4 8,6V11V4C8,2 11,2 11,4V10V3C11,1 14,1 14,3V10V5C14,3 17,3 17,5V12L19,10C21,8 23,10 21,12L18,19Q17,22 12,22Q7,22 6,20L2,14Q0,10 5,13Z",
        ["pointer"] = "M5,2L20,13 13,14 10,21 Z",
        ["move"] = "M12,2V22 M2,12H22 M9,5L12,2 15,5 M9,19L12,22 15,19 M5,9L2,12 5,15 M19,9L22,12 19,15",
        ["rotate"] = "M5,7A9,9 0 1 1 3,14 M5,2V8H11",
        ["scale"] = "M12,3H21V12 M20,4L10,14 M8,7H3V21H17V16",
        ["undo"] = "M3,10H15Q21,10 21,16V19 M9,4L3,10 9,16",
        ["redo"] = "M21,10H9Q3,10 3,16V19 M15,4L21,10 15,16",
        ["play"] = "M6,3L21,12 6,21Z",
        ["stop"] = "M5,5H19V19H5Z",
        ["pause"] = "M6,4H9V20H6Z M15,4H18V20H15Z",
        ["step"] = "M4,4L15,12 4,20Z M18,4H20V20H18Z",
        ["game"] = "M8,6H16Q21,6 22,17Q22,22 17,18L15,16H9L7,18Q2,22 2,17Q3,6 8,6Z M8,9V13 M6,11H10 M15,12H15.5 M18,10H18.5",
        ["sliders"] = "M3,6H8 M12,6H21 M3,12H14 M18,12H21 M3,18H6 M10,18H21 M8,4V8H12V4Z M14,10V14H18V10Z M6,16V20H10V16Z",
        ["grid"] = "M3,3H21V21H3Z M3,9H21 M3,15H21 M9,3V21 M15,3V21",
        ["maximize"] = "M4,4H20V20H4Z",
        ["minimize"] = "M4,12H20",
        ["close"] = "M5,5L19,19 M5,19L19,5",
        ["expand"] = "M3,9V3H9 M15,3H21V9 M21,15V21H15 M9,21H3V15",
        ["info"] = "M22,12A10,10 0 1 0 2,12A10,10 0 1 0 22,12 M12,11V17 M12,7V7.5",
        ["sphere"] = "M22,12A10,10 0 1 0 2,12A10,10 0 1 0 22,12 M12,2A5,10 0 1 0 12,22A5,10 0 1 0 12,2 M2,12H22",
        ["material"] = "M22,12A10,10 0 1 0 2,12A10,10 0 1 0 22,12 M7,11Q8,7 12,7 M5,19Q17,18 19,5",
        ["console"] = "M2,4H22V20H2Z M6,9L9,12 6,15 M12,15H17",
        ["code"] = "M7,6L1,12L7,18 M17,6L23,12L17,18 M14,3L10,21",
        ["check"] = "M4,12L10,18 21,6",
        ["bars"] = "M4,19V14 M10,19V10 M16,19V6 M22,19V2",
        ["frame"] = "M3,3H21V21H3Z M7,12H17 M12,7V17",
        ["leaf"] = "M4,21Q7,12 16,8 M6,17Q0,6 20,3 Q21,23 6,17Z",
        ["water"] = "M2,7Q4,5 7,7T12,7T17,7T22,7 M2,12Q4,10 7,12T12,12T17,12T22,12 M2,17Q4,15 7,17T12,17T17,17T22,17",
        ["lamp"] = "M12,1V5 M6,5H18 M6,5Q-1,11 6,17H18Q25,11 18,5 M12,17V23",
        ["more"] = "M4,12H5 M12,12H13 M20,12H21",
        ["clock"] = "M22,12A10,10 0 1 0 2,12A10,10 0 1 0 22,12 M12,6V12L16,15",
        ["panels"] = "M2,4H22V20H2Z M9,4V20 M9,14H22",
        ["trash"] = "M3,6H21 M9,6V3H15V6 M6,6L7,21H17L18,6 M10,10V17 M14,10V17"
    };

    public static FrameworkElement Icon(string key, string color = Soft, double size = 16)
    {
        var p = new PathShape
        {
            Data = Geometry.Parse(Icons[key]),
            Stroke = B(color),
            StrokeThickness = key == "more" ? 3.5 : 1.7,
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round
        };
        if (key is "play" or "pause" or "step" or "stop") p.Fill = B(color);
        var grid = new Grid { Width = 24, Height = 24 };
        grid.Children.Add(p);
        return new Viewbox { Width = size, Height = size, Child = grid, VerticalAlignment = VerticalAlignment.Center };
    }

    public static TextBlock Text(string s, string color = Fg, double size = 12.5, bool bold = false) => new()
    {
        Text = s,
        Foreground = B(color),
        FontSize = size,
        VerticalAlignment = VerticalAlignment.Center,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        TextTrimming = TextTrimming.CharacterEllipsis
    };

    public static T Margin<T>(this T el, double x, double y = 0, double? right = null, double? bottom = null) where T : FrameworkElement
    { el.Margin = new Thickness(x, y, right ?? x, bottom ?? y); return el; }
    public static StackPanel Row(params UIElement[] els)
    {
        var r = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var e in els) r.Children.Add(e);
        return r;
    }
    public static DockPanel Docked(UIElement? left, UIElement? right, UIElement body)
    {
        var d = new DockPanel();
        if (left != null) d.Children.Add(left);
        if (right != null) { DockPanel.SetDock(right, Dock.Right); d.Children.Add(right); }
        d.Children.Add(body); return d;
    }
    public static DockPanel Below(UIElement bar, UIElement body)
    {
        var d = new DockPanel(); DockPanel.SetDock(bar, Dock.Top); d.Children.Add(bar); d.Children.Add(body); return d;
    }
    public static Border Box(UIElement child, string color = Bg, double height = double.NaN, double corner = 0) =>
        new() { Child = child, Background = B(color), Height = height, CornerRadius = new(corner) };
    public static Border Line() => new Border { Width = 1, Height = 18, Background = B("#414141"), VerticalAlignment = VerticalAlignment.Center }.Margin(7);
    public static Button Btn(object label, string tip, Action action, double width = double.NaN)
    {
        var b = new Button { Content = label, ToolTip = string.IsNullOrEmpty(tip) ? null : tip, Width = width, BorderThickness = new(0) };
        b.Click += (_, _) => action();
        return b;
    }
    public static Button Tool(string key, string tip, Action action, double width = 31)
    {
        var button = Btn(Icon(key, Fg, 17), tip, action, width);
        button.Padding = new(2);
        return button;
    }
    public static void Highlight(Button b, bool on) => b.Background = B(on ? Active : "Transparent");
    public static StackPanel Caption(string key, string label, string color = Fg) =>
        Row(Icon(key, color), Text(label, color, 12.5, true).Margin(6, 0, 0));
    public static ScrollViewer Scroll(UIElement body) => new()
    { Content = body, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    public static void Menu(FrameworkElement? anchor, params (string title, string key, Action action)[] commands)
    {
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = anchor == null ? PlacementMode.MousePoint : PlacementMode.Bottom };
        foreach (var (title, key, action) in commands)
        {
            if (string.IsNullOrEmpty(title)) { menu.Items.Add(new Separator()); continue; }
            var item = new MenuItem { Header = title, InputGestureText = key };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    public static Grid Search(TextBox field, string hint, bool clearable = false)
    {
        var g = new Grid();
        field.Padding = new(25, 0, clearable ? 25 : 6, 0);
        var icon = Icon("search", Muted, 15).Margin(6, 0, 0);
        icon.IsHitTestVisible = false; icon.HorizontalAlignment = HorizontalAlignment.Left;
        var prompt = Text(hint, Muted, 11.5).Margin(29, 0, 0);
        prompt.IsHitTestVisible = false;
        g.Children.Add(field); g.Children.Add(icon); g.Children.Add(prompt);
        Button? clear = null;
        if (clearable)
        {
            clear = Tool("close", "清除搜索", () => { field.Clear(); field.Focus(); }, 22);
            clear.Padding = new(4); clear.Height = 21;
            clear.HorizontalAlignment = HorizontalAlignment.Right;
            g.Children.Add(clear.Margin(2));
        }
        void Refresh()
        {
            bool empty = field.Text.Length == 0;
            prompt.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            if (clear != null) clear.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        }
        field.TextChanged += (_, _) => Refresh();
        Refresh();
        return g;
    }
}
