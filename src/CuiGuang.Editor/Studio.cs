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
            if (TryForwardMaterial(args)) return 0;
            CuiGuang.Gameplay.AdventureDemo.Register();
            if (args is ["--create-asset-file", ..])
            {
                if (args.Length != 2) throw new ArgumentException("请指定一个资源文件的绝对路径。");
                CreateAssetFile(args[1]);
                return 0;
            }
            var requested = args is ["--check", "--material-startup"] ? CreateMaterialCheck() : RequestedAsset(args);
            var app = new Application();
            app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/CuiGuang.Editor;component/Styles.xaml", UriKind.Relative) });
            if (args is ["--check", "--rig2d", var output]) { RigEditor.Check(output); return 0; }
            if (args is ["--check", "--portrait", var art, var target]) { RigEditor.CheckPortrait(art, target); return 0; }
            if (args is ["--check", "--rig2d-spine", var folder]) { RigEditor.CheckSpine(folder); return 0; }
            if (args is [var manifest, "--asset-host"])
            {
                var db = manifest == "--check" ? CreateMaterialProject() : ProjectDatabase.Open(manifest);
                var host = new Studio(args, null, db);
                host.StartAssetHost();
                return app.Run(); // Run(Window) would show the editor before the first request.
            }
            return app.Run(new Studio(args, requested));
        }
        catch (Exception ex)
        {
            if (args is [not "--check", "--asset-host"])
            {
                SendAssetHost("error:" + ex.GetBaseException().Message);
                return 1;
            }
            if (args is ["--create-asset-file", ..] || args.Contains("--edit-asset"))
            {
                // The WinExe may have redirected pipes but no console code page.
                using var errors = new StreamWriter(Console.OpenStandardError());
                errors.WriteLine(ex.GetBaseException().Message);
                return 1;
            }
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
    // The material preview runs on the CPU. Keep the D3D device on the UI
    // thread, but wait for the first viewport or GPU-backed preview to need it.
    Renderer? sceneRenderer;
    Renderer renderer => sceneRenderer ?? InitializeRenderer();

    Renderer InitializeRenderer()
    {
        ObjectDisposedException.ThrowIf(closingWorkspace, this);
        var device = sceneRenderer = new Renderer(args.Contains("--warp"));
        gpu.Text = "Direct3D 11    /    " + device.DeviceName.Replace("AMD Radeon", "Radeon");
        Log("渲染器已就绪  ·  " + device.DeviceName + "  /  " + device.Samples + "× MSAA  /  " + NativeEngine.Backend);
        return device;
    }

    readonly FlyCamera camera = new(), gameCamera = new();
    readonly Stopwatch timer = new();
    readonly Stack<(Scene scene, int index)> past = new(), future = new();
    // A material document doesn't need a scene. Scene commands and linked saves
    // still see the real project scene, even before the scene tab is first shown.
    Scene? loadedScene;
    GameObject selectedObject = null!;
    Scene scene { get => loadedScene ?? LoadDeferredScene(); set => loadedScene = value; }
    GameObject selected
    {
        get { if (loadedScene == null) LoadDeferredScene(); return selectedObject; }
        set => selectedObject = value;
    }
    bool deferredDesktop;
    readonly GameObject fallbackLight = new("默认平行光") { Source = World.Light };
    GameObject Light => World.FindPrimaryLight(scene) ?? fallbackLight;
    GameObject MainCamera => World.FindMainCamera(scene) ?? throw new InvalidDataException("场景缺少摄像机。");
    bool showGrid, wireframe, playing, paused, gameView, dirty, folded;
    string? filePath;
    float sceneTime;
    int tool = 0;
    const string SceneFilter = "淬光场景 (*.cgs)|*.cgs";
    const string ModelFilter = "3D 模型|*.glb;*.gltf;*.obj|glTF 2.0|*.glb;*.gltf|Wavefront OBJ|*.obj";
    string SceneLabel => (loadedScene?.Name ?? Path.GetFileNameWithoutExtension(filePath) ?? "场景") + (dirty ? " *" : "");

    Studio(string[] args, StartupAsset? requested, ProjectDatabase? host = null)
    {
        this.args = args;
        assetHostProject = host;
        bool assetOnly = host != null || requested?.IsMaterial == true;
        Title = "淬光引擎  ·  CuiGuang Engine 1.0 预览";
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
        if (!assetOnly)
        {
            scene = Garden.Create();
            selected = scene.Objects.FirstOrDefault(o => o.Name == "朱漆山门") ?? Light;
            InitializeRenderer();
        }
        var all = new DockPanel { Margin = new(1) };
        var title = TitleBar(); var toolbar = Toolbar(); var bottom = StatusBar();
        DockPanel.SetDock(title, Dock.Top); DockPanel.SetDock(toolbar, Dock.Top); DockPanel.SetDock(bottom, Dock.Bottom);
        all.Children.Add(title); all.Children.Add(toolbar); all.Children.Add(bottom);
        SetupDesktop();
        InstallDocuments(all, toolbar); Content = all;
        if (assetOnly) desktop.Visibility = toolbar.Visibility = Collapsed;
        PreviewKeyDown += Shortcuts;
        Closing += (_, e) =>
        {
            if (AssetHostConnected) { e.Cancel = true; HideAssetHost(); return; }
            if (!args.Contains("--check") && !CanDiscard(true)) { e.Cancel = true; return; }
            closingWorkspace = true;
            modelJobs?.Writer.TryComplete();
            documentTimer.Stop();
            CloseMediaPreview();
            foreach (var d in documents) d.Page.Dispose();
            if (IsLoaded) SaveLayout();
        };
        Closed += (_, _) => { CompositionTarget.Rendering -= Draw; ProjectShutdown(); EndGame(); EndTape(); sceneUI.Dispose(); gameUI.Dispose(); scripts?.Dispose(); Debug.Sink = null; directView?.Dispose(); secondRenderer?.Dispose(); sceneRenderer?.Dispose(); };
        BlueprintWatch.LocalScene=()=>scene;
        Closed+=(_,_)=>{ BlueprintWatch.Local.Stop(); BlueprintWatch.LocalScene=null; };
        if (host == null) Loaded += (_, _) =>
        {
            try
            {
                Debug.Sink = text => { if (Dispatcher.CheckAccess()) Log(text); else Dispatcher.BeginInvoke(() => Log(text)); };
                ProjectStartup(requested);
                if (!deferredDesktop)
                {
                    Log("已打开场景  ·  " + scene.Name);
                    RefreshAll();
                    if (requested == null && args.FirstOrDefault(x => x.EndsWith(".cgs", StringComparison.OrdinalIgnoreCase)) is { } path) OpenScene(path);
                    RestoreFloating();
                    if (screen.IsVisible) screen.Focus();
                }
                // Scene loading and workspace restoration both activate the scene tab.
                if (requested != null)
                {
                    StartMaterialSession(requested);
                    animationSource = requested.AnimationSource;
                    try { UseResource(requested.Item); }
                    finally { animationSource = null; }
                    requested = null;
                }
                timer.Start();
                CompositionTarget.Rendering += Draw;
                if (args.Contains("--check")) Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, SelfCheck);
            }
            catch (Exception ex)
            {
                StopMaterialSession();
                if (deferredDesktop && activePage == null) LayoutPages();
                Report(ex);
            }
        };
        AllowDrop = true;
        DragOver += (_, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) { e.Effects = DragDropEffects.Copy; e.Handled = true; } };
        Drop += (_, e) =>
        {
            if (activePage == null && e.Data.GetData(DataFormats.FileDrop) is string[] files)
                ImportFiles(files);
        };
    }

    UIElement TitleBar()
    {
        var title = new DockPanel { Height = 33, Background = B(Dark) };
        title.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2) Maximize(); else DragMove(); };
        var mark = new Canvas { Width = 24, Height = 24 };
        foreach (var (path, color) in new[] {
            ("M12,0 L22,6 L16,9 L6,3Z","#FFB456"), ("M2,6 L6,3 L12,7 L7,10 L7,16 L2,19Z","#EF7633"),
            ("M2,19 L7,16 L12,19 L22,13 L22,18 L12,24Z","#FF9843"), ("M14,8 L20,12 L14,16 L9,12Z","#FFD197") })
            mark.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse(path), Fill = B(color) });
        var left = Row(mark.Margin(9, 0, 7), Text("淬光引擎", Fg, 13, true), Line());
        Button TopMenu(string label, params (string, string, Action)[] commands)
        {
            var b = Btn(label, "", () => { });
            b.Click += (_, _) => Menu(b, commands); return b;
        }
        (string, string, Action) separator = ("", "", () => { });
        (string, string, Action) build = ("构建设置与导出…", "Ctrl+Shift+B", ExportGame);
        (string, string, Action) run = ("构建并运行…", "Ctrl+B", () => OpenSettings(SettingsPage.Run));
        (string, string, Action) settings = ("项目设置…", "", () => OpenSettings(SettingsPage.Project));
        left.Children.Add(TopMenu("文件", ("新建场景", "Ctrl+N", () => Reset(false)), ("打开场景…", "Ctrl+O", () => OpenScene()),
            ("打开云霞渡示例", "", () => Reset(true)), separator,
            ("新建项目…", "", () => ProjectHub(true)), ("打开项目…", "", ChooseProject), separator,
            ("保存当前标签", "Ctrl+S", () => { if (FocusedPage is { } d) SaveDocument(d); else Save(); }),
            ("另存为…", "Ctrl+Shift+S", () => { if (FocusedPage is { } d) SaveAsAsset(d); else Save(true); }),
            ("全部保存", "", () => SaveDocuments(true)), separator,
            ("导入模型…", "Ctrl+I", () => Import()), ("导出视口图片…", "F12", ExportImage),
            ("导出高清渲染图…", "", ExportStill), separator,
            build, run, separator, ("退出", "Alt+F4", Close)));
        void AddMenu(string label, Action<FrameworkElement?> open)
        {
            var button = Btn(label, "", () => { });
            button.Click += (_, _) => open(button);
            left.Children.Add(button);
        }
        left.Children.Add(TopMenu("编辑", ("撤销", "Ctrl+Z", () => History(false)), ("重做", "Ctrl+Y", () => History(true)), separator,
            ("复制", "Ctrl+C", CopyObjects), ("粘贴", "Ctrl+V", PasteObjects), ("创建副本", "Ctrl+D", Duplicate),
            ("重命名", "F2", RenameSelected), ("删除对象", "Delete", DeleteSelected), separator,
            ("运行 / 停止", "Ctrl+P", PlayWithScripts), ("暂停 / 继续", "Ctrl+Shift+P", PausePreview),
            ("单帧步进", "Ctrl+Alt+P", StepPreview), separator,
            settings, ("首选项…", "", () => OpenSettings(SettingsPage.Preferences))));
        AddMenu("项目", ProjectMenu);
        AddMenu("游戏对象", ShowCreateMenu);
        AddMenu("组件", ShowComponentMenu);
        left.Children.Add(TopMenu("视图", ("聚焦所选对象", "F", FocusObject), ("重置视角", "Home", Home),
            ("切换网格", "G", ToggleGrid), ("线框模式", "", ToggleWire), ("最大化视口", "Shift+空格", Expand), ("全屏窗口", "F11", Maximize)));
        left.Children.Add(TopMenu("布局", ("恢复默认布局", "", ResetLayout), ("视口", "", () => ShowPane(Pane.Scene)),
            ("游戏", "", () => ShowPane(Pane.Game)), ("世界大纲", "", () => ShowPane(Pane.Hierarchy)),
            ("细节", "", () => ShowPane(Pane.Inspector)), ("内容浏览器", "", () => ShowPane(Pane.Project)),
            ("切换内容抽屉", "Ctrl+空格", ToggleDrawer), ("输出日志", "", () => ShowPane(Pane.Console))));
        AddMenu("图形", GraphicsMenu);
        left.Children.Add(TopMenu("开发", ("打开拾光试炼示例", "", LoadDemo), ("新建 C# 脚本…", "", NewScript),
            ("编译脚本", "F6", () => _ = CompileScripts()), ("打开 C# 工程", "", OpenCodeProject), ("事件逻辑图…", "", () => OpenLogicGraph(selected)),
            ("性能分析器", "F8", OpenProfiler), ("运行 / 停止", "Ctrl+P", PlayWithScripts)));
        AddMenu("扩展", ExtensionsMenu);
        left.Children.Add(TopMenu("构建", build, run, separator, settings));
        left.Children.Add(TopMenu("帮助", ("操作指南", "F1", Help), ("关于淬光引擎", "", () => MessageBox.Show(this,
            $"淬光引擎  CuiGuang Engine  1.0.0 Preview\n\nWindows · 计算后端 {NativeEngine.Backend} · Direct3D 11\n" + (sceneRenderer?.DeviceName ?? "尚未初始化视口") + "\n\n示例场景  云霞渡", "关于淬光引擎"))));
        left.HorizontalAlignment = HorizontalAlignment.Left;
        var right = Row(Tool("minimize", "最小化", () => WindowState = WindowState.Minimized, 40),
            Tool("maximize", "最大化 / 还原", Maximize, 40), Tool("close", "关闭", Close, 40)); right.HorizontalAlignment = HorizontalAlignment.Right;
        sceneTitle.TextAlignment = TextAlignment.Right;
        sceneTitle.IsHitTestVisible = false;
        DockPanel.SetDock(right, Dock.Right);
        title.Children.Add(right); title.Children.Add(left); title.Children.Add(sceneTitle.Margin(18));
        return title;
    }

    UIElement Toolbar()
    {
        var bar = new Grid { Height = 43, Background = B(Bg) };
        var create = Btn(Row(Icon("plus", "#79DE86", 17), Text("添加").Margin(4), Icon("down", Soft, 12)),
            "在场景中添加对象", () => { });
        create.Click += (_, _) => ShowCreateMenu(create);
        var left = Row(Tool("save", "保存场景  Ctrl+S", () => Save(), 36), Line(), create,
            Btn(Caption("import", "导入"), "导入模型  Ctrl+I", () => Import()), Line(),
            undo = Tool("undo", "撤销  Ctrl+Z", () => History(false)),
            redo = Tool("redo", "重做  Ctrl+Y", () => History(true)), Line()).Margin(8);
        left.HorizontalAlignment = HorizontalAlignment.Left;
        var transforms = Row();
        string[] icons = ["pointer", "hand", "move", "rotate", "scale"];
        string[] tips = ["选择  (V)", "平移视角  (Q)", "移动  (W)", "旋转  (E)", "缩放  (R)"];
        for (int i = 0; i < 5; i++)
        {
            int index = i;
            tools[i] = Tool(icons[i], tips[i], () => SetTool(index), 30);
            transforms.Children.Add(tools[i]);
        }
        left.Children.Add(Box(transforms.Margin(2), Dark, 31, 4));
        var center = Box(Row(play = Tool("play", "运行 / 停止  Ctrl+P", PlayWithScripts, 40),
            pause = Tool("pause", "暂停 / 继续  Ctrl+Shift+P", PausePreview, 33),
            step = Tool("step", "单帧步进  Ctrl+Alt+P", StepPreview, 33)).Margin(2), Dark, 31, 4);
        center.HorizontalAlignment = HorizontalAlignment.Center;
        var right = Row(Btn(Row(Icon("states", "#CAA3FB", 18), Text("动画控制器").Margin(6, 0, 0)),
                "打开动画控制器，编辑状态和过渡条件", OpenAnimationController), Line(),
            Btn(Caption("cube", "构建"), "构建设置与导出  Ctrl+Shift+B", ExportGame),
            Btn(Caption("sliders", "设置"), "项目设置", () => OpenSettings(SettingsPage.Project))).Margin(8);
        right.HorizontalAlignment = HorizontalAlignment.Right;
        bar.Children.Add(left); bar.Children.Add(center); bar.Children.Add(right);
        return bar;
    }

    UIElement StatusBar()
    {
        drawerButton = Btn(Caption("folder", "内容抽屉"), "显示或收起内容浏览器  Ctrl+空格", ToggleDrawer);
        var log = Btn(Caption("console", "输出日志", Soft), "显示输出日志", () => ShowPane(Pane.Console));
        var left = Row(drawerButton, log, Line(), Icon("info", Muted, 14)).Margin(4, 0, 0);
        gpu.MaxWidth = 320;
        return Box(Docked(left, Row(Line(), gpu).Margin(10), status.Margin(7)), Dark, 31);
    }

    void Maximize() => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    void Help() => MessageBox.Show(this,
        "创建    在场景或层级中右键，选 3D、2D 或 UI。创建 UI 控件时自动补齐画布和事件系统。\n" +
        "界面    选中画布或控件时可在场景中拖动控件，按 Esc 取消。\n" +
        "组件    Ctrl+Shift+A 搜索组件，方向键进入或返回分类，Enter 确认。\n" +
        "构建    Ctrl+Shift+B 打开构建设置，Ctrl+B 构建并运行 Windows 游戏。\n" +
        "设置    在「编辑」菜单打开项目设置或首选项。\n" +
        "布局    拖标签到边缘拆分、中间合并、窗口外浮动，双击最大化\n层级    拖到对象中部设父级，拖到行间排序，空白处移至根，F2 重命名\n选择    单击物体或层级，双击层级聚焦\n漫游    按住右键转向，WASD 移动，Q/E 升降，Shift 加速\n查看    中键拖拽平移，Alt + 左键环绕，滚轮推拉\n工具    V 选择   Q 平移   W 移动   E 旋转   R 缩放\n变换    选择工具后拖动画面中的彩色轴，或输入属性数值\n视角    F 聚焦   Home 复位   G 网格   Shift + 空格放大场景\n资源    右键新建资源，双击编辑，拖入场景应用，Ctrl+空格切换项目面板\n运行    Ctrl+P 预览，Esc 退出预览，F12 保存视口图片\n文件    Ctrl+S 保存当前标签，Ctrl+O 打开，Ctrl+I 导入模型\n编辑    Ctrl+Z 撤销，Ctrl+Y 重做，Ctrl+D 复制，Delete 删除",
        "淬光引擎  ·  操作指南");
}
