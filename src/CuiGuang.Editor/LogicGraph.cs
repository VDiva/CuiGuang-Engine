using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;
using WirePath = System.Windows.Shapes.Path;

namespace CuiGuang.Editor;

partial class Studio
{
    void OpenLogicGraph(GameObject owner)
    {
        if (playing) { Log("停止预览后可编辑逻辑图"); return; }
        if (!scene.Objects.Contains(owner)) return;
        ShowInlinePage(".cgbp", owner, "事件逻辑图 · " + owner.Name, () =>
            new LogicGraph(owner, scene).Page(asset =>
            {
                var rules = asset.Compile();
                Remember();
                ApplyRules(owner, rules);
                RefreshAll();
                Log($"已应用逻辑图  ·  {owner.Name}  ·  {rules.Count} 条连接");
            }));
    }

    static void ApplyRules(GameObject owner, IReadOnlyList<VisualLogicComponent> rules)
    {
        // Keep unrelated components, including their relative execution order.
        int next = 0;
        for (int i = 0; i < owner.Components.Count; ++i)
        {
            if (owner.Components[i] is not VisualLogicComponent) continue;
            if (next < rules.Count) owner.Components[i] = rules[next++];
            else owner.Components.RemoveAt(i--);
        }
        while (next < rules.Count) owner.Components.Add(rules[next++]);
    }

    sealed class LogicGraph : UserControl
    {
        const double CardWidth = 236, CardHeight = 126;
        const string Blue = "#7AC9F3", Orange = "#FFBB77";
        readonly Scene scene;
        readonly GameObject owner;
        readonly Grid surface = new() { ClipToBounds = true, Focusable = true };
        readonly Canvas canvas = new();
        readonly Canvas links = new();
        readonly MatrixTransform transform = new();
        readonly TextBlock status = Text("", Soft, 11.5), count = Text("", Soft, 11.5), zoom = Text("", Fg, 11);
        readonly List<Node> nodes = [];
        readonly List<Edge> edges = [];
        Node? selectedNode, wiring, moving;
        Edge? selectedEdge;
        Point lastPoint;
        bool panning;
        int sequence;
        readonly WirePath ghost = new()
        {
            Stroke = B("#E7DBAF"), StrokeThickness = 2.5, StrokeDashArray = new([4, 3]), IsHitTestVisible = false
        };
        readonly LogicHistory history = new();

        sealed class Node(bool source, VisualLogicComponent data)
        {
            public readonly bool Source = source;
            public readonly VisualLogicComponent Data = data;
            public readonly Grid Root = new() { Width = CardWidth, Height = CardHeight };
            public readonly Border Card = new()
            {
                Background = B("#292E36"), BorderThickness = new(1), CornerRadius = new(8), Margin = new(9, 0, 9, 0)
            };
            public readonly StackPanel Body = new();
            public readonly Border Port = new()
            {
                Background = B("#171C23"), Width = 18, Height = 18, CornerRadius = new(9),
                BorderThickness = new(4), Cursor = Cursors.Cross, VerticalAlignment = VerticalAlignment.Center
            };
            public Point Position;
            public Point Socket => new(Position.X + (Source ? CardWidth - 9 : 9), Position.Y + CardHeight / 2);
        }

        sealed class Edge(Node source, Node sink, bool enabled)
        {
            public readonly Node Source = source, Sink = sink;
            public bool Enabled = enabled;
            public (bool Active, bool Enabled)? Appearance;
            public readonly WirePath Underlay = new() { Stroke = B("#3012161C"), StrokeThickness = 13, Cursor = Cursors.Hand };
            public readonly WirePath Stroke = new() { StrokeThickness = 2.6, IsHitTestVisible = false };
            public readonly Button Badge = new() { Width = 28, Height = 23, Padding = new(2), Background = B("#333A44") };
        }

        public LogicGraph(GameObject owner, Scene scene, BlueprintAsset? asset = null)
        {
            this.owner = owner; this.scene = scene;
            Background = B(Bg); FontFamily = new FontFamily("Microsoft YaHei UI"); FontSize = 12.5;
            var top = Row(Btn(Caption("plus", "事件", Blue), "添加触发事件", () => Add(true)),
                Btn(Caption("plus", "动作", Orange), "添加执行动作", () => Add(false)), Line(),
                Btn("整理", "按事件和动作分列", ArrangeNodes), Btn("适配", "显示全部节点  F", Fit),
                zoom.Margin(6), Line(), Tool("trash", "删除选中的节点或连接  Delete", DeleteSelection));
            var heading = Box(Docked(null, top.Margin(9), Caption("tree", "事件逻辑图", Fg).Margin(13)), Header, 43);
            var bottom = Box(status.Margin(14), Header, 32);
            var hint = Box(Docked(null, count.Margin(14), Text("拖动标题移动节点    拖动圆点连线    单击线上的按钮启停    滚轮缩放",
                Muted, 11).Margin(14)), "#202329", 30);
            var panel = new DockPanel();
            DockPanel.SetDock(bottom, Dock.Bottom);
            DockPanel.SetDock(heading, Dock.Top);
            DockPanel.SetDock(hint, Dock.Top);
            panel.Children.Add(bottom); panel.Children.Add(heading); panel.Children.Add(hint);
            var grid = new DrawingGroup();
            using (var dc = grid.Open())
            {
                dc.DrawRectangle(B("#191C22"), null, new Rect(0, 0, 24, 24));
                dc.DrawEllipse(B("#424955"), null, new Point(12, 12), 1, 1);
            }
            grid.Freeze();
            surface.Background = new DrawingBrush(grid)
            {
                TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, 24, 24)
            };
            canvas.RenderTransform = transform;
            canvas.Children.Add(links);
            canvas.Children.Add(ghost);
            surface.Children.Add(canvas); panel.Children.Add(surface);
            Content = panel;
            surface.MouseDown += CanvasDown;
            surface.MouseMove += CanvasMove;
            surface.MouseUp += CanvasUp;
            surface.LostMouseCapture += (_, _) => { if (!surface.IsMouseCaptured) StopGesture(); };
            surface.MouseWheel += (_, e) =>
            {
                if (moving != null) return;
                var p = e.GetPosition(surface);
                var m = transform.Matrix;
                double factor = Math.Clamp(m.M11 * Math.Pow(1.15, e.Delta / 120d), .12, 2.8) / m.M11;
                m.ScaleAt(factor, factor, p.X, p.Y);
                SetView(m);
                e.Handled = true;
            };
            PreviewKeyDown += KeyCommand;
            if (asset == null) LoadRules();
            else Restore(asset);
            history.Start(Capture, snapshot => Restore((BlueprintAsset)snapshot));
            Loaded += (_, _) => { Fit(); surface.Focus(); };
        }

        public EditorPage Page(Action<BlueprintAsset>? apply = null) =>
            history.Page(this, (asset, path) =>
            {
                if (path.Length != 0) asset.Save(path);
                else
                {
                    if (nodes.Any(n => !edges.Any(e => e.Source == n || e.Sink == n)))
                        throw new InvalidOperationException("场景仅存储连线。请连接或删除独立节点，或另存为蓝图资源来保留全部节点。");
                    apply!((BlueprintAsset)asset);
                }
            }, StopGesture);

        BlueprintAsset Capture()
        {
            var ids = nodes.Select((n, i) => (n, i)).ToDictionary(p => p.n, p => p.i);
            return new BlueprintAsset
            {
                Nodes = nodes.Select(n => new BlueprintNode(n.Source, n.Position.X, n.Position.Y, n.Data)).ToList(),
                Edges = edges.Select(e => new BlueprintEdge(ids[e.Source], ids[e.Sink], e.Enabled)).ToList()
            };
        }

        void Restore(BlueprintAsset asset)
        {
            StopGesture();
            foreach (var n in nodes) canvas.Children.Remove(n.Root);
            links.Children.Clear();
            nodes.Clear(); edges.Clear();
            foreach (var n in asset.Nodes) Add(n.Source, new Point(n.X, n.Y), n.Data);
            foreach (var e in asset.Edges) Connect(nodes[e.Source], nodes[e.Sink], e.Enabled, loaded: true);
            HighlightSelection(null, null);
        }

        void LoadRules()
        {
            var saved = new Dictionary<(bool source, int id), Node>();
            foreach (var rule in owner.Components.OfType<VisualLogicComponent>())
            {
                BlueprintLayout? pos = null;
                if (!string.IsNullOrEmpty(rule.GraphLayout))
                    try
                    {
                        var candidate = JsonSerializer.Deserialize<BlueprintLayout>(rule.GraphLayout);
                        if (candidate.Source != candidate.Sink && double.IsFinite(candidate.X + candidate.Y + candidate.U + candidate.V))
                            pos = candidate;
                    }
                    catch (JsonException) { }
                Node Read(bool source)
                {
                    int id = source ? pos?.Source ?? -1 : pos?.Sink ?? -1;
                    if (saved.TryGetValue((source, id), out var existing))
                    {
                        var data = existing.Data;
                        if (source ? data.Event == rule.Event && data.Key == rule.Key && data.Interval == rule.Interval :
                            data.Action == rule.Action && data.Target == rule.Target) return existing;
                    }
                    Point? at = pos is { } layout ? source ? new Point(layout.X, layout.Y) : new Point(layout.U, layout.V) : null;
                    var dataCopy = (VisualLogicComponent)rule.Clone();
                    dataCopy.GraphLayout = "";
                    var node = Add(source, at, dataCopy);
                    if (pos != null) saved[(source, id)] = node;
                    return node;
                }
                Connect(Read(true), Read(false), rule.Enabled, loaded: true);
            }
            if (nodes.Count == 0)
            {
                Add(true); Add(false);
            }
            HighlightSelection(null, null);
        }

        Node Add(bool source, Point? at = null, VisualLogicComponent? rule = null)
        {
            var node = new Node(source, rule ?? new VisualLogicComponent { Action = GameAction.AddScore });
            int i = nodes.Count(n => n.Source == source);
            var pos = at ?? new Point(source ? 0 : 452, i * (CardHeight + 38));
            if (at == null)
                while (nodes.Any(n => Math.Abs(n.Position.X - pos.X) < CardWidth && Math.Abs(n.Position.Y - pos.Y) < CardHeight))
                    pos.Y += CardHeight + 38;
            nodes.Add(node);
            node.Card.Child = node.Body;
            node.Port.HorizontalAlignment = source ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            node.Port.BorderBrush = B(source ? Blue : Orange);
            node.Port.ToolTip = source ? "从这里拖向动作节点" : "从这里拖向事件节点";
            node.Port.MouseLeftButtonDown += (_, e) =>
            {
                wiring = node;
                surface.Focus();
                ghost.Data = Curve(node.Socket, node.Socket);
                surface.CaptureMouse(); e.Handled = true;
            };
            node.Root.PreviewMouseLeftButtonDown += (_, _) => HighlightSelection(node, null);
            node.Root.AddHandler(MouseRightButtonUpEvent, new MouseButtonEventHandler((_, e) =>
            {
                if (Keyboard.FocusedElement is TextBox) return;
                NodeMenu(node);
                e.Handled = true;
            }));
            node.Root.Children.Add(node.Card);
            node.Root.Children.Add(node.Port);
            canvas.Children.Add(node.Root);
            BuildCard(node);
            Place(node, pos);
            if (IsLoaded) HighlightSelection(node, null);
            if (IsLoaded && at == null) Fit();
            history.Changed();
            return node;
        }

        static string TitleOf(EventKind kind) => kind switch
        {
            EventKind.Start => "开始运行", EventKind.KeyPress => "按下按键", EventKind.Timer => "定时触发",
            EventKind.Collision => "发生碰撞", EventKind.Trigger => "进入触发器", _ => kind.ToString()
        };
        static string TitleOf(GameAction action) => action switch
        {
            GameAction.AddScore => "增加 1 分", GameAction.Jump => "跳跃", GameAction.PlaySound => "播放音频",
            GameAction.PlayVideo => "播放视频", GameAction.PauseVideo => "暂停视频",
            GameAction.ResumeVideo => "继续视频", GameAction.StopVideo => "停止视频",
            GameAction.Pause => "切换暂停状态", GameAction.Restart => "重新开始", GameAction.ToggleObject => "切换对象显隐",
            _ => "不执行动作"
        };

        void NodeMenu(Node node)
        {
            HighlightSelection(node, null);
            Menu(null, ("复制节点", "Ctrl+D", DuplicateNode), ("删除节点及其连线", "Delete", DeleteSelection));
        }

        void BuildCard(Node node)
        {
            var data = node.Data;
            var body = node.Body;
            body.Children.Clear();
            var optionsButton = Tool("more", "节点选项", () => NodeMenu(node), 27);
            optionsButton.Cursor = Cursors.Hand;
            optionsButton.Padding = new(3);
            var head = Box(Docked(Caption(node.Source ? "clock" : "play", node.Source ? "触发事件" : "执行动作",
                node.Source ? Blue : Orange).Margin(13), optionsButton.Margin(7), new Grid()),
                node.Source ? "#253D51" : "#4B3626", 33);
            head.CornerRadius = new CornerRadius(7, 7, 0, 0);
            head.Cursor = Cursors.SizeAll;
            head.MouseLeftButtonDown += (_, e) =>
            {
                surface.Focus(); moving = node; lastPoint = e.GetPosition(canvas);
                surface.CaptureMouse(); e.Handled = true;
            };
            body.Children.Add(head);
            string label = node.Source ? TitleOf(data.Event) : TitleOf(data.Action);
            var choose = Btn(Docked(null, Icon("down", Soft, 14), Text(label, Fg, 13, true)), "切换类型", () => { });
            choose.Click += (_, _) =>
            {
                if (node.Source) Menu(choose, Enum.GetValues<EventKind>().Select(k =>
                    (TitleOf(k), "", (Action)(() => { data.Event = k; BuildCard(node); history.Changed(); }))).ToArray());
                else Menu(choose, Enum.GetValues<GameAction>().Where(k => k != GameAction.None).Select(k =>
                    (TitleOf(k), "", (Action)(() => { data.Action = k; BuildCard(node); history.Changed(); }))).ToArray());
            };
            choose.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            choose.Background = B("#363D48");
            body.Children.Add(choose.Margin(14, 11, 14, 10));
            UIElement Field(string name, UIElement field) => Docked(Text(name, Soft, 11.5).Margin(0, 0, 10), null, field);
            var parameter = new TextBox { Height = 27 };
            UIElement options;
            if (node.Source && data.Event == EventKind.KeyPress)
            {
                parameter.Text = data.Key;
                parameter.IsReadOnly = true;
                parameter.Cursor = Cursors.Hand;
                parameter.ToolTip = "单击后按下要监听的键";
                parameter.GotKeyboardFocus += (_, _) => parameter.SelectAll();
                parameter.PreviewKeyDown += (_, e) =>
                {
                    if (e.Key is Key.Tab or Key.Escape) return;
                    data.Key = parameter.Text = (e.Key == Key.System ? e.SystemKey : e.Key).ToString();
                    history.Changed();
                    surface.Focus(); e.Handled = true;
                };
                options = Field("监听键", parameter);
            }
            else if (node.Source && data.Event == EventKind.Timer)
            {
                parameter.Text = data.Interval.ToString("G", CultureInfo.InvariantCulture);
                parameter.TextChanged += (_, _) =>
                {
                    data.Interval = float.TryParse(parameter.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture,
                        out float t) && float.IsFinite(t) ? t : 0;
                    history.Changed(parameter);
                };
                options = Field("间隔（秒）", parameter);
            }
            else if (!node.Source && data.Action.UsesTarget())
            {
                parameter.Text = data.Target;
                parameter.ToolTip = "填写场景对象名，留空作用于自身";
                parameter.TextChanged += (_, _) => { data.Target = parameter.Text; ShowHint(node); history.Changed(parameter); };
                var select = Tool("target", "从场景选择目标，留空为自身", () => PickTarget(parameter), 25);
                select.Padding = new(2);
                options = Field("目标", Docked(null, select, parameter));
            }
            else
            {
                var description = node.Source
                    ? data.Event == EventKind.Start ? "对象首次启用时触发" : "需要碰撞体组件"
                    : data.Action == GameAction.AddScore ? "游戏得分增加 1 分" : "作用于当前游戏";
                options = Text(description, Soft, 11.5).Margin(0, 5);
            }
            body.Children.Add(((FrameworkElement)options).Margin(14, 0));
            if (node == selectedNode) ShowHint(node);
        }

        void ShowHint(Node node)
        {
            var rule = node.Data;
            var target = string.IsNullOrWhiteSpace(rule.Target) ? owner : scene.Objects.FirstOrDefault(o => o.Name == rule.Target);
            string? hint = node.Source ? rule.Event switch
            {
                EventKind.Trigger or EventKind.Collision when owner.Get<ColliderComponent>() == null => "请在当前对象上添加碰撞体",
                EventKind.KeyPress => "单击输入框后按下要监听的按键",
                _ => null
            } : rule.Action switch
            {
                var action when action.UsesTarget() && target == null => "当前场景没有这个目标对象",
                var action when action.IsVideo() && target?.Get<VideoPlayerComponent>() == null => "请为目标对象添加视频播放器",
                GameAction.ToggleObject when target?.Source == World.Camera => "主摄像机始终启用，请选择其他对象",
                GameAction.PlaySound when target?.Get<AudioSourceComponent>() == null => "请为目标对象添加音频源",
                GameAction.Jump when target?.Get<RigidBodyComponent>() == null => "跳跃需要目标对象带有刚体",
                _ => null
            };
            status.Text = hint ?? "按 Delete 删除当前节点及连线    Ctrl+D 复制节点";
        }

        void PickTarget(TextBox field)
        {
            var popup = new Popup { PlacementTarget = field, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true };
            var filter = new TextBox();
            var entries = new StackPanel();
            void Fill()
            {
                entries.Children.Clear();
                foreach (string name in scene.Objects.Select(o => o.Name).Distinct().Prepend(""))
                {
                    if (!name.Contains(filter.Text.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                    var item = Btn(name == "" ? "自身" : name, name, () => { field.Text = name; popup.IsOpen = false; });
                    item.HorizontalContentAlignment = HorizontalAlignment.Left;
                    entries.Children.Add(item);
                }
            }
            filter.TextChanged += (_, _) => Fill(); Fill();
            var panel = Below(Search(filter, "搜索对象").Margin(6, 6), Scroll(entries));
            panel.Width = 224; panel.Height = 236;
            popup.Child = Box(panel, "#252A32", corner: 4);
            popup.Opened += (_, _) => filter.Focus();
            popup.IsOpen = true;
        }

        static PathGeometry Curve(Point source, Point sink)
        {
            double d = Math.Clamp(Math.Abs(sink.X - source.X) * .52, 62, 270);
            var segment = new BezierSegment(new(source.X + d, source.Y), new(sink.X - d, sink.Y), sink, true);
            return new PathGeometry([new PathFigure(source, [segment], false)]);
        }

        static void Route(Edge edge)
        {
            var a = edge.Source.Socket; var b = edge.Sink.Socket;
            edge.Underlay.Data = edge.Stroke.Data = Curve(a, b);
            Canvas.SetLeft(edge.Badge, (a.X + b.X) * .5 - 14);
            Canvas.SetTop(edge.Badge, (a.Y + b.Y) * .5 - 11.5);
        }

        void Place(Node node, Point p)
        {
            node.Position = p;
            Canvas.SetLeft(node.Root, p.X);
            Canvas.SetTop(node.Root, p.Y);
            foreach (var edge in edges)
                if (edge.Source == node || edge.Sink == node) Route(edge);
        }

        void Connect(Node a, Node b, bool enabled = true, bool loaded = false)
        {
            if (a.Source == b.Source) { status.Text = "请把事件连接到动作"; return; }
            if (b.Source) (a, b) = (b, a);
            if (!loaded && edges.Any(edge => edge.Source == a && edge.Sink == b))
            {
                status.Text = "这两个节点已经连接";
                return;
            }
            var edge = new Edge(a, b, enabled);
            edges.Add(edge);
            void Toggle()
            {
                edge.Enabled = !edge.Enabled;
                HighlightSelection(null, edge);
                history.Changed();
            }
            edge.Underlay.MouseDown += (_, e) =>
            {
                HighlightSelection(null, edge);
                if (e.ChangedButton == MouseButton.Right)
                    Menu(null, (edge.Enabled ? "停用连接" : "启用连接", "", Toggle),
                        ("删除连接", "Delete", DeleteSelection));
                e.Handled = true;
            };
            edge.Badge.Click += (_, _) => Toggle();
            edge.Badge.PreviewMouseRightButtonUp += (_, e) =>
            {
                HighlightSelection(null, edge);
                Menu(null, ("删除连接", "Delete", DeleteSelection));
                e.Handled = true;
            };
            links.Children.Add(edge.Underlay); links.Children.Add(edge.Stroke); links.Children.Add(edge.Badge);
            Route(edge);
            if (!loaded) { HighlightSelection(null, edge); history.Changed(); }
        }

        void HighlightSelection(Node? node, Edge? edge)
        {
            selectedNode = node; selectedEdge = edge;
            foreach (var card in nodes)
                card.Card.BorderBrush = B(card == node ? "#FFCB89" : card.Source ? "#426077" : "#745133");
            if (node != null) Panel.SetZIndex(node.Root, ++sequence);
            foreach (var link in edges)
            {
                bool active = link == edge;
                if (link.Appearance == (active, link.Enabled)) continue;
                link.Appearance = (active, link.Enabled);
                link.Stroke.Stroke = B(active ? "#FFE4A7" : link.Enabled ? "#73C7DA" : "#687380");
                link.Stroke.StrokeDashArray = link.Enabled ? null : new([4, 3]);
                link.Stroke.StrokeThickness = active ? 3.5 : 2.6;
                link.Badge.Content = Icon(link.Enabled ? "play" : "pause", link.Enabled ? Blue : Muted, 13);
                link.Badge.Background = B(active ? "#705231" : "#323945");
                link.Badge.ToolTip = link.Enabled ? "单击停用，右键删除" : "单击启用，右键删除";
            }
            count.Text = $"{nodes.Count} 个节点    ·    {edges.Count} 条连接";
            if (node != null) ShowHint(node);
            else status.Text = edge != null ? $"{TitleOf(edge.Source.Data.Event)}  →  {TitleOf(edge.Sink.Data.Action)}     Delete 断开连接"
                : "从蓝色圆点拖到橙色圆点。蓝图保留独立节点，运行时只执行已启用的连接。";
        }

        void DeleteSelection()
        {
            foreach (var link in edges.Where(e => e == selectedEdge || e.Source == selectedNode || e.Sink == selectedNode).ToArray())
            {
                links.Children.Remove(link.Stroke); links.Children.Remove(link.Underlay); links.Children.Remove(link.Badge);
                edges.Remove(link);
            }
            if (selectedNode != null)
            {
                nodes.Remove(selectedNode);
                canvas.Children.Remove(selectedNode.Root);
            }
            HighlightSelection(null, null);
            history.Changed();
        }

        void DuplicateNode()
        {
            if (selectedNode is not { } n) return;
            Add(n.Source, new Point(n.Position.X + 30, n.Position.Y + CardHeight + 18), (VisualLogicComponent)n.Data.Clone());
            Fit();
        }

        void ArrangeNodes()
        {
            int left = 0, right = 0;
            foreach (var node in nodes)
                Place(node, new Point(node.Source ? 0 : 452, (node.Source ? left++ : right++) * (CardHeight + 38)));
            history.Changed();
            Fit();
        }

        void SetView(Matrix m)
        {
            transform.Matrix = m;
            zoom.Text = $"{m.M11 * 100:0}%";
        }

        void Fit()
        {
            if (nodes.Count == 0) { SetView(Matrix.Identity); return; }
            double x = nodes.Min(n => n.Position.X), y = nodes.Min(n => n.Position.Y);
            double w = nodes.Max(n => n.Position.X) + CardWidth - x;
            double h = nodes.Max(n => n.Position.Y) + CardHeight - y;
            double s = Math.Clamp(Math.Min((surface.ActualWidth - 88) / w, (surface.ActualHeight - 80) / h), .08, 1.15);
            SetView(new Matrix(s, 0, 0, s, (surface.ActualWidth - w * s) / 2 - x * s,
                (surface.ActualHeight - h * s) / 2 - y * s));
        }

        void CanvasDown(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource != surface && e.OriginalSource != canvas && e.ChangedButton != MouseButton.Middle) return;
            surface.Focus();
            HighlightSelection(null, null);
            if (e.ChangedButton == MouseButton.Right)
            {
                var p = e.GetPosition(canvas);
                Menu(null, ("添加事件", "", () => Add(true, p)), ("添加动作", "", () => Add(false, p)),
                    ("整理节点", "", ArrangeNodes), ("适配画布", "F", Fit));
                e.Handled = true;
                return;
            }
            lastPoint = e.GetPosition(surface);
            panning = true; surface.Cursor = Cursors.SizeAll;
            surface.CaptureMouse(); e.Handled = true;
        }

        Node? WireTarget(Point point) => nodes.Where(n => n.Source != wiring?.Source &&
            new Rect(n.Position, new Size(CardWidth, CardHeight)).Contains(point))
            .MaxBy(n => Panel.GetZIndex(n.Root));

        void CanvasMove(object sender, MouseEventArgs e)
        {
            if (!surface.IsMouseCaptured) return;
            var point = e.GetPosition(canvas);
            if (moving != null)
            {
                Place(moving, moving.Position + (point - lastPoint));
                lastPoint = point;
            }
            else if (wiring != null)
            {
                var drop = WireTarget(point);
                var end = drop?.Socket ?? point;
                ghost.Data = wiring.Source ? Curve(wiring.Socket, end) : Curve(end, wiring.Socket);
                ghost.Stroke = B(drop == null ? "#D4DAE1" : "#99E0BF");
                status.Text = drop == null ? "拖到另一种节点上连接，按 Esc 取消" : "松开鼠标建立连接";
            }
            else if (panning)
            {
                var at = e.GetPosition(surface);
                var matrix = transform.Matrix;
                matrix.Translate(at.X - lastPoint.X, at.Y - lastPoint.Y);
                SetView(matrix); lastPoint = at;
            }
        }

        void StopGesture()
        {
            if (moving != null) history.Changed();
            moving = wiring = null;
            ghost.Data = null;
            panning = false;
            surface.Cursor = null;
            if (surface.IsMouseCaptured) surface.ReleaseMouseCapture();
        }

        void CanvasUp(object sender, MouseButtonEventArgs e)
        {
            if (!surface.IsMouseCaptured) return;
            if (wiring != null)
            {
                if (WireTarget(e.GetPosition(canvas)) is { } target) Connect(wiring, target);
                else status.Text = "未建立连接，请将事件拖到动作节点上";
            }
            StopGesture();
            e.Handled = true;
        }

        void KeyCommand(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                if (surface.IsMouseCaptured) StopGesture();
                else if (Keyboard.FocusedElement is TextBox) surface.Focus();
                else HighlightSelection(null, null);
                e.Handled = true;
                return;
            }
            if (surface.IsMouseCaptured) return;
            if (Keyboard.FocusedElement is TextBox) return;
            switch (e.Key)
            {
                case Key.Delete: DeleteSelection(); break;
                case Key.F: Fit(); break;
                case Key.D when Keyboard.Modifiers == ModifierKeys.Control: DuplicateNode(); break;
                default: return;
            }
            e.Handled = true;
        }

        public static void Check()
        {
            var scene = World.Create(false);
            var owner = scene.Objects[^1];
            var existing = owner.Add(new RotateComponent());
            var graph = new LogicGraph(owner, scene);
            try
            {
                var trigger = graph.nodes[0]; var action = graph.nodes[1];
                var timer = graph.Add(true); timer.Data.Event = EventKind.Timer; timer.Data.Interval = .5f;
                var sound = graph.Add(false); sound.Data.Action = GameAction.PlaySound;
                graph.Place(timer, new Point(22.5, 316));
                graph.Connect(trigger, action);
                graph.Connect(timer, action);
                graph.Connect(timer, sound, false);
                graph.Connect(action, timer);
                var rules = graph.Capture().Compile();
                if (rules.Count != 3 || rules[2].Enabled) throw new InvalidOperationException("Logic graph export");
                ApplyRules(owner, rules);
                if (owner.Components[0] != existing || owner.Components.Count != 4) throw new InvalidOperationException("Logic graph component order");
                if (PlaySession.Current == null)
                {
                    using var play = new PlaySession(scene.Clone());
                    play.Start();
                    CuiGuang.Input.Sample(["F"]); play.Step(.01f);
                    CuiGuang.Input.Sample([]);
                    for (int i = 0; i < 5; i++) play.Step(.1f);
                    if (play.Score != 2) throw new InvalidOperationException("Logic graph runtime");
                }
                var copy = new LogicGraph(owner, scene);
                try
                {
                    using var page = copy.Page();
                    if (copy.nodes.Count != 4 || copy.edges.Count != 3 || copy.edges[1].Source != copy.edges[2].Source ||
                        copy.edges[1].Source.Position != timer.Position) throw new InvalidOperationException("Logic graph layout");
                    copy.HighlightSelection(null, copy.edges[0]); copy.DeleteSelection();
                    if (!page.Dirty()) throw new InvalidOperationException("Logic graph dirty");
                    page.Undo!();
                    if (page.Dirty() || copy.edges.Count != 3) throw new InvalidOperationException("Logic graph undo");
                    page.Redo!();
                    if (!page.Dirty() || copy.edges.Count != 2) throw new InvalidOperationException("Logic graph redo");
                    copy.HighlightSelection(copy.edges[1].Sink, null); copy.DeleteSelection();
                    var remaining = copy.Capture().Compile();
                    if (remaining.Count != 1 || remaining[0].Interval != .5f)
                        throw new InvalidOperationException("Logic graph disconnect");
                    ApplyRules(owner, remaining);
                    if (owner.Components.Count != 2) throw new InvalidOperationException("Logic graph deletion");
                }
                finally { copy.StopGesture(); }
            }
            finally { graph.StopGesture(); }
        }
    }

    void CheckLogicGraph() => LogicGraph.Check();
}
