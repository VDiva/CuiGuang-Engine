using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CuiGuang.Core;
using CuiGuang.Rendering;

namespace CuiGuang.Player;

sealed class Player : Window
{
    static readonly string Folder = AppContext.BaseDirectory;
    static bool check;
    static bool checkFramework;
    [STAThread]
    public static int Main(string[] args)
    {
        check = args.Contains("--check");
        checkFramework = check && args.Contains("--require-framework");
        try
        {
            var app = new Application();
            return app.Run(new Player(args));
        }
        catch (Exception ex)
        {
            if (check) File.WriteAllText("player-error.log", ex.ToString());
            else MessageBox.Show(ex.Message,"淬光  ·  游戏运行失败");
            return 1;
        }
    }

    readonly Scene original;
    readonly ProjectSettings settings = ProjectSettings.Load(Folder);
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
    Player(string[] args)
    {
        original = SceneFile.Load(Path.Combine(Folder,"Game.cgs"));
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Width = Math.Min(settings.Width, SystemParameters.WorkArea.Width * .94);
        Height = Math.Min(settings.Height, SystemParameters.WorkArea.Height * .94);
        MinWidth=580; MinHeight=390;
        SetFullscreen(!check && settings.Fullscreen);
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
        var dll = Path.Combine(Folder,"Scripts.dll");
        if (File.Exists(dll)) library = new ScriptLibrary(File.ReadAllBytes(dll));
        renderer = new Renderer(args.Contains("--warp"));
        Debug.Sink = message =>
        {
            try { File.AppendAllText(Path.Combine(Path.GetTempPath(), "CuiGuangPlayer-" + Environment.ProcessId + ".log"), message + Environment.NewLine); }
            catch (IOException) { }
        };
        KeyDown += (_,e) =>
        {
            if (e.Key == Key.Escape) Close();
            if (e.Key == Key.F11 && !e.IsRepeat) SetFullscreen(WindowStyle != WindowStyle.None);
        };
        Loaded += (_,_) =>
        {
            if (args.Contains("--direct") && !renderer.IsSoftware)
            {
                try { direct = new DirectView(this); }
                catch (Exception e) { Debug.Log(e.GetBaseException().Message); }
            }
            Restart(); CompositionTarget.Rendering += Tick;
        };
        Closed += (_,_) =>
        {
            CompositionTarget.Rendering -= Tick;
            game?.Dispose(); surface.Dispose(); library?.Dispose(); direct?.Dispose(); renderer.Dispose();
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
        game?.Dispose();
        game = new PlaySession(original.Clone());
        UpdateTitle();
        cam = game.Scene.Objects.Single(obj=>obj.Source == World.Camera);
        sun = game.Scene.Objects.Single(obj=>obj.Source == World.Light);
        surface.Bind(game,Folder);
        game.SceneChanged += () =>
        {
            if (!game.Scene.Objects.Contains(cam)) surface.Bind(game,Folder);
            cam = game.Scene.Objects.Single(obj=>obj.Source == World.Camera);
            sun = game.Scene.Objects.Single(obj=>obj.Source == World.Light);
            UpdateTitle();
        };
        game.Start(library, Folder);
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
        if (check && rendered >= 12)
        {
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
