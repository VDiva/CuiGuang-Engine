using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using CuiGuang.Core;
using CuiGuang.PlayKit;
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
            new LogicGraph(owner, scene) { DebugProjectRoot = ProjectRoot }.Page(asset =>
            {
                var rules = asset.Compile();
                Remember();
                SceneAssetApplication.ApplyRules(owner, rules);
                RefreshAll();
                Log($"已应用逻辑图  ·  {owner.Name}  ·  {rules.Count} 条连接");
            }));
    }

    sealed partial class LogicGraph : UserControl
    {
        const double CardWidth = 236, CardHeight = 126;
        const string EventTint = "#FFA1A1", ActionTint = "#8BCBFF";
        readonly Scene scene;
        readonly GameObject owner;
        readonly Grid surface = new() { ClipToBounds = true, Focusable = true };
        readonly Canvas canvas = new();
        readonly Canvas links = new();
        readonly MatrixTransform transform = new();
        readonly DrawingBrush paper = GraphPaper.Create();
        readonly TextBlock status = Text("", Soft, 11.5), count = Text("", Soft, 11.5), zoom = Text("", Fg, 11);
        readonly List<Node> nodes = [];
        readonly List<Edge> edges = [];
        Node? selectedNode, wiring, moving;
        FlowPort wirePort;
        Edge? selectedEdge;
        Point lastPoint;
        bool panning, manualView;
        MouseButton panButton;
        Point gestureOrigin;
        readonly NodePicker library;
        readonly Border libraryPane;
        readonly Button toggleLibrary;
        bool? showLibrary;
        int sequence;
        readonly WirePath ghost = new()
        {
            Stroke = B("#E7DBAF"), StrokeThickness = 2.5, StrokeDashArray = new([4, 3]), IsHitTestVisible = false
        };
        readonly LogicHistory history = new();

        sealed class Node(bool source, VisualLogicComponent data)
        {
            public bool Breakpoint;
            public readonly bool Source = source;
            public readonly VisualLogicComponent Data = data;
            public readonly Grid Root = new() { Width = CardWidth, Height = CardHeight };
            public readonly Border Card = new()
            {
                Background = B(Bg), BorderThickness = new(1), CornerRadius = new(6), Margin = new(9, 0, 9, 0)
            };
            public readonly StackPanel Body = new();
            public FlowNode? Flow;
            public bool Collapsed;
            public readonly Dictionary<FlowPort, Border> Ports = [];
            public Point Position;
            public Point LocalSocket(FlowPort port)
            {
                var side=Ports.Keys.Where(p=>p.Out==port.Out).ToArray();
                int index=Array.IndexOf(side,port);
                double y = side.Length<2 ? Root.Height/2 : Collapsed ? 11+36d*index/(side.Length-1)
                    : side.Length==3 ? 45+32*index : (index==0 ? 55 : 101);
                return new(port.Out ? CardWidth-9 : 9,y);
            }
            public Point Socket(FlowPort port) => Position+(Vector)LocalSocket(port);
        }

        sealed class Edge(Node source, Node sink, bool enabled)
        {
            public readonly Node Source = source, Sink = sink;
            public FlowPort Output, Input;
            public bool Enabled = enabled;
            public (bool Active, bool Enabled, bool Executing)? Appearance;
            public readonly WirePath Underlay = new() { Stroke = B("#3012161C"), StrokeThickness = 13, Cursor = Cursors.Hand };
            public readonly WirePath Stroke = new() { StrokeThickness = 2.6, IsHitTestVisible = false };
            public readonly Button Badge = new() { Width = 28, Height = 23, Padding = new(2), Background = B(Header) };
        }

        public LogicGraph(GameObject owner, Scene scene, BlueprintAsset? asset = null)
        {
            this.owner = owner; this.scene = scene;
            Background = B(Bg); FontFamily = new FontFamily("Microsoft YaHei UI"); FontSize = 12.5;
            var add = Btn(Caption("plus", "添加节点"), "搜索事件和动作    Tab", () => { });
            add.Background = B(FocusBlue);
            add.Click += (_, _) => OpenPicker(null, null, add);
            var top = Row(Caption("tree", "事件图", Accent), Line(), add,
                Tool("trash", "删除节点或连接    Delete", DeleteSelection),
                Tool("tree", "按执行与数据依赖自动整理节点", ArrangeNodes),
                Btn("开门示例", "在现有节点下方插入钥匙分支，可按 Ctrl+Z 撤销", InsertDoorExample),
                Btn("导入函数", "从另一份 .cgbp 复制函数及其依赖节点，可撤销", ImportFunctions), Line(),
                Tool("frame", "显示全部    F", Fit),
                Btn(zoom, "恢复到 100% 缩放", () => ZoomAt(new(surface.ActualWidth/2, surface.ActualHeight/2), 1), 54));
            toggleLibrary = Btn(Caption("list", "节点库"), "显示或隐藏节点库    Ctrl+F 搜索", () =>
                ShowLibrary(libraryPane!.Visibility != Visibility.Visible));
            var heading = Box(Docked(top, toggleLibrary,
                Text("拖动圆点连线   ·   拖到空白处创建并连接   ·   右键平移或搜索", Muted, 11.5).Margin(12)).Margin(10), Bg, 36);
            var bottom = Box(Docked(count.Margin(12), null, status.Margin(10)), Bg, 27);
            var panel = new DockPanel();
            DockPanel.SetDock(bottom, Dock.Bottom);
            DockPanel.SetDock(heading, Dock.Top);
            panel.Children.Add(bottom); panel.Children.Add(heading);
            var debugStrip = DebugStrip();
            DockPanel.SetDock(debugStrip,Dock.Top); panel.Children.Add(debugStrip);
            // Switching back to the game removes the page from the visual tree.
            // The live connection must keep listening until the document closes.
            Unloaded += (_,_) => { if (connection == null) StopDebug(); };
            library = new NodePicker(Choices(null), () => surface.Focus());
            libraryPane = Box(Below(Box(Caption("list","节点库",Accent).Margin(10), Header, 32), library));
            libraryPane.Width = 238;
            libraryPane.BorderThickness = new(4, 0, 0, 0);
            libraryPane.BorderBrush = B(Kit.Edge);
            DockPanel.SetDock(libraryPane, Dock.Right);
            panel.Children.Add(libraryPane);
            SizeChanged += (_, _) => LayoutLibrary();
            surface.Background = paper;
            canvas.RenderTransform = transform;
            canvas.Children.Add(links);
            canvas.Children.Add(ghost);
            surface.Children.Add(canvas); panel.Children.Add(surface);
            Content = panel;
            surface.MouseDown += CanvasDown;
            surface.SizeChanged += (_, e) =>
            {
                if (!manualView) Fit();
                else
                {
                    var m = transform.Matrix;
                    m.Translate((e.NewSize.Width - e.PreviousSize.Width) / 2, (e.NewSize.Height - e.PreviousSize.Height) / 2);
                    SetView(m);
                }
            };
            surface.MouseMove += CanvasMove;
            surface.MouseUp += CanvasUp;
            surface.LostMouseCapture += (_, _) => { if (!surface.IsMouseCaptured) StopGesture(); };
            surface.MouseWheel += (_, e) =>
            {
                if (moving != null) return;
                ZoomAt(e.GetPosition(surface), transform.Matrix.M11 * Math.Pow(1.15, e.Delta / 120d));
                e.Handled = true;
            };
            PreviewKeyDown += KeyCommand;
            if (asset == null) LoadRules();
            else Restore(asset);
            history.Start(Capture, snapshot => Restore((BlueprintAsset)snapshot));
            Loaded += (_, _) => { if (!manualView) Fit(); surface.Focus(); };
        }

        void LayoutLibrary()
        {
            bool open = (showLibrary ?? ActualWidth >= 900) && ActualWidth >= 600;
            libraryPane.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            Highlight(toggleLibrary, open);
        }

        void ShowLibrary(bool open)
        {
            if (open && ActualWidth < 600) { OpenPicker(null); return; }
            showLibrary = open;
            LayoutLibrary();
            if (open) library.FocusSearch(); else surface.Focus();
        }

        IEnumerable<NodePicker.Item> Choices(Point? point, Node? wire = null, FlowPort? port=null)
        {
            var start=port ?? new FlowPort(FlowPin.Exec,FlowType.Exec,wire?.Source==true);
            bool Can(bool source,FlowOp? op,GameAction action) =>
                wire==null || BlueprintAsset.Ports(source,op,action).Any(p=>Match(start,p));
            if (Can(true,null,GameAction.None))
                foreach (var kind in Enum.GetValues<EventKind>())
                    yield return new("触发事件", TitleOf(kind), kind.ToString(), () => Icon("clock", EventTint),
                        () => Insert(true, new() { Event = kind }, point, wire,start));
            foreach (var op in Enum.GetValues<FlowOp>().Where(op=>Can(false,op,GameAction.None)))
                yield return new(GroupOf(op),TitleOf(op),op.ToString(),()=>Icon(FlowIcon(op),FlowTint(op)),
                    ()=>Insert(false,new(){Action=GameAction.None}, point,wire,start,NewFlow(op)));
            foreach (var action in Enum.GetValues<GameAction>().Where(a => a != GameAction.None && Can(false,null,a)))
                yield return new("执行动作", TitleOf(action), action.ToString(), () => Icon("play", ActionTint),
                    () => Insert(false, new() { Action = action }, point, wire,start));
        }

        void OpenPicker(Point? point, Node? wire = null, FrameworkElement? anchor = null) =>
            NodePicker.Open(anchor ?? surface, Choices(point, wire,wirePort), wire == null ? "添加节点" :
                "连接"+TypeName(wirePort.Type)+"引脚", anchor != null ? PlacementMode.Bottom :
                point == null ? PlacementMode.Center : PlacementMode.MousePoint);

        void Insert(bool source, VisualLogicComponent rule, Point? point, Node? wire, FlowPort start,FlowNode? flow=null)
        {
            if (wire != null && !nodes.Contains(wire)) return;
            if (point is Point p && wire != null)
                point = new Point(p.X - (start.Out ? 9 : CardWidth-9), p.Y - CardHeight / 2);
            var node = Add(source, point, rule, record: wire == null,flow:flow);
            if (wire != null) LinkPorts(wire,start,node,node.Ports.Keys.First(end=>Match(start,end)));
            surface.Focus();
        }

        public EditorPage Page(Action<BlueprintAsset>? apply = null) =>
            history.Page(this, (asset, path) =>
            {
                if (path.Length != 0) asset.Save(path);
                else
                {
                    if (!((BlueprintAsset)asset).UsesFlow && nodes.Any(n => !edges.Any(e => e.Source == n || e.Sink == n)))
                        throw new InvalidOperationException("场景仅存储连线。请连接或删除独立节点，或另存为蓝图资源来保留全部节点。");
                    apply!((BlueprintAsset)asset);
                }
            }, () => { closed = true; discovery?.Cancel(); StopDebug(); StopGesture(); });

        BlueprintAsset Capture()
        {
            var ids = nodes.Select((n, i) => (n, i)).ToDictionary(p => p.n, p => p.i);
            return new BlueprintAsset
            {
                Nodes = nodes.Select(n => new BlueprintNode(n.Source, n.Position.X, n.Position.Y, n.Data) { Flow=n.Flow,Collapsed=n.Collapsed }).ToList(),
                Edges = edges.Select(e => new BlueprintEdge(ids[e.Source], ids[e.Sink], e.Enabled) { Output=e.Output.Pin,Input=e.Input.Pin }).ToList()
            };
        }

        void Restore(BlueprintAsset asset)
        {
            StopDebug();
            StopGesture();
            foreach (var n in nodes) canvas.Children.Remove(n.Root);
            links.Children.Clear();
            nodes.Clear(); edges.Clear();
            AppendGraph(asset,0);
            HighlightSelection(null, null);
        }

        void LoadRules()
        {
            var saved = new Dictionary<(bool source, int id), Node>();
            var restored=new HashSet<string>(StringComparer.Ordinal);
            foreach (var rule in owner.Components.OfType<VisualLogicComponent>())
            {
                if (rule.FlowRoot!=null)
                {
                    if (restored.Add(rule.GraphLayout)) AppendGraph(BlueprintAsset.DecodeFlow(rule.GraphLayout),0);
                    continue;
                }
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
                    var node = Add(source, at, dataCopy,collapsed:(source ? pos?.FoldSource : pos?.FoldSink) ?? false);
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

        Node Add(bool source, Point? at = null, VisualLogicComponent? rule = null, bool record = true,
            FlowNode? flow=null,bool collapsed=false)
        {
            var node = new Node(source, rule ?? new VisualLogicComponent { Action = GameAction.AddScore }) { Flow=flow,Collapsed=collapsed };
            int i = nodes.Count(n => n.Source == source);
            var pos = at ?? new Point(source ? 0 : 452, i * (CardHeight + 38));
            if (at == null)
                while (nodes.Any(n => Math.Abs(n.Position.X - pos.X) < CardWidth && Math.Abs(n.Position.Y - pos.Y) < CardHeight))
                    pos.Y += CardHeight + 38;
            nodes.Add(node);
            node.Card.Child = node.Body;
            node.Root.PreviewMouseLeftButtonDown += (_, _) => HighlightSelection(node, null);
            node.Root.AddHandler(MouseRightButtonUpEvent, new MouseButtonEventHandler((_, e) =>
            {
                if (Keyboard.FocusedElement is TextBox) return;
                NodeMenu(node);
                e.Handled = true;
            }));
            node.Root.Children.Add(node.Card);
            canvas.Children.Add(node.Root);
            BuildCard(node);
            Place(node, pos);
            if (IsLoaded) HighlightSelection(node, null);
            if (IsLoaded && at == null) Fit();
            if (record) GraphChanged();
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
            Menu(null, (node.Breakpoint ? "移除断点" : "添加断点", "F9", ToggleBreakpoint),
                (node.Collapsed ? "展开节点" : "折叠节点","",()=>ToggleFold(node)),
                ("复制节点", "Ctrl+D", DuplicateNode), ("删除节点及其连线", "Delete", DeleteSelection));
        }

        void BuildCard(Node node)
        {
            var data = node.Data;
            var body = node.Body;
            body.Children.Clear();
            BuildPorts(node);
            var optionsButton = Tool("more", "节点选项", () => NodeMenu(node), 27);
            optionsButton.Cursor = Cursors.Hand;
            optionsButton.Padding = new(3);
            string title=node.Collapsed || node.Flow!=null ? NodeTitle(node) : node.Source ? "触发事件" : "执行动作";
            var head = Box(Docked(Caption(node.Flow is {} op ? FlowIcon(op.Op) : node.Source ? "clock" : "play",
                (node.Breakpoint ? "●  " : "") + title, NodeTint(node)).Margin(13), optionsButton.Margin(7), new Grid()),
                node.Breakpoint ? "#AA3232" : node.Flow is {} f ? FlowHeader(f.Op) : node.Source ? "#612930" : "#20486B", node.Collapsed ? 56 : 33);
            head.CornerRadius = new CornerRadius(5, 5, 0, 0);
            head.Cursor = Cursors.SizeAll;
            head.MouseLeftButtonDown += (_, e) =>
            {
                if (e.ClickCount==2) { ToggleFold(node); e.Handled=true; return; }
                surface.Focus(); moving = node; lastPoint = e.GetPosition(canvas);
                surface.CaptureMouse(); e.Handled = true;
            };
            body.Children.Add(head);
            if(node.Collapsed) return;
            if(node.Flow is {} spec) { BuildFlowBody(node,spec); return; }
            string label = node.Source ? TitleOf(data.Event) : TitleOf(data.Action);
            var choose = Btn(Docked(null, Icon("down", Soft, 14), Text(label, Fg, 13, true)), "切换类型", () => { });
            choose.Click += (_, _) =>
            {
                if (node.Source) Menu(choose, Enum.GetValues<EventKind>().Select(k =>
                    (TitleOf(k), "", (Action)(() => { data.Event = k; BuildCard(node); GraphChanged(); }))).ToArray());
                else Menu(choose, Enum.GetValues<GameAction>().Where(k => k != GameAction.None).Select(k =>
                    (TitleOf(k), "", (Action)(() =>
                    {
                        if(!k.UsesTarget() && edges.Any(e=>e.Sink==node && e.Input.Pin==FlowPin.Target))
                        { status.Text="请先断开对象引脚。"; return; }
                        data.Action = k; BuildCard(node); GraphChanged();
                    }))).ToArray());
            };
            choose.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            choose.Background = B("#393939");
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
                    GraphChanged();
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
                    GraphChanged(parameter);
                };
                options = Field("间隔（秒）", parameter);
            }
            else if (!node.Source && data.Action.UsesTarget())
            {
                parameter.Text = data.Target;
                parameter.ToolTip = "填写场景对象名，留空作用于自身";
                parameter.TextChanged += (_, _) => { data.Target = parameter.Text; ShowHint(node); GraphChanged(parameter); };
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
            if(node.Flow is {} flow) { status.Text=FlowHint(flow.Op); return; }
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
            popup.Child = Box(panel, Bg, corner: 4);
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
            var a = edge.Source.Socket(edge.Output); var b = edge.Sink.Socket(edge.Input);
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

        void Connect(Node a, Node b, bool enabled = true, bool loaded = false,FlowPin output=FlowPin.Exec,FlowPin input=FlowPin.Exec)
        {
            if (b.Source) (a, b) = (b, a);
            var from=a.Ports.Keys.SingleOrDefault(p=>p.Out && p.Pin==output);
            var to=b.Ports.Keys.SingleOrDefault(p=>!p.Out && p.Pin==input);
            if (a==b || !from.Out || !b.Ports.ContainsKey(to) || !Match(from,to))
            { status.Text="请连接类型相同的输入和输出引脚。"; return; }
            if (!loaded && edges.Any(edge => edge.Source == a && edge.Sink == b && edge.Output==from && edge.Input==to))
            {
                status.Text = "这两个节点已经连接";
                return;
            }
            if (!loaded && to.Type!=FlowType.Exec && edges.Any(e=>e.Enabled && e.Sink==b && e.Input==to))
            { status.Text="该数据引脚已连接，请先停用或移除原连线。"; return; }
            var edge = new Edge(a, b, enabled){Output=from,Input=to};
            edges.Add(edge);
            void Toggle()
            {
                if (!edge.Enabled && to.Type!=FlowType.Exec && edges.Any(e=>e.Enabled && e.Sink==b && e.Input==to))
                { status.Text="该输入已连接其他数据。"; return; }
                edge.Enabled = !edge.Enabled;
                HighlightSelection(null, edge);
                GraphChanged();
            }
            edge.Underlay.MouseDown += (_, e) =>
            {
                surface.Focus();
                HighlightSelection(null, edge);
                if (e.ChangedButton == MouseButton.Left && Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
                    DeleteSelection();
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
            if (!loaded) { HighlightSelection(null, edge); GraphChanged(); }
        }

        void HighlightSelection(Node? node, Edge? edge)
        {
            selectedNode = node; selectedEdge = edge;
            foreach (var card in nodes)
            {
                bool executing = liveNode == card;
                card.Card.BorderBrush = B(executing ? livePaused ? SelectedGold : LiveGreen :
                    card == node ? SelectedGold : card.Flow is {} f ? FlowHeader(f.Op) : card.Source ? "#8F4850" : "#4276A0");
                card.Card.BorderThickness = new(executing ? 3 : card == node ? 2 : 1);
            }
            var connected = new HashSet<(Node,FlowPort)>();
            if (node != null) Panel.SetZIndex(node.Root, ++sequence);
            foreach (var link in edges)
            {
                connected.Add((link.Source,link.Output)); connected.Add((link.Sink,link.Input));
                bool active = link == edge || node != null && (link.Source == node || link.Sink == node);
                bool executing = liveEdge == link;
                if (link.Appearance == (active, link.Enabled, executing)) continue;
                link.Appearance = (active, link.Enabled, executing);
                link.Stroke.Stroke = B(executing ? LiveGreen : active ? SelectedGold : link.Enabled ? PinColor(link.Output.Type) : "#747474");
                link.Stroke.StrokeDashArray = link.Enabled ? null : new([4, 3]);
                link.Stroke.StrokeThickness = executing ? 5 : active ? 3.5 : 2.6;
                link.Badge.Content = Icon(link.Enabled ? "play" : "pause", link.Enabled ? "#85E59A" : Muted, 13);
                link.Badge.Background = B(executing ? "#204E3D" : active ? "#705231" : "#383838");
                link.Badge.ToolTip = link.Enabled ? "单击停用，右键删除" : "单击启用，右键删除";
            }
            foreach (var card in nodes)
                foreach (var (port,element) in card.Ports)
                    element.Background = connected.Contains((card,port)) ? element.BorderBrush : B(Dark);
            count.Text = $"{nodes.Count} 个节点    /    {edges.Count(e => e.Enabled)} 条启用    /    {edges.Count} 条连接";
            if (node != null) ShowHint(node);
            else status.Text = edge != null ? $"{NodeTitle(edge.Source)}  →  {NodeTitle(edge.Sink)}    ·    {TypeName(edge.Output.Type)}    Delete 断开连接"
                : "单击连线按钮启用或停用    ·    Alt + 单击断线    ·    F 显示全部";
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
            GraphChanged();
        }

        void DuplicateNode()
        {
            if (selectedNode is not { } n) return;
            Add(n.Source, new Point(n.Position.X + 30, n.Position.Y + CardHeight + 18), (VisualLogicComponent)n.Data.Clone(),flow:n.Flow,collapsed:n.Collapsed);
            Fit();
        }

        void ArrangeNodes()
        {
            ArrangeByDependencies();
            GraphChanged();
            Fit();
        }

        void SetView(Matrix m)
        {
            transform.Matrix = m;
            GraphPaper.Align(paper, m.M11, m.OffsetX, m.OffsetY);
            zoom.Text = $"{m.M11 * 100:0}%";
        }

        void ZoomAt(Point cursor, double scale)
        {
            manualView = true;
            var m = transform.Matrix;
            double factor = Math.Clamp(scale, .01, 3) / m.M11;
            m.ScaleAt(factor, factor, cursor.X, cursor.Y);
            SetView(m);
        }

        void Fit()
        {
            manualView = false;
            if (nodes.Count == 0) { SetView(Matrix.Identity); return; }
            double x = nodes.Min(n => n.Position.X), y = nodes.Min(n => n.Position.Y);
            double w = nodes.Max(n => n.Position.X) + CardWidth - x;
            double h = nodes.Max(n => n.Position.Y+n.Root.Height) - y;
            double s = Math.Clamp(Math.Min((surface.ActualWidth - 88) / w, (surface.ActualHeight - 80) / h), .01, 1.2);
            SetView(new Matrix(s, 0, 0, s, (surface.ActualWidth - w * s) / 2 - x * s,
                (surface.ActualHeight - h * s) / 2 - y * s));
        }

        void CanvasDown(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource != surface && e.OriginalSource != canvas && e.ChangedButton != MouseButton.Middle) return;
            surface.Focus();
            HighlightSelection(null, null);
            if (surface.IsMouseCaptured) return;
            panButton = e.ChangedButton;
            gestureOrigin = lastPoint = e.GetPosition(surface);
            panning = surface.CaptureMouse();
            e.Handled = true;
        }

        Node? WireTarget(Point point) => nodes.Where(n => n != wiring && n.Ports.Keys.Any(p=>Match(wirePort,p)) &&
            new Rect(n.Position, new Size(CardWidth, n.Root.Height)).Contains(point))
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
                var end = drop==null ? point : drop.Socket(ClosestPort(drop,point));
                var start=wiring.Socket(wirePort);
                ghost.Data = wirePort.Out ? Curve(start, end) : Curve(end, start);
                ghost.Stroke = B(drop == null ? PinColor(wirePort.Type) : "#99E0BF");
                status.Text = drop == null ? "拖到空白处创建并连接节点，按 Esc 取消" : "松开鼠标建立连接";
            }
            else if (panning)
            {
                var at = e.GetPosition(surface);
                if (!dragged && (at - gestureOrigin).Length < 4) return;
                dragged = manualView = true;
                surface.Cursor = Cursors.SizeAll;
                var matrix = transform.Matrix;
                matrix.Translate(at.X - lastPoint.X, at.Y - lastPoint.Y);
                SetView(matrix); lastPoint = at;
            }
        }

        bool dragged;
        void StopGesture()
        {
            if (moving != null) GraphChanged();
            moving = wiring = null;
            ghost.Data = null;
            dragged = panning = false;
            surface.Cursor = null;
            if (surface.IsMouseCaptured) surface.ReleaseMouseCapture();
        }

        void CanvasUp(object sender, MouseButtonEventArgs e)
        {
            if (!surface.IsMouseCaptured) return;
            if (e.ChangedButton != (panning ? panButton : MouseButton.Left)) return;
            var p = e.GetPosition(canvas);
            var origin = wiring;
            bool picker = panning && !dragged && panButton == MouseButton.Right;
            if (origin != null)
            {
                if (WireTarget(p) is { } target) LinkPorts(origin,wirePort,target,ClosestPort(target,p));
                else if ((e.GetPosition(surface) - gestureOrigin).Length >= 5 &&
                    new Rect(surface.RenderSize).Contains(e.GetPosition(surface)) &&
                    !nodes.Any(n => new Rect(n.Position, n.Root.RenderSize).Contains(p))) picker = true;
                else status.Text = "已取消连线。";
            }
            StopGesture();
            if (picker) OpenPicker(p, origin);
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
                case Key.F5 when Keyboard.Modifiers==ModifierKeys.Shift: StopDebug(); break;
                case Key.F5: AdvanceDebug(false); break;
                case Key.F9: ToggleBreakpoint(); break;
                case Key.F10: AdvanceDebug(true); break;
                case Key.Delete: DeleteSelection(); break;
                case Key.F when Keyboard.Modifiers == ModifierKeys.Control: ShowLibrary(true); break;
                case Key.Tab when Keyboard.Modifiers == ModifierKeys.None: OpenPicker(null); break;
                case Key.F: Fit(); break;
                case Key.D when Keyboard.Modifiers == ModifierKeys.Control: DuplicateNode(); break;
                default: return;
            }
            e.Handled = true;
        }

        public static void Check()
        {
            CheckFlowCards();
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
                graph.HighlightSelection(timer,null);
                action.Breakpoint = true;
                graph.AdvanceDebug(false);
                graph.AdvanceDebug(false);
                if (graph.sandbox?.Score != 0 || graph.pausedAt != action) throw new InvalidOperationException("蓝图断点未暂停。");
                graph.AdvanceDebug(true);
                if (graph.sandbox?.Score != 1 || graph.trace.Count!=0) throw new InvalidOperationException("蓝图单步执行错误。");
                graph.StopDebug(); action.Breakpoint=false;
                if (rules.Count != 3 || rules[2].Enabled) throw new InvalidOperationException("Logic graph export");
                SceneAssetApplication.ApplyRules(owner, rules);
                if (owner.Components[0] != existing || owner.Components.Count != 4) throw new InvalidOperationException("Logic graph component order");
                if (PlaySession.Current == null)
                {
                    graph.CheckLiveDebug();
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
                    var insert = copy.Choices(new(800, 120), copy.nodes[0]).Single(i => NodePicker.Matches(i, "动作 playSound"));
                    insert.Add();
                    if (copy.nodes.Count != 5 || copy.edges.Count != 4 || copy.nodes[^1].Data.Action != GameAction.PlaySound)
                        throw new InvalidOperationException("Blueprint quick connection");
                    page.Undo!();
                    if (page.Dirty() || copy.nodes.Count != 4 || copy.edges.Count != 3)
                        throw new InvalidOperationException("Undo must remove both new node and connection");
                    copy.ZoomAt(new(50, 60), 2);
                    copy.Fit();
                    if (page.Dirty()) throw new InvalidOperationException("Blueprint navigation changed document");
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
                    SceneAssetApplication.ApplyRules(owner, remaining);
                    if (owner.Components.Count != 2) throw new InvalidOperationException("Logic graph deletion");
                }
                finally { copy.StopGesture(); }
            }
            finally { graph.StopGesture(); }
        }
    }

    void CheckLogicGraph() => LogicGraph.Check();
}
