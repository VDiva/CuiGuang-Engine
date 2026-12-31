using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CuiGuang.Core;
using CuiGuang.Rendering;
using CuiGuang.Updates;

namespace CuiGuang.Player;

sealed class Player : Window
{
    static bool check;
    static bool checkFramework;
    [STAThread]
    public static int Main(string[] args)
    {
        check = args.Contains("--check");
        checkFramework = check && args.Contains("--require-framework");
        bool server = args.Contains("--server");
        bool interactive = !check && !server && !args.Contains("--probe-client") && Environment.UserInteractive;
        try
        {
            using var update = UpdateWindow.Prepare(AppContext.BaseDirectory, interactive);
            Application? app = null;
            bool running = false;
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    if (server) return NetworkLaunch.Serve(update, args);
                    var scene = SceneFile.Load(Path.Combine(update.DataRoot,"Game.cgs"));
                    NetworkLaunch.Apply(scene, args);
                    using var overlay = check ? null : NetworkLaunch.PrepareOverlay(scene);
                    using var scripts = OpenScripts(update);
                    app ??= new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
                    var player = new Player(args, scene, update, scripts);
                    app.MainWindow = player;
                    // Loaded and Rendering are dispatched from native callbacks. Capture a startup
                    // failure here so the player can release its resources before rolling back.
                    Exception? startupError = null;
                    app.DispatcherUnhandledException += (_, e) =>
                    {
                        if (player.firstFrameReady) return;
                        e.Handled = true;
                        if (startupError != null) return;
                        startupError = e.Exception;
                        CompositionTarget.Rendering -= player.Tick;
                        app.Shutdown(1);
                    };
                    running = true;
                    int result = app.Run(player);
                    if (startupError != null) throw new InvalidOperationException("游戏初始化失败。", startupError);
                    return result;
                }
                catch (Exception error)
                {
                    if (attempt != 0 || !update.IsPending || !update.Rollback(error.GetBaseException().Message)) throw;
                    // A failed WPF dispatcher cannot be restarted in this process.
                    if (running) throw new InvalidOperationException("新版启动失败，已回退到上一版本。请重新打开游戏。",error);
                }
            }
        }
        catch (Exception ex)
        {
            if (!interactive) File.WriteAllText("player-error.log", ex.ToString());
            else MessageBox.Show(ex.Message,"淬光  ·  游戏运行失败");
            return 1;
        }
    }

    internal static ScriptLibrary? OpenScripts(UpdateSession update) =>
        update.ReadScripts() is { } bytes ? new ScriptLibrary(bytes) : null;

    readonly UpdateSession update;
    readonly string[] launchArgs;
    readonly string folder;
    bool firstFrameReady;
    readonly Scene original;
    readonly ProjectSettings settings;
    readonly bool checkPair, probeClient;
    readonly string? webLobby;
    readonly long checkStart = Environment.TickCount64;
    int pairedFrames;
    readonly Renderer renderer;
    readonly FlyCamera camera = new();
    readonly GameSurface surface = new();
    readonly Image view = new() { Stretch=Stretch.Fill };
    readonly ScriptLibrary? library;
    PlaySession game = null!;
    GameObject cam = null!, sun = null!;
    WriteableBitmap? back, front;
    TimeSpan? previous;
    double nextFrame;
    int rendered;
    DirectView? direct;
    readonly Grid host = new() { Background=Brushes.Black };
    Player(string[] args, Scene scene, UpdateSession update, ScriptLibrary? scripts)
    {
        this.update = update;
        launchArgs = args;
        folder = update.DataRoot;
        settings = ProjectSettings.Load(folder);
        library = scripts;
        original = scene;
        webLobby = NetworkLaunch.LoadLobby(args);
        checkPair = check && args.Contains("--net-local");
        probeClient = check && args.Contains("--probe-client");
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Width = Math.Min(settings.Width, SystemParameters.WorkArea.Width * .94);
        Height = Math.Min(settings.Height, SystemParameters.WorkArea.Height * .94);
        MinWidth=580; MinHeight=390;
        bool split = !check && (args.Contains("--split-right") || args.Contains("--net-local"));
        SetFullscreen(!check && !split && settings.Fullscreen);
        if (split)
        {
            var area = SystemParameters.WorkArea;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Width = Math.Max(MinWidth, Math.Min(Width, area.Width / 2));
            Height = Math.Max(MinHeight, Math.Min(Height, Width * .72));
            Left = args.Contains("--split-right") ? area.Right - Width : area.Left;
            Top = area.Top + (area.Height - Height) / 2;
        }
        if (check)
        {
            ShowActivated = false; ShowInTaskbar = false; WindowStyle=WindowStyle.None;
            WindowStartupLocation=WindowStartupLocation.Manual;
            // D3DImage needs a visible strip of client area for WPF to consume the shared surface.
            Left=SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth-(args.Contains("--direct") ? 50 : 2);
            Top=SystemParameters.VirtualScreenTop;
            Width=1280; Height=720;
        }
        host.Children.Add(view); host.Children.Add(surface); Content=host;
        renderer = new Renderer(args.Contains("--warp"));
        Debug.Sink = message =>
        {
            try { File.AppendAllText(Path.Combine(Path.GetTempPath(), "CuiGuangPlayer-" + Environment.ProcessId + ".log"), message + Environment.NewLine); }
            catch (IOException) { }
        };
        if (update.Notice is { Length: > 0 } notice) Debug.Log(notice);
        KeyDown += (_,e) =>
        {
            if (e.Key == Key.Escape) Close();
            if (e.Key == Key.F11 && !e.IsRepeat) SetFullscreen(WindowStyle != WindowStyle.None);
        };
        // WPF can suspend Rendering while minimized. Keep an active room and Steam callbacks alive.
        var background = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        background.Tick += (_, _) =>
        {
            float dt = (float)Math.Min(.1, elapsed.Elapsed.TotalSeconds);
            elapsed.Restart();
            if (game?.Network.Active != true) return;
            CuiGuang.Input.Sample([],default,[]);
            game.Step(dt);
        };
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized) { elapsed.Restart(); background.Start(); }
            else { background.Stop(); previous = null; }
        };
        Loaded += (_,_) =>
        {
            if (args.Contains("--direct") && !renderer.IsSoftware)
            {
                try { direct = new DirectView(this); }
                catch (Exception e) { Debug.Log(e.GetBaseException().Message); }
            }
            Restart();
            CompositionTarget.Rendering += Tick;
        };
        Closed += (_,_) =>
        {
            CompositionTarget.Rendering -= Tick;
            background.Stop();
            game?.Dispose(); surface.Dispose(); direct?.Dispose(); renderer.Dispose();
        };
    }
    void SetFullscreen(bool fullscreen)
    {
        WindowState = WindowState.Normal;
        WindowStyle = fullscreen ? WindowStyle.None : WindowStyle.SingleBorderWindow;
        ResizeMode = fullscreen ? ResizeMode.NoResize : settings.Resizable ? ResizeMode.CanResize : ResizeMode.CanMinimize;
        if (fullscreen) WindowState = WindowState.Maximized;
    }

    void UpdateTitle() => Title = string.IsNullOrWhiteSpace(settings.ProductName) ? game.Scene.Name : settings.ProductName;

    void Restart()
    {
        bool firstLaunch = game == null;
        game?.Dispose();
        game = new PlaySession(original.Clone());
        UpdateTitle();
        cam = game.Scene.Objects.Single(obj=>obj.Source == World.Camera);
        sun = game.Scene.Objects.Single(obj=>obj.Source == World.Light);
        surface.Bind(game,folder);
        game.SceneChanged += () =>
        {
            if (!game.Scene.Objects.Contains(cam)) surface.Bind(game,folder);
            cam = game.Scene.Objects.Single(obj=>obj.Source == World.Camera);
            sun = game.Scene.Objects.Single(obj=>obj.Source == World.Light);
            UpdateTitle();
        };
        game.Start(library, folder);
        NetworkLaunch.ServeLobby(game, webLobby, openBrowser: firstLaunch && !check);
    }

    unsafe void Tick(object? sender, EventArgs args)
    {
        if (WindowState == WindowState.Minimized || host.ActualWidth<=1 || host.ActualHeight<=1) return;
        var stamp = ((RenderingEventArgs)args).RenderingTime;
        if (previous == stamp) return;
        if (!check && settings.FrameRate > 0)
        {
            // Keep the target cadence across fractional display ticks, and resync after a stall.
            double now = stamp.TotalSeconds, interval = 1d / settings.FrameRate;
            if (now + .0005 < nextFrame) return;
            nextFrame = (previous == null || now >= nextFrame + interval ? now : nextFrame) + interval;
        }
        float dt = (float)Math.Clamp((stamp-(previous ?? stamp)).TotalSeconds,0,.09);
        previous = stamp;
        if (check) Input.Sample([]);
        else surface.SampleInput(IsActive);
        game.Step(dt);
        if (game.RestartRequested) Restart();
        camera.Match(cam);
        surface.Draw(camera,dt);
        int maxHeight = renderer.IsSoftware ? 450 : settings.RenderHeight;
        double scale = Math.Min(VisualTreeHelper.GetDpi(host).DpiScaleX,
            Math.Min(maxHeight*16d/9/host.ActualWidth,maxHeight/host.ActualHeight));
        int w = Math.Max(2,(int)Math.Round(host.ActualWidth*scale)), h = Math.Max(2,(int)Math.Round(host.ActualHeight*scale));
        var frame = new RenderFrame(w,h,camera.View,camera.Projection((float)w/h),camera.Position,
            World.Sun(sun),sun.ActiveInHierarchy ? game.Scene.SunIntensity : 0,game.Elapsed,settings.Shadows && game.Scene.Shadows && sun.ActiveInHierarchy,false,false,null);
        if (direct != null)
        {
            try { direct.Draw(view,game.Scene,frame); rendered = direct.Count; }
            catch (Exception e)
            {
                Debug.Log(e.GetBaseException().Message);
                direct.Dispose(); direct = null; rendered = 0;
            }
        }
        if (direct == null) Readback(frame,w,h);
        if (!firstFrameReady && rendered > 0)
        {
            update.Confirm();
            firstFrameReady = true;
            NetworkLaunch.LaunchClients(game, launchArgs);
        }
        if (check && rendered >= 12)
        {
            if (probeClient)
            {
                if (game.Network.Active && Environment.TickCount64 - checkStart < 15000) return;
                Application.Current.Shutdown(0);
                return;
            }
            // Wait for scene updates and GPU readback to include both newly spawned actors.
            if (checkPair && (game.Network.Room.Players.Count < 2 || ++pairedFrames < 8))
            {
                if (game.Network.Active && Environment.TickCount64 - checkStart < 15000) return;
                File.WriteAllText("player-error.log", game.Network.LastError ?? "Local client did not join");
                Application.Current.Shutdown(3);
                return;
            }
            if (checkFramework && (!FrameWork.FrameworkLauncher.HotUpdateStarted || FrameWork.UiManager.GetCamera() == null))
            {
                if (rendered < 240) return;
                File.WriteAllText("player-error.log", "FrameWork did not initialize");
                Application.Current.Shutdown(2);
                return;
            }
            CompositionTarget.Rendering -= Tick;
            var image = new RenderTargetBitmap((int)host.ActualWidth,(int)host.ActualHeight,96,96,PixelFormats.Pbgra32);
            image.Render(host);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using (var file = File.Create("player.png")) encoder.Save(file);
            var mode = direct == null ? "readback" : "direct";
            File.WriteAllText("player-check.txt",$"{Title}  {rendered} frames  {renderer.DeviceName}  {direct?.Triangles ?? renderer.VisibleTriangleCount} tris  {direct?.DrawCalls ?? renderer.DrawCalls} draws  goal={game.Goal}  C#={library?.Classes.Count() ?? 0}  core={NativeEngine.Backend}  {mode}");
            if (checkFramework) File.AppendAllText("player-check.txt", "  framework=ready  uiCamera=ready");
            if (checkPair) File.AppendAllText("player-check.txt", $"  players={game.Network.Room.Players.Count}");
            if (!string.IsNullOrEmpty(update.Version)) File.AppendAllText("player-check.txt", $"  update={update.Version}");
            Application.Current.Shutdown(0);
        }
    }

    unsafe void Readback(RenderFrame frame,int w,int h)
    {
        if (back == null || w!=back.PixelWidth || h!=back.PixelHeight)
            back = new WriteableBitmap(w,h,96,96,PixelFormats.Bgra32,null);
        else if (renderer.HasPendingFrame && back.TryLock(new Duration(TimeSpan.Zero)))
        {
            bool ready;
            try
            {
                int stride = back.BackBufferStride;
                ready = renderer.TryReadLatest(new Span<byte>(back.BackBuffer.ToPointer(),checked(stride*h)),stride,out _);
                if (ready) back.AddDirtyRect(new Int32Rect(0,0,w,h));
            }
            finally { back.Unlock(); }
            if (ready)
            {
                rendered++;
                var spare = front; front = back; view.Source = front;
                back = spare != null && spare.PixelWidth==w && spare.PixelHeight==h ? spare : new WriteableBitmap(w,h,96,96,PixelFormats.Bgra32,null);
            }
        }
        renderer.TrySubmit(game.Scene,frame);
    }
}
