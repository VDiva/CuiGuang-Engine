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

    NodePicker.Item EntryFor(SurfaceNodeKind kind, Vector2? location = null) =>
        new(Info(kind).Group, Info(kind).Name, kind.ToString(), () => NodeIcon(kind),
            () => { viewport.Focus(); Add(kind, location); });

    void OpenPicker(Vector2? location, bool connected = false, FrameworkElement? anchor = null)
    {
        var kinds = Enum.GetValues<SurfaceNodeKind>().Where(k => !connected || k.InputCount() > 0);
        var choices = kinds.Select(kind => EntryFor(kind, location));
        NodePicker.Open(anchor ?? viewport, choices, connected ? $"连接节点 #{selected?.Id} 到输入 A" : "添加材质节点",
            anchor != null ? PlacementMode.Bottom : location == null ? PlacementMode.Center : PlacementMode.MousePoint);
    }

    internal Func<GraphLayout>? SnapshotWorkspace {get;private set;}
    internal Action<GraphLayout>? LoadWorkspace {get;private set;}
    void BuildWorkspace()
    {
        var prefs = GraphLayout.Read();
        var left = new ColumnDefinition { Width = new(prefs.Left) };
        var right = new ColumnDefinition { Width = new(prefs.Right) };
        var lower = new RowDefinition { Height = new(0), MaxHeight = 360 };
        var savedHeight = new GridLength(prefs.Bottom, GridUnitType.Star);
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
        var report = Tool("list", "列出缺失的输入、未连接的节点和编译错误", () => { });
        report.Click += (_, _) => Diagnostics(report);
        var mapToggle = Tool("grid", "显示或隐藏小地图    M", ToggleMap);
        var graphBar = PanelBar("tree", "材质图", Row(report, mapToggle, arrange, Line(), actual, fit), graphStats);
        graphStats.MouseLeftButtonDown+=(_,e)=>{LocateError(); e.Handled=true;};
        Hint.MouseLeftButtonDown+=(_,_)=>LocateError();
        Place(Below(graphBar, WithMinimap()), 2);

        bool showDetails = prefs.Details;
        bool? showLibrary = prefs.Library;
        int dock = prefs.Dock;
        var toggleDetails = Btn(Caption("sliders", "细节"), "显示或隐藏预览和细节", () => { });
        var toggleLibrary = Btn(Caption("list", "节点库"), "显示或隐藏节点库    Ctrl+F 搜索", () => { });
        var palette = NodePalette();
        var layout = Btn("布局 ▾", "停靠细节、保存或恢复个人布局", () => { });
        panelTools.Children.Add(layout);
        panelTools.Children.Add(toggleDetails);
        panelTools.Children.Add(toggleLibrary.Margin(3));
        Place(palette, 4);

        // In split views use the full page width for the graph. Move the same controls
        // below it so the user's selection, scroll position and draft survive resizing.
        var previewHeight = new RowDefinition { Height = new(prefs.Height, GridUnitType.Star), MinHeight = 138, MaxHeight = 460 };
        var detailHeight = new RowDefinition { Height = new(1-prefs.Height, GridUnitType.Star), MinHeight = 120 };
        var previewWidth = new ColumnDefinition { Width = new(prefs.Width, GridUnitType.Star), MinWidth = 212 };
        var detailWidth = new ColumnDefinition { Width = new(1-prefs.Width, GridUnitType.Star), MinWidth = 244 };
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
            bool below = dock == 2 || width < (dock == 1 ? (hasLibrary ? 790 : 640) : (hasLibrary ? 1030 : 890));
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
        void PlaceDetails(int next) { dock = next; showDetails = true; LayoutPanels(); }
        SnapshotWorkspace=()=>
        {
            double height=previewHeight.Height.Value, width=previewWidth.Width.Value;
            double ratio=lower.Height.IsStar ? lower.Height.Value/Stage.RowDefinitions[0].Height.Value : savedHeight.Value;
            return new GraphLayout(left.Width.Value,right.Width.Value,ratio,height/(height+detailHeight.Height.Value),
                width/(width+detailWidth.Width.Value),showDetails,showLibrary,dock);
        };
        LoadWorkspace=model=>
        {
            left.Width=new(Math.Clamp(model.Left,100,1000));right.Width=new(Math.Clamp(model.Right,100,1000));
            double height=Math.Clamp(model.Height,.05,.95),width=Math.Clamp(model.Width,.05,.95);
            previewHeight.Height=new(height,GridUnitType.Star);detailHeight.Height=new(1-height,GridUnitType.Star);
            previewWidth.Width=new(width,GridUnitType.Star);detailWidth.Width=new(1-width,GridUnitType.Star);
            savedHeight=new(Math.Clamp(model.Bottom,.05,9),GridUnitType.Star);
            Stage.RowDefinitions[0].Height=new(1,GridUnitType.Star);
            if(lower.Height.IsStar)lower.Height=savedHeight;
            dock=Math.Clamp(model.Dock,0,2);showDetails=model.Details;showLibrary=model.Library;
            LayoutPanels();
        };
        void SaveLayout()
        {
            try
            {
                SnapshotWorkspace().Save();
                Status("已保存个人布局");
            }
            catch (Exception ex) { Error(ex.Message); }
        }
        void ResetLayout()
        {
            left.Width = new(314); right.Width = new(214);
            previewHeight.Height = new(.44, GridUnitType.Star); detailHeight.Height = new(.56, GridUnitType.Star);
            previewWidth.Width = new(.42, GridUnitType.Star); detailWidth.Width = new(.58, GridUnitType.Star);
            Stage.RowDefinitions[0].Height = new(1, GridUnitType.Star);
            savedHeight = new(.64, GridUnitType.Star);
            if (lower.Height.IsStar) lower.Height = savedHeight;
            showLibrary = null;
            PlaceDetails(0);
            SaveLayout();
        }
        layout.Click += (_, _) => Menu(layout,
            ("自动停靠", "", () => PlaceDetails(0)),
            ("细节停靠在左侧", "", () => PlaceDetails(1)),
            ("细节停靠在下方", "", () => PlaceDetails(2)),
            ("保存为个人布局", "", SaveLayout),
            ("恢复默认布局", "", ResetLayout));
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
        static string? DroppedTexture(IDataObject data)
        {
            var path = data.GetDataPresent("CuiGuang.Asset") ? ArtAssetDrag.Path :
                data.GetData(DataFormats.FileDrop) is string[] files ? files.FirstOrDefault() : null;
            return System.IO.Path.GetExtension(path)?.ToLowerInvariant() is
                ".png" or ".jpg" or ".jpeg" or ".bmp" or ".tif" or ".tiff" ? path : null;
        }
        viewport.DragOver += (_, e) =>
        {
            if (paletteDrag == null && DroppedTexture(e.Data) == null) return;
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        };
        viewport.Drop += (_, e) =>
        {
            if (paletteDrag == null && DroppedTexture(e.Data) is { } path)
            {
                e.Handled = true;
                var pt = e.GetPosition(board);
                try
                {
                    viewport.Focus();
                    Add(SurfaceNodeKind.Texture, new((float)pt.X - CardWidth / 2, (float)pt.Y - 15),
                        new SurfaceNode { Kind = SurfaceNodeKind.Texture, Texture = ReadImage(path) });
                }
                catch (Exception ex) { Error("无法载入贴图 · " + ex.Message); }
                return;
            }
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
        viewport.MouseLeftButtonDown += BeginSelection;
        viewport.MouseMove += DragSelection;
        viewport.MouseLeftButtonUp += EndSelection;
        viewport.LostMouseCapture += (_, e) => { if (e.OriginalSource == viewport) CancelSelection(); };
        viewport.MouseWheel += (_, e) =>
        {
            ZoomAt(e.GetPosition(viewport), Math.Clamp(zoom * Math.Pow(1.15, e.Delta / 120d), .01, 3));
            e.Handled = true;
        };
        viewport.PreviewMouseRightButtonDown += (_, e) =>
        {
            if (dragging != null) { e.Handled = true; return; }
            if (linking != 0 || dragLink) { linking = 0; Rebuild(); e.Handled = true; return; }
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
            if (linking != 0 || dragLink) DrawPendingWire(e.GetPosition(board));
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
                dragInput = null;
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
            if (dragging != null || panOrigin != null || (linking != 0 || dragLink || marquee != null) && e.Key != Key.Escape) return;
            switch (e.Key)
            {
                case Key.F when Keyboard.Modifiers == ModifierKeys.Control:
                    showLibrary = true;
                    LayoutPanels();
                    search.Focus(); search.SelectAll();
                    break;
                case Key.F: FitGraph(); break;
                case Key.H when Keyboard.Modifiers == ModifierKeys.None: ToggleFold(); break;
                case Key.M when Keyboard.Modifiers == ModifierKeys.None: ToggleMap(); break;
                case Key.A when Keyboard.Modifiers == ModifierKeys.Control: SelectNodes(graph.Nodes); Rebuild(); break;
                case Key.C when Keyboard.Modifiers == ModifierKeys.Control: CopySelection(); break;
                case Key.V when Keyboard.Modifiers == ModifierKeys.Control: PasteSelection(); break;
                case Key.G when Keyboard.Modifiers == ModifierKeys.Control: MakeComment(); break;
                case Key.C when Keyboard.Modifiers == ModifierKeys.None: MakeComment(); break;
                case Key.D when Keyboard.Modifiers == ModifierKeys.Control: Duplicate(); break;
                case Key.Space when Keyboard.Modifiers == ModifierKeys.None:
                case Key.Tab when Keyboard.Modifiers == ModifierKeys.None: OpenPicker(null); break;
                case Key.Delete: Remove(); break;
                case Key.P when Keyboard.Modifiers == ModifierKeys.None && selected != null: ToggleSolo(selected); break;
                case Key.Escape:
                    if (dragLink) { linking = 0; ReleaseLink(); Rebuild(); }
                    else if (marquee != null) { CancelSelection(); viewport.ReleaseMouseCapture(); }
                    else if (linking == 0 && solo != null) ToggleSolo(null);
                    else if (linking == 0 && additional.Count != 0) { selected = null; Rebuild(); }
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
            var entries = Enum.GetValues<SurfaceNodeKind>().Select(kind => (kind, item: EntryFor(kind)));
            foreach (var group in entries.Where(pair => NodePicker.Matches(pair.item, query)).GroupBy(pair => pair.item.Group))
            {
                var items = new StackPanel();
                var header = Btn("", "", () => { });
                header.Height = 26;
                header.Background = B(Header);
                header.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                void CaptionGroup() => header.Content = Docked(
                    Row(Icon(items.Visibility == Visibility.Visible ? "down" : "right", Soft, 13), Text(group.Key, Fg, 12, true).Margin(6)),
                    Text(group.Count().ToString(), Soft, 11).Margin(6), new Border());
                CaptionGroup();
                header.Click += (_, _) =>
                {
                    items.Visibility = items.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
                    CaptionGroup();
                };
                library.Children.Add(header.Margin(0, 3, 0, 0));
                library.Children.Add(items);
                foreach (var (kind, item) in group)
                {
                    var label = Row(item.Symbol(), Text(item.Title, Fg, 12.5).Margin(10, 0, 8));
                    var button = Btn(Docked(label, Icon("plus", Muted, 14), Text(item.Key, Muted, 11)),
                        $"{Info(kind).Hint}\n单击添加{item.Title}，或拖入材质图", item.Add);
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
        DrawMinimap();
    }

    void FitGraph()
    {
        if (graph == null || viewport.ActualWidth <= 0 || viewport.ActualHeight <= 0) return;
        var area = new Rect(EndX, EndY, OutputWidth, OutputHeight);
        manualView = false;
        foreach (var node in graph.Nodes)
            area.Union(new Rect(node.Position.X, node.Position.Y, CardWidth, NodeHeight(node)));
        foreach (var comment in graph.Comments) area.Union(CommentBounds(comment));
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
            foreach (var port in Ports(node)) Rank(SourceOf(node, port), column + 1);
        }
        foreach (var port in Channels) Rank(SourceOf(null, port), 1);
        float center = EndY + OutputHeight / 2;
        float bottom = EndY + OutputHeight;
        const float dx = CardWidth + 92, dy = CardHeight + 32;
        var positions = new Dictionary<SurfaceNode, Vector2>();
        // Give annotations their own vertical lanes, then order inputs by the centers of their consumers.
        var groups = graph.Comments.SelectMany((c, index) => c.Members.Select(id => (id, index)))
            .ToDictionary(pair => pair.id, pair => pair.index);
        var lanes = depth.Keys.GroupBy(n => groups.GetValueOrDefault(n.Id, -1)).OrderBy(g => g.Key)
            .Select(g => g.GroupBy(n => depth[n]).OrderBy(c => c.Key).ToArray()).ToArray();
        static float Height(IEnumerable<SurfaceNode> nodes) => nodes.Sum(n => (float)NodeHeight(n) + 32) - 32;
        float laneY = center - (lanes.Sum(lane => lane.Max(c => Height(c)) + 82) - 82) / 2;
        foreach (var lane in lanes)
        {
            float height = lane.Max(c => Height(c));
            foreach (var column in lane)
            {
                float y = laneY + (height - Height(column)) / 2;
                float Target(SurfaceNode n) => positions.Where(p => p.Key.A == n.Id || p.Key.B == n.Id || p.Key.Mask == n.Id)
                    .Select(p => p.Value.Y + (float)NodeHeight(p.Key) / 2).DefaultIfEmpty(center).Average();
                foreach (var node in column.OrderBy(Target))
                {
                    positions[node] = new(EndX - column.Key * dx, y);
                    bottom = Math.Max(bottom, y + (float)NodeHeight(node));
                    y += (float)NodeHeight(node) + 32;
                }
            }
            laneY += height + 82;
        }
        int i = 0;
        foreach (var node in graph.Nodes.Where(n => !depth.ContainsKey(n)))
        {
            positions[node] = new(EndX - (2 - i % 3) * dx, bottom + 52 + i / 3 * dy);
            ++i;
        }
        foreach (var (node, position) in positions) MoveNode(node, position);
        DrawMinimap();
        UpdateCommentBounds();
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
