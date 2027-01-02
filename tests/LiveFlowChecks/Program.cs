using CuiGuang.Core;
using CuiGuang.Rendering;
using System.Numerics;

if (args is ["--bench"]) { LiveFlowBench.Run(); return; }
PackageChecks.Run();

foreach (bool warp in new[] { true, false })
{
    using var gpu = new Renderer(forceSoftware: warp);
    if (!warp && gpu.IsSoftware) { Console.WriteLine("Hardware D3D11 unavailable"); continue; }
    Run(gpu);
}

static void Require(bool ok, string message)
{
    if (!ok) throw new InvalidOperationException(message);
}

static FluidSample Read(FluidFieldComponent field, Vector3 p)
{
    Require(field.TrySample(p, out var s) && float.IsFinite(s.Velocity.LengthSquared()) &&
        s.Density is >= 0 and <= 1 && s.Foam is >= 0 and <= 1, $"Missing or invalid sample at {p} on channel {field.Channel}");
    return s;
}

static void Run(Renderer gpu)
{
    var scene = new Scene();
    GameObject Add(string name, Vector3 p = default)
    {
        var obj = new GameObject(name) { Position = p };
        scene.AddObject(obj);
        return obj;
    }
    var stream = Add("Stream").Add(new FluidFieldComponent
    {
        Channel = 1, Size = 8, Resolution = 64, PressureIterations = 7, Readback = true,
        Drive = 20, Current = new(2.5f, 0, 0), Display = FluidDisplay.Hidden
    });
    var tracks = Add("Tracks").Add(new FluidFieldComponent
    {
        Channel = 2, Size = 8, Resolution = 128, Readback = true, TrailsOnly = true,
        FollowCamera = true, Display = FluidDisplay.Hidden
    });
    var inlet = Add("Inlet", -Vector3.UnitX);
    inlet.Add(new FluidEmitterComponent { Channel = 1, Radius = .6f, Density = 16, Velocity = stream.Current, Swirl = 1 });
    var gate = Add("Gate");
    gate.Add(new FluidEmitterComponent { Channel = 1, Brush = FluidBrush.Box, Radius = .09f, RadiusY = 5, Force = 0 });
    var pen = Add("Pen", Vector3.UnitX);
    var brush = pen.Add(new FluidEmitterComponent { Channel = 2, Density = 10, Velocity = new(5, 0, 0) });
    var disc = Add("Disc", new(0, 0, 2));
    disc.Add(new FluidEmitterComponent { Channel = 2, Brush = FluidBrush.Disc, Radius = .5f });

    // Exercise alternating render snapshots and the same readback path used by scripts.
    var buffers = new[] { new RenderSnapshot(), new RenderSnapshot() };
    var particles = new SceneParticles();
    var pipeline = new RenderPipelineAsset { Weather = false, PostProcessing = false };
    int hiddenPasses = 0;
    gpu.Pipeline = new RenderPipeline(pipeline, graph => graph.AddPass("ReadFlow", RenderStage.Transparent, context =>
    {
        bool found = context.TryGetFluid(1, out var texture);
        Require(found == stream.Enabled && !context.TryGetFluid(99, out _), "Fluid channel lookup mismatch");
        if (!found) return;
        Require(texture.Size == stream.Size && texture.Center == Vector3.Zero &&
            texture.Resolution == stream.Resolution && texture.Vertical == stream.Vertical &&
            texture.State.NativePointer != 0 && texture.State.Description.Format == Vortice.DXGI.Format.R16G16B16A16_Float,
            "Invalid borrowed fluid texture or plane metadata");
        if (stream.Display == FluidDisplay.Hidden) hiddenPasses++;
    }));
    int tick = 0, index = 0, reads = 0;
    float cameraX = 0;
    byte[] Draw(bool advance = true)
    {
        if (advance) tick++;
        var copy = buffers[index++ % 2];
        copy.Capture(scene);
        var eye = new Vector3(cameraX, 7, 0);
        var frame = new RenderFrame(96, 96, Matrix4x4.CreateLookAt(eye, eye - Vector3.UnitY, -Vector3.UnitZ),
            Matrix4x4.CreateOrthographic(8, 8, .1f, 20), eye, Vector3.UnitY, 1, tick / 30f, false, false, false, null)
            { Pipeline = pipeline };
        var image = gpu.RenderParticles(copy.Scene, frame, particles);
        reads += gpu.FluidReadbacks;
        return image;
    }
    void Advance(int count) { for (int i = 0; i < count; i++) Draw(); }

    Require(!stream.HasSamples && !tracks.TrySample(Vector3.Zero, out _), "Unexpected initial history");
    Advance(21);
    Require(hiddenPasses > 0 && gpu.ActiveFluidFields == 2 && gpu.FluidEmitterCount == 4 && gpu.FluidSteps > 0 && reads > 0,
        "Missing fields, brushes, simulation steps or asynchronous transfers");
    Require(!stream.TrySample(new(5, 0, 0), out _) && !stream.TrySample(new(0, 2, 0), out _) &&
        !stream.TrySample(new(float.NaN), out _), "Invalid sample position accepted");
    Require(!scene.Clone().Objects.Single(o => o.Name == "Stream").Get<FluidFieldComponent>()!.HasSamples,
        "Scene clone inherited live GPU data");
    var upstream = Read(stream, inlet.Position);
    Require(upstream.Velocity.X > .5f && upstream.Density > .35f, $"Inlet failed {upstream}");
    Require(Read(stream, Vector3.Zero).Solid && Read(stream, pen.Position).Density < .001f, "Thin wall or channel leaked");
    Require(Read(tracks, disc.Position).Solid && !Read(tracks, Vector3.Zero).Solid &&
        Read(tracks, inlet.Position).Density == 0 && Read(tracks, 2 * Vector3.UnitX).Density == 0,
        "Invalid disc, cross-channel write or unwanted advection in stamp mode");
    var hidden = Draw(false).ToArray();
    var pixels = new List<int>();
    foreach (var mode in Enum.GetValues<FluidDisplay>())
    {
        if (mode == FluidDisplay.Hidden) continue;
        stream.Display = mode;
        var visible = Draw(false);
        int changed = 0;
        for (int i = 0; i < visible.Length; i += 4)
            if (Math.Abs(visible[i] - hidden[i]) + Math.Abs(visible[i+1] - hidden[i+1]) +
                Math.Abs(visible[i+2] - hidden[i+2]) > 20) changed++;
        Require(gpu.FluidSteps == 0 && changed > 25, $"Paused simulation advanced or {mode} invisible ({changed} pixels)");
        pixels.Add(changed);
    }

    // Move farther than a brush diameter in one tick. Neither endpoint covers the midpoint.
    var start = pen.Position;
    pen.Position -= 1.2f * Vector3.UnitZ;
    Draw();
    gate.Enabled = pen.Enabled = false;
    Advance(2);
    float stroke = Read(tracks, (start + pen.Position) * .5f).Density;
    Require(stroke > .08f, $"Gap in fast stroke ({stroke})");
    float stamp = Read(tracks, start).Density;
    cameraX = 2;
    Advance(6);
    float faded = Read(tracks, start).Density;
    Require(faded > .3f && faded < stamp && Read(tracks, new(3, 0, 0)).Density == 0 &&
        !tracks.TrySample(new(-3, 0, 0), out _), $"Stamp drifted or failed to fade ({stamp} -> {faded})");
    cameraX = 12;
    Advance(20);
    Require(!tracks.TrySample(start, out _) && Read(tracks, new(11, 0, 0)).Density == 0, "Teleport retained stale data");
    var downstream = Read(stream, start);
    Require(!Read(stream, Vector3.Zero).Solid && downstream.Density > .04f, $"No flow through open gate {downstream}");

    // The stamp centre is at a four-cell intersection and its radius is below one texel.
    pen.Position = new(cameraX, 0, 0);
    brush.Radius = .005f;
    pen.Enabled = true;
    Advance(2);
    Require(Read(tracks, pen.Position).Density > .1f, "Sub-cell brush disappeared at grid intersection");
    tracks.Enabled = false;
    stream.Readback = false;
    Advance(3);
    Require(!tracks.HasSamples && !stream.HasSamples && gpu.ActiveFluidFields == 1 && gpu.FluidReadbacks == 0,
        "Disabled readback or retired field still active");
    stream.Readback = stream.Vertical = true;
    stream.Current = 2 * Vector3.UnitY;
    stream.Resolution = 256;
    Advance(5);
    Require(Read(stream, Vector3.Zero).Velocity.Y > .2f && !stream.TrySample(new(0, 0, 2), out _),
        "Vertical field used wrong axes after resize");
    stream.Enabled = false;
    Draw();
    Require(!stream.HasSamples && gpu.ActiveFluidFields == 0 && gpu.FluidSteps == 0, "Final field not detached");
    Console.WriteLine($"PASS {gpu.DeviceName}  dye {upstream.Density:F3} -> {downstream.Density:F3}, " +
        $"stroke {stroke:F3}, stamp {stamp:F3} -> {faded:F3}, changed pixels [{string.Join(", ", pixels)}], {reads} transfers");
}
