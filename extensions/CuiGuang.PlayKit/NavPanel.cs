using System.Diagnostics;
using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CuiGuang.Core;
using Microsoft.Win32;

namespace CuiGuang.PlayKit;

/// <summary>Two-level navmesh exercise and read-only inspection of static CGS colliders.</summary>
public sealed class NavPanel : UserControl
{
    readonly record struct Transfer(int From, int To, LinkKind Kind, float Cost);
    sealed record Asset(string Format, bool Sample, WalkFace[] Faces, Transfer[] Transfers, LinkKind[] Disabled,
        int Start, int Finish, int[] Blocked, int[] Terrain, float Cost, bool ShowCrowd);
    Asset saved = null!;
    NavSurface savedMesh = null!;
    bool busy;
    static readonly LinkKind[] Special = [LinkKind.Stair, LinkKind.Jump, LinkKind.Lift];

    static IEnumerable<Transfer> Transfers(NavSurface mesh)
    {
        for (int i = 0; i < mesh.Links.Count; i++)
            foreach (var edge in mesh.Links[i])
                if (edge.Kind != LinkKind.Floor && edge.To > i) yield return new Transfer(i, edge.To, edge.Kind, edge.Cost);
    }
    static Asset Snapshot(Journey map, bool crowd) => new("CuiGuang.Navigation/1", map.Sample, map.Mesh.Faces.ToArray(),
        Transfers(map.Mesh).ToArray(), map.Disabled.Order().ToArray(), map.Start, map.Finish, map.Mesh.Blocked.Order().ToArray(),
        map.Terrain.Order().ToArray(), map.Cost, crowd);
    public static void CreateAsset(string path) => PanelAssets.Write(path, Snapshot(Journey.Demo(), true), false);
    public void SaveAsset(string path)
    {
        if (busy) throw new InvalidOperationException("请等导航面烘焙完成后再保存。");
        var snapshot = Snapshot(board.Data, board.ShowCrowd);
        PanelAssets.Write(path, snapshot, true);
        saved = snapshot; savedMesh = board.Data.Mesh;
    }
    public bool IsDirty
    {
        get
        {
            var current = board.Data;
            return current.Start != saved.Start || current.Finish != saved.Finish || current.Sample != saved.Sample ||
                current.Cost != saved.Cost || board.ShowCrowd != saved.ShowCrowd ||
                !current.Mesh.Blocked.SetEquals(saved.Blocked) || !current.Terrain.SetEquals(saved.Terrain) ||
                !current.Disabled.SetEquals(saved.Disabled) ||
                (savedMesh != current.Mesh && !current.Mesh.Faces.SequenceEqual(saved.Faces)) ||
                !current.ExtraLinks.SequenceEqual(saved.Transfers);
        }
    }
    static Journey Open(Asset data)
    {
        if (data.Format != "CuiGuang.Navigation/1" || data.Faces is not { Length: >= 1 and <= 18000 } ||
            data.Transfers is not { Length: <= 4096 } || data.Disabled == null || data.Blocked == null ||
            data.Terrain == null || data.Cost is < 1 or > 9 || data.Disabled.Any(kind => !Special.Contains(kind)))
            throw new InvalidDataException("导航资源格式或参数无效。");
        var nav = NavSurface.Bake(data.Faces);
        bool Invalid(int i) => (uint)i >= (uint)nav.Nodes.Count;
        if (nav.Nodes.Count != data.Faces.Length || nav.Nodes.Any(n => !float.IsFinite(n.LengthSquared())) ||
            Invalid(data.Start) || Invalid(data.Finish) || data.Blocked.Any(Invalid) || data.Terrain.Any(Invalid) ||
            data.Blocked.Contains(data.Start) || data.Blocked.Contains(data.Finish))
            throw new InvalidDataException("导航面、起终点或障碍索引无效。");
        foreach (var t in data.Transfers)
        {
            if (Invalid(t.From) || Invalid(t.To) || t.From >= t.To || !Special.Contains(t.Kind) ||
                !float.IsFinite(t.Cost) || t.Cost <= 0 || nav.Links[t.From].Any(e => e.To == t.To && e.Kind == t.Kind))
                throw new InvalidDataException("导航链接无效或重复。");
            nav.Links[t.From].Add(new(t.To, t.Cost, t.Kind));
            nav.Links[t.To].Add(new(t.From, t.Cost, t.Kind));
        }
        var map = new Journey { Mesh = nav, Start = data.Start, Finish = data.Finish, Cost = data.Cost, Sample = data.Sample };
        map.Disabled.UnionWith(data.Disabled); map.Terrain.UnionWith(data.Terrain); nav.Blocked.UnionWith(data.Blocked);
        map.Plan();
        return map;
    }

    sealed class Journey
    {
        public NavSurface Mesh = new();
        public readonly HashSet<int> Terrain = [];
        public readonly HashSet<LinkKind> Disabled = [];
        public int Start, Finish;
        public float Cost = 3;
        public int[] Route = [];
        public LinkKind[] Steps = [];
        public float Total;
        public bool Sample;
        public Transfer[] ExtraLinks = [];
        public readonly List<Walker> Crowd = [];
        public void ToggleLink(LinkKind kind)
        {
            if (Start == Finish) return;
            if (Mesh.Links[Start].Any(e => e.To == Finish && e.Kind == kind))
            {
                Mesh.Links[Start].RemoveAll(e => e.To == Finish && e.Kind == kind);
                Mesh.Links[Finish].RemoveAll(e => e.To == Start && e.Kind == kind);
            }
            else
            {
                if (ExtraLinks.Length >= 4096) throw new InvalidOperationException("最多可添加 4096 条特殊链接。");
                Mesh.Join(Start, Finish, kind);
                Disabled.Remove(kind);
            }
        }

        public static Journey Demo()
        {
            var triangles = new List<WalkFace>();
            for (int floor = 0; floor <= 1; floor++)
            for (int z = 0; z < 6; z++)
            for (int x = 0; x < 12; x++)
            {
                if (floor == 1 && x == 6 && z < 5) continue;
                var p = new Vector3(x, 3 * floor, z);
                var q = p + Vector3.UnitZ;
                var r = p + Vector3.UnitX;
                var s = q + Vector3.UnitX;
                triangles.Add(new(p, q, s)); triangles.Add(new(p, s, r));
            }
            var j = new Journey { Mesh = NavSurface.Bake(triangles), Sample = true };
            int At(float x, float y, float z) => j.Mesh.Nearest(new Vector3(x, y, z));
            j.Start = At(.4f, 0, 4.4f); j.Finish = At(11.5f, 3, 1.5f);
            j.Mesh.Join(At(1.3f,0,.7f), At(3.3f,3,.7f), LinkKind.Stair);
            j.Mesh.Join(At(10.3f,0,4.7f), At(10.3f,3,4.7f), LinkKind.Lift, .76f);
            j.Mesh.Join(At(5.7f,3,1.3f), At(7.3f,3,1.7f), LinkKind.Jump, 1.15f);
            for (int i = 0; i < j.Mesh.Nodes.Count; i++)
            {
                var p = j.Mesh.Nodes[i];
                if (p.Y == 0 && p.X is > 4 and < 8 && p.Z is > 2 and < 6) j.Terrain.Add(i);
            }
            j.Plan();
            return j;
        }

        public void Plan()
        {
            ExtraLinks = Transfers(Mesh).ToArray();
            Mesh.Costs.Clear();
            foreach (int i in Terrain) Mesh.Costs[i] = Cost;
            Route = Mesh.Path(Start, Finish, (_, edge) => !Disabled.Contains(edge.Kind));
            Steps = new LinkKind[Math.Max(0, Route.Length - 1)]; Total = 0;
            for (int i = 0; i < Steps.Length; i++)
            {
                int target = Route[i + 1];
                var edge = Mesh.Links[Route[i]].Where(e => e.To == target && !Disabled.Contains(e.Kind)).MinBy(e => e.Cost);
                Steps[i] = edge.Kind;
                Total += edge.Cost * Mesh.Costs.GetValueOrDefault(target, 1);
            }
            Restart();
        }
        public void Restart()
        {
            Crowd.Clear();
            if (Route.Length < 2) return;
            for (int i = 0; i < 6; i++)
                Crowd.Add(new Walker { At = Mesh.Nodes[Start], Delay = i * .36f, Speed = 2.15f + (i % 3) * .36f });
        }
        public void Tick(float dt)
        {
            if (Crowd.Count == 0) return;
            foreach (var w in Crowd)
            {
                if (w.Index >= Steps.Length || (w.Delay -= dt) > 0) continue;
                var from = Mesh.Nodes[Route[w.Index]];
                int next = Route[w.Index + 1];
                var to = Mesh.Nodes[next];
                var kind = Steps[w.Index];
                float speed = w.Speed / MathF.Sqrt(Mesh.Costs.GetValueOrDefault(next, 1));
                if (kind != LinkKind.Floor)
                {
                    w.Progress = Math.Clamp(w.Progress + dt * speed / Math.Max(.01f, Vector3.Distance(from, to)), 0, 1);
                    w.At = Vector3.Lerp(from, to, w.Progress);
                    if (kind == LinkKind.Jump) w.At.Y += 2.7f * w.Progress * (1 - w.Progress);
                    if (w.Progress < 1) continue;
                }
                else
                {
                    Vector3 delta = to - w.At;
                    if (delta.Length() > Math.Max(.015f, dt * speed))
                    {
                        var desired = Vector3.Normalize(delta) * speed;
                        var separated = NavSurface.Avoid(w.At, desired, Crowd.Where(b => b != w && b.Delay <= 0 && b.Index < Steps.Length)
                            .Select(b => b.At), .205f);
                        // Preserve forward progress and restrict steering to the two triangles of this segment.
                        var candidate = w.At + Vector3.Lerp(desired, separated, .46f) * dt;
                        if (Sample && !Contains(Mesh.Faces[Route[w.Index]], candidate) && !Contains(Mesh.Faces[next], candidate))
                            candidate = w.At + desired * dt;
                        w.At = candidate; continue;
                    }
                }
                w.Index++; w.Progress = 0; w.At = to;
            }
            if (Crowd.All(w => w.Index >= Steps.Length)) Restart();
        }
        static bool Contains(WalkFace f, Vector3 p) =>
            Vector3.Cross(f.B - f.A, p - f.A).Y >= -.0001f &&
            Vector3.Cross(f.C - f.B, p - f.B).Y >= -.0001f &&
            Vector3.Cross(f.A - f.C, p - f.C).Y >= -.0001f;
    }
    sealed class Walker
    {
        public Vector3 At;
        public float Speed, Delay, Progress;
        public int Index;
    }

    public static void Check()
    {
        static void Require(bool ok) { if (!ok) throw new InvalidOperationException("跨层导航自检失败"); }
        var demo = Journey.Demo();
        Require(demo.Mesh.Faces.Count == 278 && demo.Route.Length > 1);
        demo.Cost = 1; demo.Plan();
        Require(demo.Steps.Contains(LinkKind.Lift));
        demo.Cost = 3; demo.Plan();
        Require(!demo.Steps.Contains(LinkKind.Lift));
        demo.Disabled.Add(LinkKind.Lift); demo.Plan();
        Require(demo.Steps.Contains(LinkKind.Stair) && demo.Steps.Contains(LinkKind.Jump));
        var first = demo.Crowd[0];
        for (int i = 0; i < 900; i++) demo.Tick(1f / 30);
        Require(first.Index == demo.Steps.Length);
        demo.Disabled.Add(LinkKind.Jump); demo.Plan();
        Require(!demo.Steps.Contains(LinkKind.Jump) && demo.Steps.Contains(LinkKind.Stair));
        demo.Disabled.Add(LinkKind.Stair); demo.Plan();
        Require(demo.Route.Length == 0);
        demo.Disabled.Remove(LinkKind.Lift); demo.Plan();
        Require(demo.Steps.Contains(LinkKind.Lift));
        demo.Mesh.Blocked.Add(demo.Route[1]); demo.Plan();
        Require(!demo.Route.Any(demo.Mesh.Blocked.Contains));
        demo.ToggleLink(LinkKind.Jump); demo.Plan();
        var doc = Snapshot(demo, false);
        var copy = Open(doc);
        Require(copy.Route.SequenceEqual(demo.Route) && copy.ExtraLinks.SequenceEqual(demo.ExtraLinks) &&
            copy.Disabled.SetEquals(demo.Disabled) && copy.Mesh.Blocked.SetEquals(demo.Mesh.Blocked));
    }

    static SolidColorBrush ColorOf(int rgb)
    {
        var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        brush.Freeze(); return brush;
    }
    static string Caption(LinkKind kind) => kind switch
    {
        LinkKind.Stair => "楼梯", LinkKind.Lift => "电梯", LinkKind.Jump => "跳跃", LinkKind.Portal => "传送", _ => "地面"
    };
    static int Accent(LinkKind kind) => kind switch
    {
        LinkKind.Stair => 0x82b7ff, LinkKind.Lift => 0xc7a5ff, LinkKind.Jump => 0xfb9e69, _ => 0x61ecd1
    };

    sealed class PlanView : FrameworkElement
    {
        public Journey Data = Journey.Demo();
        public bool ShowCrowd = true;
        readonly List<StreamGeometry> polys = [];
        DrawingGroup? backdrop;
        double tilt, scale, left, top;
        Point Project(Vector3 p) => new(left + scale * (p.X + .36 * p.Z + .24 * p.Y), top + scale * (.67 * p.Z - tilt * p.Y));
        public int Pick(Point p)
        {
            for (int i = polys.Count - 1; i >= 0; i--) if (polys[i].FillContains(p)) return i;
            return -1;
        }
        public void Redraw() { backdrop = null; InvalidateVisual(); }
        protected override void OnRenderSizeChanged(SizeChangedInfo change) { base.OnRenderSizeChanged(change); Redraw(); }
        void Rebuild()
        {
            var nav = Data.Mesh;
            var bounds = nav.Faces.SelectMany(f => new[] { f.A, f.B, f.C }).ToArray();
            var low = bounds.Aggregate(Vector3.Min); var high = bounds.Aggregate(Vector3.Max);
            tilt = Data.Sample ? 1.87 : Math.Min(1.8, Math.Max(.1, (high.Z - low.Z) / Math.Max(.001, high.Y - low.Y) * .76));
            left = top = 0; scale = 1;
            var projected = bounds.Select(Project).ToArray();
            double x = projected.Min(q => q.X), y = projected.Min(q => q.Y);
            double width = projected.Max(q => q.X) - x, height = projected.Max(q => q.Y) - y;
            scale = Math.Max(.001, Math.Min((ActualWidth - 55) / Math.Max(.01, width), (ActualHeight - 50) / Math.Max(.01, height)));
            left = (ActualWidth - width * scale) / 2 - x * scale;
            top = (ActualHeight - height * scale) / 2 - y * scale;
            polys.Clear();
            backdrop = new DrawingGroup();
            using (var d = backdrop.Open())
            {
                var border = new Pen(ColorOf(0x436072), .75);
                var upper = ColorOf(0x254455); var lower = ColorOf(0x1a3347);
                var water = ColorOf(0x5a4938); var wall = ColorOf(0x8c3c49);
                for (int i = 0; i < nav.Faces.Count; i++)
                {
                    var f = nav.Faces[i];
                    var shape = new StreamGeometry();
                    using (var ctx = shape.Open())
                    {
                        ctx.BeginFigure(Project(f.A), true, true);
                        ctx.LineTo(Project(f.B), true, false); ctx.LineTo(Project(f.C), true, false);
                    }
                    shape.Freeze(); polys.Add(shape);
                    d.DrawGeometry(nav.Blocked.Contains(i) ? wall : Data.Terrain.Contains(i) ? water :
                        f.Center.Y > (low.Y + high.Y) * .5 ? upper : lower, border, shape);
                }
                for (int i = 0; i < nav.Links.Count; i++)
                foreach (var edge in nav.Links[i])
                {
                    if (edge.Kind == LinkKind.Floor || edge.To < i || Data.Disabled.Contains(edge.Kind)) continue;
                    var a = Project(nav.Nodes[i]); var b = Project(nav.Nodes[edge.To]);
                    var ink = ColorOf(Accent(edge.Kind));
                    d.DrawLine(new Pen(ink, 2) { DashStyle = DashStyles.Dash }, a, b);
                    d.DrawEllipse(ink, null, a, 5, 5); d.DrawEllipse(ink, null, b, 5, 5);
                }
                for (int i = 0; i < Data.Steps.Length; i++)
                {
                    var a = Project(nav.Nodes[Data.Route[i]]); var b = Project(nav.Nodes[Data.Route[i+1]]);
                    d.DrawLine(new Pen(ColorOf(Accent(Data.Steps[i])), 3.4) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, a,b);
                }
                void Pin(int index, string title, int rgb)
                {
                    var p = Project(nav.Nodes[index]);
                    d.DrawEllipse(ColorOf(rgb), new Pen(ColorOf(0x0f212b), 2), p, 12, 12);
                    var note = new FormattedText(title, System.Globalization.CultureInfo.CurrentUICulture,
                        FlowDirection.LeftToRight, new Typeface("Microsoft YaHei UI"), 13, ColorOf(0x09151d),
                        VisualTreeHelper.GetDpi(this).PixelsPerDip);
                    d.DrawText(note, new Point(p.X - note.Width * .5, p.Y - note.Height * .5));
                }
                if (Data.Start == Data.Finish) Pin(Data.Start, "合", 0xffcf77);
                else { Pin(Data.Start, "起", 0x69e8cc); Pin(Data.Finish, "终", 0xffcf77); }
            }
            backdrop.Freeze();
        }
        static readonly Brush WalkerInk = ColorOf(0xe6f6ff);
        static readonly Pen Outline = new(ColorOf(0x172a36),1.2);
        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
            if (ActualWidth < 60 || ActualHeight < 60) return;
            if (backdrop == null) Rebuild();
            dc.DrawDrawing(backdrop);
            if (!ShowCrowd) return;
            var start = Project(Data.Mesh.Nodes[Data.Start]); var end = Project(Data.Mesh.Nodes[Data.Finish]);
            foreach (var w in Data.Crowd)
            {
                if (w.Delay > 0 || w.Index >= Data.Steps.Length) continue;
                var p = Project(w.At);
                if ((p - start).Length > 14 && (p - end).Length > 14)
                    dc.DrawEllipse(WalkerInk, Outline, p, 4.8, 4.8);
            }
        }
    }

    readonly PlanView board = new() { ClipToBounds = true, Cursor = Cursors.Cross };
    readonly TextBlock route = Text("", 14, 0x8ff1d4), status = Text("", 12, 0xb8cbd8);
    readonly DispatcherTimer timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(33) };
    readonly Stopwatch elapsed = new();
    readonly List<CheckBox> permissions = [];
    readonly ComboBox linkTypes = new() { Margin = new Thickness(0, 8, 0, 0), Foreground = ColorOf(0x10202c), FontSize = 13 };
    readonly Button editLink = Tool("连接起点与终点");
    readonly Slider cost = new() { Minimum = 1, Maximum = 9, Value = 3, IsMoveToPointEnabled = true };
    static TextBlock Text(string value, int size = 13, int color = 0xd9e6ef) => new()
    {
        Text = value, FontSize = size, Foreground = ColorOf(color), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 5)
    };
    static Button Tool(string value) => new()
    {
        Content = value, Padding = new Thickness(6, 7, 6, 7), Foreground = ColorOf(0x10202c), Background = ColorOf(0x83decc),
        Margin = new Thickness(0, 8, 0, 0), BorderThickness = new Thickness(0), FontSize = 13, Cursor = Cursors.Hand
    };
    public NavPanel() : this((Asset?)null) { }
    public NavPanel(string path) : this(PanelAssets.Read<Asset>(path, 24)) { }
    NavPanel(Asset? data)
    {
        if (data != null)
        {
            board.Data = Open(data);
            board.ShowCrowd = data.ShowCrowd;
        }
        FontFamily = new FontFamily("Microsoft YaHei UI");
        var layout = new Grid { Background = ColorOf(0x0c1622) };
        layout.ColumnDefinitions.Add(new ColumnDefinition());
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(260) });
        Content = layout; layout.Children.Add(board);
        var panel = new StackPanel { Margin = new Thickness(18,14,18,18) };
        var scroller = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = ColorOf(0x152432) };
        Grid.SetColumn(scroller, 1); layout.Children.Add(scroller);
        panel.Children.Add(Text("多层导航", 19));
        panel.Children.Add(route); panel.Children.Add(status);
        panel.Children.Add(Text("左键选终点，Shift + 左键选起点。右键切换障碍，Ctrl + 左键标记高代价区域。", 12, 0xa1bacc));
        CheckBox Toggle(string label, int color)
        {
            var box = new CheckBox { Content = label, Foreground = ColorOf(color), FontSize = 13,
                IsChecked = true, Margin = new Thickness(0, 7, 0, 4), VerticalContentAlignment = VerticalAlignment.Center };
            panel.Children.Add(box); return box;
        }
        foreach (var kind in Special)
        {
            var link = Toggle("允许" + Caption(kind), Accent(kind));
            permissions.Add(link);
            link.Click += (_, _) =>
            {
                if (link.IsChecked == true) board.Data.Disabled.Remove(kind);
                else board.Data.Disabled.Add(kind);
                Refresh();
            };
        }
        var crowd = Toggle("群体避让演示", 0xe7f4f8);
        crowd.IsChecked = board.ShowCrowd;
        crowd.Click += (_, _) => { board.ShowCrowd = crowd.IsChecked == true; board.Data.Restart(); SyncTimer(); board.InvalidateVisual(); };
        var costLabel = Text("棕色区域代价  ×3.0", 13, 0xe5bd8c);
        panel.Children.Add(costLabel); panel.Children.Add(cost);
        panel.Children.Add(Text("示例中将代价降至 1，观察电梯路线。", 12, 0xa1bacc));
        cost.ValueChanged += (_,_) =>
        {
            board.Data.Cost = (float)cost.Value;
            costLabel.Text = $"棕色区域代价  ×{cost.Value:0.0}"; Refresh();
        };
        var clear = Tool("清除障碍与代价区"); panel.Children.Add(clear);
        clear.Click += (_, _) => { board.Data.Mesh.Blocked.Clear(); board.Data.Terrain.Clear(); Refresh(); };
        linkTypes.ItemsSource = Special.Select(Caption).ToArray(); linkTypes.SelectedIndex = 0;
        linkTypes.SelectionChanged += (_, _) => UpdateLinkButton();
        panel.Children.Add(linkTypes); panel.Children.Add(editLink);
        editLink.Click += (_, _) =>
        {
            if (linkTypes.SelectedIndex < 0) return;
            try { board.Data.ToggleLink(Special[linkTypes.SelectedIndex]); Refresh(); }
            catch (InvalidOperationException ex) { status.Text = ex.Message; }
        };
        var reset = Tool("恢复双层示例"); panel.Children.Add(reset);
        reset.Click += (_, _) => LoadMap(Journey.Demo());
        var open = Tool("从 .cgs 烘焙导航面"); panel.Children.Add(open);
        open.Click += async (_, _) =>
        {
            var file = new OpenFileDialog { Filter = "淬光场景 (*.cgs)|*.cgs" };
            if (file.ShowDialog() != true) return;
            string name = file.FileName;
            busy = true; panel.IsEnabled = board.IsEnabled = false;
            status.Text = "正在读取静态碰撞网格…";
            try
            {
                var map = await Task.Run(() =>
                {
                    var scene = SceneFile.Load(name);
                    long faces = scene.Objects.Where(o => o.ActiveInHierarchy && o.Get<ColliderComponent>() is { Static: true, Trigger: false })
                        .SelectMany(o => o.Meshes).Sum(m => (long)m.Indices.Length / 3);
                    if (faces > 120000) throw new InvalidDataException("静态碰撞网格过大，请选取局部场景。");
                    var mesh = NavSurface.BakeScene(scene);
                    if (mesh.Faces.Count == 0) throw new InvalidDataException("场景缺少朝上且坡度不超过 43° 的静态碰撞网格。");
                    if (mesh.Faces.Count > 18000) throw new InvalidDataException("预览最多显示 18000 个导航面，请选取局部场景。");
                    if (mesh.Nodes.Any(n => !float.IsFinite(n.LengthSquared()))) throw new InvalidDataException("网格坐标无效。");
                    return new Journey { Mesh = mesh, Finish = mesh.Nodes.Count - 1 };
                });
                LoadMap(map);
            }
            catch (Exception ex) { status.Text = "烘焙失败 · " + ex.GetBaseException().Message; }
            finally { panel.IsEnabled = board.IsEnabled = true; busy = false; }
        };
        panel.Children.Add(Text("烘焙只读取静态非触发碰撞网格。选好起点、终点后可增加或移除双向链接。", 12, 0x97afbf));
        board.MouseDown += (_, e) =>
        {
            var map = board.Data;
            int index = board.Pick(e.GetPosition(board));
            if ((uint)index >= map.Mesh.Nodes.Count) return;
            if (e.ChangedButton == MouseButton.Right)
            {
                if (index == map.Start || index == map.Finish) return;
                if (!map.Mesh.Blocked.Add(index)) map.Mesh.Blocked.Remove(index);
            }
            else if (e.ChangedButton == MouseButton.Left)
            {
                if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
                {
                    if (!map.Terrain.Add(index)) map.Terrain.Remove(index);
                }
                else
                {
                    if (map.Mesh.Blocked.Contains(index)) return;
                    if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) map.Start = index;
                    else map.Finish = index;
                }
            }
            Refresh(); e.Handled = true;
        };
        timer.Tick += (_, _) =>
        {
            float dt = Math.Min(.066f, (float)elapsed.Elapsed.TotalSeconds); elapsed.Restart();
            board.Data.Tick(dt); board.InvalidateVisual();
        };
        Loaded += (_, _) => SyncTimer(); IsVisibleChanged += (_, _) => SyncTimer();
        Unloaded += (_, _) => { timer.Stop(); elapsed.Reset(); };
        LoadMap(board.Data);
        savedMesh = board.Data.Mesh; saved = Snapshot(board.Data, board.ShowCrowd);
    }
    void LoadMap(Journey data)
    {
        board.Data = data;
        cost.Value = data.Cost; Refresh();
    }
    void UpdateLinkButton()
    {
        var map = board.Data;
        editLink.IsEnabled = map.Start != map.Finish && linkTypes.SelectedIndex >= 0;
        if (!editLink.IsEnabled) { editLink.Content = "请指定不同的起点与终点"; return; }
        var kind = Special[linkTypes.SelectedIndex];
        bool exists = map.Mesh.Links[map.Start].Any(e => e.To == map.Finish && e.Kind == kind);
        editLink.Content = (exists ? "移除两点间的" : "连接两点 · ") + Caption(kind);
    }
    void Refresh()
    {
        var map = board.Data;
        map.Plan();
        for (int i = 0; i < permissions.Count; i++) permissions[i].IsChecked = !map.Disabled.Contains(Special[i]);
        UpdateLinkButton();
        var links = string.Join(" → ", map.Steps.Where(k => k != LinkKind.Floor).Select(Caption));
        route.Text = map.Route.Length == 0 ? "路径不通" : $"{map.Route.Length} 个节点   ·   代价 {map.Total:0.0}" +
            (links.Length == 0 ? "" : "\n" + links);
        status.Text = $"{map.Mesh.Faces.Count} 个导航面   ·   {map.Mesh.Blocked.Count} 个障碍";
        board.Redraw(); SyncTimer();
    }
    void SyncTimer()
    {
        if (IsLoaded && IsVisible && board.ShowCrowd && board.Data.Crowd.Count > 0)
        { elapsed.Restart(); timer.Start(); }
        else { timer.Stop(); elapsed.Reset(); }
    }
}
