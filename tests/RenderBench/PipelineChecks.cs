using System.Numerics;
using CuiGuang.Core;
using CuiGuang.Rendering;
using Vortice.Mathematics;

internal static class PipelineChecks
{
    static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static void Run()
    {
        foreach (bool warp in new[] { true, false })
        {
            using var renderer = new Renderer(warp);
            if (!warp && renderer.IsSoftware) continue;
            CheckViewModes(renderer);
            CheckRenderer(renderer);
            CheckDeferredTransmission(renderer);
            CheckPresets(renderer);
            CheckSampling(renderer);
            CheckStills(renderer);
            CheckToonEdges(renderer);
            CheckToonLights(renderer);
            CheckToonMaterials(renderer);
            CheckToonHairShadow(renderer);
            CheckWaveShading(renderer);
            CheckSky(renderer);
            Console.WriteLine($"PASS pipeline, {renderer.DeviceName}, {renderer.Samples}x MSAA");
        }
    }

    static void CheckDeferredTransmission(Renderer gpu)
    {
        const int size = 64, center = (size / 2 * size + size / 2) * 4;
        var scene = World.Create(true);
        var cube = SceneObjectFactory.Create(scene,"cube");
        cube.Tint = new(.52f,.52f,.52f,1);
        var slot = cube.MaterialSlots[0] = new MaterialSlot { Roughness=.75f, Metallic=0, Emission=0 };
        var blue = new SurfaceSettings { Transmission=new Vector3(0,0,3) };
        var eye = new Vector3(0,0,4);
        var frame = new RenderFrame(size,size,Matrix4x4.CreateLookAt(eye,Vector3.Zero,Vector3.UnitY),
            Matrix4x4.CreateOrthographic(2,2,.1f,20),eye,new(.6f,0,-.8f),1,0,false,false,false,null);
        foreach (var mode in new[] { RenderPerformance.Balanced, RenderPerformance.Quality })
        {
            if (mode==RenderPerformance.Quality && gpu.MaxSamples==1) continue;
            var deferred = new RenderPipelineAsset(RenderPipelinePreset.HDRP)
                { PerformanceMode=mode, PostProcessing=false, Weather=false, WaterReflections=false };
            var forward = deferred with { Path=RenderPath.Forward };
            byte[] Draw(RenderPipelineAsset asset) => gpu.Render(scene,frame with { Pipeline=asset }).ToArray();
            long Targets() => gpu.GetResourceStats().TargetBytes;
            slot.Surface=null;
            slot.Emission=0;
            bool supportsNarrow = mode==RenderPerformance.Balanced;
            if (!supportsNarrow)
            {
                // Query the actual device before asserting allocation sizes on 4x hardware.
                var pipeline = gpu.Pipeline;
                gpu.Pipeline = new RenderPipeline(forward, graph => graph.AddPass("ProbeR16",RenderStage.Shadows,
                    c => supportsNarrow=c.Device.CheckMultisampleQualityLevels(Vortice.DXGI.Format.R16_Float,4)>0));
                try { Draw(forward); }
                finally { gpu.Pipeline=pipeline; }
            }
            var plainForward = Draw(forward);
            long baseBytes = Targets(), samples = gpu.Samples;
            slot.Emission=.75f;
            var glowForward = Draw(forward);
            slot.Surface=blue;
            var blueForward = Draw(forward);
            slot.Emission=0;
            slot.Surface=null;
            var plain = Draw(deferred);
            long narrowBytes = Targets();
            CheckNear(plainForward,plain,"Deferred ordinary surface");
            slot.Emission=.75f;
            var glow = Draw(deferred);
            CheckNear(glowForward,glow,"Deferred scalar emission");
            Check(glow[center+1]>plain[center+1]+10 && Targets()==narrowBytes,
                "Scalar emission was lost or unnecessarily expanded the G-buffer");
            slot.Surface=blue;
            var transmitted = Draw(deferred);
            long wideBytes = Targets();
            CheckNear(blueForward,transmitted,"Deferred blue transmission on the first frame");
            Check(transmitted[center]>glow[center]+10 && Math.Abs(transmitted[center+2]-glow[center+2])<=1,
                "Blue transmission lost or leaked into another channel");
            long pixels = size*size*samples;
            Check(wideBytes-baseBytes==24*pixels && wideBytes-narrowBytes==(supportsNarrow ? 6*pixels : 0),
                $"Unexpected {samples}x G-buffer bytes, forward {baseBytes}, ordinary {narrowBytes}, transmission {wideBytes}");
            slot.Surface=null;
            Check(Draw(deferred).SequenceEqual(glow) && Targets()==wideBytes,
                "Stale transmission or premature G-buffer shrink");
            slot.Surface=blue;
            Check(Draw(deferred).SequenceEqual(transmitted),"Transmission did not return on re-entry");
            slot.Surface=null;
            if (supportsNarrow)
            {
                for (int i=0; i<119; i++) gpu.Render(scene,frame with { Pipeline=deferred });
                Check(Targets()==wideBytes,"Transmission retention was not reset on re-entry");
                Check(Draw(deferred).SequenceEqual(glow) && Targets()==narrowBytes,
                    "Deferred buffer did not shrink cleanly after 120 frames");
            }
            slot.Surface=blue;
            Check(Draw(deferred).SequenceEqual(transmitted) && Targets()==wideBytes,
                "G-buffer did not expand on the first frame after shrink");
            Check(Draw(forward).SequenceEqual(blueForward) && Targets()==baseBytes,
                "Forward switch retained the transmission target");
            Draw(deferred);
            slot.Surface=null;
            gpu.Render(scene,frame with { Pipeline=deferred, Width=size-1 });
            Check(Draw(deferred).SequenceEqual(glow) && Targets()==narrowBytes,
                "Resize retained the previous transmission format or its contents");
        }
    }

    sealed class ProgressLog(CancellationTokenSource? stop=null) : IProgress<int>
    {
        public int Percent;
        public void Report(int value)
        {
            Check(value > Percent && value <= 100,"Invalid still progress");
            Percent = value;
            stop?.Cancel();
        }
    }

    static void CheckStills(Renderer gpu)
    {
        var scene = World.Create(true);
        var cube = SceneObjectFactory.Create(scene,"cube");
        cube.Rotation = new(0,0,23);
        cube.Tint = new(.9f,.55f,.25f,1);
        const int w=65, h=51;
        var eye = new Vector3(0,0,4);
        var frame = new RenderFrame(w,h,Matrix4x4.CreateLookAt(eye,Vector3.Zero,Vector3.UnitY),
            Matrix4x4.CreateOrthographic(3,2.35f,.1f,20),eye,Vector3.UnitZ,1,0,false,false,false,null)
        {
            Pipeline = new RenderPipelineAsset { Path=RenderPath.Deferred, AdaptiveShading=true },
            TransparentBackground=true, ViewMode=SceneViewMode.Unlit
        };
        var report = new ProgressLog();
        var still = gpu.RenderStill(scene,frame,16,report);
        int center = w*h/2*4;
        Check(still[3]==0 && still[center+3]==255 && report.Percent==100,"Still alpha and progress");
        var edges = new HashSet<byte>();
        for (int i=0; i<still.Length; i+=4)
        {
            if (still[i+3] is 0 or 255) continue;
            edges.Add(still[i+3]);
            for (int k=0; k<3; k++) Check(Math.Abs(still[i+k]-still[center+k])<=2,
                "Transparent still has dark or tinted edges");
        }
        Check(edges.Count>4,"Still lost subpixel coverage");
        using var stop = new CancellationTokenSource();
        try
        {
            gpu.RenderStill(scene,frame,4,new ProgressLog(stop),stop.Token);
            throw new InvalidOperationException("Still ignored cancellation");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) {}
        Check(still.SequenceEqual(gpu.RenderStill(scene,frame,16)),"Still cancellation leaked into next render");
        var volume = SceneObjectFactory.Create(scene,"empty").Add(new PostProcessVolumeComponent
            { TemporalAA=true, Profile=new PostProcessProfile { MotionBlur=1 } });
        var lit = frame with { TransparentBackground=false, ViewMode=SceneViewMode.Lit };
        var stable = gpu.RenderStill(scene,lit,4);
        volume.TemporalAA=false;
        volume.Profile=volume.Profile with { MotionBlur=0 };
        Check(stable.SequenceEqual(gpu.RenderStill(scene,lit,4)),"Still blended a temporal history");
        Console.WriteLine($"PASS linear still export, straight alpha, shutter, cancellation, {gpu.DeviceName}");
    }

    static void CheckSampling(Renderer gpu)
    {
        const int w = 167, h = 109;
        var scene = World.Create(true);
        var sphere = SceneObjectFactory.Create(scene,"sphere");
        sphere.Scale = new(1.4f);
        sphere.Metallic = .96f;
        sphere.Roughness = .1f;
        var eye = new Vector3(0,0,4);
        var frame = new RenderFrame(w,h,Matrix4x4.CreateLookAt(eye,Vector3.Zero,Vector3.UnitY),
            Matrix4x4.CreateOrthographic(3.5f,2.3f,.1f,20),eye,new(.35f,.3f,1),1,0,false,false,false,null);
        byte[] Draw(RenderPipelineAsset asset, SceneViewMode mode = SceneViewMode.Lit) =>
            gpu.Render(scene,frame with { Pipeline=asset, ViewMode=mode }).ToArray();
        var hd = RenderPipelineAsset.ForPreset(RenderPipelinePreset.HDRP) with { PostProcessing=false, AdaptiveShading=true };
        Check(hd.SpecularAA && !new RenderPipelineAsset().SpecularAA, "Specular AA defaults");
        foreach (var path in new[] { RenderPath.Forward,RenderPath.Deferred })
        {
            var filtered = hd with { Path=path };
            var raw = filtered with { SpecularAA=false };
            Check(!Draw(filtered).SequenceEqual(Draw(raw)), $"{path} specular AA ignored");
            Check(Draw(filtered,SceneViewMode.Roughness).SequenceEqual(Draw(raw,SceneViewMode.Roughness)),
                $"{path} specular AA changed authored roughness");
        }
        var plate = SceneObjectFactory.Create(scene,"cube");
        plate.Rotation = new(3,4,21);
        plate.Position = new(.61f,0,.55f);
        plate.Tint = new(.05f,.7f,.1f,1);
        sphere.Tint = new(.85f,.05f,.05f,1);
        var perSample = hd with { AdaptiveShading=false };
        var reference = Draw(perSample);
        var bytes = gpu.GetResourceStats().TargetBytes;
        var adaptive = Draw(hd);
        CheckNear(reference,adaptive,"MSAA depth and material boundaries");
        if (gpu.Samples==1) Check(adaptive.SequenceEqual(reference),"Adaptive path changed 1× output");
        Check(reference.SequenceEqual(Draw(perSample)) && gpu.GetResourceStats().TargetBytes==bytes,
            "Adaptive mask leaked after opt-out");
        plate.Tint = plate.Tint with { W=.45f };
        CheckNear(Draw(perSample),Draw(hd),"Adaptive MSAA with transparency");
        if (!gpu.IsSoftware) return;
        // Base and emission have different hues. A single scalar in the G-buffer
        // cannot represent their combination, even when there's no emission map.
        plate.Tint = Vector4.One;
        plate.Position = new(0,0,1);
        var graph = new SurfaceGraph { LiveShader=true, Output=1, EmissionMapInput=2, Emission=2,
            Nodes=[new() { Id=1, Kind=SurfaceNodeKind.Color, Rgb=0x000000 },
                   new() { Id=2, Kind=SurfaceNodeKind.Color, Rgb=0x00FF00 }] };
        plate.MaterialSlots[0] = new MaterialSlot { Shader=graph.CompileShader() };
        var lit = Draw(hd);
        int at = (h/2*w+w/2)*4;
        Check(gpu.GraphCompileError==null && lit[at+1]>lit[at+2]+90,
            "Deferred graph lost independent emission " + gpu.GraphCompileError);
    }

    static void CheckViewModes(Renderer gpu)
    {
        var scene = World.Create(true);
        var cube = SceneObjectFactory.Create(scene, "cube");
        cube.Tint = new(.8f, .4f, .2f, 1);
        const int size = 65, center = (size * size / 2) * 4;
        foreach (var path in new[] { RenderPath.Forward, RenderPath.Deferred })
        {
            var eye = new Vector3(0, 0, 5);
            var frame = new RenderFrame(size, size, Matrix4x4.CreateLookAt(eye, Vector3.Zero, Vector3.UnitY),
                Matrix4x4.CreateOrthographic(3, 3, .1f, 100), eye, Vector3.UnitY, 1, 0, true, false, false, cube)
                { Pipeline = new RenderPipelineAsset { Path = path } };
            void CheckColor(RenderFrame input, int r, int g, int b)
            {
                var pixel = gpu.Render(scene, input).AsSpan(center, 4);
                Check(Math.Abs(pixel[2]-r) <= 3 && Math.Abs(pixel[1]-g) <= 3 && Math.Abs(pixel[0]-b) <= 3,
                    $"{path} {input.ViewMode} expected RGB {r},{g},{b}, got {pixel[2]},{pixel[1]},{pixel[0]}");
            }
            var lit = gpu.Render(scene, frame).ToArray();
            var unlit = frame with { ViewMode = SceneViewMode.Unlit };
            CheckColor(unlit, 204, 102, 51);
            CheckColor(unlit with { SunDirection = Vector3.UnitZ, SunIntensity = 8 }, 204, 102, 51);
            var normal = frame with { ViewMode = SceneViewMode.WorldNormal };
            CheckColor(normal, 128, 128, 255);
            eye = new(5, 0, 0);
            CheckColor(normal with { View = Matrix4x4.CreateLookAt(eye, Vector3.Zero, Vector3.UnitY),
                CameraPosition = eye }, 255, 128, 128);
            Check(gpu.Render(scene, frame).SequenceEqual(lit), $"{path} failed to restore lit shading");
            Console.WriteLine($"PASS scene view modes, {path}, {gpu.DeviceName}");
        }
    }

    static void CheckWaveShading(Renderer gpu)
    {
        // At a grazing angle, one crest hides the next. Their depth jumps
        // should not turn into ink lines across the open sea.
        var scene = World.Create(true);
        var sea = SceneObjectFactory.Create(scene, "water");
        sea.Scale = new(48, 1, 48);
        sea.Tint = sea.Tint with { W = 1 };
        var flow = sea.Get<WaterFlowComponent>()!;
        flow.WaveHeight = .7f;
        flow.WaveLength = 8;
        flow.Speed = flow.Foam = flow.Ripples = flow.Interaction = 0;
        const int w = 192, h = 128;
        var eye = new Vector3(0, 1.8f, 8);
        var frame = new RenderFrame(w, h, Matrix4x4.CreateLookAt(eye, Vector3.Zero, Vector3.UnitY),
            Matrix4x4.CreatePerspectiveFieldOfView(.8f, (float)w/h, .1f, 100), eye,
            new(.1f, .8f, .6f), 1, .35f, false, false, false, null);
        foreach (var path in new[] { RenderPath.Forward, RenderPath.Deferred })
        {
            var cel = RenderPipelineAsset.ForPreset(RenderPipelinePreset.Toon) with { Path = path };
            var raw = frame with { Pipeline = cel with { PostProcessing = false } };
            var source = gpu.Render(scene, raw).ToArray();
            var toon = gpu.Render(scene, frame with { Pipeline = cel });
            Check(gpu.VisibleTriangleCount > 100, "Missing displaced wave grid");
            int ink = 0;
            for (int i = 1; i < toon.Length; i += 4)
                if (source[i] - toon[i] > 75) ink++;
            Check(ink < w / 4, $"Toon {path} painted {ink} dark pixels across wave crests");
            Check(!gpu.Render(scene, raw with { Time = .85f }).SequenceEqual(source), "Missing wave motion");
            Console.WriteLine($"PASS toon waves, {path}, {gpu.DeviceName}, {ink} dark pixels");
        }

        // A bright panorama should remain bright overhead, while neighbouring
        // crests screen part of its reflection in the lightweight water pass.
        World.FindPrimaryLight(scene)!.Add(new EnvironmentComponent {
            Panorama = new TextureMap("sky", 2, 1, [255,255,255,255, 255,255,255,255])
        });
        byte[] Water(RenderPipelinePreset preset) => gpu.Render(scene, frame with {
            Pipeline = RenderPipelineAsset.ForPreset(preset) with { WaterReflections = false, PostProcessing = false }
        }).ToArray();
        var baseline = Water(RenderPipelinePreset.BuiltIn);
        var urp = Water(RenderPipelinePreset.URP);
        Check(baseline.AsSpan(0,4*w).SequenceEqual(urp.AsSpan(0,4*w)), "URP changed the panorama itself");
        int masked = 0;
        for (int i = 1; i < urp.Length; i += 4)
            if (baseline[i] - urp[i] > 8) masked++;
        Check(masked > w, $"Missing URP crest masking under a panorama ({masked} pixels)");
    }

    static void CheckSky(Renderer gpu)
    {
        var scene = World.CreateEditorScene(true);
        var camera = World.FindMainCamera(scene)!.Get<CameraComponent>()!;
        var env = World.FindPrimaryLight(scene)!.Add(new EnvironmentComponent());
        const int size = 65, center = (size * size / 2) * 4;
        var frame = new RenderFrame(size, size, Matrix4x4.Identity,
            Matrix4x4.CreatePerspectiveFieldOfView(1, 1, .1f, 100), Vector3.Zero,
            Vector3.UnitY, 1, 0, false, false, false, null)
            { Pipeline = new RenderPipelineAsset { PostProcessing = false } };
        byte[] Draw() => gpu.Render(scene, frame).ToArray();
        var original = Draw();
        // Red across the centre of the panorama (-Z), blue across the seam (+Z).
        var pixels = new byte[16 * 8 * 4];
        for (int i = 0; i < 16 * 8; i++)
        {
            pixels[4*i + (i % 16 is >= 4 and < 12 ? 2 : 0)] = 255;
            pixels[4*i + 3] = 255;
        }
        env.Panorama = new TextureMap("sky", 16, 8, pixels);
        var front = Draw();
        Check(front[center+2] > front[center]+80, "Panorama must face -Z");
        env.SkyRotation = 180;
        var back = Draw();
        Check(back[center] > back[center+2]+80, "Panorama rotation");
        env.SkyBrightness = 0;
        Check(Draw()[center] < 10, "Sky brightness");
        env.SkyBrightness = 1;
        camera.SolidBackground = true;
        var clear = Draw();
        env.Panorama = null;
        Check(clear.SequenceEqual(Draw()) && !clear.SequenceEqual(back), "Camera solid background overrides sky");
        camera.SolidBackground = false;
        Check(original.SequenceEqual(Draw()), "Procedural sky restored after clearing panorama");

        var secondary = new GameObject("Secondary camera");
        secondary.Add(new CameraComponent { IsMain = false, SolidBackground = true, ClearColor = camera.ClearColor });
        scene.AddObject(secondary);
        Check(clear.SequenceEqual(gpu.Render(scene, frame with { CameraOverride = secondary }).ToArray()),
            "Preview must use the selected camera's background");
        Check(original.SequenceEqual(Draw()), "Preview must leave the main camera unchanged");

        // The HDRP tone curve must distinguish low radiances without lifting true black.
        camera.ClearColor = new(0,.035f,.07f,1);
        frame = frame with { Pipeline = RenderPipelineAsset.ForPreset(RenderPipelinePreset.HDRP)
            with { PostProcessing = false } };
        var shadow = Draw();
        Check(shadow[center+2] == 0 && shadow[center+1] > 0 && shadow[center] > shadow[center+1],
            "HDRP clipped the near-black sky gradient");
    }

    static void CheckPresets(Renderer gpu)
    {
        var scene = World.Create(true);
        var ball = SceneObjectFactory.Create(scene, "sphere");
        ball.Scale = new(2);
        ball.Tint = new(.91f, .41f, .18f, 1);
        var eye = new Vector3(0, 0, 5);
        var frame = new RenderFrame(192, 192, Matrix4x4.CreateLookAt(eye, Vector3.Zero, Vector3.UnitY),
            Matrix4x4.CreateOrthographic(3,3,.1f,30), eye, new(.75f,.35f,.6f), 1, 0, true, false, false, null);
        byte[] Draw(RenderPipelineAsset asset) => gpu.Render(scene, frame with { Pipeline = asset }).ToArray();
        var builtIn = gpu.Render(scene, frame).ToArray();
        var urp = Draw(RenderPipelineAsset.ForPreset(RenderPipelinePreset.URP));
        Check(gpu.PassNames.Contains("ForwardOpaque") && !gpu.PassNames.Contains("WaterReflection") &&
            !urp.SequenceEqual(builtIn), "URP should apply lightweight forward defaults");
        var hd = Draw(RenderPipelineAsset.ForPreset(RenderPipelinePreset.HDRP));
        Check(gpu.PassNames.Contains("DeferredLighting") && gpu.PassNames.Contains("WaterReflection") &&
            !hd.SequenceEqual(builtIn), "HDRP should use deferred lighting and filmic output");
        var cel = RenderPipelineAsset.ForPreset(RenderPipelinePreset.Toon);
        var toon = Draw(cel);
        Check(gpu.PassNames.Contains("ForwardOpaque") && !toon.SequenceEqual(urp), "Toon shading");
        var noPost = Draw(cel with { PostProcessing = false });
        int outlines = 0;
        for (int i = 2; i < toon.Length; i += 4)
            if (noPost[i] - toon[i] > 75) outlines++;
        Check(outlines > 100, $"Missing toon outline ({outlines} dark pixels)");
        CheckNear(toon, Draw(cel with { Path = RenderPath.Deferred }), "Toon path override");
        Check(builtIn.SequenceEqual(Draw(RenderPipelineAsset.ForPreset(RenderPipelinePreset.BuiltIn))),
            "Preset switch left the built-in pipeline modified");
    }

    static void CheckToonEdges(Renderer gpu)
    {
        const int size = 64, left = size / 4;
        var scene = World.Create(true);
        // Offset the horizontal edges by half a pixel for MSAA. The vertical
        // edges stay pixel-aligned so the two sides can be checked separately.
        SceneObjectFactory.Create(scene, "quad").Position = new(0, 1f / size, 0);
        var cel = RenderPipelineAsset.ForPreset(RenderPipelinePreset.Toon);
        var eye = new Vector3(0, 0, 5);
        var frame = new RenderFrame(size, size, Matrix4x4.CreateLookAt(eye, Vector3.Zero, Vector3.UnitY),
            Matrix4x4.CreateOrthographic(2, 2, .01f, 24), eye, Vector3.UnitZ, 1, 0, false, false, false, null)
            { Pipeline = cel, TransparentBackground = true };
        var source = gpu.Render(scene, frame with { Pipeline = cel with { PostProcessing = false } }).ToArray();
        var outlined = gpu.Render(scene, frame);
        Check(source[3] == 0 && source[(size * size / 2 + left) * 4 + 3] == 255, "Expected opaque quad on transparent sky");
        int partialPixels = 0;
        for (int i = 0; i < source.Length; i += 4)
        {
            Check(outlined[i+3] == source[i+3], "Toon outline changed background coverage");
            if (source[i+3] is 0 or 255) continue;
            partialPixels++;
            Check(source[i+1] - outlined[i+1] > 50, "Missing toon ink on a partially covered edge");
        }
        Check(gpu.Samples == 1 || partialPixels > 0, "Missing multisample edge coverage");

        var back = SceneObjectFactory.Create(scene, "quad");
        back.Scale = new(2);
        back.Position = -Vector3.UnitZ;
        var layered = gpu.Render(scene, frame);
        int Green(int x) => layered[4 * (size * size / 2 + x) + 1];
        Check(Green(left + 8) - Green(left) > 35, "Missing toon line on the foreground object");
        Check(Green(left - 8) > 100 && Math.Abs(Green(left - 8) - Green(left - 1)) < 8,
            "Toon line spilled onto the rear object");
        int adjacent = Green(left + 1);
        layered = gpu.Render(scene, frame with { ToonOutlineWidth = 2 });
        Check(adjacent - Green(left + 1) > 35 && Math.Abs(adjacent - Green(left + 2)) < 8,
            "Supersampled toon outline width");
        layered = gpu.Render(scene, frame with { Projection = Matrix4x4.CreateOrthographic(2,2,.01f,10_000) });
        Check(Green(left + 8) - Green(left) > 35, "Ortho clip range changed toon edge detection");
    }

    static void CheckToonLights(Renderer gpu)
    {
        // A neutral fill on dark paint should retain its hue even at close
        // range. Polishing the same surface should add a distinct glint.
        const int size = 65, center = size * size / 2 * 4;
        var scene = World.Create(true);
        var quad = SceneObjectFactory.Create(scene, "quad");
        quad.Tint = new(.52f,.2f,.13f,1);
        quad.Roughness = 1;
        var eye = new Vector3(0,0,5);
        var cel = RenderPipelineAsset.ForPreset(RenderPipelinePreset.Toon) with { PostProcessing = false };
        var frame = new RenderFrame(size, size, Matrix4x4.CreateLookAt(eye, Vector3.Zero, Vector3.UnitY),
            Matrix4x4.CreateOrthographic(2,2,.1f,30), eye, Vector3.UnitZ, 0, 0, false, false, false, null)
            { Pipeline = cel };
        var ambient = gpu.Render(scene, frame)[center+2];
        var lamp = SceneObjectFactory.Create(scene, "empty");
        lamp.Position = new(0,0,.45f);
        lamp.Add(new PointLightComponent { Color = Vector3.One, Intensity = 18, Range = 3 });
        var matte = gpu.Render(scene, frame).ToArray();
        Check(matte[center+2] > ambient+15 && matte[center+2] > matte[center+1]+40,
            "Toon fill lost painted color");
        quad.Roughness = .15f;
        var polished = gpu.Render(scene, frame).ToArray();
        Check(polished[center+1] > matte[center+1]+30, "Missing toon glint");
        var deferred = cel with { Path = RenderPath.Deferred, LightTiles = false };
        CheckNear(polished, gpu.Render(scene, frame with { Pipeline = deferred }), "Toon local light paths");

        scene.Objects.Remove(lamp);
        quad.Metallic = 1;
        int front = gpu.Render(scene, frame)[center+2];
        eye.Y = -1.7f;
        var oblique = frame with { View = Matrix4x4.CreateLookAt(eye, Vector3.Zero, Vector3.UnitY), CameraPosition = eye };
        Check(gpu.Render(scene, oblique)[center+2] > front+30, "Missing view-dependent toon metal reflection");
    }

    static void CheckToonMaterials(Renderer gpu)
    {
        // A backlit matte surface isolates the shade palette from the light bands.
        const int size = 33, center = size * size / 2 * 4;
        var scene = World.Create(true);
        var quad = SceneObjectFactory.Create(scene, "quad");
        quad.Scale = new(2);
        var slot = quad.MaterialSlots[0] = new MaterialSlot { Roughness = 1 };
        var eye = new Vector3(0,0,5);
        var frame = new RenderFrame(size, size, Matrix4x4.CreateLookAt(eye, Vector3.Zero, Vector3.UnitY),
            Matrix4x4.CreateOrthographic(2,2,.1f,30), eye, new(0,.8f,-.6f), 1, 0, false, false, false, null);
        var cel = RenderPipelineAsset.ForPreset(RenderPipelinePreset.Toon) with { PostProcessing = false };
        byte[] Draw(RenderPipelineAsset pipeline, ToonSettings? settings)
        {
            slot.Toon = settings;
            return gpu.Render(scene, frame with { Pipeline = pipeline }).ToArray();
        }

        var generic = new ToonSettings(ToonMaterialKind.Generic);
        var shade = Draw(cel, generic);
        var face = Draw(cel, new ToonSettings(ToonMaterialKind.Face));
        Check(face[center+1] > shade[center+1] + 5, "Toon face lost shadow brightness");
        var warm = generic with { ShadeColor = "#FF4030", DeepShadeColor = "#CE2010" };
        var tinted = Draw(cel, warm);
        Check(tinted[center+2] > tinted[center] + 20 && tinted[center] < shade[center] - 10,
            "Toon shade color override ignored");
        CheckNear(tinted, Draw(cel with { Path = RenderPath.Deferred }, warm), "Toon material paths");
        var standard = new RenderPipelineAsset { PostProcessing = false };
        Check(Draw(standard, null).SequenceEqual(Draw(standard, warm)), "Toon material changed built-in shading");

        frame = frame with { SunDirection = Vector3.UnitY };
        int a = Draw(cel, generic with { Step = 0 })[center+1];
        int b = Draw(cel, generic with { Step = 1 })[center+1];
        Check(Math.Abs(a - b) > 10, "Toon shadow threshold ignored at grazing incidence");
    }

    static void CheckToonHairShadow(Renderer gpu)
    {
        // The strand covers columns 28..35, 1.5 pixels in front of the face.
        // Only sample the face, beyond the strand's physical shadow.
        const int size = 64;
        const float pixel = 2f / size;
        var scene = World.Create(true);
        var face = SceneObjectFactory.Create(scene, "quad");
        face.Scale = new(2);
        face.MaterialSlots[0] = new() { Toon = new(ToonMaterialKind.Face) };
        var strand = SceneObjectFactory.Create(scene, "quad");
        strand.Scale = new(8 * pixel, 1, 1);
        strand.Position = new(0, 0, 1.5f * pixel);
        var eye = new Vector3(0,0,5);
        var frame = new RenderFrame(size, size, Matrix4x4.CreateLookAt(eye, Vector3.Zero, Vector3.UnitY),
            Matrix4x4.CreateOrthographic(2,2,.1f,30), eye, new(-.6f,0,.8f), 1, 0, true, false, false, null)
            { Pipeline = RenderPipelineAsset.ForPreset(RenderPipelinePreset.Toon) };
        foreach (bool shadows in new[] { true, false })
        {
            strand.MaterialSlots[0] = new() { Toon = new(ToonMaterialKind.Generic) };
            var plain = gpu.Render(scene, frame with { Shadows = shadows }).ToArray();
            strand.MaterialSlots[0].Toon = new(ToonMaterialKind.Hair);
            var hair = gpu.Render(scene, frame with { Shadows = shadows });
            int Delta(int x) => plain[(size * size / 2 + x) * 4 + 1] - hair[(size * size / 2 + x) * 4 + 1];
            Check(shadows ? Delta(38) > 12 : Math.Abs(Delta(38)) <= 2, $"Toon hair shadow with shadows={shadows}");
            Check(Math.Abs(Delta(25)) <= 2 && Math.Abs(Delta(45)) <= 2, "Toon hair shadow extended beyond the fringe");
        }
    }

    static void CheckRenderer(Renderer gpu)
    {
        const int w = 241, h = 151;
        var scene = World.Create(true);
        var eye = new Vector3(0, 2.6f, 6);
        var cube = SceneObjectFactory.Create(scene, "cube");
        cube.Tint = new(.85f, .12f, .05f, 1);
        cube.Scale = new(2.3f);
        var frame = new RenderFrame(w, h, Matrix4x4.CreateLookAt(eye, Vector3.Zero, Vector3.UnitY),
            Matrix4x4.CreatePerspectiveFieldOfView(.95f, (float)w/h, .05f, 100), eye, new(.1f,.8f,.6f),
            1, .7f, true, false, false, cube);
        var standard = new RenderPipelineAsset();
        var deferred = standard with { Path = RenderPath.Deferred };
        byte[] Draw(RenderPipelineAsset? asset = null) => gpu.Render(scene, frame with { Pipeline = asset }).ToArray();
        var before = Draw();
        var bytes = gpu.GetResourceStats().TargetBytes;
        Check(gpu.PassNames.Contains("ForwardOpaque") && before.SequenceEqual(Draw(standard)), "Forward defaults");
        Check(!before.SequenceEqual(Draw(standard with { PostProcessing = false })), "Post bypass ignored");

        var lit = Draw(deferred);
        Check(gpu.PassNames.Contains("GBuffer") && gpu.PassNames.Contains("DeferredLighting") &&
            !gpu.PassNames.Contains("ForwardOpaque"), "Missing deferred passes");
        Check(gpu.GetResourceStats().TargetBytes > bytes, "No G-buffer allocated");
        CheckNear(before, lit, "deferred lighting");
        int center = (h/2*w + w/2)*4;
        Check(lit[center+2] > lit[center+1] + 40, "Lost opaque cube");
        Check(before.SequenceEqual(Draw()) && gpu.GetResourceStats().TargetBytes == bytes, "Forward switch or resource leak");
        var small = frame with { Width = 127, Height = 81, Pipeline = deferred };
        Check(gpu.Render(scene, small).Length == 127*81*4 && Draw(deferred).SequenceEqual(lit), "Deferred resize");
        var film = SceneObjectFactory.Create(scene, "cube");
        film.Position = new(0, .9f, 2);
        film.Tint = new(.05f, .85f, .2f, .65f);
        var transparent = Draw(deferred);
        Check(transparent[center+1] > lit[center+1] + 15, "Transparent geometry after lighting");
        CheckNear(Draw(), transparent, "deferred transparency");
        scene.Objects.Remove(film);

        var controller = SceneObjectFactory.Create(scene, "empty").Add(ClimateComponent.CreateWeather());
        controller.Weather = SkyWeather.Rain;
        controller.Density = 1;
        Check(!before.SequenceEqual(Draw()), "Missing rain");
        Check(before.SequenceEqual(Draw(standard with { Weather = false })) && !gpu.PassNames.Contains("Weather"),
            "Weather switch left wet surfaces, clouds or precipitation");
        controller.Enabled = false;
        var water = SceneObjectFactory.Create(scene, "water");
        water.Scale = new(10, 1, 10);
        water.Tint = water.Tint with { W = 1 };
        var flow = water.Get<WaterFlowComponent>()!;
        flow.Speed = flow.Ripples = flow.Foam = 0;
        cube.Position = Vector3.UnitY;
        cube.Scale = new(.65f);
        var reflection = Draw();
        Check(!reflection.SequenceEqual(Draw(standard with { WaterReflections = false })) &&
            !gpu.PassNames.Contains("WaterReflection"), "Water reflection switch");
        CheckNear(reflection, Draw(deferred), "deferred water");
        scene.Objects.Remove(water);
        cube.Position = Vector3.Zero;
        cube.Scale = new(2.3f);
        Check(before.SequenceEqual(Draw()), "Scene restoration");

        var order = new List<string>();
        int builds = 0;
        gpu.Pipeline = new RenderPipeline(standard, graph =>
        {
            builds++;
            graph.AddPass("B", RenderStage.Opaque, context => order.Add("B"), "A");
            graph.AddPass("A", RenderStage.Opaque, context =>
            {
                Check(context.Resources is { Target: not null, DepthTarget: not null, Color: null },
                    "Wrong geometry attachments");
                context.Commands.ClearState();
                order.Add("A");
            });
            graph.AddPass("C", RenderStage.Resolve, context =>
            {
                Check(context.Resources is { Color: not null, Depth: not null, Mask: not null },
                    "Missing resolved inputs");
                order.Add("C");
            }, "B");
        });
        Check(Draw().SequenceEqual(before) && Draw(standard).SequenceEqual(before) && builds == 1 &&
            order.SequenceEqual(["A","B","C","A","B","C"]), "Pass order, graph caching or D3D state isolation");
        Check(Draw(deferred).SequenceEqual(lit) && builds == 2, "Camera override lost features");

        gpu.Pipeline = new RenderPipeline(deferred, graph =>
        {
            graph.SetPostProcess(c => c.Commands.ClearRenderTargetView(c.Resources.Target!, new Color4(1,0,0,1)));
            graph.AddPass("AfterOutput", RenderStage.PostProcess, c =>
            {
                if (c.Asset.Path == RenderPath.Forward)
                    c.Commands.ClearRenderTargetView(c.Resources.Target!, new Color4(0,1,0,1));
            });
        });
        Check(Draw().AsSpan(0,4).SequenceEqual(new byte[] { 0,0,255,255 }), "Replacement pass did not draw");
        Check(Draw(standard).AsSpan(0,4).SequenceEqual(new byte[] { 0,255,0,255 }), "Final custom pass did not draw");

        void Reject(RenderFeature feature)
        {
            gpu.Pipeline = new RenderPipeline(standard, feature);
            try { Draw(); }
            catch (InvalidOperationException) { return; }
            throw new InvalidOperationException("Invalid graph was accepted");
        }
        Reject(g => g.AddPass("Missing", RenderStage.Sky, _ => {}, "Absent"));
        Reject(g =>
        {
            g.AddPass("First", RenderStage.Opaque, _ => {}, "Second");
            g.AddPass("Second", RenderStage.Opaque, _ => {}, "First");
        });
        Reject(g => g.AddPass("Recursive", RenderStage.Sky, _ => Draw()));
        Reject(g => g.AddPass("Dispose", RenderStage.Opaque, _ => gpu.Dispose()));
        gpu.Pipeline = RenderPipeline.Default;
        Check(Draw().SequenceEqual(before), "Failed pass poisoned the next frame");

        for (int i = -5; i <= 5; i++)
        {
            var light = SceneObjectFactory.Create(scene, "empty");
            light.Position = new(.52f*i, .1f, 1.55f);
            light.Add(new PointLightComponent { Color = Vector3.UnitY, Range = .8f, Intensity = 3 });
        }
        var tiled = Draw();
        Check(gpu.AverageTileLights < gpu.ActiveLightCount && !tiled.SequenceEqual(before), "Missing tiled lights");
        Check(tiled.SequenceEqual(Draw(standard with { LightTiles = false })) &&
            gpu.AverageTileLights == gpu.ActiveLightCount, "Light tiling opt-out");
        CheckNear(tiled, Draw(deferred), "deferred local lighting");
    }

    static void CheckNear(byte[] a, byte[] b, string label)
    {
        long delta = 0;
        for (int i = 0; i < a.Length; i++) delta += Math.Abs(a[i]-b[i]);
        double mean = (double)delta / (a.Length / 4 * 3);
        Check(mean < 2, $"{label} mean absolute channel error {mean:F3}");
    }
}
