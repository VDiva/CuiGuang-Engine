using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

sealed partial class GraphPanel
{
    readonly Image minimap = new()
    {
        Width = 158, Height = 104, HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(12),
        Cursor = Cursors.Hand, ToolTip = "单击或拖动定位，按 M 隐藏缩略图。"
    };
    bool? minimapShown;
    Matrix mapToGraph;

    void LayoutChanged()
    {
        changed.Add(slot);
        Checkpoint();
        Rebuild();
    }

    void ToggleFold()
    {
        if (selected == null) return;
        bool fold = !selected.Collapsed;
        foreach (var n in Selection()) n.Collapsed = fold;
        LayoutChanged();
    }

    static StackPanel HeaderPalette(Action<uint?> set)
    {
        var row = Row();
        foreach (uint color in new uint[] { 0x84473F, 0x765631, 0x326051, 0x365785, 0x614888, 0x653C5B })
        {
            var swatch = new Border { Width = 14, Height = 14, CornerRadius = new(3), Background = B($"#{color:X6}") };
            var button = Btn(swatch, $"#{color:X6}", () => set(color), 19);
            button.Padding = new(1);
            row.Children.Add(button);
        }
        row.Children.Add(Tool("close", "恢复默认颜色", () => set(null), 20));
        return row;
    }

    void NodeAppearance(StackPanel group)
    {
        if (selected == null) return;
        var row = Row(Btn(selected.Collapsed ? "展开" : "折叠", "切换所选节点的展开状态    H", ToggleFold, 50),
            HeaderPalette(color =>
            {
                foreach (var n in Selection()) n.HeaderColor = color;
                LayoutChanged();
            }).Margin(6));
        group.Children.Add(row.Margin(0, 5, 0, 1));
    }

    void ToggleMap()
    {
        minimapShown = minimap.Visibility != Visibility.Visible;
        DrawMinimap();
    }

    Grid WithMinimap()
    {
        var host = new Grid();
        host.Children.Add(viewport);
        host.Children.Add(minimap);
        void Navigate(Point point)
        {
            point = mapToGraph.Transform(point);
            manualView = true;
            SetView(zoom, viewport.ActualWidth * .5 - zoom * point.X, viewport.ActualHeight * .5 - zoom * point.Y);
        }
        minimap.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            viewport.Focus();
            minimap.CaptureMouse();
            Navigate(e.GetPosition(minimap));
        };
        minimap.MouseMove += (_, e) => { if (minimap.IsMouseCaptured) Navigate(e.GetPosition(minimap)); };
        minimap.MouseLeftButtonUp += (_, _) => minimap.ReleaseMouseCapture();
        return host;
    }

    void DrawMinimap()
    {
        if (graph == null || !(minimapShown ?? graph.Nodes.Count >= 10) || viewport.ActualWidth < 370 ||
            viewport.ActualHeight < 216)
        {
            minimap.Visibility = Visibility.Collapsed;
            return;
        }
        minimap.Visibility = Visibility.Visible;
        double w = minimap.Width, h = minimap.Height;
        var area = new Rect(EndX, EndY, OutputWidth, OutputHeight);
        foreach (var n in graph.Nodes) area.Union(new Rect(n.Position.X, n.Position.Y, CardWidth, NodeHeight(n)));
        double k = Math.Min((w - 16) / area.Width, (h - 16) / area.Height);
        var matrix = new Matrix(k, 0, 0, k, (w - k * area.Width) / 2 - k * area.X, (h - k * area.Height) / 2 - k * area.Y);
        if (!minimap.IsMouseCaptured)
        {
            mapToGraph = matrix;
            mapToGraph.Invert();
        }
        Rect Scale(double x, double y, double width, double height) =>
            new(matrix.Transform(new Point(x, y)), new Size(Math.Max(2, width * k), Math.Max(2, height * k)));
        var image = new DrawingGroup();
        using (var dc = image.Open())
        {
            var edge = new Rect(0, 0, w, h);
            dc.PushClip(new RectangleGeometry(edge, 5, 5));
            dc.DrawRectangle(B("#EC111820"), null, edge);
            var line = new Pen(B("#798697"), .8);
            foreach (var wire in wires)
                dc.DrawLine(line, matrix.Transform(new Point(wire.source.Position.X + CardWidth,
                    wire.source.Position.Y + OutputY(wire.source))), matrix.Transform(Endpoint(wire.target, wire.port)));
            foreach (var node in graph.Nodes)
            {
                string color = IsPicked(node) ? SelectedGold : node.HeaderColor is { } rgb ? $"#{rgb:X6}" : "#7297C0";
                dc.DrawRectangle(B(color), null, Scale(node.Position.X, node.Position.Y, CardWidth, NodeHeight(node)));
            }
            dc.DrawRectangle(B(Gold), null, Scale(EndX, EndY, OutputWidth, OutputHeight));
            dc.DrawRectangle(B("#164AABFF"), new Pen(B("#93D5FF"), 1),
                Scale(-offsetX / zoom, -offsetY / zoom, viewport.ActualWidth / zoom, viewport.ActualHeight / zoom));
            dc.DrawRoundedRectangle(null, new Pen(B("#5A687A"), 1.5), edge, 5, 5);
            dc.Pop();
        }
        image.Freeze();
        minimap.Source = new DrawingImage(image);
    }

    void JumpTo(SurfaceNode node)
    {
        selected = node;
        linking = 0;
        manualView = true;
        double scale = Math.Clamp(zoom, .8, 1.2);
        SetView(scale, viewport.ActualWidth / 2 - scale * (node.Position.X + CardWidth / 2),
            viewport.ActualHeight / 2 - scale * (node.Position.Y + NodeHeight(node) / 2));
        details.ScrollToTop();
        Rebuild();
    }

    void Diagnostics(Button anchor)
    {
        var used = graph.Reachable();
        var issues = new List<(string, string, Action)>();
        if (graphError != null) issues.Add((graphError, "定位", LocateError));
        foreach (var node in graph.Nodes)
        {
            string? issue = null;
            if (!used.Contains(node.Id)) issue = "未参与输出";
            if (node.Kind is SurfaceNodeKind.Texture or SurfaceNodeKind.TextureUV && node.Texture == null) issue = "未指定贴图";
            if (node.Kind is not (SurfaceNodeKind.Custom or SurfaceNodeKind.Function))
            {
                if (node.Kind.InputCount() > 0 && node.A == 0) issue = "缺少输入 A";
                else if (node.Kind.InputCount() > 1 && node.B == 0) issue = "缺少输入 B";
            }
            if (node.Kind is SurfaceNodeKind.Custom or SurfaceNodeKind.Function)
            {
                try { graph.EvaluateNode(node.Id, default); }
                catch (System.IO.InvalidDataException e) { issue = e.Message; }
            }
            if (issue == null) continue;
            issues.Add(($"#{node.Id}  {Info(node.Kind).Name}", issue, () => JumpTo(node)));
        }
        if (issues.Count == 0) { Status("节点均已连接，未发现错误。"); return; }
        var protectedIds = graph.Reachable(true);
        int unused = graph.Nodes.Count(n => !protectedIds.Contains(n.Id));
        if (unused > 0) issues.Insert(0, ($"清理 {unused} 个未使用节点", "可撤销", CleanGraph));
        Menu(anchor, issues.ToArray());
    }
}
