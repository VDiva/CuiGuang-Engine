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
    const double PortA = 50, OutPort = 104;
    static double NodeHeight(SurfaceNode n) => n.Collapsed ? 38 : CardHeight;
    static double OutputY(SurfaceNode n) => n.Collapsed ? 19 : OutPort;
    static double InputY(SurfaceNode? n, Port port) => n is { Collapsed: true }
        ? 19 + ((int)port - (n.Kind.InputCount() - 1) * .5) * 12 : PortY(port);
    const string Pin = "#86DCC1", Gold = "#F3BE79";
    readonly Dictionary<int, ImageSource> thumbnails = [];
    readonly Wire pending = new() { Stroke = B(Blue), StrokeThickness = 2, IsHitTestVisible = false };
    readonly Dictionary<Button, (SurfaceNode? node, Port port)> inputs = [];
    readonly Dictionary<Button, SurfaceNode> outputs = [];
    (SurfaceNode? node, Port port)? dragInput;
    readonly Dictionary<SurfaceNode, Canvas> cards = [];
    readonly List<(Wire path, Wire hit, SurfaceNode source, SurfaceNode? target, Port port)> wires = [];
    bool dragLink;

    static (string Group, string Name, string Hint) Info(SurfaceNodeKind kind) => kind switch
    {
        SurfaceNodeKind.Color => ("输入", "颜色", "设置固定颜色。"),
        SurfaceNodeKind.Texture => ("输入", "贴图采样", "导入贴图或采样原图，输出 RGB 或 Alpha，可独立调整 UV。"),
        SurfaceNodeKind.Scalar => ("输入", "标量", "向所有通道输出相同数值，可驱动自发光。"),
        SurfaceNodeKind.Checker => ("图案", "棋盘格", "交替排列 A 和 B。"),
        SurfaceNodeKind.Stripe => ("图案", "条纹", "沿 U 轴交替排列 A 和 B。"),
        SurfaceNodeKind.Gradient => ("图案", "渐变", "沿 U 轴从 A 渐变到 B。"),
        SurfaceNodeKind.Noise => ("图案", "噪声", "用可平铺的噪声混合 A 和 B。"),
        SurfaceNodeKind.Radial => ("图案", "径向渐变", "从圆心 A 渐变到边缘 B。"),
        SurfaceNodeKind.Rings => ("图案", "同心环", "围绕贴图中心循环混合 A 和 B。"),
        SurfaceNodeKind.Dots => ("图案", "圆点", "用 A 绘制圆点，B 填充背景。"),
        SurfaceNodeKind.Bricks => ("图案", "砖墙", "用 A 铺砖，B 填充砖缝。"),
        SurfaceNodeKind.Clouds => ("图案", "云纹", "叠加四层不同尺度的噪声来混合 A 和 B。"),
        SurfaceNodeKind.Add => ("运算", "相加", "逐通道相加，纯颜色相加时上限为 1。"),
        SurfaceNodeKind.Multiply => ("运算", "相乘", "逐通道相乘，可用标量改变亮度。"),
        SurfaceNodeKind.Subtract => ("运算", "相减", "从 A 中减去 B，负值取 0。"),
        SurfaceNodeKind.Divide => ("运算", "相除", "A 除以 B，除数为 0 的通道输出 0。"),
        SurfaceNodeKind.Minimum => ("运算", "最小值", "逐通道取 A 和 B 中较小的值。"),
        SurfaceNodeKind.Maximum => ("运算", "最大值", "逐通道取 A 和 B 中较大的值。"),
        SurfaceNodeKind.Difference => ("运算", "差值", "逐通道输出 A 和 B 之差的绝对值。"),
        SurfaceNodeKind.Power => ("运算", "幂运算", "对 A 的每个通道取指定次幂。"),
        SurfaceNodeKind.Threshold => ("运算", "阈值", "亮度达到阈值的区域输出白色，其余为黑色。"),
        SurfaceNodeKind.Mix => ("混合", "混合", "可连接遮罩代替混合系数。黑色取 A，白色取 B。"),
        SurfaceNodeKind.Screen => ("混合", "滤色", "叠加两层光，黑色保持原色。"),
        SurfaceNodeKind.Overlay => ("混合", "叠加", "以 A 为底色，用 B 增强明暗对比。"),
        SurfaceNodeKind.Invert => ("调色", "反相", "逐通道反转明暗，黑白互换。"),
        SurfaceNodeKind.Grayscale => ("调色", "灰度", "按亮度转换为灰度图。"),
        SurfaceNodeKind.Saturation => ("调色", "饱和度", "0 为灰度，1 保持原色。"),
        SurfaceNodeKind.Contrast => ("调色", "对比度", "以中灰为中心调整明暗，1 保持原色。"),
        SurfaceNodeKind.Posterize => ("调色", "色阶分离", "限制每个颜色通道的色阶数。"),
        SurfaceNodeKind.Hue => ("调色", "色相偏移", "旋转色相，保持饱和度和明度。"),
        SurfaceNodeKind.Red => ("通道", "红通道", "将红通道提取为灰度图。"),
        SurfaceNodeKind.Green => ("通道", "绿通道", "将绿通道提取为灰度图。"),
        SurfaceNodeKind.Blue => ("通道", "蓝通道", "将蓝通道提取为灰度图。"),
        SurfaceNodeKind.UV => ("空间", "纹理坐标", "模型 UV 的缩放与偏移，可连接滚动或旋转。"),
        SurfaceNodeKind.Time => ("空间", "时间", "输出游戏秒数乘以速率。"),
        SurfaceNodeKind.WorldPosition => ("空间", "世界位置", "世界空间 XYZ 坐标，单位为米。"),
        SurfaceNodeKind.ParticleAge => ("粒子", "粒子寿命", "由出生时的 0 变化到消亡时的 1。"),
        SurfaceNodeKind.KeyTrack => ("动画", "关键帧", "按循环时间混合 A 和 B，点击轨道插入关键帧。"),
        SurfaceNodeKind.ParticleColor => ("粒子", "粒子颜色", "当前粒子传入的 RGB，包含图层亮度。"),
        SurfaceNodeKind.ParticleSpeed => ("粒子", "粒子速度", "发射或反弹速度的大小，每秒世界单位。"),
        SurfaceNodeKind.ParticleRandom => ("粒子", "粒子随机", "每颗粒子独立、随种子保持不变的 0 到 1 随机数。"),
        SurfaceNodeKind.ParticlePosition => ("粒子", "粒子位置", "当前粒子中心的世界坐标 XYZ。"),
        SurfaceNodeKind.ParticleDirection => ("粒子", "粒子方向", "归一化的粒子发射或反弹方向。"),
        SurfaceNodeKind.ParticleSize => ("粒子", "粒子大小", "粒子在世界空间的半径。"),
        SurfaceNodeKind.ParticleData => ("粒子", "自定义数据", "由特效渲染模块的三个自定义通道传入，可用 RGB 分量节点拆分。"),
        SurfaceNodeKind.CameraDistance => ("粒子", "相机距离", "粒子中心到相机的距离，单位为米。"),
        SurfaceNodeKind.SceneDepth => ("粒子", "场景深度", "游戏粒子预览中，当前像素处的线性场景深度。"),
        SurfaceNodeKind.WorldNormal => ("空间", "世界法线", "世界空间单位法线。"),
        SurfaceNodeKind.ViewDirection => ("空间", "观察方向", "表面指向相机的单位向量。"),
        SurfaceNodeKind.DepthFade => ("空间", "深度淡化", "透明物体与场景相交时柔化边界，接入不透明度并选择混合模式。"),
        SurfaceNodeKind.Fresnel => ("空间", "菲涅尔", "视线与法线越垂直，输出越亮。"),
        SurfaceNodeKind.Panner => ("空间", "滚动 UV", "A 为坐标，按每秒 U、V 速度滚动。"),
        SurfaceNodeKind.Rotator => ("空间", "旋转 UV", "以 UV 中心旋转 A，支持负转速。"),
        SurfaceNodeKind.TextureUV => ("空间", "按 UV 采样", "使用输入 A 的 XY 坐标采样图片。"),
        SurfaceNodeKind.Sine => ("运算", "正弦", "逐分量计算 sin(A)，单位为弧度。"),
        SurfaceNodeKind.Cosine => ("运算", "余弦", "逐分量计算 cos(A)，单位为弧度。"),
        SurfaceNodeKind.Abs => ("运算", "绝对值", "逐分量取绝对值。"),
        SurfaceNodeKind.Floor => ("运算", "向下取整", "逐分量向下取整。"),
        SurfaceNodeKind.Fract => ("运算", "小数部分", "输出 A 减去向下取整值。"),
        SurfaceNodeKind.Saturate => ("运算", "限制范围", "逐分量限制在 0 到 1。"),
        SurfaceNodeKind.Normalize => ("运算", "归一化", "将非零向量长度缩放为 1。"),
        SurfaceNodeKind.Length => ("运算", "向量长度", "计算 A 的长度。"),
        SurfaceNodeKind.Distance => ("运算", "距离", "计算 A 与 B 的距离。"),
        SurfaceNodeKind.Dot => ("运算", "点积", "计算 A 与 B 的点积。"),
        SurfaceNodeKind.Cross => ("运算", "叉积", "计算垂直于 A 和 B 的向量。"),
        SurfaceNodeKind.Step => ("运算", "阶跃", "B 大于或等于 A 的分量输出 1。"),
        SurfaceNodeKind.SmoothStep => ("运算", "平滑阶跃", "从 0 到上限平滑过渡。"),
        SurfaceNodeKind.SignedSubtract => ("运算", "有符号相减", "计算 A 减 B，保留负值。"),
        SurfaceNodeKind.Reroute => ("工具", "绕线", "原样传递输入，双击连线可插入。"),
        SurfaceNodeKind.Custom => ("函数", "自定义公式", "单个数学表达式。未连接的 a 或 b 取零。"),
        SurfaceNodeKind.Function => ("函数", "材质函数", "共享可复用的双输入函数。修改会同步当前槽的全部调用。"),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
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
            SurfaceNodeKind.Noise or SurfaceNodeKind.Clouds => ("M1,2H6V6H1Z M9,1H12V4H9Z M7,6H10V9H7Z M2,10H5V14H2Z M11,10H15V15H11Z", Blue),
            SurfaceNodeKind.Radial or SurfaceNodeKind.Rings => ("M8,1A7,7 0 1 0 8,15A7,7 0 1 0 8,1 M8,3A5,5 0 1 0 8,13A5,5 0 1 0 8,3 M8,5A3,3 0 1 0 8,11A3,3 0 1 0 8,5", Blue),
            SurfaceNodeKind.Dots => ("M4,2A2,2 0 1 0 4,6A2,2 0 1 0 4,2 M12,2A2,2 0 1 0 12,6A2,2 0 1 0 12,2 M4,10A2,2 0 1 0 4,14A2,2 0 1 0 4,10 M12,10A2,2 0 1 0 12,14A2,2 0 1 0 12,10", Blue),
            SurfaceNodeKind.Bricks => ("M1,1H7V5H1Z M9,1H15V5H9Z M1,6H4V10H1Z M5,6H11V10H5Z M12,6H15V10H12Z M1,11H7V15H1Z M9,11H15V15H9Z", Blue),
            SurfaceNodeKind.Add => ("M7,2H9V7H14V9H9V14H7V9H2V7H7Z", "#D1ABFA"),
            SurfaceNodeKind.Subtract => ("M2,7H14V9H2Z", "#D1ABFA"),
            SurfaceNodeKind.Divide => ("M2,7H14V9H2Z M6,2H10V5H6Z M6,11H10V14H6Z", "#D1ABFA"),
            SurfaceNodeKind.Multiply => ("M4,2L8,6 12,2 14,4 10,8 14,12 12,14 8,10 4,14 2,12 6,8 2,4Z", "#D1ABFA"),
            SurfaceNodeKind.Red => ("M2,2H14V14H2Z", "#F88B81"),
            SurfaceNodeKind.Green => ("M2,2H14V14H2Z", "#79DBA3"),
            SurfaceNodeKind.Blue => ("M2,2H14V14H2Z", "#84BBFF"),
            _ when Info(kind).Group == "调色" => ("M8,1A7,7 0 1 0 8,15A7,7 0 1 0 8,1 M8,3V13A5,5 0 0 0 8,3", "#FFB591"),
            _ when Info(kind).Group == "运算" => ("M1,12L6,7 9,10 15,3V6L9,13 6,10 1,15Z", "#D1ABFA"),
            _ => ("M1,8L6,2 11,8 6,14Z M6,8L11,2 16,8 11,14Z", "#D1ABFA")
        };
        Brush fill = kind == SurfaceNodeKind.Gradient
            ? new LinearGradientBrush(Colors.Transparent, ((SolidColorBrush)B(color)).Color, 0) : B(color);
        return new Wire { Data = Geometry.Parse(path), Fill = fill, Width = 16, Height = 16,
            VerticalAlignment = VerticalAlignment.Center };
    }

    readonly record struct ThumbnailKey(SurfaceNodeKind Kind, int A, int B, int Mask, uint RGB, float Value,
        float Frequency, float Weight, TextureMap? Texture, bool SampleAlpha, Vector2 Scale, Vector2 Offset, string? Formula);
    readonly Dictionary<int, ThumbnailKey> previousNodes = [];
    int thumbnailSize;

    void BuildThumbnails()
    {
        int size = graph.Nodes.Count <= 16 ? 131 : 67;
        var dirty = new HashSet<int>();
        var downstream = new Dictionary<int, List<int>>();
        foreach (var n in graph.Nodes)
        {
            var key = new ThumbnailKey(n.Kind, n.A, n.B, n.Mask, n.Rgb, n.Value, n.Frequency, n.Weight,
                n.Texture, n.SampleAlpha, n.UVScale, n.UVOffset, n.FunctionName == null ? n.Expression :
                    graph.Functions.FirstOrDefault(f => f.Name == n.FunctionName)?.Expression);
            if (size != thumbnailSize || !previousNodes.TryGetValue(n.Id, out var old) || old != key)
                dirty.Add(n.Id);
            previousNodes[n.Id] = key;
            foreach (var port in Ports(n))
            {
                int input = SourceOf(n, port);
                if (input == 0) continue;
                if (!downstream.TryGetValue(input, out var outputs)) downstream[input] = outputs = [];
                outputs.Add(n.Id);
            }
        }
        thumbnailSize = size;
        foreach (int id in previousNodes.Keys.Except(graph.Nodes.Select(n => n.Id)).ToArray())
        {
            previousNodes.Remove(id);
            dirty.Add(id);
        }
        if (dirty.Count == 0) return;
        var pendingIds = new Queue<int>(dirty);
        while (pendingIds.TryDequeue(out int id))
            if (downstream.TryGetValue(id, out var outputs))
                foreach (int output in outputs)
                    if (dirty.Add(output)) pendingIds.Enqueue(output);
        foreach (int id in dirty) thumbnails.Remove(id);
        var copy = IsolatedGraph();
        foreach (var node in copy.Nodes.Where(n => dirty.Contains(n.Id) && n.Kind is not (SurfaceNodeKind.Color or SurfaceNodeKind.Scalar)))
        {
            copy.Output = node.Id;
            try
            {
                // Supersample thin details such as mortar. Avoid sampling the same phase
                // of every tile when the repeat count divides the thumbnail size.
                var map = copy.Bake(size);
                var bitmap = BitmapSource.Create(map.Width, map.Height, 96, 96, PixelFormats.Bgra32, null, map.Bgra, map.Width * 4);
                bitmap.Freeze();
                thumbnails[node.Id] = bitmap;
            }
            catch (InvalidDataException) { /* Unconnected nodes can be edited before they are complete. */ }
        }
    }

    static PathGeometry Curve(SurfaceNode source, Point end) =>
        Curve(new Point(source.Position.X + CardWidth, source.Position.Y + OutputY(source)), end);
    static PathGeometry Curve(Point start, Point end)
    {
        double offset = Math.Max(42, Math.Abs(end.X - start.X) * .48);
        var arc = new BezierSegment(new(start.X + offset, start.Y), new(end.X - offset, end.Y), end, true);
        return new([new PathFigure(start, [arc], false)]);
    }

    void DrawPendingWire(Point point)
    {
        if (dragInput is { } dest)
        {
            pending.Stroke = B(Blue);
            if (FindOutput(board.TranslatePoint(point, viewport)) is { } output)
            {
                point = new Point(output.Position.X + CardWidth, output.Position.Y + OutputY(output));
                pending.Stroke = B(ConnectionError(output.Id, dest.node, dest.port) == null ? Pin : "#FF8484");
            }
            pending.Data = Curve(point, Endpoint(dest.node, dest.port));
            if (pending.Parent == null) board.Children.Add(pending);
            return;
        }
        if (graph.Nodes.Find(n => n.Id == linking) is not { } source) return;
        pending.Stroke = B(Blue);
        if (FindPort(board.TranslatePoint(point, viewport)) is { } input)
        {
            point = Endpoint(input.node, input.port);
            pending.Stroke = B(ConnectionError(linking, input.node, input.port) == null ? Pin : "#FF8484");
        }
        pending.Data = Curve(source, point);
        if (pending.Parent == null) board.Children.Add(pending);
    }

    static Point Endpoint(SurfaceNode? target, Port port) =>
        new(target?.Position.X ?? EndX, (target?.Position.Y ?? EndY) + InputY(target, port));

    void DrawWire(int id, SurfaceNode? target, Port port)
    {
        if (graph.Nodes.Find(n => n.Id == id) is not { } source) return;
        var color = B(IsPicked(source) ? SelectedGold : source.Kind == SurfaceNodeKind.Scalar ? Gold : Pin);
        var path = new Wire { Data = Curve(source, Endpoint(target, port)), Stroke = color,
            StrokeThickness = IsPicked(source) ? 2.7 : 2, IsHitTestVisible = false };
        var hit = new Wire { Data = path.Data, Stroke = Brushes.Transparent, StrokeThickness = 12, Cursor = Cursors.Hand,
            ToolTip = $"{Info(source.Kind).Name} #{source.Id} → {PortLabel(port)}    双击绕线    Shift + 单击插入节点    Alt + 单击断开" };
        hit.MouseEnter += (_, _) => path.Stroke = B(Blue);
        hit.MouseLeave += (_, _) => path.Stroke = color;
        hit.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) SetSource(target, port, 0);
            else if (e.ClickCount == 2) InsertAtInput(target, port, e.GetPosition(board), SurfaceNodeKind.Reroute);
            else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
                OpenInputPicker(target, port, e.GetPosition(board));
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
            if (node == source || node == target) hit.Data = path.Data = Curve(source, Endpoint(target, port));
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
        bool optional = port is not (Port.A or Port.B or Port.BaseColor) ||
            node?.Kind is SurfaceNodeKind.Custom or SurfaceNodeKind.Function;
        var caption = Row(Socket(source != 0, linking != 0), Text(label, Fg, 12.5, true).Margin(9, 0, 8));
        if (!optional || source != 0)
            caption.Children.Add(Text(source == 0 ? "未连接" : $"#{source}", source == 0 ? Gold : Soft, 11.5));
        var tip = port == Port.Emission ? "发光强度 0–16，支持常量和实时运算" :
            port == Port.Vertex ? "顶点的世界空间 XYZ 位移，单位为米" :
            port == Port.EmissionMap ? "独立发光颜色，RGB 线性值乘发光强度。可连接图案或贴图" :
            port == Port.Normal ? "切线空间法线贴图，默认朝向为 RGB 128、128、255" :
            port == Port.Alpha ? "按亮度写入底色透明度，透明模式见表面参数" :
            port == Port.Mask ? "可选。使用遮罩亮度混合，黑色取 A，白色取 B" :
            optional ? "图案按亮度取值，范围 0–1" : "连接到" + label;
        var button = Btn(caption, tip + (source == 0 ? "" : "。单击选中来源，Alt + 单击断线")
            + "。拖到输出端改接，拖到空白处创建节点", () => Input(node, port));
        Point start = default;
        button.PreviewMouseLeftButtonDown += (_, e) => start = e.GetPosition(viewport);
        button.PreviewMouseMove += (_, e) =>
        {
            if (!button.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed ||
                (e.GetPosition(viewport) - start).Length < SystemParameters.MinimumHorizontalDragDistance) return;
            if (!viewport.CaptureMouse()) return;
            viewport.Focus();
            dragInput = (node, port);
            dragLink = true;
            linking = 0;
            Status("拖到输出端改接，拖到空白处创建节点。按 Esc 取消。");
        };
        button.Cursor = Cursors.Hand;
        button.Padding = new(4, 0, 6, 0);
        button.Height = 26;
        inputs[button] = (node, port);
        if (node is { Collapsed: true })
        {
            button.Content = Socket(source != 0, linking != 0);
            button.ToolTip = label + "  ·  " + button.ToolTip;
            button.Width = button.Height = 12;
            button.Padding = new(0);
            At(card, button, -6, InputY(node, port) - 6);
            return;
        }
        At(card, button, -10, PortY(port) - 13);
        if (node != null) return;
        if (source != 0)
        {
            var cut = Tool("close", "断开" + label, () => SetSource(null, port, 0), 24);
            cut.Height = 23;
            At(card, cut, OutputWidth - 33, PortY(port) - 11.5);
        }
        else if (port is Port.Metallic or Port.Roughness or Port.Emission)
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
        outputs[button] = node;
        button.Width = 66;
        if (node.Collapsed)
        {
            button.Content = Socket(true, linking == node.Id);
            button.Width = 20; button.Padding = new(0);
        }
        At(card, button, CardWidth - button.Width + 10, OutputY(node) - 13);
    }

    void ReleaseLink()
    {
        dragLink = false;
        dragInput = null;
        viewport.ReleaseMouseCapture();
    }

    SurfaceNode? FindOutput(Point point)
    {
        for (var hit = viewport.InputHitTest(point) as DependencyObject; hit != null && hit != viewport;
             hit = VisualTreeHelper.GetParent(hit))
            if (hit is Button button && outputs.TryGetValue(button, out var node)) return node;
        return null;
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
        var reverse = dragInput;
        ReleaseLink();
        e.Handled = true;
        var at = e.GetPosition(viewport);
        if (reverse is { } dest)
        {
            if (FindOutput(at) is { } output)
            {
                linking = output.Id;
                Input(dest.node, dest.port);
                return;
            }
            bool blank = viewport.InputHitTest(at) == viewport;
            Rebuild();
            if (blank) OpenInputPicker(dest.node, dest.port, e.GetPosition(board));
            return;
        }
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
        outputs.Clear();
        cards.Clear();
        wires.Clear();
        DrawComments();
        foreach (var node in graph.Nodes)
            foreach (var port in Ports(node)) DrawWire(SourceOf(node, port), node, port);
        foreach (var port in Channels) DrawWire(SourceOf(null, port), null, port);
        DrawResult();
        foreach (var node in graph.Nodes.OrderBy(IsPicked)) DrawNode(node);
        DrawMinimap();
    }

    Canvas Card(double x, double y, double width, double height, UIElement caption, string tint, SurfaceNode? node)
    {
        var card = new Canvas { Width = width, Height = height };
        var panel = Box(new Border(), Bg, height, 6);
        panel.Width = width;
        bool invalid = errorNode==(node?.Id??0);
        bool active = node == null ? selected == null : IsPicked(node);
        panel.BorderBrush = B(invalid ? "#FF7777" : active ? SelectedGold : node == null ? "#876849" : solo == node ? Pin : "#515151");
        panel.BorderThickness = new(invalid || active ? 2 : 1);
        if(invalid) card.ToolTip=graphError;
        At(card, panel, 0, 0);
        var header = Box(caption, tint, node?.Collapsed == true ? 34 : 31);
        header.CornerRadius = new(4, 4, 0, 0);
        double inset = active ? 2 : 1;
        header.Width = width - 2 * inset;
        At(card, header, inset, inset);
        if (node != null)
        {
            cards[node] = card;
            header.Cursor = Cursors.SizeAll;
            if (!invalid) header.ToolTip = "双击展开或折叠，下方端口可拖动连接。";
            header.MouseLeftButtonDown += (_, e) =>
            {
                if (ExtendSelection) return;
                if (e.ClickCount == 2)
                {
                    selected = node;
                    ToggleFold();
                    e.Handled = true;
                    return;
                }
                var p = e.GetPosition(board);
                grip = new Vector2((float)p.X, (float)p.Y) - node.Position;
                if (board.CaptureMouse()) dragging = node;
            };
        }
        card.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            if (node != null && ExtendSelection) ToggleNode(node);
            else if (dragging == null || !IsPicked(node)) selected = node;
            linking = 0;
            details.ScrollToTop();
            Rebuild();
        };
        At(board, card, x, y);
        return card;
    }

    void DrawNode(SurfaceNode node)
    {
        var (group, name, _) = Info(node.Kind);
        string tint = group switch
        {
            "输入" or "通道" => "#25443F", "图案" => "#273F59", "调色" => "#5A3C32", _ => "#473957"
        };
        if (node.HeaderColor is { } custom) tint = $"#{custom:X6}";
        var title = Text(node.Parameter ?? node.FunctionName ?? name, Fg, 13, true);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        title.MaxWidth = 80;
        title.ToolTip = node.Parameter == null ? name : $"{name} · {node.Parameter}";
        var header = Docked(Row(NodeIcon(node.Kind), title.Margin(8)),
            Row(solo == node ? Icon("eye", Pin, 15).Margin(6) : new Border(),
                Text($"#{node.Id}", "#BCC9D9", 11.5)), new Border()).Margin(10);
        var card = Card(node.Position.X, node.Position.Y, CardWidth, NodeHeight(node), header, tint, node);
        if (node.Collapsed)
        {
            foreach (var port in Ports(node)) InputPort(card, node, port);
            OutputPort(card, node);
            return;
        }
        if (node.Kind == SurfaceNodeKind.Color)
        {
            var swatch = new Border { Background = ColorBrush($"#{node.Rgb:X6}"), CornerRadius = new(3), Width = CardWidth - 24, Height = 44 };
            swatch.Cursor = Cursors.Hand;
            swatch.ToolTip = "单击调色";
            swatch.MouseLeftButtonDown += (_, e) =>
            {
                e.Handled = true;
                selected = node;
                linking = 0;
                Rebuild();
                if (ColorPicker.Pick(this, $"#{node.Rgb:X6}", false, hex => PreviewColor(node, hex)) is { } next)
                    SetColor(node, next);
            };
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
            foreach (var port in Ports(node)) InputPort(card, node, port);
            if (thumbnails.TryGetValue(node.Id, out var bitmap))
            {
                var sample = new Image { Source = bitmap, Width = 44, Height = 44, ToolTip = "当前节点输出" };
                RenderOptions.SetBitmapScalingMode(sample, BitmapScalingMode.HighQuality);
                At(card, sample, 125, 40);
            }
            if (node.Kind == SurfaceNodeKind.Texture)
            {
                var nameLabel = Text(node.Texture?.Name ?? "选择贴图…", Soft, 11.5);
                nameLabel.MaxWidth = 94; nameLabel.TextTrimming = TextTrimming.CharacterEllipsis;
                At(card, Btn(nameLabel, "更换贴图", () => SelectTexture(node)), 9, 41);
                At(card, Text(node.SampleAlpha ? "Alpha" : "RGB", Soft, 11.5), 13, 76);
            }
            else if (node.Kind == SurfaceNodeKind.TextureUV)
                At(card, Text(node.SampleAlpha ? "Alpha" : "RGB", Soft, 11.5), 13, 76);
            else if (node.Kind is SurfaceNodeKind.Custom or SurfaceNodeKind.Function)
                At(card, Text("ƒ", Pin, 18, true), 94, 46);
            else if (node.Kind.IsPattern()) At(card, Text("× " + F(node.Frequency), Soft, 11.5), 78, 44);
            else if (node.Kind == SurfaceNodeKind.Mix && node.Mask == 0)
                At(card, Text($"{node.Weight:P0}", Soft, 11.5), 78, 44);
            else if (node.Kind.ValueRange() != null) At(card, Text(F(node.Value), Soft, 11.5), 12, 75);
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
