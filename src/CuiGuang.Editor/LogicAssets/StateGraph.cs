using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

sealed partial class LogicForm
{
    readonly StateView? controller;

    sealed partial class StateView(LogicForm form, AnimatorComponent? source)
    {
        const double Width = 180, Height = 68;
        const int Entry = -2, Any = -1;
        const string Gold = "#FFBD58", Violet = "#C8A8FC";
        StateMachineAsset State => (StateMachineAsset)form.data;
        readonly Canvas viewport = new() { ClipToBounds = true, Focusable = true };
        readonly Canvas board = new(), wires = new();
        readonly DrawingBrush paper = GridPaper();
        readonly Dictionary<int, Rect> boxes = [];
        readonly TextBlock zoomLabel = Text("", Soft, 11.5);
        readonly StackPanel details = new();
        readonly ScrollViewer inspector = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        readonly Border side = new();
        readonly Line pending = new() { Stroke = B(Gold), StrokeThickness = 2, IsHitTestVisible = false };
        int? selected, transition, linking, playing, traversed;
        double zoom = 1, offsetX, offsetY;
        bool manual, narrow, wide, showModel, showDetails = true;

        string ClipText(int id) => id switch
        {
            Entry => "入口", Any => "任意状态",
            _ => (uint)id < form.clips.Length ? form.clips[id] : $"片段 {id}"
        };

        static DrawingBrush GridPaper()
        {
            var drawing = new DrawingGroup();
            using (var dc = drawing.Open())
            {
                dc.DrawRectangle(B("#171717"), null, new Rect(0, 0, 128, 128));
                for (int i = 0; i < 128; i += 16)
                {
                    var pen = new Pen(B(i == 0 ? "#343434" : "#222222"), 1);
                    dc.DrawLine(pen, new(i + .5, 0), new(i + .5, 128));
                    dc.DrawLine(pen, new(0, i + .5), new(128, i + .5));
                }
            }
            drawing.Freeze();
            return new DrawingBrush(drawing) { TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute };
        }

        public FrameworkElement Build()
        {
            var add = Btn(Caption("plus", "添加状态"), "添加动画片段作为状态", () => { });
            add.Background = B("#2F80D7");
            add.Click += (_, _) => AddState(add);
            var watch = Btn("观察场景", "只读查看正在运行的场景角色、参数和过渡", () => { });
            watch.Click += (_, _) => ObserveScene(watch);
            var title = Row(Caption("tree", "动画控制器", Accent), Line());
            var tools = new WrapPanel();
            foreach (var item in new FrameworkElement[] { title, add, Btn("添加过渡", "创建一条过渡并编辑条件", NewTransition),
                Tool("grid", "自动排列状态", Arrange), Line(), Tool("frame", "显示全部状态    F", Fit),
                Btn(zoomLabel, "恢复至 100%", () => Zoom(new(viewport.ActualWidth / 2, viewport.ActualHeight / 2), 1)),
                Btn(Caption("camera", "预览"), "显示或隐藏角色预览", ToggleModel),
                watch, Btn("动画分层", "编辑叠加片段和骨骼遮罩", ShowLayers),
                Btn(Caption("tree", "动作工具"), "骨架与 IK、同步组、区间通知、蒙太奇", () => OpenMotion(MotionPage.Rig)),
                Tool("sliders", "显示或隐藏细节", () => Layout(!showDetails)),
                Btn(Caption("play", "试运行", Green), "检查配置，实时模拟或逐步检查过渡", () =>
                {
                    if (narrow) Layout(false);
                    form.Preview();
                }) })
                tools.Children.Add(item.Margin(item is Border ? 6 : 2, 4));
            var bar = Box(tools.Margin(8), "#242424");
            viewport.Background = paper;
            viewport.Children.Add(board);
            BindMouse();
            viewport.SizeChanged += (_, e) =>
            {
                if (!manual) Fit();
                else if (e.PreviousSize.Width > 0)
                    View(zoom, offsetX + (e.NewSize.Width - e.PreviousSize.Width) / 2,
                        offsetY + (e.NewSize.Height - e.PreviousSize.Height) / 2);
            };

            inspector.Content = details;
            side.Background = B("#242424");
            side.BorderBrush = B("#101010");
            side.BorderThickness = new(4, 0, 0, 0);
            side.Child = Below(Box(Docked(Caption("sliders", "细节").Margin(12),
                Row(Btn("控制器设置", "编辑默认状态与播放参数", () => Select()),
                    Tool("close", "隐藏细节", () => Layout(false))), new Grid()), Header, 34), inspector);
            var stage = new Grid();
            stage.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            stage.ColumnDefinitions.Add(new());
            stage.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            BuildModelPane();
            Grid.SetColumn(side, 2);
            Grid.SetColumn(viewport, 1);
            stage.Children.Add(modelPane);
            stage.Children.Add(viewport);
            stage.Children.Add(side);
            stage.SizeChanged += (_, e) =>
            {
                title.Visibility = e.NewSize.Width < 665 ? Visibility.Collapsed : Visibility.Visible;
                bool compact = e.NewSize.Width < 640, full = e.NewSize.Width >= 1000;
                modelPane.Width = compact ? double.NaN : Math.Clamp(e.NewSize.Width * .25, 274, 420);
                if (compact != narrow || full != wide || e.PreviousSize.Width == 0)
                {
                    narrow = compact;
                    wide = full;
                    showModel = wide || (!narrow && model != null);
                    Layout(wide || (!narrow && !showModel));
                }
            };
            form.preview.Background = B("#20322A");
            var run = Scroll(form.preview);
            var footer = Box(form.hint.Margin(10), "#242424", 26);
            DockPanel.SetDock(footer, Dock.Bottom);
            var workspace = new DockPanel();
            workspace.Children.Add(footer);
            workspace.Children.Add(stage);
            var page = Below(bar, Below(run, workspace));
            page.SizeChanged += (_, e) => run.MaxHeight = Math.Clamp(e.NewSize.Height * .23, 52, 128);
            return page;
        }

        void ToggleModel()
        {
            showModel = !showModel;
            Layout(showDetails && (wide || !showModel));
        }

        void Layout(bool visible)
        {
            showDetails = visible;
            if (showDetails && !wide && (motionPage == null || narrow)) showModel = false;
            side.Width = narrow ? double.NaN : 302;
            Grid.SetColumn(modelPane, narrow ? 1 : 0);
            Grid.SetColumn(side, narrow ? 1 : 2);
            modelPane.Visibility = showModel ? Visibility.Visible : Visibility.Collapsed;
            side.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            viewport.Visibility = (visible || showModel) && narrow ? Visibility.Collapsed : Visibility.Visible;
        }

        void View(double scale, double x, double y)
        {
            zoom = scale;
            offsetX = x;
            offsetY = y;
            board.RenderTransform = new MatrixTransform(scale, 0, 0, scale, x, y);
            double pitch = scale * 128;
            while (pitch < 70) pitch *= 2;
            paper.Viewport = new Rect(x % pitch, y % pitch, pitch, pitch);
            zoomLabel.Text = $"{scale:P0}";
        }

        void Fit()
        {
            manual = false;
            if (viewport.ActualWidth <= 0 || viewport.ActualHeight <= 0) return;
            var area = Rect.Empty;
            foreach (var box in boxes.Values) area.Union(box);
            area.Inflate(36, 24);
            double scale = Math.Min(1.25, Math.Min(viewport.ActualWidth / area.Width, viewport.ActualHeight / area.Height));
            View(scale, (viewport.ActualWidth - area.Width * scale) / 2 - area.X * scale,
                (viewport.ActualHeight - area.Height * scale) / 2 - area.Y * scale);
        }

        void Zoom(Point cursor, double scale)
        {
            manual = true;
            View(scale, cursor.X - (cursor.X - offsetX) * scale / zoom,
                cursor.Y - (cursor.Y - offsetY) * scale / zoom);
        }

        static Point Cell(int i) => new(32 + 288 * (i % 2), 32 + 144 * (i / 2));

        Point Vacant(ref int cell)
        {
            Point slot;
            do { slot = Cell(cell++); } while (boxes.Values.Any(b =>
                Math.Abs(slot.X - b.X) < Width + 12 && Math.Abs(slot.Y - b.Y) < Height + 8));
            return slot;
        }

        void Locations()
        {
            boxes.Clear();
            foreach (var node in State.Nodes) boxes[node.Clip] = new Rect(node.X, node.Y, Width, Height);
            int next = 0;
            foreach (int id in State.ReferencedClips())
                if (!boxes.ContainsKey(id)) boxes[id] = new Rect(Vacant(ref next), new Size(Width, Height));
            // Entry and Any are virtual nodes. Keep both out of the serialized clip list.
            var first = boxes.GetValueOrDefault(State.Clip, new Rect(32, 32, Width, Height));
            double x = boxes.Count == 0 ? 32 : boxes.Values.Min(b => b.X);
            boxes[Entry] = new Rect(x - 208, first.Y + 12, 122, 44);
            boxes[Any] = new Rect(x - 208, first.Y + 155, 150, 46);
        }

        void SaveLocation(int id, Point p)
        {
            var node = new AnimationStateNode(id, p.X, p.Y);
            int slot = State.Nodes.FindIndex(n => n.Clip == id);
            if (slot < 0) State.Nodes.Add(node);
            else State.Nodes[slot] = node;
        }

        void Arrange() => form.Change(() =>
        {
            manual = false;
            var ids = State.ReferencedClips().ToArray();
            State.Nodes.Clear();
            for (int i = 0; i < ids.Length; ++i) SaveLocation(ids[i], Cell(i));
        });

        public void Refresh()
        {
            StopDebug();
            drawWeights = null;
            trialFields.Clear();
            linking = playing = traversed = null;
            Locations();
            if (selected is int id && !boxes.ContainsKey(id)) selected = null;
            if (transition >= State.Transitions.Count) transition = null;
            SyncModel();
            ShowDetails();
            Draw();
        }

        public void FieldChanged()
        {
            StopDebug();
            if (transition is int i && activeRule != null)
                activeRule.Text = RuleText(State.Transitions[i]);
            playing = traversed = null;
            SyncModel();
            Locations();
            Draw();
        }

        void Select(int? node = null, int? edge = null)
        {
            motionPage = null;
            showLayers = false;
            linking = null;
            selected = node;
            transition = edge;
            inspector.ScrollToTop();
            Layout(true);
            if (playing == null && node is >= 0) ShowClip(node.Value);
            ShowDetails();
            Draw();
        }

        void Draw()
        {
            board.Children.Clear();
            board.Children.Add(wires);
            PaintWires();
            foreach (var (id, box) in boxes)
            {
                var card = Card(id, box);
                Canvas.SetLeft(card, box.X);
                Canvas.SetTop(card, box.Y);
                board.Children.Add(card);
            }
            if (linking is int from && boxes.TryGetValue(from, out var start))
            {
                pending.X1 = pending.X2 = start.Right - 13;
                pending.Y1 = pending.Y2 = start.Y + start.Height / 2;
                board.Children.Add(pending);
                form.hint.Text = $"从 {ClipText(from)} 连线    ·    单击目标状态    ·    Esc 取消";
            }
            else form.hint.Text = $"{boxes.Count - 2} 个状态    /    {State.Transitions.Count} 条过渡    /    {State.Markers.Count + (State.Tracks?.Windows.Sum(p=>p.Value.Count) ?? 0)} 个事件" +
                "        拖动圆点连接状态    ·    滚轮缩放    ·    右键拖动画布    ·    F 显示全部";
            if (!manual) Fit();
        }

        Border Card(int id, Rect box)
        {
            bool current = playing == id;
            bool chosen = selected == id || linking == id;
            string tint = current || id == Entry ? Green : id == Any ? Violet : Blue;
            string fill = current || id == Entry ? "#234334" : id == Any ? "#3C3051" : "#253E5B";
            var caption = Text(ClipText(id), Fg, 13, true);
            var header = Docked(Icon(id == Entry ? "play" : id == Any ? "tree" : "game", tint, 16).Margin(9),
                null, caption);
            UIElement body = header;
            if (id >= 0)
            {
                string label = current ? "当前" : State.Clip == id ? "默认" :
                    State.MovingClip == id ? "移动" : State.JumpClip == id ? "腾空" : "状态";
                var note = State.StateBlends2D.TryGetValue(id, out var space)
                    ? Text($"二维  ·  {space.Nodes.Length} 样本", Blue, 11)
                    : State.StateBlends.TryGetValue(id, out var blend)
                    ? Text($"混合  ·  {blend.Nodes.Length} 样本", Blue, 11)
                    : Text($"{State.Transitions.Count(t => t.From == id)} 过渡   {State.Markers.Count(m => m.Clip == id) + (State.Tracks?.Windows.GetValueOrDefault(id)?.Count ?? 0)} 事件", Soft, 11);
                body = Below(Box(header, fill, 33), Docked(Text(label, current || State.Clip == id ? Green : Soft, 11).Margin(10), null, note));
            }
            var card = new Border
            {
                Width = box.Width, Height = box.Height, CornerRadius = new(5),
                BorderBrush = B(chosen ? Gold : current ? Green : id == Entry ? "#448361" : id == Any ? "#8A6AB1" : "#537BA6"),
                BorderThickness = new(2), Background = B(id < 0 ? fill : "#252525"),
                ToolTip = ClipText(id), Cursor = id < 0 ? Cursors.Hand : Cursors.SizeAll
            };
            if (id != Entry)
            {
                var pin = new Border { Width = 26, Background = Brushes.Transparent, Cursor = Cursors.Cross,
                    ToolTip = "拖到目标状态，或点击后选择目标", Child = new Ellipse
                    { Width = 13, Height = 13, Stroke = B(linking == id ? Gold : tint), StrokeThickness = 2,
                        Fill = B(linking == id ? Gold : "#151515") } };
                pin.MouseLeftButtonDown += (_, e) =>
                {
                    if (linking != null) Connect(id);
                    else
                    {
                        linking = id;
                        Draw();
                        viewport.CaptureMouse();
                    }
                    e.Handled = true;
                };
                body = Docked(null, pin, body);
            }
            card.Child = body;
            card.MouseLeftButtonDown += (_, e) =>
            {
                if (linking != null) Connect(id);
                else if (id < 0) Select(id == Entry ? null : id);
                else BeginMove(id, card, e.GetPosition(board));
                e.Handled = true;
            };
            return card;
        }

        static Point Center(Rect b) => new(b.X + b.Width / 2, b.Y + b.Height / 2);

        void PaintWires()
        {
            wires.Children.Clear();
            void Wire(int from, int to, int[] indices)
            {
                if (!boxes.TryGetValue(from, out var first) || !boxes.TryGetValue(to, out var second)) return;
                var a = Center(first);
                var b = Center(second);
                var d = b - a;
                if (d.Length < 1) return;
                d.Normalize();
                var side = new Vector(-d.Y, d.X);
                bool reverse = State.Transitions.Any(t => t.From == to && t.To == from);
                var offset = side * (reverse ? 14 : 0);
                // Intersect the shifted ray with each card to keep reverse arrows visible.
                Point Port(Rect rect, Point p, Vector dir)
                {
                    double x = dir.X == 0 ? double.PositiveInfinity : ((dir.X > 0 ? rect.Right : rect.Left) - p.X) / dir.X;
                    double y = dir.Y == 0 ? double.PositiveInfinity : ((dir.Y > 0 ? rect.Bottom : rect.Top) - p.Y) / dir.Y;
                    return p + dir * Math.Min(x, y);
                }
                var start = Port(first, a + offset, d);
                var end = Port(second, b + offset, -d);
                bool active = traversed is int running && indices.Contains(running);
                bool chosen = transition is int edge && indices.Contains(edge);
                string color = active ? Green : chosen ? Gold : from == Entry ? "#7AC49A" : "#B9C9DC";
                var line = new Line { X1 = start.X, Y1 = start.Y, X2 = end.X, Y2 = end.Y,
                    Stroke = B(color), StrokeThickness = chosen || active ? 3 : 2 };
                wires.Children.Add(line);
                wires.Children.Add(new Polygon { Fill = B(color), Points = [end, end - d*11 + side*6, end - d*11 - side*6] });
                if (indices.Length == 0) return;
                var mid = start + (end - start) * .5;
                int number = chosen ? transition!.Value : active ? traversed!.Value : indices[0];
                string text = indices.Length == 1 ? $"{number + 1}" : $"{number + 1} +{indices.Length - 1}";
                var tag = Box(Text(text, color, 11, true).Margin(7), "#191919", 22, 11);
                tag.BorderBrush = B(color);
                tag.BorderThickness = new(1.4);
                tag.Measure(new Size(double.PositiveInfinity, 22));
                Canvas.SetLeft(tag, mid.X - tag.DesiredSize.Width / 2);
                Canvas.SetTop(tag, mid.Y - 11);
                string tip = string.Join("\n", indices.Select(i => $"{i + 1}   {RuleText(State.Transitions[i])}"));
                var hit = new Line { X1 = start.X, Y1 = start.Y, X2 = end.X, Y2 = end.Y,
                    Stroke = Brushes.Transparent, StrokeThickness = 14 };
                foreach (FrameworkElement target in new FrameworkElement[] { hit, tag })
                {
                    target.Cursor = Cursors.Hand;
                    target.ToolTip = tip;
                    target.MouseLeftButtonDown += (_, e) =>
                    {
                        int i = transition is int current ? Array.IndexOf(indices, current) : -1;
                        Select(edge: indices[(i + 1) % indices.Length]);
                        e.Handled = true;
                    };
                    wires.Children.Add(target);
                }
            }
            Wire(Entry, State.Clip, []);
            foreach (var group in State.Transitions.Select((edge, i) => (edge, i)).GroupBy(x => (x.edge.From, x.edge.To)))
                Wire(group.Key.From, group.Key.To, group.Select(x => x.i).ToArray());
        }

        void BeginMove(int id, Border card, Point start)
        {
            if (!card.CaptureMouse()) return;
            Point origin = boxes[id].Location;
            bool moved = false;
            card.MouseMove += (_, e) =>
            {
                if (!card.IsMouseCaptured) return;
                var delta = e.GetPosition(board) - start;
                if (!moved && delta.Length * zoom < 4) return;
                moved = manual = true;
                double Snap(double n) => Math.Clamp(Math.Round(n / 8) * 8, 0, 100000);
                var p = new Point(Snap(origin.X + delta.X), Snap(origin.Y + delta.Y));
                boxes[id] = new Rect(p, new Size(Width, Height));
                Canvas.SetLeft(card, p.X);
                Canvas.SetTop(card, p.Y);
                PaintWires();
            };
            card.MouseLeftButtonUp += (_, e) => { card.ReleaseMouseCapture(); e.Handled = true; };
            card.LostMouseCapture += (_, _) =>
            {
                if (!board.Children.Contains(card)) return;
                if (moved && boxes[id].Location != origin)
                {
                    SaveLocation(id, boxes[id].Location);
                    form.history.Changed();
                    Locations();
                }
                Select(id);
            };
        }

        void BindMouse()
        {
            Point? pan = null;
            viewport.PreviewMouseLeftButtonDown += (_, _) => viewport.Focus();
            viewport.MouseLeftButtonDown += (_, _) =>
            {
                if (linking != null) { linking = null; Draw(); }
                else if (selected != null || transition != null || showLayers) Select();
            };
            viewport.MouseLeftButtonUp += (_, e) =>
            {
                if (!viewport.IsMouseCaptured || linking is not int from) return;
                viewport.ReleaseMouseCapture();
                var p = e.GetPosition(board);
                foreach (var (id, rect) in boxes)
                    if (id >= 0 && from != id && rect.Contains(p)) { Connect(id); break; }
            };
            viewport.MouseWheel += (_, e) =>
            {
                Zoom(e.GetPosition(viewport), Math.Clamp(zoom * Math.Pow(1.15, e.Delta / 120d), .01, 3));
                e.Handled = true;
            };
            viewport.PreviewMouseRightButtonDown += (_, e) =>
            {
                viewport.Focus();
                if (linking != null) { linking = null; viewport.ReleaseMouseCapture(); Draw(); }
                else if (viewport.CaptureMouse()) pan = e.GetPosition(viewport);
                e.Handled = true;
            };
            viewport.MouseMove += (_, e) =>
            {
                if (linking != null)
                {
                    var p = e.GetPosition(board);
                    pending.X2 = p.X;
                    pending.Y2 = p.Y;
                }
                if (pan is not Point last) return;
                var next = e.GetPosition(viewport);
                manual = true;
                View(zoom, offsetX + next.X - last.X, offsetY + next.Y - last.Y);
                pan = next;
            };
            viewport.MouseRightButtonUp += (_, _) => { if (pan != null) viewport.ReleaseMouseCapture(); };
            viewport.LostMouseCapture += (_, _) => pan = null;
            viewport.KeyDown += (_, e) =>
            {
                if (Keyboard.Modifiers != ModifierKeys.None) return;
                switch (e.Key)
                {
                    case Key.F: Fit(); break;
                    case Key.Delete: DeleteSelection(); break;
                    case Key.Escape: viewport.ReleaseMouseCapture(); linking = null; Draw(); break;
                    default: return;
                }
                e.Handled = true;
            };
        }
    }
}
