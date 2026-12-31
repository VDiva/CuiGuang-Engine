using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;
using Wire = System.Windows.Shapes.Path;

namespace CuiGuang.Editor;

sealed partial class GraphPanel
{
    const double PortA = 56, PortB = 91, OutPort = 104;
    const string Pin = "#86DCC1", Gold = "#F3BE79";
    readonly Dictionary<int, ImageSource> thumbnails = [];
    readonly Wire pending = new() { Stroke = B(Blue), StrokeThickness = 2, IsHitTestVisible = false };
    readonly Dictionary<Button, (SurfaceNode? node, Port port)> inputs = [];
    readonly Dictionary<SurfaceNode, Canvas> cards = [];
    readonly List<(Wire path, Wire hit, SurfaceNode source, SurfaceNode? target, Port port)> wires = [];
    bool dragLink;

    static string Category(SurfaceNodeKind kind) => kind switch
    {
        SurfaceNodeKind.Color or SurfaceNodeKind.Scalar => "输入",
        SurfaceNodeKind.Add or SurfaceNodeKind.Multiply or SurfaceNodeKind.Mix => "运算",
        _ => "图案"
    };

    static FrameworkElement NodeIcon(SurfaceNodeKind kind)
    {
        var (path, color) = kind switch
        {
            SurfaceNodeKind.Color => ("M8,1 L15,8 8,15 1,8Z", Pin),
            SurfaceNodeKind.Scalar => ("M3,6 L8,1 H10 V13 H14 V15 H3 V13 H7 V5 L5,8 Z", Gold),
            SurfaceNodeKind.Checker => ("M1,1H8V8H1Z M8,8H15V15H8Z", Blue),
            SurfaceNodeKind.Stripe => ("M1,2H4V14H1Z M6,2H9V14H6Z M11,2H14V14H11Z", Blue),
            SurfaceNodeKind.Gradient => ("M1,1H15V15H1Z", Blue),
            SurfaceNodeKind.Noise => ("M1,2H6V6H1Z M9,1H12V4H9Z M7,6H10V9H7Z M2,10H5V14H2Z M11,10H15V15H11Z", Blue),
            SurfaceNodeKind.Add => ("M7,2H9V7H14V9H9V14H7V9H2V7H7Z", "#D1ABFA"),
            SurfaceNodeKind.Multiply => ("M4,2L8,6 12,2 14,4 10,8 14,12 12,14 8,10 4,14 2,12 6,8 2,4Z", "#D1ABFA"),
            _ => ("M1,8L6,2 11,8 6,14Z M6,8L11,2 16,8 11,14Z", "#D1ABFA")
        };
        Brush fill = kind == SurfaceNodeKind.Gradient
            ? new LinearGradientBrush(Colors.Transparent, ((SolidColorBrush)B(color)).Color, 0) : B(color);
        return new Wire { Data = Geometry.Parse(path), Fill = fill, Width = 16, Height = 16,
            VerticalAlignment = VerticalAlignment.Center };
    }

    void BuildThumbnails()
    {
        // Evaluate intermediate outputs on a copy. Panning and selection reuse the baked images.
        thumbnails.Clear();
        var copy = IsolatedGraph();
        foreach (var node in copy.Nodes.Where(n => HasInputs(n.Kind)))
        {
            copy.Output = node.Id;
            try
            {
                var map = copy.Bake(48);
                var bitmap = BitmapSource.Create(map.Width, map.Height, 96, 96, PixelFormats.Bgra32, null, map.Bgra, map.Width * 4);
                bitmap.Freeze();
                thumbnails[node.Id] = bitmap;
            }
            catch (InvalidDataException) { /* Unconnected nodes can be edited before they are complete. */ }
        }
    }

    static PathGeometry Curve(SurfaceNode source, Point end)
    {
        var start = new Point(source.Position.X + CardWidth, source.Position.Y + OutPort);
        double offset = Math.Max(42, Math.Abs(end.X - start.X) * .48);
        var arc = new BezierSegment(new(start.X + offset, start.Y), new(end.X - offset, end.Y), end, true);
        return new([new PathFigure(start, [arc], false)]);
    }

    void DrawPendingWire(Point point)
    {
        if (graph.Nodes.Find(n => n.Id == linking) is not { } source) return;
        pending.Stroke = B(Blue);
        if (FindPort(board.TranslatePoint(point, viewport)) is { } input)
        {
            point = Endpoint(input.node, PortY(input.port));
            pending.Stroke = B(input.node == source || input.port == Port.Emission && !graph.CanDriveEmission(linking)
                ? "#FF8484" : Pin);
        }
        pending.Data = Curve(source, point);
        if (pending.Parent == null) board.Children.Add(pending);
    }

    static Point Endpoint(SurfaceNode? target, double port) =>
        new(target?.Position.X ?? EndX, (target?.Position.Y ?? EndY) + port);

    void DrawWire(int id, SurfaceNode? target, Port port)
    {
        if (graph.Nodes.Find(n => n.Id == id) is not { } source) return;
        var color = B(selected == source ? SelectedGold : source.Kind == SurfaceNodeKind.Scalar ? Gold : Pin);
        var path = new Wire { Data = Curve(source, Endpoint(target, PortY(port))), Stroke = color,
            StrokeThickness = selected == source ? 2.7 : 2, IsHitTestVisible = false };
        var hit = new Wire { Data = path.Data, Stroke = Brushes.Transparent, StrokeThickness = 12, Cursor = Cursors.Hand,
            ToolTip = $"{Kinds[(int)source.Kind]} #{source.Id} → {PortLabel(port)}    Alt + 单击断开" };
        hit.MouseEnter += (_, _) => path.Stroke = B(Blue);
        hit.MouseLeave += (_, _) => path.Stroke = color;
        hit.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) SetSource(target, port, 0);
            else { selected = source; linking = 0; Rebuild(); }
        };
        wires.Add((path, hit, source, target, port));
        board.Children.Add(hit);
        board.Children.Add(path);
    }

    void MoveNode(SurfaceNode node, Vector2 position)
    {
        if (position == node.Position || !cards.TryGetValue(node, out var card)) return;
        node.Position = position;
        changed.Add(slot);
        Canvas.SetLeft(card, position.X);
        Canvas.SetTop(card, position.Y);
        foreach (var (path, hit, source, target, port) in wires)
            if (node == source || node == target) hit.Data = path.Data = Curve(source, Endpoint(target, PortY(port)));
    }

    static Border Socket(bool connected, bool active) => new()
    {
        Width = 12, Height = 12, CornerRadius = new(6), BorderThickness = new(2),
        BorderBrush = B(active ? Blue : connected ? Pin : Muted),
        Background = B(!connected ? CanvasColor : active ? Blue : Pin)
    };

    void InputPort(Canvas card, SurfaceNode? node, Port port)
    {
        int source = SourceOf(node, port);
        string label = PortLabel(port);
        bool optional = port is Port.Metallic or Port.Roughness or Port.Emission;
        var caption = Row(Socket(source != 0, linking != 0), Text(label, Fg, 12.5, true).Margin(9, 0, 8));
        if (!optional || source != 0)
            caption.Children.Add(Text(source == 0 ? "未连接" : $"#{source}", source == 0 ? Gold : Soft, 11.5));
        var tip = port == Port.Emission ? "自发光强度 0–16，只接受常量" :
            optional ? "图案按亮度取值，范围 0–1" : "连接到" + label;
        var button = Btn(caption, tip + (source == 0 ? "" : "。单击选中来源，Alt + 单击断线"), () => Input(node, port));
        button.Cursor = Cursors.Hand;
        button.Padding = new(4, 0, 6, 0);
        button.Height = 26;
        inputs[button] = (node, port);
        At(card, button, -10, PortY(port) - 13);
        if (node != null) return;
        if (source != 0)
        {
            var cut = Tool("close", "断开" + label, () => SetSource(null, port, 0), 24);
            cut.Height = 23;
            At(card, cut, OutputWidth - 33, PortY(port) - 11.5);
        }
        else if (optional)
        {
            float value = port == Port.Metallic ? graph.Metallic : port == Port.Roughness ? graph.Roughness : graph.Emission;
            var text = Text(F(value), Soft, 12);
            text.TextAlignment = TextAlignment.Right;
            text.Width = 56;
            At(card, Box(text.Margin(8), CanvasColor, 22, 3), OutputWidth - 86, PortY(port) - 11);
        }
    }

    void OutputPort(Canvas card, SurfaceNode node)
    {
        var label = Row(Text("输出", Soft, 12).Margin(4, 0, 9), Socket(true, linking == node.Id));
        var button = Btn(label, "单击或拖动到输入端口", () =>
        {
            selected = node;
            linking = linking == node.Id ? 0 : node.Id;
            viewport.Focus();
            Rebuild();
        });
        button.Cursor = Cursors.Hand;
        button.Padding = new(4, 0, 4, 0);
        button.Height = 26;
        Point start = default;
        button.PreviewMouseLeftButtonDown += (_, e) => start = e.GetPosition(viewport);
        button.PreviewMouseMove += (_, e) =>
        {
            if (!button.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed ||
                (e.GetPosition(viewport) - start).Length < SystemParameters.MinimumHorizontalDragDistance) return;
            if (!viewport.CaptureMouse()) return;
            dragLink = true;
            viewport.Focus();
            selected = node;
            linking = node.Id;
            Rebuild();
        };
        button.HorizontalContentAlignment = HorizontalAlignment.Right;
        button.Width = 66;
        At(card, button, CardWidth - button.Width + 10, OutPort - 13);
    }

    void ReleaseLink()
    {
        dragLink = false;
        viewport.ReleaseMouseCapture();
    }

    (SurfaceNode? node, Port port)? FindPort(Point point)
    {
        for (var hit = viewport.InputHitTest(point) as DependencyObject; hit != null && hit != viewport;
             hit = VisualTreeHelper.GetParent(hit))
            if (hit is Button button && inputs.TryGetValue(button, out var port)) return port;
        return null;
    }

    void FinishLink(object sender, MouseButtonEventArgs e)
    {
        if (!dragLink) return;
        ReleaseLink();
        e.Handled = true;
        var at = e.GetPosition(viewport);
        if (FindPort(at) is { } port)
        {
            Input(port.node, port.port);
            return;
        }
        bool empty = viewport.InputHitTest(at) == viewport;
        var point = e.GetPosition(board);
        linking = 0;
        Rebuild();
        if (empty) OpenPicker(new Vector2((float)point.X, (float)point.Y - (float)PortA), connected: true);
    }

    void PaintGraph()
    {
        board.Children.Clear();
        inputs.Clear();
        cards.Clear();
        wires.Clear();
        foreach (var node in graph.Nodes)
        {
            if (!HasInputs(node.Kind)) continue;
            DrawWire(node.A, node, Port.A);
            DrawWire(node.B, node, Port.B);
        }
        foreach (var port in Channels) DrawWire(SourceOf(null, port), null, port);
        DrawResult();
        foreach (var node in graph.Nodes.OrderBy(n => selected == n)) DrawNode(node);
    }

    Canvas Card(double x, double y, double width, double height, UIElement caption, string tint, SurfaceNode? node)
    {
        var card = new Canvas { Width = width, Height = height };
        var panel = Box(new Border(), Bg, height, 6);
        panel.Width = width;
        bool invalid = errorNode==(node?.Id??0);
        panel.BorderBrush = B(invalid ? "#FF7777" : selected == node ? SelectedGold : node == null ? "#876849" : solo == node ? Pin : "#515151");
        panel.BorderThickness = new(invalid || selected == node ? 2 : 1);
        if(invalid) card.ToolTip=graphError;
        At(card, panel, 0, 0);
        var header = Box(caption, tint, 31);
        header.CornerRadius = new(4, 4, 0, 0);
        double inset = selected == node ? 2 : 1;
        header.Width = width - 2 * inset;
        At(card, header, inset, inset);
        if (node != null)
        {
            cards[node] = card;
            header.Cursor = Cursors.SizeAll;
            header.MouseLeftButtonDown += (_, e) =>
            {
                var p = e.GetPosition(board);
                grip = new Vector2((float)p.X, (float)p.Y) - node.Position;
                if (board.CaptureMouse()) dragging = node;
            };
        }
        card.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            selected = node; linking = 0;
            details.ScrollToTop();
            Rebuild();
        };
        At(board, card, x, y);
        return card;
    }

    void DrawNode(SurfaceNode node)
    {
        string tint = Category(node.Kind) switch { "输入" => "#25443F", "图案" => "#273F59", _ => "#473957" };
        var header = Docked(Row(NodeIcon(node.Kind), Text(Kinds[(int)node.Kind], Fg, 13, true).Margin(8)),
            Row(solo == node ? Icon("eye", Pin, 15).Margin(6) : new Border(),
                Text($"#{node.Id}", "#BCC9D9", 11.5)), new Border()).Margin(10);
        var card = Card(node.Position.X, node.Position.Y, CardWidth, CardHeight, header, tint, node);
        if (node.Kind == SurfaceNodeKind.Color)
        {
            var swatch = new Border { Background = ColorBrush($"#{node.Rgb:X6}"), CornerRadius = new(3), Width = CardWidth - 24, Height = 44 };
            At(card, swatch, 12, 42);
            At(card, Text($"#{node.Rgb:X6}", Soft, 12), 12, 95);
        }
        else if (node.Kind == SurfaceNodeKind.Scalar)
        {
            var text = Text(F(node.Value), Gold, 21, true);
            text.TextAlignment = TextAlignment.Center;
            text.Width = CardWidth - 24;
            At(card, Box(text, CanvasColor, 44, 3), 12, 42);
            At(card, Text("Float", Soft, 12), 12, 95);
        }
        else
        {
            InputPort(card, node, Port.A);
            InputPort(card, node, Port.B);
            if (thumbnails.TryGetValue(node.Id, out var bitmap))
            {
                var sample = new Image { Source = bitmap, Width = 44, Height = 44, ToolTip = "当前节点输出" };
                RenderOptions.SetBitmapScalingMode(sample, BitmapScalingMode.HighQuality);
                At(card, sample, 125, 40);
            }
            if (node.Kind is not (SurfaceNodeKind.Add or SurfaceNodeKind.Multiply))
                At(card, Text(node.Kind == SurfaceNodeKind.Mix ? $"{node.Weight:P0}" : "× " + F(node.Frequency), Soft, 11.5), 79, 50);
        }
        OutputPort(card, node);
    }

    void DrawResult()
    {
        var caption = Docked(Caption("material", "材质输出", Gold), Text("PBR", Gold, 11.5, true), new Border()).Margin(11);
        var card = Card(EndX, EndY, OutputWidth, OutputHeight, caption, "#49382C", null);
        foreach (var port in Channels) InputPort(card, null, port);
        Stroke(card, 12, 74, OutputWidth - 12, 74, "#3C424B");
    }
}
