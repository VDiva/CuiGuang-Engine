using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using CuiGuang.Core;
using CuiGuang.Runtime;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

internal sealed record ReferenceSnapshot(string Root, string? File, Scene Scene)
{
    internal string ActiveKey => string.IsNullOrEmpty(File) ? ProjectAudit.Active : Path.GetRelativePath(Root, File);
    internal string Key(string path) => Path.GetRelativePath(Root, ProjectDatabase.Inside(Path.Combine(Root, "Assets"), path));
    internal ReferenceMap Scan(CancellationToken token) =>
        new(ActiveKey, ProjectAudit.References(Scene, File, Root, token));
}

// Asset paths, not display names, are the node identities. A scene with twenty
// instances produces a single wire whose tooltip lists all twenty owners.
internal sealed class ReferenceMap
{
    public sealed record Link(string Other, string Details, bool Missing);
    public readonly string Active;
    readonly Dictionary<string, List<Link>> users = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, List<Link>> dependencies = new(StringComparer.OrdinalIgnoreCase);
    public int Unreadable { get; }

    public ReferenceMap(string active, IReadOnlyList<AuditRow> rows)
    {
        Active = active;
        static void Add(Dictionary<string, List<Link>> outgoing, string origin, Link detail)
        {
            if (!outgoing.TryGetValue(origin, out var group)) outgoing[origin] = group = [];
            group.Add(detail);
        }
        foreach (var row in rows)
        {
            var doc = row.Document == ProjectAudit.Active ? active : row.Document;
            bool valid = row.Level == Finding.Link && row.AssetPath != null;
            if (row.Level == Finding.Error && row.Kind == "文件") Unreadable++;
            if (!valid && !(row.Level is Finding.Warning or Finding.Error &&
                (Guid.TryParse(row.Target, out _) || row.Kind is "glTF" or "父材质" or "音频" or "视频" or "文件"))) continue;
            string detail = row.Owner == "—" ? row.Kind : $"{row.Owner}   ·   {row.Kind}";
            Add(dependencies, doc, new(row.Target, valid ? detail : $"{detail}   ·   {row.Detail}", !valid));
            if (valid) Add(users, row.Target, new(doc, detail, false));
        }
    }

    public Link[] Neighbors(string center, bool incoming, string query)
    {
        var links = (incoming ? users : dependencies).GetValueOrDefault(center);
        if (links == null) return [];
        return links.Where(x => x.Other.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                                x.Details.Contains(query, StringComparison.OrdinalIgnoreCase))
            .GroupBy(x => x.Other, StringComparer.OrdinalIgnoreCase)
            .Select(g => new Link(g.Key, string.Join("\n", g.Select(item => item.Details)), g.First().Missing))
            .OrderByDescending(link => link.Other == Active).ThenBy(link => link.Other, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }
}

internal sealed class ReferenceExplorer : Window
{
    const string Amber = "#FFC36A", Mint = "#7CDBB0", Red = "#FF8884";
    const double CardHeight = 92, Pitch = 115;
    bool reusable = true, closed;
    string root = "", activeKey = "", start = "", center = "";
    readonly Stack<string> history = new();
    readonly TextBlock projectName = Text("", Soft);
    readonly TextBlock pathText = Text("", Fg, 13, true), status = Text("正在读取项目引用…", Soft, 12);
    readonly Canvas canvas = new();
    readonly TextBox filter = new() { Height = 27 };
    readonly Button back;
    readonly ScrollViewer scroll;
    CancellationTokenSource? scan;
    internal ReferenceMap? CurrentMap { get; private set; }
    int page;

    internal ReferenceExplorer(ReferenceSnapshot source, string path) : this()
    {
        reusable = false;
        SetTarget(source, source.Key(path));
        Loaded += (_, _) => _ = ReadAsync(source);
    }

    internal ReferenceExplorer()
    {
        Title = "引用关系图";
        Resources.MergedDictionaries.Add(new ResourceDictionary {
            Source = new Uri($"/{GetType().Assembly.GetName().Name};component/Styles.xaml", UriKind.Relative)
        });
        Width = Math.Min(1060, SystemParameters.WorkArea.Width * .94);
        Height = Math.Min(640, SystemParameters.WorkArea.Height * .92);
        MinWidth = 740; MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        WindowStyle = WindowStyle.None;
        WindowChrome.SetWindowChrome(this, new WindowChrome {
            CaptionHeight = 36, ResizeBorderThickness = new(5), GlassFrameThickness = new(0), UseAeroCaptionButtons = false
        });
        Background = B(Bg); Foreground = B(Fg);
        FontFamily = new("Microsoft YaHei UI"); FontSize = 12.5;
        UseLayoutRounding = SnapsToDevicePixels = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        var shell = new DockPanel();
        void Bar(UIElement content, Dock side, string color, double height)
        {
            var strip = Box(content, color, height);
            DockPanel.SetDock(strip, side); shell.Children.Add(strip);
        }
        var close = Tool("close", "关闭  Esc", Close, 38);
        WindowChrome.SetIsHitTestVisibleInChrome(close, true);
        Bar(Docked(Row(Caption("tree", "引用关系图", Accent), Line()).Margin(12, 0, 0), close,
            projectName.Margin(6)), Dock.Top, Dark, 36);
        back = Btn("←  返回", "返回上一个资源", Back);
        var search = Search(filter, "筛选文件或对象", true);
        search.Width = 198;
        Bar(Docked(Row(back, Btn("起点", "回到最初打开的资源", () => Go(start)), Line()),
            Row(search, Line(), Btn("复制路径", "复制项目内相对路径", CopyPath)),
            pathText.Margin(7)).Margin(8, 6), Dock.Top, Bg, 42);
        Bar(Docked(null, Row(Btn("上一页", "上一页", () => { if (page > 0) { page--; Draw(); } }),
            Btn("下一页", "下一页", () => { page++; Draw(); })),
            status.Margin(8)).Margin(4, 3), Dock.Bottom, Dark, 32);
        var grid = new DrawingGroup();
        grid.Children.Add(new GeometryDrawing(B("#191919"), null, new RectangleGeometry(new Rect(0, 0, 20, 20))));
        grid.Children.Add(new GeometryDrawing(null, new Pen(B("#282828"), 1), Geometry.Parse("M0,20V0H20")));
        grid.Freeze();
        scroll = Scroll(canvas);
        scroll.Background = new DrawingBrush(grid) { TileMode = TileMode.Tile,
            ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, 20, 20) };
        shell.Children.Add(scroll);
        Content = shell;
        filter.TextChanged += (_, _) => { page = 0; Draw(); };
        scroll.SizeChanged += (_, _) => Draw();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
            if (e.Key == Key.F && e.KeyboardDevice.Modifiers.HasFlag(ModifierKeys.Control)) filter.Focus();
        };
        Closing += (_, e) =>
        {
            if (!reusable) return;
            e.Cancel = true;
            Reset();
        };
        Closed += (_, _) => { closed = true; ClearSnapshot(); };
    }

    void SetTarget(ReferenceSnapshot source, string key)
    {
        root = source.Root;
        activeKey = source.ActiveKey;
        start = center = key;
        projectName.Text = Path.GetFileName(root);
        Title = "引用关系图  ·  " + Path.GetFileName(key);
        pathText.Text = center;
        status.Text = "正在读取项目引用…";
    }

    internal void OpenOrActivate(ReferenceSnapshot snapshot, string path)
    {
        if (closed) return;
        string key = snapshot.Key(path);
        var comparer = StringComparer.OrdinalIgnoreCase;
        bool reuse = IsVisible && (scan != null || CurrentMap != null) && comparer.Equals(root, snapshot.Root)
            && comparer.Equals(activeKey, snapshot.ActiveKey) && comparer.Equals(start, key);
        if (!reuse)
        {
            ClearSnapshot();
            SetTarget(snapshot, key);
        }
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        if (ShowActivated) Activate();
        if (!reuse) _ = ReadAsync(snapshot);
    }

    async Task ReadAsync(ReferenceSnapshot source)
    {
        using var request = new CancellationTokenSource();
        scan = request;
        var token = request.Token;
        try
        {
            var result = await Task.Run(() => source.Scan(token), token);
            // The previous project's scan may complete after another open or close.
            if (scan == request) RenderMap(result);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception e)
        {
            if (scan == request) status.Text = "读取引用失败  ·  " + e.GetBaseException().Message;
        }
        finally { if (scan == request) scan = null; }
    }

    void ClearSnapshot()
    {
        scan?.Cancel();
        scan = null;
        CurrentMap = null;
        root = activeKey = start = center = "";
        history.Clear();
        page = 0;
        back.IsEnabled = false;
        filter.Clear();
        canvas.Children.Clear();
        canvas.Height = double.NaN;
        scroll.ScrollToTop();
        pathText.ToolTip = null;
        projectName.Text = pathText.Text = status.Text = "";
    }

    internal void Reset()
    {
        if (closed) return;
        if (IsVisible) Hide();
        Title = "引用关系图";
        ClearSnapshot();
    }

    internal void Shutdown()
    {
        if (closed) return;
        reusable = false;
        Close();
    }

    void CopyPath()
    {
        try { Clipboard.SetText(center); status.Text = "已复制    " + center; }
        catch (System.Runtime.InteropServices.ExternalException) { status.Text = "剪贴板正忙，请重试。"; }
    }

    internal void RenderMap(ReferenceMap result) { CurrentMap = result; Draw(); }

    void Back()
    {
        if (history.TryPop(out var previous)) Go(previous, false);
    }

    void Go(string key, bool remember = true)
    {
        if (remember && key != center) history.Push(center);
        center = key; page = 0; filter.Clear(); scroll.ScrollToTop(); Draw();
    }

    void Place(FrameworkElement item, double x, double y)
    {
        Canvas.SetLeft(item, x); Canvas.SetTop(item, y);
        canvas.Children.Add(item);
    }

    void Wire(double x, double y, double end, double dy, string color)
    {
        double mid = (x + end) / 2;
        var figure = new PathFigure { StartPoint = new Point(x, y), IsFilled = false };
        figure.Segments.Add(new BezierSegment(new(mid, y), new(mid, dy), new(end, dy), true));
        var path = new System.Windows.Shapes.Path { Data = new PathGeometry([figure]), Stroke = B(color), StrokeThickness = 2 };
        canvas.Children.Add(path);
        var head = new System.Windows.Shapes.Polygon { Fill = B(color),
            Points = [new(end, dy), new(end - 9, dy - 4), new(end - 9, dy + 4)] };
        canvas.Children.Add(head);
    }

    void Card(string key, string color, string details, double x, double y, double width, bool central = false, bool missing = false)
    {
        bool active = key.Equals(activeKey, StringComparison.OrdinalIgnoreCase);
        string kind = active ? "当前场景" : Path.GetExtension(key).ToLowerInvariant() switch
        {
            ".cgs" => "场景", ".prefab" => "预制体", ".cgmi" => "材质实例", ".cgmat" => "材质",
            ".cgstate" => "动画控制器", ".cgfx" => "粒子特效", ".cgbp" => "事件蓝图",
            ".obj" or ".glb" or ".gltf" => "模型", ".cs" => "脚本", _ => "资源"
        };
        if (missing) { kind = "引用异常"; color = Red; }
        var lines = details.Split('\n');
        var top = Docked(Caption(active ? "scene" : "cube", kind, color),
            Text(central ? "选中" : lines.Length > 1 ? $"{lines.Length} 处" : "", Soft, 11), new Grid());
        var content = Below(Box(top.Margin(10), central ? "#254260" : "#313131", 30),
            Below(Text(Path.GetFileName(key), Fg, 14, true).Margin(10, 6, 10, 0), Text(lines[0], Soft, 11.5).Margin(10)));
        var border = new Border { Width = width, Height = CardHeight, CornerRadius = new(5), Background = B(Bg),
            BorderBrush = B(central ? Amber : color), BorderThickness = new(central ? 2 : 1), Child = content,
            ToolTip = key + "\n" + details, ClipToBounds = true };
        if (!central && !missing)
        {
            border.Cursor = Cursors.Hand;
            border.MouseEnter += (_, _) => border.Background = B("#393939");
            border.MouseLeave += (_, _) => border.Background = B(Bg);
            border.MouseLeftButtonUp += (_, _) => Go(key);
        }
        Place(border, x, y);
    }

    void Draw()
    {
        if (CurrentMap is not { } map || scroll.ActualWidth < 1) return;
        const int limit = 6;
        var incoming = map.Neighbors(center, true, filter.Text.Trim());
        var outgoing = map.Neighbors(center, false, filter.Text.Trim());
        int pages = Math.Max(1, (Math.Max(incoming.Length, outgoing.Length) + limit - 1) / limit);
        page = Math.Clamp(page, 0, pages - 1);
        back.IsEnabled = history.Count > 0;
        pathText.Text = center;
        pathText.ToolTip = center;
        var left = incoming.Skip(page * limit).Take(limit).ToArray();
        var right = outgoing.Skip(page * limit).Take(limit).ToArray();
        canvas.Children.Clear();
        double w = scroll.ActualWidth - 26, card = Math.Min(265, w * .263);
        double height = Math.Max(scroll.ActualHeight - 4, Math.Max(left.Length, right.Length) * Pitch + 72);
        canvas.Height = height;
        double midY = (height + 37) * .5, midX = (w - card) * .5;
        void Side(ReferenceMap.Link[] items, bool before)
        {
            double x = before ? 24 : w - card - 24;
            var color = before ? "#B99AFC" : Mint;
            Place(Text(before ? $"引用它的文件    {incoming.Length}" : $"它依赖的资源    {outgoing.Length}", color, 13, true), x, 19);
            if (items.Length == 0) Place(Text(page > 0 ? "本页无条目" : filter.Text.Length > 0 ? "没有匹配项" : "未发现直接引用", Muted), x, midY - 10);
            for (int i = 0; i < items.Length; i++)
            {
                var link = items[i];
                double y = midY + (i - (items.Length - 1) * .5) * Pitch;
                if (before) Wire(x + card, y, midX, midY, color);
                else Wire(midX + card, midY, x, y, link.Missing ? Red : color);
                Card(link.Other, color, link.Details, x, y - CardHeight * .5, card, missing: link.Missing);
            }
        }
        Side(left, true); Side(right, false);
        Card(center, Accent, Path.GetDirectoryName(center) ?? ProjectAudit.Active, midX, midY - CardHeight * .5, card, true);
        status.Text = $"引用快照    {page + 1} / {pages} 页    ·    单击节点继续追踪    ·    悬停查看对象"
            + (map.Unreadable > 0 ? $"    ·    {map.Unreadable} 个文件读取失败" : "");
    }
}
