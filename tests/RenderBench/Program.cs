using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using CuiGuang.Core;
using CuiGuang.Rendering;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (args is ["--native-fps", ..]) { NativeFrameBench.Run(args); return; }
if (args is ["--window-output"]) { WindowOutputChecks.Run(); return; }
if (args is ["--mesh-overlay"]) { MeshOverlayChecks.Run(); return; }
if (args is ["--thin-lines"]) { ThinLineChecks.Run(); return; }
if (args is ["--shape-motion"]) { ShapeMotionChecks.Run(); return; }
if (args is ["--surface-light"]) { SurfaceLightChecks.Run(); return; }
if (args is ["--radiance"]) { RadianceChecks.Run(); return; }
if (args is ["--smoke"]) { SmokeChecks.Run(); return; }
if (args.Contains("--quality")) { RenderQualityChecks.Run(); return; }
if (args.Contains("--instances")) { InstanceChecks.Run(); return; }
if (args.Contains("--all-quality"))
{
    InstanceChecks.Run();
    FrameRateChecks.Run();
    RenderQualityChecks.Run();
    PostQualityChecks.Run();
    ThinLineChecks.Run();
    LightQualityChecks.Run();
    SurfaceLightChecks.Run();
    VisualComponentsChecks.Run();
    PipelineChecks.Run();
    return;
}
if (args.Contains("--light-quality")) { LightQualityChecks.Run(); return; }
if (args.Contains("--post-quality")) { PostQualityChecks.Run(); return; }
if (args.Contains("--visual-components")) { VisualComponentsChecks.Run(); return; }
if (args.Contains("--frame-modes")) { FrameRateChecks.Run(); return; }
if (args.Contains("--pipeline"))
{
    PipelineChecks.Run();
    return;
}
if (args.Contains("--clusters"))
{
    ClusterChecks.Run(args.Contains("--million"), args.Contains("--timings"));
    return;
}
if (args is ["--character", var modelPath, ..] && (args.Length == 2 || args is [_, _, "--prewarm"]))
{
    CharacterBench.Run(modelPath, args.Length == 3);
    return;
}
if (args is ["--compare", var before, var after])
{
    FrameChecks.Compare(before, after);
    return;
}
var native = typeof(Scene).Assembly.GetType("CuiGuang.Core.NativeEngine")?.GetProperty("Backend")?.GetValue(null);
if (args.Contains("--require-rust") && !Equals(native, "Rust")) throw new InvalidOperationException("Rust disabled");
if (args.Contains("--profiles"))
{
    ProfileChecks.Run();
    return;
}
if (args.Contains("--sprites"))
{
    SpriteChecks.Run();
    return;
}
if (args.Contains("--water"))
{
    WaterChecks.Run();
    return;
}
if (args is ["--water-surface"]) { WaterSurfaceChecks.Run(); return; }
if (args is ["--rain-film"]) { RainFilmChecks.Run(); return; }
if (args.Contains("--gi"))
{
    IndirectLightChecks.Run();
    return;
}
using var gpu = new Renderer();
if (gpu.IsSoftware) throw new InvalidOperationException("Hardware D3D11 required for this benchmark.");
Console.WriteLine($"{gpu.DeviceName} | {gpu.Samples}x MSAA | {native ?? "baseline"} | {Environment.Version}");
const int frames = 120, warmup = 32;
var dump = Array.IndexOf(args, "--dump");
if (dump >= 0) Directory.CreateDirectory(args[dump + 1]);
if (args.Contains("--ao"))
{
    OcclusionBench.Run(gpu, dump >= 0 ? args[dump + 1] : null);
    return;
}
bool capture = args.Contains("--captures");
bool instanceTimings = args.Contains("--instance-timings");
if (instanceTimings) gpu.EnableGpuProfiling = true;
if (capture && dump < 0) throw new ArgumentException("--captures requires --dump <folder>");
var shadowDraws = typeof(Renderer).GetProperty("ShadowDrawCalls")?.GetMethod?.CreateDelegate<Func<int>>(gpu);
var modes = instanceTimings ? new[] {"StaticInstances", "Instances"} :
    args.Contains("--effects") ? new[] {"Fly", "NoAO", "NoBloom", "NoPostLights"} :
    new[] {"Fly", "Drag", "SSR+DoF", "Instances", "StaticInstances"};
foreach (string mode in modes)
{
    bool dense = mode.EndsWith("Instances");
    var scene = dense ? World.Create() : Garden.Create();
    var env = new EnvironmentComponent();
    if (mode == "SSR+DoF") { env.Reflections = .85f; env.Aperture = 4; }
    if (mode is "NoAO" or "NoPostLights") env.AmbientOcclusion = 0;
    if (mode is "NoBloom" or "NoPostLights") env.Bloom = 0;
    scene.Objects[1].Components.Add(env);
    if (dense)
    {
        var template = World.Primitive("立方体");
        for (int z = 0; z < 64; ++z)
        for (int x = 0; x < 64; ++x)
        {
            var cube = template.Clone();
            cube.Scale = new(.36f, .25f + (x * 3 + z * 7) % 13 * .068f, .36f);
            cube.Position = new((x - 32) * .55f, cube.Scale.Y / 2, 5 - z * .55f);
            scene.Objects.Add(cube);
        }
    }
    var subject = dense ? scene.Objects[32 + 3] : scene.Objects.Single(o => o.Name == "朱漆山门");
    var origin = subject.Position;
    var cam = new FlyCamera();
    int w = dense ? 1280 : 1920, h = dense ? 720 : 1080;
    var data = new RenderFrame(w, h, cam.View, cam.Projection((float)w/h), cam.Position,
        World.Sun(scene.Objects[1]), 1, 0, true, false, false, subject);
    var samples = new double[frames];
    var submit = new double[frames];
    var timings = instanceTimings ? new InstanceTimings(frames) : null;
    var pixels = new byte[w*h*4];
    long bytes = 0;
    int updates = 0, draws = 0;
    for (int i = -warmup; i < frames; i++)
    {
        float t = i / 60f, s = MathF.Sin(t * MathF.PI);
        cam.Position = dense ? new(0, 6, 10) : new(2.9f*s, 2.15f, 9+2.2f*(MathF.Cos(t*MathF.PI)-1));
        cam.Look(dense ? 0 : -.43f*s, dense ? -.41f : .095f*MathF.Cos(t*2*MathF.PI));
        if (mode is "Drag" or "Instances") subject.Position = origin + new Vector3(.2f*s, .3f*s, 0);
        var frame = data with { CameraPosition = cam.Position, View = cam.View, Time = t };
        long alloc = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        if (!gpu.TrySubmit(scene, frame)) throw new InvalidOperationException("Frame queue full");
        long sent = Stopwatch.GetTimestamp();
        // Exactly one outstanding frame. Include GPU completion and the full CPU copy; no refresh-rate cap.
        long ready = sent;
        while (!gpu.TryReadLatest(pixels, w*4, out _))
        {
            Thread.SpinWait(40);
            if (Stopwatch.GetElapsedTime(sent).TotalSeconds > 10) throw new TimeoutException();
            if (instanceTimings) ready = Stopwatch.GetTimestamp();
        }
        if (i < 0) continue;
        samples[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        submit[i] = Stopwatch.GetElapsedTime(start, sent).TotalMilliseconds;
        bytes += GC.GetAllocatedBytesForCurrentThread() - alloc;
        timings?.Record(gpu, i, submit[i], samples[i], Stopwatch.GetElapsedTime(sent, ready).TotalMilliseconds);
        updates += gpu.ShadowMapUpdates;
        draws += shadowDraws?.Invoke() ?? 0;
        if (capture && i % 15 == 0)
            File.WriteAllBytes(Path.Combine(args[dump+1], $"{mode}-{w}x{h}-{i:D3}.bgra"), pixels);
    }
    if (dump >= 0) File.WriteAllBytes(Path.Combine(args[dump+1], $"{mode}-{w}x{h}.bgra"), pixels);
    if (capture) { Console.WriteLine($"Captured {mode}, last frame {gpu.VisibleTriangleCount} triangles"); continue; }
    timings?.Report(gpu, mode, dump < 0 ? null : args[dump + 1]);
    Array.Sort(samples);
    Array.Sort(submit);
    Console.WriteLine($"{mode,-16} {w}x{h} mean={samples.Average():F3} p50={samples[59]:F3} p95={samples[113]:F3} submitP50={submit[59]:F3} submitP95={submit[113]:F3} ms >25={samples.Count(x=>x>25)} B/frame={bytes/frames} mainDraws={gpu.DrawCalls} shadowUpdates={updates} shadowDraws={(shadowDraws == null ? "n/a" : draws.ToString())} tris={gpu.VisibleTriangleCount}");
}
