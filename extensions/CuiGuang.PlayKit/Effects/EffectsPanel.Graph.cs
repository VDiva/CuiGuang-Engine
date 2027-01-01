using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace CuiGuang.PlayKit.Effects;

public sealed partial class EffectsPanel
{
    // Stage order is part of the particle format. Pan and zoom a fixed set of
    // four columns, keeping all navigation state out of undo and serialized data.
    const double NodePitch = 212, NodeHeight = 66;
    readonly Canvas graphView = new() { ClipToBounds = true, Focusable = true };
    readonly StackPanel graphTools = new() { Orientation = Orientation.Horizontal };
    readonly DrawingBrush nodeGrid = GraphPaper.Create();
    readonly MatrixTransform graphTransform = new();
    readonly Button zoomValue = Act("100%");
    bool manualView;

    void SetupNodeView()
    {
        nodes.RenderTransform = graphTransform;
        graphView.Background = nodeGrid;
        graphView.Children.Add(nodes);
        var less = Act("−", () => ZoomAt(Center, Scale / 1.2));
        var more = Act("＋", () => ZoomAt(Center, Scale * 1.2));
        less.ToolTip = "缩小";
        more.ToolTip = "放大";
        zoomValue.ToolTip = "恢复 100% 缩放";
        zoomValue.Width = 53;
        zoomValue.Click += (_, _) => ZoomAt(Center, 1);
        var fit = Act("显示全部", FitNodes);
        fit.ToolTip = "显示全部发射器    F";
        foreach (var button in new[] { less, zoomValue, more, fit })
        {
            button.Margin = new Thickness(1, 0, 1, 0);
            button.Padding = new Thickness(5, 2, 5, 2);
            Put(graphTools, button);
        }
        graphView.SizeChanged += (_, e) =>
        {
            if (!manualView) FitNodes();
            else PanNodes((e.NewSize.Width - e.PreviousSize.Width) / 2, (e.NewSize.Height - e.PreviousSize.Height) / 2);
        };
        graphView.PreviewMouseWheel += (_, e) =>
        {
            if (!nodes.IsMouseCaptureWithin)
                ZoomAt(e.GetPosition(graphView), Scale * Math.Pow(1.15, e.Delta / 120.0));
            e.Handled = true;
        };
        graphView.PreviewMouseLeftButtonDown += (_, _) => graphView.Focus();
        Point last = default;
        graphView.PreviewMouseDown += (_, e) =>
        {
            if (e.ChangedButton is not (MouseButton.Middle or MouseButton.Right) || graphView.IsMouseCaptureWithin) return;
            last = e.GetPosition(graphView);
            graphView.Focus();
            if (graphView.CaptureMouse()) graphView.Cursor = Cursors.ScrollAll;
            e.Handled = true;
        };
        graphView.MouseMove += (_, e) =>
        {
            if (!graphView.IsMouseCaptured) return;
            var point = e.GetPosition(graphView);
            PanNodes(point.X - last.X, point.Y - last.Y);
            last = point;
        };
        graphView.MouseUp += (_, _) => { if (graphView.IsMouseCaptured) graphView.ReleaseMouseCapture(); };
        graphView.LostMouseCapture += (_, _) => graphView.Cursor = null;
        graphView.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && graphView.IsMouseCaptureWithin) Mouse.Capture(null);
            else if (e.Key == Key.F && !graphView.IsMouseCaptureWithin) FitNodes();
            else return;
            e.Handled = true;
        };
    }

    Point Center => new(graphView.ActualWidth / 2, graphView.ActualHeight / 2);
    double Scale => graphTransform.Matrix.M11;
    void PositionGraph(Matrix m)
    {
        graphTransform.Matrix = m;
        GraphPaper.Align(nodeGrid, m.M11, m.OffsetX, m.OffsetY);
        zoomValue.Content = $"{m.M11:P0}";
    }
    void PanNodes(double dx, double dy)
    {
        manualView = true;
        var m = graphTransform.Matrix;
        m.Translate(dx, dy);
        PositionGraph(m);
    }
    void ZoomAt(Point cursor, double zoom)
    {
        manualView = true;
        var m = graphTransform.Matrix;
        double factor = Math.Clamp(zoom, .1, 3) / Scale;
        m.ScaleAt(factor, factor, cursor.X, cursor.Y);
        PositionGraph(m);
    }
    void FitNodes()
    {
        manualView = false;
        if (graphView.ActualWidth <= 0 || graphView.ActualHeight <= 0 || !(nodes.Height > 0)) return;
        double scale = Math.Clamp(Math.Min(graphView.ActualWidth / nodes.Width,
            graphView.ActualHeight / nodes.Height), .1, 1.35);
        PositionGraph(new Matrix(scale, 0, 0, scale, Center.X - nodes.Width * scale / 2,
            Center.Y - nodes.Height * scale / 2));
    }
    void RevealNode()
    {
        if (!manualView) return;
        var node = graphTransform.Transform(new Point((Math.Max(0, column) + .5) * NodePitch, (row + .5) * NodeHeight));
        if (!new Rect(graphView.RenderSize).Contains(node)) PanNodes(Center.X - node.X, Center.Y - node.Y);
    }

    void ConnectInput(int layer, int stage, int source)
    {
        if (graph.Layers[layer].Source(stage) == source) { Choose(layer, stage); return; }
        if(!graph.CanConnect(layer,stage,source))
        {
            Refresh(false);
            status.Text="不能连接，子发射器不支持循环或嵌套。";
            return;
        }
        BeforeEdit();
        graph.Connect(layer, stage, source);
        row = layer;
        column = stage;
        Refresh();
    }
}
