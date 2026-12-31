using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using CuiGuang.Core;
using CuiGuang.PlayKit;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

sealed partial class GraphPanel
{
    readonly Canvas viewport = new() { ClipToBounds = true, Focusable = true };
    readonly TextBlock graphStats = Text("", Soft, 11.5);
    readonly TextBlock zoomLabel = Text("", Soft, 11.5);
    readonly DrawingBrush paper = GraphPaper.Create();
    Point? panOrigin;
    Point previous;
    bool panning, manualView;
    double zoom = 1, offsetX, offsetY;
    SurfaceNodeKind? paletteDrag;
    readonly TextBox search = new();
    readonly StackPanel library = new();

    void OpenPicker(Vector2? location, bool connected = false, FrameworkElement? anchor = null)
    {
        var kinds = Enum.GetValues<SurfaceNodeKind>().Where(k => !connected || HasInputs(k));
        var choices = kinds.Select(kind => new NodePicker.Item(Category(kind), Kinds[(int)kind], kind.ToString(),
            () => NodeIcon(kind), () => { viewport.Focus(); Add(kind, location); }));
        NodePicker.Open(anchor ?? viewport, choices, connected ? $"连接节点 #{selected?.Id} 到输入 A" : "添加材质节点",
            anchor != null ? PlacementMode.Bottom : location == null ? PlacementMode.Center : PlacementMode.MousePoint);
    }

    void BuildWorkspace()
    {
        var left = new ColumnDefinition { Width = new(314) };
        var right = new ColumnDefinition { Width = new(214) };
        var lower = new RowDefinition { Height = new(0), MaxHeight = 360 };
        var savedHeight = new GridLength(.64, GridUnitType.Star);
        Stage.RowDefinitions.Add(new() { MinHeight = 200 });
        Stage.RowDefinitions.Add(new() { Height = GridLength.Auto });
        Stage.RowDefinitions.Add(lower);
        Stage.ColumnDefinitions.Add(left);
        Stage.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        Stage.ColumnDefinitions.Add(new() { MinWidth = 200 });
        Stage.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        Stage.ColumnDefinitions.Add(right);
        void Place(UIElement panel, int col)
        {
            Grid.SetColumn(panel, col);
            Stage.Children.Add(panel);
        }
        var splitLeft = Splitter(GridResizeDirection.Columns);
        var splitRight = Splitter(GridResizeDirection.Columns);
        splitLeft.Width = splitRight.Width = 5;
        Place(splitLeft, 1);
        Place(splitRight, 3);

        var sidebar = new Grid();
        var split = Splitter(GridResizeDirection.Rows);
        var properties = DetailsPane();
        var previewArea = new Grid();
        previewArea.Children.Add(PreviewPane());
        stopSolo.VerticalAlignment = VerticalAlignment.Top;
        stopSolo.HorizontalAlignment = HorizontalAlignment.Center;
        stopSolo.Margin = new(0, 39, 0, 0);
        stopSolo.ToolTip = "返回完整材质预览    Esc";
        stopSolo.Click += (_, _) => ToggleSolo(null);
        previewArea.Children.Add(stopSolo);
        sidebar.Children.Add(previewArea);
        sidebar.Children.Add(split);
        sidebar.Children.Add(properties);
        Place(sidebar, 0);

        var fit = Tool("frame", "显示全部节点    F", FitGraph);
        var actual = Btn(zoomLabel, "恢复到 100% 缩放", () =>
            ZoomAt(new(viewport.ActualWidth / 2, viewport.ActualHeight / 2), 1));
        var arrange = Tool("tree", "按输入和输出顺序整理节点", ArrangeNodes);
        var graphBar = PanelBar("tree", "材质图", Row(arrange, Line(), actual, fit), graphStats);
        graphStats.MouseLeftButtonDown+=(_,e)=>{LocateError(); e.Handled=true;};
        Hint.MouseLeftButtonDown+=(_,_)=>LocateError();
        Place(Below(graphBar, viewport), 2);

        bool showDetails = true;
        bool? showLibrary = null;
        var toggleDetails = Btn(Caption("sliders", "细节"), "显示或隐藏预览和细节", () => { });
        var toggleLibrary = Btn(Caption("list", "节点库"), "显示或隐藏节点库    Ctrl+F 搜索", () => { });
        var palette = NodePalette();
        panelTools.Children.Add(toggleDetails);
        panelTools.Children.Add(toggleLibrary.Margin(3));
        Place(palette, 4);

        // In split views use the full page width for the graph. Move the same controls
        // below it so the user's selection, scroll position and draft survive resizing.
        var previewHeight = new RowDefinition { Height = new(.44, GridUnitType.Star), MinHeight = 138, MaxHeight = 460 };
        var detailHeight = new RowDefinition { Height = new(.56, GridUnitType.Star), MinHeight = 120 };
        var previewWidth = new ColumnDefinition { Width = new(.42, GridUnitType.Star), MinWidth = 212 };
        var detailWidth = new ColumnDefinition { Width = new(.58, GridUnitType.Star), MinWidth = 244 };
        bool? stacked = null;
        void ArrangeSidebar(bool below)
        {
            if (stacked == below) return;
            stacked = below;
            Grid.SetColumn(splitLeft, below ? 0 : 1);
            Grid.SetRow(splitLeft, below ? 1 : 0);
            Grid.SetColumnSpan(splitLeft, below ? 5 : 1);
            splitLeft.ResizeDirection = below ? GridResizeDirection.Rows : GridResizeDirection.Columns;
            splitLeft.Width = below ? double.NaN : 5;
            splitLeft.Height = below ? 5 : double.NaN;
            Grid.SetRow(sidebar, below ? 2 : 0);
            Grid.SetColumnSpan(sidebar, below ? 5 : 1);
            sidebar.RowDefinitions.Clear();
            sidebar.ColumnDefinitions.Clear();
            if (below)
            {
                sidebar.ColumnDefinitions.Add(previewWidth);
                sidebar.ColumnDefinitions.Add(new() { Width = new(5) });
                sidebar.ColumnDefinitions.Add(detailWidth);
            }
            else
            {
                sidebar.RowDefinitions.Add(previewHeight);
                sidebar.RowDefinitions.Add(new() { Height = new(5) });
                sidebar.RowDefinitions.Add(detailHeight);
            }
            split.ResizeDirection = below ? GridResizeDirection.Columns : GridResizeDirection.Rows;
            Grid.SetRow(split, below ? 0 : 1); Grid.SetColumn(split, below ? 1 : 0);
            Grid.SetRow(properties, below ? 0 : 2); Grid.SetColumn(properties, below ? 2 : 0);
        }

        void LayoutPanels()
        {
            double width = Stage.ActualWidth;
            bool hasLibrary = showLibrary ?? width >= 1150;
            bool below = width < (hasLibrary ? 1030 : 890);
            ArrangeSidebar(below);
            sidebar.Visibility = splitLeft.Visibility = showDetails ? Visibility.Visible : Visibility.Collapsed;
            palette.Visibility = splitRight.Visibility = hasLibrary ? Visibility.Visible : Visibility.Collapsed;
            // Keep the splitter sizes while a pane is collapsed.
            if (showDetails && below)
            {
                lower.MinHeight = 142;
                if (!lower.Height.IsStar) lower.Height = savedHeight;
            }
            else if (lower.Height.IsStar)
            {
                savedHeight = lower.Height;
                lower.MinHeight = 0;
                lower.Height = new(0);
            }
            left.MinWidth = showDetails && !below ? 244 : 0;
            left.MaxWidth = showDetails && !below ? Math.Clamp(width * .36, 244, 460) : 0;
            right.MinWidth = hasLibrary ? 168 : 0;
            right.MaxWidth = hasLibrary ? Math.Clamp(width * .25, 168, 340) : 0;
            Highlight(toggleDetails, showDetails);
            Highlight(toggleLibrary, hasLibrary);
        }
        toggleDetails.Click += (_, _) =>
        {
            showDetails = !showDetails;
            LayoutPanels();
        };
        toggleLibrary.Click += (_, _) =>
        {
            showLibrary = palette.Visibility != Visibility.Visible;
            LayoutPanels();
            if (showLibrary.Value) search.Focus();
        };
        Stage.SizeChanged += (_, _) => LayoutPanels();
        LayoutPanels();
        viewport.AllowDrop = true;
        viewport.DragOver += (_, e) =>
        {
            if (paletteDrag == null) return;
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        };
        viewport.Drop += (_, e) =>
        {
            if (paletteDrag is not { } kind) return;
            Point point = e.GetPosition(board);
            viewport.Focus();
            Add(kind, new((float)point.X - CardWidth / 2, (float)point.Y - 15));
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        };

        viewport.Background = paper;
        viewport.Children.Add(board);
        viewport.SizeChanged += (_, e) =>
        {
            graphStats.Visibility = e.NewSize.Width < 440 ? Visibility.Collapsed : Visibility.Visible;
            if (!manualView) FitGraph();
            else SetView(zoom, offsetX + (e.NewSize.Width - e.PreviousSize.Width) / 2,
                offsetY + (e.NewSize.Height - e.PreviousSize.Height) / 2);
        };
        viewport.PreviewMouseLeftButtonDown += (_, _) => viewport.Focus();
        viewport.PreviewMouseLeftButtonUp += FinishLink;
        viewport.MouseLeftButtonDown += (_, _) => { linking = 0; selected = null; Rebuild(); };
        viewport.MouseWheel += (_, e) =>
        {
            ZoomAt(e.GetPosition(viewport), Math.Clamp(zoom * Math.Pow(1.15, e.Delta / 120d), .01, 3));
            e.Handled = true;
        };
        viewport.PreviewMouseRightButtonDown += (_, e) =>
        {
            if (dragging != null) { e.Handled = true; return; }
            if (linking != 0) { linking = 0; Rebuild(); e.Handled = true; return; }
            viewport.Focus();
            if (viewport.CaptureMouse()) panOrigin = previous = e.GetPosition(viewport);
            e.Handled = true;
        };
        viewport.PreviewMouseDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Middle || dragging != null || linking != 0) return;
            viewport.Focus();
            if (viewport.CaptureMouse()) panOrigin = previous = e.GetPosition(viewport);
            e.Handled = true;
        };
        viewport.PreviewMouseUp += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Middle || panOrigin == null) return;
            viewport.ReleaseMouseCapture();
            e.Handled = true;
        };
        viewport.MouseMove += (_, e) =>
        {
            if (linking != 0) DrawPendingWire(e.GetPosition(board));
            if (panOrigin is not Point start) return;
            var point = e.GetPosition(viewport);
            if (!panning && (point - start).Length < 4) return;
            panning = manualView = true;
            viewport.Cursor = Cursors.ScrollAll;
            SetView(zoom, offsetX + point.X - previous.X, offsetY + point.Y - previous.Y);
            previous = point;
        };
        viewport.LostMouseCapture += (_, e) =>
        {
            if (e.OriginalSource != viewport) return;
            if (dragLink)
            {
                dragLink = false;
                linking = 0;
                Rebuild();
            }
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
            if (add) OpenPicker(new Vector2((float)point.X, (float)point.Y));
            e.Handled = true;
        };
        viewport.PreviewKeyDown += (_, e) =>
        {
            if (dragging != null || panOrigin != null || linking != 0 && e.Key != Key.Escape) return;
            switch (e.Key)
            {
                case Key.F when Keyboard.Modifiers == ModifierKeys.Control:
                    showLibrary = true;
                    LayoutPanels();
                    search.Focus(); search.SelectAll();
                    break;
                case Key.F: FitGraph(); break;
                case Key.D when Keyboard.Modifiers == ModifierKeys.Control: Duplicate(); break;
                case Key.Tab when Keyboard.Modifiers == ModifierKeys.None: OpenPicker(null); break;
                case Key.Delete: Remove(); break;
                case Key.P when Keyboard.Modifiers == ModifierKeys.None && selected != null: ToggleSolo(selected); break;
                case Key.Escape:
                    if (linking == 0 && solo != null) ToggleSolo(null);
                    else { linking = 0; Rebuild(); }
                    break;
                default: return;
            }
            e.Handled = true;
        };
    }

    Border NodePalette()
    {
        void Filter()
        {
            library.Children.Clear();
            string query = search.Text.Trim();
            foreach (var group in Enum.GetValues<SurfaceNodeKind>().GroupBy(Category))
            {
                var matches = group.Where(k => (group.Key + Kinds[(int)k] + k).Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
                if (matches.Count == 0) continue;
                var items = new StackPanel();
                var header = Btn("", "", () => { });
                header.Height = 26;
                header.Background = B(Header);
                header.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                void CaptionGroup() => header.Content = Docked(
                    Row(Icon(items.Visibility == Visibility.Visible ? "down" : "right", Soft, 13), Text(group.Key, Fg, 12, true).Margin(6)),
                    Text(matches.Count.ToString(), Soft, 11).Margin(6), new Border());
                CaptionGroup();
                header.Click += (_, _) =>
                {
                    items.Visibility = items.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
                    CaptionGroup();
                };
                library.Children.Add(header.Margin(0, 3, 0, 0));
                library.Children.Add(items);
                foreach (var kind in matches)
                {
                    var name = Kinds[(int)kind];
                    var label = Row(NodeIcon(kind), Text(name, Fg, 12.5).Margin(10, 0, 8));
                    var button = Btn(Docked(label, Icon("plus", Muted, 14), Text(kind.ToString(), Muted, 11)),
                        $"单击添加{name}，或拖入材质图", () => { viewport.Focus(); Add(kind); });
                    button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                    button.Height = 32;
                    button.Cursor = Cursors.Hand;
                    Point start = default;
                    button.PreviewMouseLeftButtonDown += (_, e) => start = e.GetPosition(button);
                    button.PreviewMouseMove += (_, e) =>
                    {
                        if (!button.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed ||
                            (e.GetPosition(button) - start).Length < SystemParameters.MinimumHorizontalDragDistance) return;
                        button.ReleaseMouseCapture();
                        paletteDrag = kind;
                        try { DragDrop.DoDragDrop(button, new DataObject("CuiGuang.SurfaceNode", kind.ToString()), DragDropEffects.Copy); }
                        finally { paletteDrag = null; }
                    };
                    items.Children.Add(button.Margin(5));
                }
            }
            if (library.Children.Count == 0) library.Children.Add(Text("未找到节点", Soft).Margin(10, 8));
        }
        search.TextChanged += (_, _) => Filter();
        search.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { search.Clear(); viewport.Focus(); e.Handled = true; }
            if (e.Key == Key.Enter && library.Children.OfType<StackPanel>()
                .SelectMany(panel => panel.Children.OfType<Button>()).FirstOrDefault() is { } button)
            {
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                e.Handled = true;
            }
        };
        Filter();
        return Box(Below(PanelBar("list", "节点库"),
            Below(Search(search, "搜索节点", true).Margin(8, 8, 8, 4), Scroll(library))), Pane);
    }

    void ZoomAt(Point cursor, double next)
    {
        manualView = true;
        SetView(next, cursor.X - (cursor.X - offsetX) * next / zoom, cursor.Y - (cursor.Y - offsetY) * next / zoom);
    }

    void SetView(double scale, double x, double y)
    {
        zoom = scale; offsetX = x; offsetY = y;
        board.RenderTransform = new MatrixTransform(scale, 0, 0, scale, x, y);
        GraphPaper.Align(paper, scale, x, y);
        zoomLabel.Text = $"{scale:P0}";
    }

    void FitGraph()
    {
        if (graph == null || viewport.ActualWidth <= 0 || viewport.ActualHeight <= 0) return;
        var area = new Rect(EndX, EndY, OutputWidth, OutputHeight);
        manualView = false;
        foreach (var node in graph.Nodes)
            area.Union(new Rect(node.Position.X, node.Position.Y, CardWidth, CardHeight));
        area.Inflate(32, viewport.ActualHeight < 350 ? 15 : 34);
        double scale = Math.Clamp(Math.Min(viewport.ActualWidth / area.Width, viewport.ActualHeight / area.Height), .01, 1.24);
        SetView(scale, (viewport.ActualWidth - area.Width * scale) / 2 - area.X * scale,
            (viewport.ActualHeight - area.Height * scale) / 2 - area.Y * scale);
    }

    void ArrangeNodes()
    {
        // Place shared expressions once, to the left of their most distant consumer.
        var depth = new Dictionary<SurfaceNode, int>();
        void Rank(int id, int column)
        {
            if (column > graph.Nodes.Count || graph.Nodes.Find(n => n.Id == id) is not { } node ||
                depth.GetValueOrDefault(node) >= column) return;
            depth[node] = column;
            if (!HasInputs(node.Kind)) return;
            Rank(node.A, column + 1);
            Rank(node.B, column + 1);
        }
        foreach (var port in Channels) Rank(SourceOf(null, port), 1);
        float center = EndY + OutputHeight / 2;
        float bottom = EndY + OutputHeight;
        const float dx = CardWidth + 92, dy = CardHeight + 32;
        var positions = new Dictionary<SurfaceNode, Vector2>();
        foreach (var column in depth.Keys.GroupBy(n => depth[n]))
        {
            float y = center - (column.Count() * dy - 32) / 2;
            foreach (var node in column)
            {
                positions[node] = new(EndX - column.Key * dx, y);
                bottom = Math.Max(bottom, y + CardHeight);
                y += dy;
            }
        }
        int i = 0;
        foreach (var node in graph.Nodes.Where(n => !depth.ContainsKey(n)))
        {
            positions[node] = new(EndX - (2 - i % 3) * dx, bottom + 52 + i / 3 * dy);
            ++i;
        }
        foreach (var (node, position) in positions) MoveNode(node, position);
        Checkpoint();
        FitGraph();
    }

    Vector2 FreePosition()
    {
        for (int i = 0; i < 256; ++i)
        {
            var position = new Vector2(36 + i % 3 * 207, 30 + i / 3 * 150);
            if (!graph.Nodes.Any(node => Math.Abs(node.Position.X - position.X) < CardWidth + 8 &&
                Math.Abs(node.Position.Y - position.Y) < CardHeight + 8)) return position;
        }
        return new(36, 30);
    }
}
