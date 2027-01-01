using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using CuiGuang.Core;
using CuiGuang.Rendering;

// Measure the DXGI scene path without pixel readback, gameplay, or editor overlays.
internal static class NativeFrameBench
{
    const int Width = 1920, Height = 1080, Warmup = 60, Delay = 16;
    const double Budget = 1000d / 60;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    static extern nint CreateWindowExW(uint ex, string cls, string title, uint style,
        int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll")] static extern bool DestroyWindow(nint hwnd);

    struct Sample
    {
        public int Frame, Width, Height, ShadowUpdates, PartialUpdates;
        public uint Samples;
        public bool Presented;
        public double Interval, Submit, Present;
        public Renderer.GpuTiming? Gpu;
    }

    public static void Run(string[] args)
    {
        if (args.Length < 5 || !int.TryParse(args[3], out int count) || count <= 0 ||
            args.Skip(5).Any(arg => arg is not ("--sync" or "--taa") && !arg.StartsWith("--move=",StringComparison.Ordinal)))
            throw new ArgumentException("Usage: --native-fps <project-root> <Project|RenderPerformance> <frames> <output.csv> [--taa] [--sync] [--move=objectName]");
        string root = Path.GetFullPath(args[1]), csv = Path.GetFullPath(args[4]);
        bool sync = args.Skip(5).Contains("--sync"), taa = args.Skip(5).Contains("--taa");
        var settings = ProjectSettings.Load(root);
        var pipeline = settings.RenderPipeline;
        if (!args[2].Equals("Project", StringComparison.OrdinalIgnoreCase))
        {
            if (!Enum.TryParse<RenderPerformance>(args[2], true, out var mode) || !Enum.IsDefined(mode))
                throw new ArgumentException("Expected Project or " + string.Join(", ", Enum.GetNames<RenderPerformance>()));
            pipeline = pipeline with { PerformanceMode = mode };
        }
        string choice = settings.StartScene;
        if (choice.Length == 0)
        {
            var scenes = ProjectSettings.Scenes(root);
            choice = scenes.FirstOrDefault(s => Path.GetFileName(s).Equals("Main.cgs", StringComparison.OrdinalIgnoreCase))
                ?? scenes.Order(StringComparer.Ordinal).FirstOrDefault() ?? throw new FileNotFoundException("No project scenes found.");
        }
        var scene = ProjectSettings.ResolveScene(root, choice, new Scene());
        var name = args.Skip(5).SingleOrDefault(s => s.StartsWith("--move=",StringComparison.Ordinal))?[7..];
        var moving = name == null ? null : scene.Objects.Single(o => o.Name == name);
        var initial = moving?.Position ?? Vector3.Zero;
        var camera = World.FindMainCamera(scene) ?? throw new InvalidDataException("Missing main camera.");
        var sun = World.FindPrimaryLight(scene) ?? throw new InvalidDataException("Missing primary light.");
        var volume = sun.Get<PostProcessVolumeComponent>();
        if (taa)
        {
            if (volume == null) throw new InvalidDataException("--taa requires an enabled post volume on the primary light.");
            volume.TemporalAA = true;
        }
        var lens = new FlyCamera();
        lens.Match(camera, Width, Height);
        var origin = lens.Position;
        var view = new RenderFrame(Width, Height, lens.View, lens.Projection((float)Width / Height),
            origin, World.Sun(sun), scene.SunIntensity, 0, settings.Shadows && scene.Shadows, false, false, null)
            { AssetRoot = root, CameraOverride = camera, Pipeline = pipeline };
        Directory.CreateDirectory(Path.GetDirectoryName(csv)!);
        var samples = new Sample[count];
        using var gpu = new Renderer { EnableGpuProfiling = true };
        if (gpu.IsSoftware) throw new InvalidOperationException("Hardware D3D11 required for this benchmark.");
        Console.WriteLine($"{gpu.DeviceName} | {choice} | {pipeline.Preset} {pipeline.Path} {pipeline.PerformanceMode} " +
            $"scale={pipeline.RenderScale} sunVolumeTAA={volume?.TemporalAA == true} sync={sync} hidden DXGI {Width}x{Height} " +
            $"moving={name ?? "(camera only)"}");
        nint hwnd = CreateWindowExW(0, "STATIC", "RenderBench", 0x80000000, 0, 0, Width, Height, 0, 0, 0, 0);
        if (hwnd == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            using var output = new Renderer.WindowOutput(gpu, hwnd, Width, Height) { Auxiliary = !sync };
            long previous = 0;
            for (int i = -Warmup; i < count + Delay; i++)
            {
                float phase = MathF.Tau * ((i % 120) / 120f);
                // Optional motion invalidates cached shadows of a real scene
                // object without changing the project on disk.
                if (moving != null) moving.Position = initial + Vector3.UnitX * (.35f * MathF.Sin(phase));
                lens.Position = origin + new Vector3(.74f * MathF.Sin(phase), .05f * MathF.Sin(2 * phase),
                    -.24f * (1 - MathF.Cos(phase)));
                var frame = view with { View = lens.View, CameraPosition = lens.Position, Time = 1.5f + i / 60f };
                long start = Stopwatch.GetTimestamp();
                bool ok = output.Present(scene, frame);
                long end = Stopwatch.GetTimestamp();
                if (i >= 0 && i < count)
                {
                    samples[i] = new Sample
                    {
                        Frame = gpu.FrameNumber, Width = gpu.InternalWidth, Height = gpu.InternalHeight,
                        Samples = gpu.Samples, ShadowUpdates = gpu.ShadowMapUpdates, PartialUpdates = gpu.PartialShadowUpdates, Presented = ok,
                        Interval = Stopwatch.GetElapsedTime(previous, end).TotalMilliseconds,
                        Submit = Stopwatch.GetElapsedTime(start, end).TotalMilliseconds - output.PresentMilliseconds,
                        Present = output.PresentMilliseconds
                    };
                }
                previous = end;
                // Query results arrive asynchronously. Read by ID before the 256-frame ring wraps.
                if (i >= Delay)
                {
                    ref var pending = ref samples[i - Delay];
                    pending.Gpu = gpu.TimingFor(pending.Frame);
                }
            }
        }
        finally { DestroyWindow(hwnd); }
        long bytes = gpu.GetResourceStats().TargetBytes;
        using var writer = new StreamWriter(csv);
        writer.WriteLine("index,frame,mode,sync,sun_volume_taa,width,height,samples,shadow_updates,present_ok," +
            "interval_ms,submit_ms,present_ms,gpu_ms,captures_ms,shadows_ms,opaque_ms,setup_reflections_ms," +
            "geometry_ms,deferred_ms,sky_opaque_ms,transparent_ms,post_ms,overlay_ms,target_bytes,partial_updates");
        for (int i = 0; i < count; i++)
        {
            var s = samples[i];
            var t = s.Gpu;
            writer.WriteLine($"{i},{s.Frame},{pipeline.PerformanceMode},{sync},{volume?.TemporalAA == true}," +
                $"{s.Width},{s.Height},{s.Samples},{s.ShadowUpdates},{s.Presented},{s.Interval:F6},{s.Submit:F6},{s.Present:F6}," +
                $"{t?.Total:F6},{t?.Captures:F6},{t?.Shadows:F6},{t?.Opaque:F6},{t?.SceneSetupAndReflections:F6}," +
                $"{t?.Geometry:F6},{t?.DeferredLighting:F6},{t?.SkyAndOpaquePasses:F6},{t?.Transparent:F6},{t?.Post:F6},{t?.Overlay:F6},{bytes},{s.PartialUpdates}");
        }
        int failed = samples.Count(s => !s.Presented);
        Console.WriteLine($"Internal={samples[0].Width}x{samples[0].Height} {samples[0].Samples}x MSAA TargetBytes={bytes} " +
            $"shadowUpdates={samples.Sum(s => s.ShadowUpdates)} partial={samples.Sum(s => s.PartialUpdates)} nonSuccess={failed}/{count} " +
            $"loopFPS={1000 / samples.Average(s => s.Interval):F2}");
        Report("Interval", samples.Select(s => s.Interval));
        Report("Submit", samples.Select(s => s.Submit));
        Report("Present", samples.Select(s => s.Present));
        Report("GPU", samples.Where(s => s.Gpu.HasValue).Select(s => s.Gpu!.Value.Total));
        if (failed > 0) Console.WriteLine("WARNING: Present returned non-success status. Loop throughput includes these attempts.");
    }

    static void Report(string name, IEnumerable<double> values)
    {
        var ms = values.Order().ToArray();
        if (ms.Length == 0) { Console.WriteLine($"{name}: no timing samples"); return; }
        double Q(double p) => ms[(int)Math.Ceiling(ms.Length * p) - 1];
        Console.WriteLine($"{name} n={ms.Length} P50={Q(.5):F3} P95={Q(.95):F3} P99={Q(.99):F3} ms " +
            $">{Budget:F3}ms={ms.Count(x => x > Budget) * 100d / ms.Length:F2}%");
    }
}
