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
            CheckPresets(renderer);
            CheckWaveShading(renderer);
            CheckSky(renderer);
            Console.WriteLine($"PASS pipeline, {renderer.DeviceName}, {renderer.Samples}x MSAA");
        }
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
