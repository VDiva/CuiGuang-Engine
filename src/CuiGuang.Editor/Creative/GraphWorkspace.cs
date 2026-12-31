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
    readonly Canvas viewport = new() { ClipToBounds = true, Focusable = true };
    readonly TextBlock graphStats = Text("", Soft, 11);
    readonly TextBlock zoomLabel = Text("", Muted, 11);
    readonly DrawingBrush paper = new()
    {
        TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute,
        Drawing = new GeometryDrawing(B(Ink), new Pen(B("#262D37"), .8), new RectangleGeometry(new Rect(0, 0, 24, 24)))
    };
    Point? panOrigin;
    Point previous;
    bool panning;
    double zoom = 1, offsetX, offsetY;

    void BuildWorkspace()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new() { Width = new(269), MinWidth = 244, MaxWidth = 420 });
        grid.ColumnDefinitions.Add(new() { Width = new(4) });
        grid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star), MinWidth = 350 });
        grid.ColumnDefinitions.Add(new() { Width = new(4) });
        grid.ColumnDefinitions.Add(new() { Width = new(173), MinWidth = 135, MaxWidth = 290 });
        void Place(UIElement panel, int col)
        {
            Grid.SetColumn(panel, col);
            grid.Children.Add(panel);
        }
        foreach (int col in new[] { 1, 3 })
            Place(new GridSplitter { HorizontalAlignment = HorizontalAlignment.Stretch, ResizeDirection = GridResizeDirection.Columns,
                ResizeBehavior = GridResizeBehavior.PreviousAndNext, Background = B(Edge) }, col);

        var details = new Grid();
        details.RowDefinitions.Add(new() { Height = new(.42, GridUnitType.Star), MinHeight = 123, MaxHeight = 345 });
        details.RowDefinitions.Add(new() { Height = new(4) });
        details.RowDefinitions.Add(new() { Height = new(.58, GridUnitType.Star), MinHeight = 110 });
        var previewBar = Docked(null, Btn("球体 / 平面", "在材质球与底色贴图间切换", preview.ToggleSurface),
            Caption("material", "预览").Margin(10));
        details.Children.Add(Below(Box(previewBar, Header, 30),
            Box(new Viewbox { Child = preview, Stretch = Stretch.Uniform }.Margin(6, 6), "#202328")));
        var split = new GridSplitter { VerticalAlignment = VerticalAlignment.Stretch, HorizontalAlignment = HorizontalAlignment.Stretch,
            ResizeDirection = GridResizeDirection.Rows, ResizeBehavior = GridResizeBehavior.PreviousAndNext, Background = B(Edge) };
        Grid.SetRow(split, 1); details.Children.Add(split);
        var properties = Below(Box(Caption("sliders", "细节").Margin(10), Header, 30), Scroll(Inspector.Margin(12, 0, 12, 14)));
        Grid.SetRow(properties, 2); details.Children.Add(properties);
        Place(Box(details, "#252931"), 0);

        var graphBar = Docked(Row(Caption("tree", "材质图"), Line(), graphStats),
            Row(zoomLabel, Tool("frame", "显示全部节点    F", FitGraph)), new Border());
        Place(Below(Box(graphBar.Margin(10), Header, 30), viewport), 2);
        Place(NodePalette(), 4);
        Stage.Children.Add(grid);

        viewport.Background = paper;
        viewport.Children.Add(board);
        viewport.SizeChanged += (_, _) => FitGraph();
        viewport.PreviewMouseLeftButtonDown += (_, _) => viewport.Focus();
        viewport.MouseLeftButtonDown += (_, _) => { linking = 0; selected = null; Rebuild(); };
        viewport.MouseWheel += (_, e) =>
        {
            Point cursor = e.GetPosition(viewport);
            double next = Math.Clamp(zoom * Math.Pow(1.15, e.Delta / 120d), .08, 3);
            SetView(next, cursor.X - (cursor.X - offsetX) * next / zoom, cursor.Y - (cursor.Y - offsetY) * next / zoom);
            e.Handled = true;
        };
        viewport.PreviewMouseRightButtonDown += (_, e) =>
        {
            if (dragging != null) return;
            viewport.Focus();
            if (viewport.CaptureMouse()) panOrigin = previous = e.GetPosition(viewport);
            e.Handled = true;
        };
        viewport.MouseMove += (_, e) =>
        {
            if (panOrigin is not Point start) return;
            var point = e.GetPosition(viewport);
            if (!panning && (point - start).Length < 4) return;
            panning = true;
            viewport.Cursor = Cursors.ScrollAll;
            SetView(zoom, offsetX + point.X - previous.X, offsetY + point.Y - previous.Y);
            previous = point;
        };
        viewport.LostMouseCapture += (_, _) =>
        {
            panOrigin = null;
            panning = false;
            viewport.Cursor = null;
        };
        viewport.PreviewMouseRightButtonUp += (_, e) =>
        {
            if (panOrigin == null) return;
            bool add = !panning;
            Point point = e.GetPosition(board);
            viewport.ReleaseMouseCapture();
            if (add)
            {
                var position = new Vector2((float)point.X, (float)point.Y);
                Menu(null, Kinds.Select((name, i) => (name, "", (Action)(() => Add((SurfaceNodeKind)i, position)))).ToArray());
            }
            e.Handled = true;
        };
        viewport.KeyDown += (_, e) =>
        {
            switch (e.Key)
            {
                case Key.F: FitGraph(); break;
                case Key.Delete: Remove(); break;
                case Key.Escape: linking = 0; Rebuild(); break;
                default: return;
            }
            e.Handled = true;
        };
    }

    Border NodePalette()
    {
        var search = new TextBox();
        var list = new StackPanel();
        void Filter()
        {
            list.Children.Clear();
            string query = search.Text.Trim();
            string? group = null;
            foreach (var kind in Enum.GetValues<SurfaceNodeKind>())
            {
                string name = Kinds[(int)kind];
                string category = kind switch
                {
                    SurfaceNodeKind.Color => "输入",
                    SurfaceNodeKind.Add or SurfaceNodeKind.Multiply or SurfaceNodeKind.Mix => "运算",
                    _ => "图案"
                };
                if (!(category + name + kind).Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
                if (group != category) list.Children.Add(Text(group = category, Cyan, 12, true).Margin(9, 12, 9, 4));
                var button = Btn(Row(Icon("plus", Soft, 13), Text(name).Margin(8)), $"添加 {name}   {kind}", () =>
                {
                    viewport.Focus();
                    Add(kind);
                });
                button.HorizontalContentAlignment = HorizontalAlignment.Left;
                list.Children.Add(button);
            }
            if (list.Children.Count == 0) list.Children.Add(Text("未找到节点", Muted).Margin(8, 10));
        }
        search.TextChanged += (_, _) => Filter();
        Filter();
        return Box(Below(Box(Caption("list", "节点库").Margin(10), Header, 30),
            Below(Search(search, "搜索节点", true).Margin(7, 8, 7, 0), Scroll(list.Margin(5)))), "#252931");
    }

    void SetView(double scale, double x, double y)
    {
        zoom = scale; offsetX = x; offsetY = y;
        board.RenderTransform = new MatrixTransform(scale, 0, 0, scale, x, y);
        double pitch = 24 * scale * (scale < .5 ? 4 : 1);
        paper.Viewport = new Rect(x % pitch, y % pitch, pitch, pitch);
        zoomLabel.Text = $"{scale:P0}";
    }

    void FitGraph()
    {
        if (graph == null || viewport.ActualWidth <= 0 || viewport.ActualHeight <= 0) return;
        var area = new Rect(EndX, EndY, 173, 155);
        foreach (var node in graph.Nodes)
            area.Union(new Rect(node.Position.X, node.Position.Y, CardWidth, CardHeight));
        area.Inflate(36, 36);
        double scale = Math.Clamp(Math.Min(viewport.ActualWidth / area.Width, viewport.ActualHeight / area.Height), .01, 1.4);
        SetView(scale, (viewport.ActualWidth - area.Width * scale) / 2 - area.X * scale,
            (viewport.ActualHeight - area.Height * scale) / 2 - area.Y * scale);
    }

    Vector2 FreePosition()
    {
        for (int i = 0; i < 256; ++i)
        {
            var position = new Vector2(36 + i % 3 * 195, 30 + i / 3 * 150);
            if (!graph.Nodes.Any(node => Math.Abs(node.Position.X - position.X) < CardWidth + 8 &&
                Math.Abs(node.Position.Y - position.Y) < CardHeight + 8)) return position;
        }
        return new(36, 30);
    }
}
