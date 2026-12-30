using System.Diagnostics;
using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using CuiGuang.Core;
using CuiGuang.Rendering;
using Microsoft.Win32;
using static CuiGuang.Editor.Kit;
using static System.Windows.Visibility;
using Vector = System.Windows.Vector;

namespace CuiGuang.Editor;

partial class Studio : Window
{
    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            var app = new Application();
            app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/CuiGuang.Editor;component/Styles.xaml", UriKind.Relative) });
            return app.Run(new Studio(args));
        }
        catch (Exception ex)
        {
            if (args.Contains("--check")) { File.WriteAllText("check-error.log", ex.ToString()); return 1; }
            MessageBox.Show(ex.ToString(), "淬光引擎 · 初始化失败", MessageBoxButton.OK, MessageBoxImage.Error);
            return 1;
        }
    }

    readonly string[] args;
    readonly TextBlock sceneTitle = Text("", Soft), status = Text("正在初始化渲染器…", Soft, 11.5), gpu = Text("", Soft, 11), stats = Text("", Fg, 11);
    readonly TextBox filter = new(), assetFilter = new();
    readonly StackPanel hierarchy = new(), inspector = new(), console = new();
    readonly List<string> logs = [];
    readonly Grid desktop = new(), screen = new() { Background = B(Dark), Focusable = true, ClipToBounds = true };
    readonly Image viewport = new() { Stretch = Stretch.Fill, IsHitTestVisible = false };
    readonly Canvas overlay = new() { IsHitTestVisible = false };
    readonly Button[] tools = new Button[5];
    Button play = null!, pause = null!, step = null!, shadow = null!, grid = null!, mode = null!, undo = null!, redo = null!, perf = null!;
    Border statsBox = null!;
    readonly Renderer renderer;
    readonly FlyCamera camera = new(), gameCamera = new();
    readonly Stopwatch timer = new();
    readonly Stack<(Scene scene, int index)> past = new(), future = new();
    Scene scene = World.Create();
    GameObject selected = null!;
    GameObject Light => scene.Objects.Single(o => o.Source == World.Light);
    GameObject MainCamera => scene.Objects.Single(o => o.Source == World.Camera);
    bool showGrid, wireframe, playing, paused, gameView, dirty, folded;
    string? filePath;
    float sceneTime;
    int tool = 0;
    const string SceneFilter = "淬光场景 (*.cgs)|*.cgs";
    const string ModelFilter = "3D 模型|*.glb;*.gltf;*.obj|glTF 2.0|*.glb;*.gltf|Wavefront OBJ|*.obj";
    string SceneLabel => scene.Name + (dirty ? " *" : "");

    Studio(string[] args)
    {
        this.args = args;
        Title = "淬光引擎  ·  CuiGuang Engine 0.1";
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Width = Math.Min(1580, SystemParameters.WorkArea.Width * .96);
        Height = Math.Min(960, SystemParameters.WorkArea.Height * .95);
        if (args.Contains("--check"))
        {
            ShowActivated = false;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 2;
            Top = SystemParameters.VirtualScreenTop;
        }
        MinWidth = 1040; MinHeight = 640;
        WindowStyle = WindowStyle.None;
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 0,
            ResizeBorderThickness = new Thickness(5),
            GlassFrameThickness = new Thickness(0),
            CornerRadius = new(0),
            UseAeroCaptionButtons = false
        });
        Background = B(Edge); Foreground = B(Fg); FontFamily = new("Microsoft YaHei UI"); FontSize = 12.5;
        UseLayoutRounding = true; SnapsToDevicePixels = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        selected = scene.Objects.FirstOrDefault(o => o.Name == "朱漆山门") ?? Light;
        renderer = new Renderer(args.Contains("--warp"));
        gpu.Text = "Direct3D 11    /    " + renderer.DeviceName.Replace("AMD Radeon", "Radeon");
        var all = new DockPanel { Margin = new(1) };
        var title = TitleBar(); var toolbar = Toolbar(); var bottom = StatusBar();
        DockPanel.SetDock(title, Dock.Top); DockPanel.SetDock(toolbar, Dock.Top); DockPanel.SetDock(bottom, Dock.Bottom);
        all.Children.Add(title); all.Children.Add(toolbar); all.Children.Add(bottom);
        SetupDesktop();
        all.Children.Add(desktop); Content = all;
        PreviewKeyDown += Shortcuts;
        Closing += (_, e) =>
        {
            if (!args.Contains("--check") && !CanDiscard()) { e.Cancel = true; return; }
            closingWorkspace = true;
            SaveLayout();
        };
        Closed += (_, _) => { CompositionTarget.Rendering -= Draw; secondRenderer?.Dispose(); renderer.Dispose(); };
        Loaded += (_, _) =>
        {
            try
            {
                Log("渲染器已就绪  ·  " + renderer.DeviceName + "  /  " + renderer.Samples + "× MSAA  /  异步双缓冲");
                Log("已打开示例场景  ·  " + scene.Name);
                RefreshAll();
                if (args.FirstOrDefault(x => x.EndsWith(".cgs", StringComparison.OrdinalIgnoreCase)) is { } path) OpenScene(path);
                RestoreFloating();
                if (screen.IsVisible) screen.Focus();
                timer.Start();
                CompositionTarget.Rendering += Draw;
                if (args.Contains("--check")) Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, SelfCheck);
            }
            catch (Exception ex) { Report(ex); }
        };
        AllowDrop = true;
        DragOver += (_, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) { e.Effects = DragDropEffects.Copy; e.Handled = true; } };
        Drop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
                ImportFiles(files);
        };
    }

    UIElement TitleBar()
    {
        var title = new Grid { Height = 37, Background = B("#191B1F") };
        title.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2) Maximize(); else DragMove(); };
        var mark = new Canvas { Width = 24, Height = 24 };
        foreach (var (path, color) in new[] {
            ("M12,0 L22,6 L16,9 L6,3Z","#FFB456"), ("M2,6 L6,3 L12,7 L7,10 L7,16 L2,19Z","#EF7633"),
            ("M2,19 L7,16 L12,19 L22,13 L22,18 L12,24Z","#FF9843"), ("M14,8 L20,12 L14,16 L9,12Z","#FFD197") })
            mark.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse(path), Fill = B(color) });
        var left = Row(mark.Margin(10, 0, 7), Text("淬光引擎", "#F0F1F3", 14, true), Text("v0.1", Muted, 11.5).Margin(6), Line());
        Button TopMenu(string label, params (string, string, Action)[] commands)
        {
            var b = Btn(label, "", () => { });
            b.Click += (_, _) => Menu(b, commands); return b;
        }
        left.Children.Add(TopMenu("文件", ("新建场景", "Ctrl+N", () => Reset(false)), ("打开场景…", "Ctrl+O", () => OpenScene()),
            ("打开云霞渡示例", "", () => Reset(true)), ("保存场景", "Ctrl+S", () => Save()), ("场景另存为…", "Ctrl+Shift+S", () => Save(true)),
            ("导入模型…", "Ctrl+I", () => Import()), ("导出视口图片…", "F12", ExportImage), ("退出", "Alt+F4", Close)));
        left.Children.Add(TopMenu("编辑", ("撤销", "Ctrl+Z", () => History(false)), ("重做", "Ctrl+Y", () => History(true)),
            ("复制对象", "Ctrl+D", Duplicate), ("删除对象", "Delete", DeleteSelected)));
        left.Children.Add(TopMenu("游戏对象", CreateCommands()));
        left.Children.Add(TopMenu("视图", ("聚焦所选对象", "F", FocusObject), ("重置视角", "Home", Home),
            ("切换网格", "G", ToggleGrid), ("线框模式", "", ToggleWire), ("最大化视口", "Shift+空格", Expand), ("全屏窗口", "F11", Maximize)));
        left.Children.Add(TopMenu("布局", ("恢复默认布局", "", ResetLayout), ("场景", "", () => ShowPane(Pane.Scene)),
            ("游戏", "", () => ShowPane(Pane.Game)), ("层级", "", () => ShowPane(Pane.Hierarchy)),
            ("属性检查器", "", () => ShowPane(Pane.Inspector)), ("项目", "", () => ShowPane(Pane.Project)),
            ("控制台", "", () => ShowPane(Pane.Console))));
        left.Children.Add(TopMenu("帮助", ("操作指南", "F1", Help), ("关于淬光引擎", "", () => MessageBox.Show(this,
            "淬光引擎  CuiGuang Engine  0.1.0\n\nWindows · C# · Direct3D 11\n" + renderer.DeviceName + "\n\n示例场景  云霞渡", "关于淬光引擎"))));
        left.HorizontalAlignment = HorizontalAlignment.Left;
        var right = Row(Tool("minimize", "最小化", () => WindowState = WindowState.Minimized, 40),
            Tool("maximize", "最大化 / 还原", Maximize, 40), Tool("close", "关闭", Close, 40)); right.HorizontalAlignment = HorizontalAlignment.Right;
        sceneTitle.HorizontalAlignment = HorizontalAlignment.Center; sceneTitle.IsHitTestVisible = false;
        title.Children.Add(sceneTitle); title.Children.Add(left); title.Children.Add(right);
        return title;
    }

    UIElement Toolbar()
    {
        var bar = new Grid { Height = 44, Background = B(Header) };
        var left = Row().Margin(9); left.HorizontalAlignment = HorizontalAlignment.Left;
        string[] icons = ["pointer", "hand", "move", "rotate", "scale"];
        string[] tips = ["选择  (V)", "平移视角  (Q)", "移动  (W)", "旋转  (E)", "缩放  (R)"];
        for (int i = 0; i < 5; i++)
        {
            int index = i;
            tools[i] = Tool(icons[i], tips[i], () => SetTool(index), 34);
            left.Children.Add(tools[i].Margin(1));
        }
        left.Children.Add(Line());
        left.Children.Add(undo = Tool("undo", "撤销  Ctrl+Z", () => History(false)));
        left.Children.Add(redo = Tool("redo", "重做  Ctrl+Y", () => History(true)));
        var center = Row(play = Tool("play", "运行 / 停止  Ctrl+P", TogglePlay, 42),
            pause = Tool("pause", "暂停 / 继续", () => { paused = !paused; UpdateToolbar(); }, 38),
            step = Tool("step", "单帧步进", () => { paused = true; Advance(1f / 60); UpdateToolbar(); }, 38));
        center.HorizontalAlignment = HorizontalAlignment.Center;
        foreach (Button b in center.Children) { b.Background = B("#353940"); b.Margin = new(1, 0, 1, 0); }
        var save = Btn(Caption("save", "保存"), "保存场景  Ctrl+S", () => Save());
        var import = Btn(Caption("import", "导入模型", Accent), "选择 OBJ、GLB 或 glTF 文件", () => Import());
        import.Background = B("#42342A"); import.BorderBrush = B("#795337"); import.BorderThickness = new(1); import.Padding = new(11, 3, 11, 3);
        var right = Row(save, Line(), import).Margin(12); right.HorizontalAlignment = HorizontalAlignment.Right;
        bar.Children.Add(left); bar.Children.Add(center); bar.Children.Add(right);
        return bar;
    }

    UIElement StatusBar()
    {
        var hint = Text("右键 + WASD 漫游     ·     滚轮缩放     ·     F 聚焦", Soft, 11);
        return Box(Docked(Row(Icon("check", "#73D5AA", 15), status.Margin(6)).Margin(8, 0, 0), Row(hint, Line(), gpu).Margin(8), new Grid()), "#191B20", 25);
    }

    void Maximize() => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    void Help() => MessageBox.Show(this,
        "布局    拖标签到边缘拆分、中间合并、窗口外浮动，双击最大化\n层级    拖到对象中部设父级，拖到行间排序，空白处移至根，F2 重命名\n选择    单击物体或层级，双击层级聚焦\n漫游    按住右键转向，WASD 移动，Q/E 升降，Shift 加速\n查看    中键拖拽平移，Alt + 左键环绕，滚轮推拉\n工具    V 选择   Q 平移   W 移动   E 旋转   R 缩放\n变换    选择工具后拖动画面中的彩色轴，或输入属性数值\n视角    F 聚焦   Home 复位   G 网格   Shift + 空格放大场景\n资源    双击模型创建实例，双击材质应用到所选物体\n运行    Ctrl+P 预览，Esc 退出预览，F12 保存视口图片\n文件    Ctrl+S 保存场景，Ctrl+O 打开，Ctrl+I 导入模型\n编辑    Ctrl+Z 撤销，Ctrl+Y 重做，Ctrl+D 复制，Delete 删除",
        "淬光引擎  ·  操作指南");
}
