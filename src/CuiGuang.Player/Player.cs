using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using CuiGuang.Core;
using CuiGuang.Rendering;
using CuiGuang.StudioBridge;
using CuiGuang.Updates;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace CuiGuang.Player;

internal sealed class Player : IDisposable
{
    [STAThread]
    public static int Main(string[] args)
    {
        bool server = args.Contains("--server");
        bool interactive = !server && !args.Contains("--check") && !args.Contains("--probe-client") && Environment.UserInteractive;
        GameLog? log = server ? new GameLog(true) : null;
        try
        {
            using var instance = RegisterInstance(args, out bool duplicate);
            if (duplicate) return 0;
            CuiGuang.Gameplay.AdventureDemo.Register();
            if (!server) NativeWindow.EnableDpiAwareness();
            using var update = UpdateWindow.Prepare(AppContext.BaseDirectory, interactive);
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    if (server) return NetworkLaunch.Serve(update, args);
                    var settings = ProjectSettings.Load(update.DataRoot);
                    if (settings.UsePlayerLog) log ??= new GameLog(false);
                    else { log?.Dispose(); log = null; }
                    var scene = SceneFile.Load(Path.Combine(update.DataRoot, "Game.cgs"));
                    NetworkLaunch.Apply(scene, args);
                    using var overlay = interactive ? NetworkLaunch.PrepareOverlay(scene) : null;
                    using var scripts = OpenScripts(update);
                    using var player = new Player(args, scene, update, scripts, settings);
                    return player.Run();
                }
                catch (Exception error)
                {
                    // All session, graphics and window resources have been released. The last
                    // confirmed version can start right here, without restarting the process.
                    if (attempt != 0 || !update.IsPending || !update.Rollback(error.GetBaseException().Message)) throw;
                }
            }
        }
        catch (Exception ex)
        {
            Debug.Log(ex);
            if (interactive) NativeWindow.Message(ex.Message, "淬光  ·  游戏运行失败");
            else
            {
                try { File.WriteAllText("player-error.log", ex.ToString()); }
                catch (Exception io) when (io is UnauthorizedAccessException or IOException) { }
            }
            return 1;
        }
        finally { log?.Dispose(); }
    }

    // Use the installed identity before staging any update. A rejected launch must
    // never leave a pending revision or count as a startup failure.
    static Mutex? RegisterInstance(string[] args, out bool duplicate)
    {
        duplicate = false;
        if (args.Any(arg => arg is "--server" or "--check" or "--probe-client" or "--split-right" ||
            arg.StartsWith("--net-", StringComparison.Ordinal))) return null;
        var root = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        ProjectSettings installed;
        try
        {
            using var mounted = CuiGuang.Runtime.GameFiles.Mount(root);
            installed = ProjectSettings.Load(root);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException &&
            UpdateSession.IsConfigured(root))
        {
            // An intact, verified update can still run if the original settings are damaged.
            return null;
        }
        if (!installed.ForceSingleInstance) return null;
        string identity = string.IsNullOrWhiteSpace(installed.ApplicationIdentifier) ? root : installed.ApplicationIdentifier;
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity.ToUpperInvariant())));
        var handle = new Mutex(false, @"Local\CuiGuang.Player." + key, out bool created);
        duplicate = !created;
        return handle;
    }

    internal static ScriptLibrary? OpenScripts(UpdateSession update) =>
        update.ReadScripts() is { } bytes ? new ScriptLibrary(bytes) : null;

    readonly UpdateSession update;
    readonly string[] launchArgs;
    readonly Scene original;
    readonly ProjectSettings settings;
    readonly bool check, checkPair, probeClient, forceSoftware;
    readonly string? webLobby;
    readonly ScriptLibrary? library;
    readonly NativeWindow window;
    readonly FlyCamera camera = new();
    readonly SceneParticles particles = new();
    readonly Stopwatch clock = new();
    readonly Action<Vector2> click;
    Renderer renderer = null!;
    Renderer.WindowOutput output = null!;
    GameAudio? audio;
    GameVideo? video;
    PlaySession game = null!;
    string title;
    int rendered, pairedFrames, deviceFailures;
    double previous, nextFrame;
    bool firstFrameReady;
    bool traceFrames;

    Player(string[] args, Scene scene, UpdateSession update, ScriptLibrary? scripts, ProjectSettings settings)
    {
        this.update = update;
        launchArgs = args;
        this.settings = settings;
        library = scripts;
        original = scene;
        webLobby = NetworkLaunch.LoadLobby(args);
        check = args.Contains("--check");
        checkPair = check && args.Contains("--net-local");
        probeClient = check && args.Contains("--probe-client");
        forceSoftware = args.Contains("--warp");
        int split = check ? 0 : args.Contains("--split-right") ? 1 : args.Contains("--net-local") ? -1 : 0;
        title = ProductName(scene);
        if (update.Notice is { Length: > 0 } notice) Debug.Log(notice);
        click = point =>
        {
            Input.PointerMoved(point);
            output.ClickHud(game, point.X, point.Y);
        };
        window = new NativeWindow(title, check ? 1280 : settings.Width, check ? 720 : settings.Height,
            settings.Resizable, hidden: check, fullscreen: settings.Fullscreen && split == 0, split: split);
    }

    string ProductName(Scene scene) => string.IsNullOrWhiteSpace(settings.ProductName) ? scene.Name : settings.ProductName;

    // Limit vertical resolution only. The swap chain stretches to fit the client area,
    // so a 21:9 monitor retains both the selected height and the correct aspect ratio.
    (int Width, int Height) FrameSize()
    {
        int maxHeight = renderer.IsSoftware ? 450 : settings.RenderHeight;
        double scale = Math.Min(1d, Math.Min(maxHeight / (double)window.Height, 16384d / window.Width));
        return (Math.Max(2, (int)Math.Round(window.Width * scale)), Math.Max(2, (int)Math.Round(window.Height * scale)));
    }

    void CreateGraphics()
    {
        renderer = new Renderer(forceSoftware || deviceFailures >= 2) { EnableGpuProfiling = traceFrames };
        var (width, height) = FrameSize();
        output = new Renderer.WindowOutput(renderer, window.Handle, width, height) { TrackPresentation = traceFrames };
    }

    void Restart()
    {
        bool firstLaunch = game == null;
        StopSession();
        particles.Reset();
        game = new PlaySession(original.Clone()) { Burst = particles.Burst, ProfileStep = traceFrames };
        game.SceneChanged += SceneChanged;
        SceneChanged();
        if (!check) audio = new GameAudio(game, update.DataRoot);
        game.Start(library, update.DataRoot);
        NetworkLaunch.ServeLobby(game, webLobby, openBrowser: firstLaunch && !check);
    }

    void SceneChanged()
    {
        window.Title = title = ProductName(game.Scene);
        particles.Reset();
    }

    void StopSession()
    {
        video?.Dispose();
        video = null;
        audio?.Dispose();
        audio = null;
        game?.Dispose();
    }

    int Run()
    {
        using var trace = PlayerFrameTrace.Open();
        traceFrames = trace!=null;
        long waitTicks = 0;
        Input.HostWindow = window.Handle;
        CreateGraphics();
        Restart();
        window.Show();
        clock.Start();
        while (!window.Closing)
        {
            window.Pump(settings.AllowFullscreenSwitch);
            if (window.Closing) break;
            double now = clock.Elapsed.TotalSeconds;
            bool minimized = window.Minimized || window.Width <= 1 || window.Height <= 1;
            // Confirm the first frame even if launched in the background. Hidden
            // checks never receive focus, and active rooms must keep pumping.
            bool inactive = firstFrameReady && !check && !settings.RunInBackground && !window.Focused;
            if ((minimized || inactive) && !game.Network.Active)
            {
                Input.Sample([], Input.MousePosition, []);
                if (audio != null) audio.Paused = true;
                video?.Tick(game: false, paused: true);
                NativeWindow.Wait(100);
                previous = nextFrame = clock.Elapsed.TotalSeconds;
                waitTicks = 0;
                continue;
            }

            double interval = minimized ? .05 : check || settings.FrameRate == 0 ? 0 : 1d / settings.FrameRate;
            if (now + .0005 < nextFrame)
            {
                long beforeWait = traceFrames ? Stopwatch.GetTimestamp() : 0;
                if (minimized) NativeWindow.Wait((int)((nextFrame - now) * 1000));
                else window.WaitForFrame(clock, nextFrame);
                if (traceFrames) waitTicks += Stopwatch.GetTimestamp()-beforeWait;
                continue;
            }
            nextFrame = (now >= nextFrame + interval ? now : nextFrame) + interval;
            float dt = (float)Math.Clamp(now - previous, 0, .1);
            previous = now;
            if (minimized)
            {
                waitTicks = 0;
                if (audio != null) audio.Paused = true;
                // Keep active rooms and Steam callbacks alive while no frames are visible.
                Input.Sample([], default, []);
                game.Step(dt);
                if (game.RestartRequested) Restart();
                video?.Tick(game: false, paused: true);
                continue;
            }

            var (width, height) = FrameSize();
            window.SampleInput(width, height, click);
            long start = traceFrames ? Stopwatch.GetTimestamp() : 0;
            game.Step(dt);
            var phases = game.LastStepTimes;
            double cloth = !game.Paused ? game.Scene.FabricMilliseconds : 0;
            if (game.RestartRequested) Restart();
            long simulationEnd = traceFrames ? Stopwatch.GetTimestamp() : 0;
            if (!game.Paused) particles.Step(game.Scene, Time.deltaTime);
            long particlesEnd = traceFrames ? Stopwatch.GetTimestamp() : 0;
            bool capture = check && !probeClient && rendered >= 11 &&
                (!checkPair || game.Network.Room.Players.Count >= 2 && ++pairedFrames >= 8);
            try
            {
                if (capture) output.CaptureNextFrame = pixels => Screenshot.Save(pixels, width, height);
                bool presented = Present(width, height);
                trace?.Record(renderer,output,presented,deviceFailures,width,height,
                    waitTicks,start,simulationEnd,particlesEnd,phases,cloth);
                waitTicks = 0;
                if (!presented && !check)
                {
                    NativeWindow.Wait(50);
                    continue;
                }
            }
            catch (Exception) when (renderer.DeviceLost && deviceFailures < 2)
            {
                Debug.Log($"显卡已重置 (0x{renderer.DeviceRemovedReason:X8})，重新创建设备。");
                deviceFailures++;
                trace?.Drain();
                waitTicks = 0;
                video?.Dispose();
                video = null;
                output.Dispose();
                renderer.Dispose();
                CreateGraphics();
                continue;
            }
            rendered++;
            if (!firstFrameReady)
            {
                update.Confirm();
                firstFrameReady = true;
                NetworkLaunch.LaunchClients(game, launchArgs);
            }
            if (!check || rendered < 12) continue;
            if (capture)
            {
                WriteReport(width, height);
                return 0;
            }
            if (game.Network.Active && clock.Elapsed.TotalSeconds < 15) continue;
            if (probeClient) return 0;
            File.WriteAllText("player-error.log", game.Network.LastError ?? "Local client did not join");
            return 3;
        }
        return 0;
    }

    bool Present(int width, int height)
    {
        var scene = game.Scene;
        var mainCamera = World.FindMainCamera(scene) ?? throw new InvalidDataException("场景缺少主摄像机。");
        camera.Match(mainCamera,width,height);
        audio?.Sync(camera, game.Paused);
        var sun = World.FindPrimaryLight(scene);
        bool lit = sun?.ActiveInHierarchy == true;
        var frame = new RenderFrame(width, height, camera.View, camera.Projection((float)width / height),
            camera.Position, lit ? World.Sun(sun!) : -Vector3.UnitZ, lit ? scene.SunIntensity : 0,
            game.Elapsed, settings.Shadows && scene.Shadows, false, false, null)
            { AssetRoot = update.DataRoot, Pipeline = settings.RenderPipeline, CameraOverride = mainCamera };
        video ??= new GameVideo(game, update.DataRoot, output);
        video.Tick(game: true, paused: false);
        return output.Present(scene, frame, game, particles: particles);
    }

    void WriteReport(int width, int height)
    {
        string report = $"{title}  {rendered} frames  {renderer.DeviceName}  {renderer.VisibleTriangleCount} tris  " +
            $"{renderer.DrawCalls} draws  goal={game.Goal}  C#={library?.Classes.Count() ?? 0}  " +
            $"core={NativeEngine.Backend}  direct  DXGI {width}x{height}";
        if (checkPair) report += $"  players={game.Network.Room.Players.Count}";
        if (!string.IsNullOrEmpty(update.Version)) report += $"  update={update.Version}";
        File.WriteAllText("player-check.txt", report);
    }

    public void Dispose()
    {
        try { StopSession(); }
        finally
        {
            Input.HostWindow = 0;
            output?.Dispose();
            renderer?.Dispose();
            window.Dispose();
        }
    }
}
