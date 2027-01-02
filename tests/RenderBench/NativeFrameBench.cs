using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using CuiGuang.Core;
using CuiGuang.Rendering;
using Microsoft.Win32.SafeHandles;

// Measure the DXGI scene path without pixel readback, gameplay, or editor overlays.
internal static class NativeFrameBench
{
    const int Width = 1920, Height = 1080, Warmup = 60, Delay = 16;
    const double Budget = 1000d / 60;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    static extern nint CreateWindowExW(uint ex, string cls, string title, uint style,
        int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll")] static extern bool DestroyWindow(nint hwnd);

    readonly record struct Pacing(double StartInterval, double Wait, double StartLate);
    readonly record struct Simulation(double UpdateMs, int LiveParticles, int SubmittedParticles,
        double SceneMs, double ClothMs, double ParticleMs);

    // Mirror Player.Run and NativeWindow.WaitForFrame. The hidden benchmark HWND
    // has no player input to dispatch, so only the timer needs to wake this thread.
    sealed class FramePacer : IDisposable
    {
        [DllImport("kernel32.dll", ExactSpelling = true)]
        static extern SafeWaitHandle CreateWaitableTimerExW(nint attributes, nint name, uint flags, uint access);
        [DllImport("kernel32.dll", ExactSpelling = true)]
        static extern bool SetWaitableTimer(SafeWaitHandle timer, in long dueTime, int period,
            nint completionRoutine, nint argument, bool resume);
        [DllImport("kernel32.dll", ExactSpelling = true)]
        static extern uint WaitForSingleObject(SafeWaitHandle handle, uint milliseconds);

        const uint HighResolution = 2, SynchronizeAndModify = 0x100002;
        readonly SafeWaitHandle timer = CreateWaitableTimerExW(0, 0, HighResolution, SynchronizeAndModify);
        readonly Stopwatch clock = Stopwatch.StartNew();
        double previous, nextFrame;
        public bool CoarseTimer { get; private set; }

        public Pacing StartFrame()
        {
            const double interval = 1d / 60;
            double before = clock.Elapsed.TotalSeconds, now = before;
            while (now + .0005 < nextFrame)
            {
                double left = nextFrame - now;
                long relative = -(long)Math.Ceiling(left * TimeSpan.TicksPerSecond);
                if (!CoarseTimer && (timer.IsInvalid || !SetWaitableTimer(timer, in relative, 0, 0, 0, false) ||
                    WaitForSingleObject(timer, (uint)(left * 1000) + 16) == uint.MaxValue))
                    CoarseTimer = true;
                if (CoarseTimer) Thread.Sleep(Math.Max(1, (int)(left * 1000)));
                now = clock.Elapsed.TotalSeconds;
            }
            var sample = new Pacing((now - previous) * 1000, (now - before) * 1000, Math.Max(0, now - nextFrame) * 1000);
            previous = now;
            nextFrame = (now >= nextFrame + interval ? now : nextFrame) + interval;
            return sample;
        }

        public void Dispose() => timer.Dispose();
    }

    struct Sample
    {
        public int Frame, Width, Height, ShadowUpdates, PartialUpdates;
        public uint Samples;
        public bool Presented;
        public double Interval, Submit, Present;
        public Renderer.GpuTiming? Gpu;
        public RenderEcsStats Cpu;
        public int BudgetFrame;
        public string Decision;
        public double P90;
        public long Targets, PresentBegin, PresentEnd;
        public uint? PresentId;
        public Vortice.DXGI.FrameStatistics? Display;
        public bool Reuse, Upscale, ReflectionHistory, Coverage, Cut;
    }

    public static void Run(string[] args)
    {
        if (args.Length < 5 || !int.TryParse(args[3], out int count) || count <= 0 ||
            args.Skip(5).Any(arg => arg is not ("--sync" or "--taa" or "--pace=60" or "--simulate" or
                "--no-sync" or "--fixed" or "--temporal-scale" or "--spatial" or "--temporal-ssr" or "--cold" or
                "--no-ssr" or "--no-dof" or "--no-local" or "--no-bloom" or "--no-taa") &&
                !new[]{"--move=","--scale=","--dynamic=","--cut-every="}.Any(p=>arg.StartsWith(p,StringComparison.Ordinal))))
            throw new ArgumentException("Usage: --native-fps <project-root> <Project|RenderPerformance> <frames> <output.csv> " +
                "[--taa|--no-taa] [--sync|--no-sync] [--pace=60] [--simulate] [--move=name] [--cold] [--cut-every=N] " +
                "[--scale=0.85] [--fixed|--dynamic=0.75] [--temporal-scale|--spatial] [--temporal-ssr] [--no-ssr] [--no-dof] [--no-bloom] [--no-local]");
        bool Flag(string flag) => args.Skip(5).Contains(flag);
        string? Option(string prefix) => args.Skip(5).SingleOrDefault(a=>a.StartsWith(prefix,StringComparison.Ordinal))?[prefix.Length..];
        int warmup = Flag("--cold") ? 0 : Warmup;
        int cutEvery = Option("--cut-every=") is {} cadence ? int.Parse(cadence) : 0;
        if (cutEvery<0 || Flag("--sync") && Flag("--no-sync") || Flag("--fixed") && Option("--dynamic=")!=null ||
            Flag("--temporal-scale") && Flag("--spatial") || Flag("--no-ssr") && Flag("--temporal-ssr") ||
            Flag("--no-taa") && (Flag("--taa") || Flag("--temporal-scale") || Flag("--temporal-ssr")))
            throw new ArgumentException("Conflicting or invalid native benchmark options.");
        string root = Path.GetFullPath(args[1]), csv = Path.GetFullPath(args[4]);
        bool simulate = args.Skip(5).Contains("--simulate");
        bool paced = args.Skip(5).Contains("--pace=60");
        bool sync = !Flag("--no-sync") && (paced || Flag("--sync"));
        bool taa = Flag("--taa") || Flag("--temporal-scale") || Flag("--temporal-ssr");
        PostEffectBypass bypass = PostEffectBypass.None;
        if (Flag("--no-ssr")) bypass |= PostEffectBypass.ScreenReflections;
        if (Flag("--no-dof")) bypass |= PostEffectBypass.DepthOfField;
        if (Flag("--no-local")) bypass |= PostEffectBypass.LocalExposure;
        if (Flag("--no-bloom")) bypass |= PostEffectBypass.Bloom;
        if (Flag("--no-taa")) bypass |= PostEffectBypass.TemporalAA;
        var settings = ProjectSettings.Load(root);
        var pipeline = settings.RenderPipeline;
        if (!args[2].Equals("Project", StringComparison.OrdinalIgnoreCase))
        {
            if (!Enum.TryParse<RenderPerformance>(args[2], true, out var mode) || !Enum.IsDefined(mode))
                throw new ArgumentException("Expected Project or " + string.Join(", ", Enum.GetNames<RenderPerformance>()));
            pipeline = pipeline with { PerformanceMode = mode };
        }
        if (Flag("--fixed")) pipeline = pipeline with { DynamicResolution = null };
        if (Option("--scale=") is {} scale) pipeline = pipeline with { RenderScale = float.Parse(scale) };
        if (Option("--dynamic=") is {} minimum)
            pipeline = pipeline with { DynamicResolution = new(60,float.Parse(minimum)){AdaptiveBudget=true} };
        if (Flag("--temporal-scale")) pipeline = pipeline with { TemporalUpscale=true,HdrParticles=true };
        if (Flag("--spatial")) pipeline = pipeline with { TemporalUpscale=false };
        if (Flag("--temporal-ssr")) pipeline = pipeline with { TemporalReflections=true };
        pipeline.Validate();
        string choice = settings.StartScene;
        if (choice.Length == 0)
        {
            var scenes = ProjectSettings.Scenes(root);
            choice = scenes.FirstOrDefault(s => Path.GetFileName(s).Equals("Main.cgs", StringComparison.OrdinalIgnoreCase))
                ?? scenes.Order(StringComparer.Ordinal).FirstOrDefault() ?? throw new FileNotFoundException("No project scenes found.");
        }
        var scene = ProjectSettings.ResolveScene(root, choice, new Scene());
        var particles = simulate ? new SceneParticles() : null;
        if (simulate) { scene.ProfileFabric=true; scene.Start(); }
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
        var pacing = paced ? new Pacing[count] : null;
        var simulation = simulate ? new Simulation[count] : null;
        using var gpu = new Renderer { EnableGpuProfiling = true, BypassEffects = bypass };
        if (gpu.IsSoftware) throw new InvalidOperationException("Hardware D3D11 required for this benchmark.");
        Console.WriteLine($"{gpu.DeviceName} | {choice} | {pipeline.Preset} {pipeline.Path} {pipeline.PerformanceMode} " +
            $"scale={pipeline.RenderScale} sunVolumeTAA={volume?.TemporalAA == true} sync={sync} hidden DXGI {Width}x{Height} " +
            $"moving={name ?? (simulate ? "(camera + scene)" : "(camera only)")}");
        if (simulate) Console.WriteLine("simulate=60 Hz; submit_ms includes scene + particles update, rendering and HUD preview.");
        if (paced) Console.WriteLine($"pace=60 with Present({(sync ? 1 : 0)}). Intervals measure hidden-window submissions only.");
        Console.WriteLine($"warmup={warmup} dynamic={pipeline.DynamicResolution} temporalScale={pipeline.TemporalUpscale} " +
            $"temporalSSR={pipeline.TemporalReflections} bypass={bypass} cutEvery={cutEvery} QPC={Stopwatch.Frequency}");
        nint hwnd = CreateWindowExW(0, "STATIC", "RenderBench", 0x80000000, 0, 0, Width, Height, 0, 0, 0, 0);
        if (hwnd == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            using var output = new Renderer.WindowOutput(gpu, hwnd, Width, Height)
                { Auxiliary = !sync, EnableGameResolution=true, TrackPresentation=true };
            using var pacer = paced ? new FramePacer() : null;
            long previous = Stopwatch.GetTimestamp();
            for (int i = -warmup; i < count + Delay; i++)
            {
                if (pacer != null)
                {
                    // Pace warmup and query-drain frames too. Record by submit index,
                    // independently of the delayed GPU timestamp lookup below.
                    var timing = pacer.StartFrame();
                    if (i >= 0 && i < count) pacing![i] = timing;
                }
                float phase = MathF.Tau * ((i % 120) / 120f);
                // Optional motion invalidates cached shadows of a real scene
                // object without changing the project on disk.
                if (moving != null) moving.Position = initial + Vector3.UnitX * (.35f * MathF.Sin(phase));
                var offset = new Vector3(.74f * MathF.Sin(phase), .05f * MathF.Sin(2 * phase),
                    -.24f * (1 - MathF.Cos(phase)));
                bool cut = cutEvery>0 && i>=0 && i%cutEvery==0;
                if (cut) gpu.ResetShotHistory();
                if (cutEvery>0 && i>=0 && (i/cutEvery)%2!=0) offset.X += 1.2f;
                RenderFrame frame;
                long start;
                double updateMs = 0, sceneMs = 0;
                if (particles != null)
                {
                    // Tick warmup and query-drain frames as well. Keep the scene and
                    // shader clocks together even when Present runs uncapped.
                    const float dt = 1f / 60;
                    start = Stopwatch.GetTimestamp();
                    scene.Update(dt);
                    sceneMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    particles.Step(scene, dt);
                    updateMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    var activeCamera = World.FindMainCamera(scene) ?? throw new InvalidDataException("Missing main camera.");
                    lens.Match(activeCamera, Width, Height);
                    lens.Position += offset;
                    var light = World.FindPrimaryLight(scene);
                    bool lit = light?.ActiveInHierarchy == true;
                    frame = view with
                    {
                        View = lens.View, CameraPosition = lens.Position, CameraOverride = activeCamera,
                        Projection = lens.Projection((float)Width / Height), Time = (i + warmup + 1) * dt,
                        SunDirection = lit ? World.Sun(light!) : -Vector3.UnitZ, SunIntensity = lit ? scene.SunIntensity : 0,
                        Shadows = settings.Shadows && scene.Shadows
                    };
                }
                else
                {
                    lens.Position = origin + offset;
                    frame = view with { View = lens.View, CameraPosition = lens.Position, Time = 1.5f + i / 60f };
                    start = Stopwatch.GetTimestamp();
                }
                bool ok = output.Present(scene, frame, previewUi: simulate, particles: particles);
                long end = Stopwatch.GetTimestamp();
                if (i >= 0 && i < count)
                {
                    if (simulation != null)
                        simulation[i] = new Simulation(updateMs, particles!.Items.Count, gpu.LastSubmittedParticles,
                            sceneMs,scene.FabricMilliseconds,updateMs-sceneMs);
                    samples[i] = new Sample
                    {
                        Frame = gpu.FrameNumber, Width = gpu.InternalWidth, Height = gpu.InternalHeight,
                        Samples = gpu.Samples, ShadowUpdates = gpu.ShadowMapUpdates, PartialUpdates = gpu.PartialShadowUpdates, Presented = ok,
                        Interval = Stopwatch.GetElapsedTime(previous, end).TotalMilliseconds,
                        Submit = Stopwatch.GetElapsedTime(start, end).TotalMilliseconds - output.PresentMilliseconds,
                        Present = output.PresentMilliseconds, Cpu=gpu.RenderStats, Targets=gpu.EstimatedTargetBytes,
                        PresentBegin=output.PresentStartedQpc, PresentEnd=output.PresentEndedQpc,
                        PresentId=output.SubmittedPresentId, Display=output.LatestDisplayEvent,
                        BudgetFrame=gpu.ResolutionSampleFrame, Decision=gpu.ResolutionDecision, P90=gpu.ResolutionP90Milliseconds,
                        Reuse=gpu.HistoryRetainedOnResize, Upscale=gpu.TemporalUpscaleActive, Cut=cut,
                        ReflectionHistory=gpu.ReflectionHistoryActive, Coverage=gpu.ParticleCoverageActive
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
            if (pacer?.CoarseTimer == true) Console.WriteLine("WARNING: High-resolution frame timer unavailable. Used coarse sleep.");
        }
        finally { DestroyWindow(hwnd); }
        long bytes = gpu.GetResourceStats().TargetBytes;
        using var writer = new StreamWriter(csv);
        writer.WriteLine("index,frame,mode,sync,sun_volume_taa,width,height,samples,shadow_updates,present_ok," +
            "interval_ms,submit_ms,present_ms,gpu_ms,captures_ms,shadows_ms,opaque_ms,setup_reflections_ms," +
            "geometry_ms,deferred_ms,sky_opaque_ms,transparent_ms,post_ms,overlay_ms,target_bytes,partial_updates" +
            (paced ? ",pace_fps,start_interval_ms,wait_ms,start_late_ms" : "") +
            (simulate ? ",simulation_ms,live_particles,submitted_particles" : "") +
            ",legacy_gpu_ms,air_ms,air_read_cpu_ms,fog_smoke_ms,smoke_ms,resolve_ms,effects_ms,meter_ms,temporal_ms,scale_ms,final_copy_ms,ui_ms" +
            ",scene_update_ms,cloth_ms,particle_update_ms,render_submit_ms,scene_sync_ms,visibility_ms,sort_ms,instance_upload_ms,instance_upload_bytes,pose_upload_bytes,particle_draw_gpu_ms" +
            ",internal_scale,budget_frame,budget_p90_ms,decision,retained_history,temporal_upscale,temporal_ssr,particle_coverage,cut,post_bypass" +
            ",present_begin_qpc,present_end_qpc,qpc_frequency,submitted_present_id,displayed_present_id,display_refresh,sync_refresh,sync_qpc");
        for (int i = 0; i < count; i++)
        {
            var s = samples[i];
            var t = s.Gpu;
            var sim = simulation?[i];
            writer.WriteLine($"{i},{s.Frame},{pipeline.PerformanceMode},{sync},{volume?.TemporalAA == true && !Flag("--no-taa")}," +
                $"{s.Width},{s.Height},{s.Samples},{s.ShadowUpdates},{s.Presented},{s.Interval:F6},{s.Submit:F6},{s.Present:F6}," +
                $"{t?.Total:F6},{t?.Captures:F6},{t?.Shadows:F6},{t?.Opaque:F6},{t?.SceneSetupAndReflections:F6}," +
                $"{t?.Geometry:F6},{t?.DeferredLighting:F6},{t?.SkyAndOpaquePasses:F6},{t?.Transparent:F6},{t?.Post:F6},{t?.Overlay:F6},{s.Targets},{s.PartialUpdates}" +
                (pacing == null ? "" : $",60,{pacing[i].StartInterval:F6},{pacing[i].Wait:F6},{pacing[i].StartLate:F6}") +
                (simulation == null ? "" : $",{simulation[i].UpdateMs:F6},{simulation[i].LiveParticles},{simulation[i].SubmittedParticles}") +
                $",{t?.LegacyTotal:F6},{t?.Air:F6},{t?.AirReadCpu:F6},{t?.FogAndSmoke:F6},{t?.Smoke:F6},{t?.Resolve:F6},{t?.PostEffects:F6}" +
                $",{t?.Meter:F6},{t?.Temporal:F6},{t?.Scale:F6},{t?.FinalCopy:F6},{t?.Interface:F6}" +
                $",{sim?.SceneMs:F6},{sim?.ClothMs:F6},{sim?.ParticleMs:F6},{s.Submit-(sim?.UpdateMs??0):F6},{s.Cpu.SceneSyncMs:F6},{s.Cpu.VisibilityMs:F6},{s.Cpu.SortMs:F6}" +
                $",{s.Cpu.InstanceUploadMs:F6},{s.Cpu.InstanceUploadBytes},{s.Cpu.PoseUploadBytes},{t?.ParticleDraw:F6}" +
                $",{(double)s.Width/Width:F6},{s.BudgetFrame},{s.P90:F6},{s.Decision},{s.Reuse},{s.Upscale},{s.ReflectionHistory},{s.Coverage},{s.Cut},{(int)bypass}" +
                $",{s.PresentBegin},{s.PresentEnd},{Stopwatch.Frequency},{s.PresentId},{s.Display?.PresentCount},{s.Display?.PresentRefreshCount},{s.Display?.SyncRefreshCount},{s.Display?.SyncQPCTime}");
        }
        int failed = samples.Count(s => !s.Presented);
        foreach(var group in samples.GroupBy(s=>(s.Width,s.Height)))
            Console.WriteLine($"Tier {group.Key.Width}x{group.Key.Height}: {group.Count()} frames, retained {group.Count(s=>s.Reuse)} transitions");
        Console.WriteLine($"Internal={samples[0].Width}x{samples[0].Height} {samples[0].Samples}x MSAA TargetBytes={bytes} " +
            $"shadowUpdates={samples.Sum(s => s.ShadowUpdates)} partial={samples.Sum(s => s.PartialUpdates)} nonSuccess={failed}/{count} " +
            $"loopFPS={1000 / samples.Average(s => s.Interval):F2}");
        if (pacing != null)
        {
            Console.WriteLine($"successfulPresentFPS={(count - failed) * 1000d / samples.Sum(s => s.Interval):F2}");
            Report("StartInterval", pacing.Select(p => p.StartInterval), paced);
            Report("Wait", pacing.Select(p => p.Wait), paced);
            Report("StartLate", pacing.Select(p => p.StartLate), paced);
        }
        if (simulation != null)
        {
            Report("Simulation (included in Submit)", simulation.Select(s => s.UpdateMs), paced);
            Console.WriteLine($"Average particles live={simulation.Average(s => s.LiveParticles):F1} submitted={simulation.Average(s => s.SubmittedParticles):F1}");
        }
        Report("Interval", samples.Select(s => s.Interval), paced);
        Report("Submit", samples.Select(s => s.Submit), paced);
        Report("Present", samples.Select(s => s.Present), paced);
        Report("GPU", samples.Where(s => s.Gpu.HasValue).Select(s => s.Gpu!.Value.Total), paced);
        if (failed > 0) Console.WriteLine("WARNING: Present returned non-success status. Loop throughput includes these attempts.");
    }

    static void Report(string name, IEnumerable<double> values, bool paced)
    {
        var ms = values.Order().ToArray();
        if (ms.Length == 0) { Console.WriteLine($"{name}: no timing samples"); return; }
        double Q(double p) => ms[(int)Math.Ceiling(ms.Length * p) - 1];
        string tail = paced
            ? $"max={ms[^1]:F3} ms >25ms={ms.Count(x => x > 25)}/{ms.Length} >{2 * Budget:F3}ms={ms.Count(x => x > 2 * Budget)}/{ms.Length}"
            : $">{Budget:F3}ms={ms.Count(x => x > Budget) * 100d / ms.Length:F2}%";
        Console.WriteLine($"{name} n={ms.Length} P50={Q(.5):F3} P95={Q(.95):F3} P99={Q(.99):F3} ms " + tail);
    }
}
