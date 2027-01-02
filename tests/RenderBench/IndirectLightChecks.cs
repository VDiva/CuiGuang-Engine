using System.Numerics;
using CuiGuang.Core;
using CuiGuang.Rendering;

internal static class IndirectLightChecks
{
    public static void Run()
    {
        var forward = new RenderPipelineAsset { PerformanceMode = RenderPerformance.Quality };
        var deferred = forward with { Path = RenderPath.Deferred };
        var adaptive = deferred with { AdaptiveShading = true };
        foreach (bool warp in new[] { true, false })
        {
            using var gpu = new Renderer(warp);
            if (!warp && gpu.IsSoftware) continue;
            if (gpu.MaxSamples == 1)
                Console.WriteLine($"SKIP  {gpu.DeviceName}: 4x MSAA unavailable, checking 1x GI fallback.");
            // 18 m is halfway through the 15–21 m directional cascade transition.
            foreach (int distance in new[] { 6, 18, 42 })
            {
                var reference = CheckWall(gpu, distance, forward);
                foreach (var pipeline in new[] { deferred, adaptive })
                {
                    var actual = CheckWall(gpu, distance, pipeline);
                    // Compare reflected energy on the receiver. Subpixel sample
                    // positions and the half-float G-buffer can differ from forward.
                    if (Vector3.Distance(reference.Red, actual.Red) > 2 ||
                        Vector3.Distance(reference.Green, actual.Green) > 2)
                        throw new InvalidOperationException($"Deferred GI brightness changed at {distance} m " +
                            $"(adaptive={pipeline.AdaptiveShading}): expected {reference}, got {actual}.");
                }
            }
            // Exercise the HDRP half-resolution irradiance pass at the cascade blend.
            // Compare to the same device's GI-off frame, independent of Quality's tone curve.
            CheckWall(gpu, 18, new RenderPipelineAsset(RenderPipelinePreset.HDRP)
                { PerformanceMode = RenderPerformance.High60 });
            CheckMovingCaster(gpu);
        }
    }

    private static void CheckMovingCaster(Renderer gpu)
    {
        var scene = World.Create(true);
        var env = scene.Objects[1].Add(new EnvironmentComponent
        {
            Cascades = true, FogDensity = 0, Ambient = .3f, SunRadiance = new(4)
        });
        scene.AddObject(World.Primitive("平面"));
        foreach (float x in new[] { -3f, 0f, 3f })
        {
            var pillar = World.Primitive("立方体");
            pillar.Position = new(x, 1, -1.8f);
            pillar.Scale = new(.52f, 2, .52f);
            scene.AddObject(pillar);
        }
        var moving = World.Primitive("立方体");
        moving.Scale = new(.7f);
        moving.Tint = new(.95f, .18f, .09f, 1);
        scene.AddObject(moving);

        // At 18 m the receiver samples both cascades. Looking straight down
        // separates the suspended cube from its shadow in the lower third.
        const int w = 160, h = 120;
        var eye = new Vector3(0, 18, 0);
        var frame = new RenderFrame(w, h, Matrix4x4.CreateLookAt(eye, Vector3.Zero, -Vector3.UnitZ),
            Matrix4x4.CreateOrthographic(8, 6, .1f, 50), eye, new(.3f, 1, -.86f), 1, 1, true, false, false, null)
        {
            Pipeline = new RenderPipelineAsset(RenderPipelinePreset.HDRP)
                { PerformanceMode = RenderPerformance.High60, PostProcessing = false }
        };
        byte[] FullRedraw()
        {
            gpu.Render(scene, frame with { Shadows = false });
            var result = gpu.Render(scene, frame).ToArray();
            if (gpu.PartialShadowUpdates != 0 || gpu.ShadowMapUpdates == 0)
                throw new InvalidOperationException("Shadow reset failed to force a full redraw.");
            return result;
        }
        foreach (float gi in new[] { 0f, 1f })
        {
            env.GlobalIllumination = gi;
            moving.Position = new(-1.3f, 1.6f, 0);
            var previous = FullRedraw();
            foreach (float x in new[] { -.55f, .3f, 1.15f, .4f, -.5f, -1.3f })
            {
                moving.Position = new(x, 1.6f, 0);
                var incremental = gpu.Render(scene, frame).ToArray();
                if (gpu.PartialShadowUpdates == 0)
                    throw new InvalidOperationException($"Moving caster missed partial update at x={x}, GI={gi}.");
                var expected = FullRedraw();
                if (!incremental.AsSpan().SequenceEqual(expected))
                    throw new InvalidOperationException($"Partial and full shadow redraws differ at x={x}, GI={gi}.");
                int changed = 0;
                for (int i = (h * 2 / 3) * w * 4 + 1; i < expected.Length; i += 4)
                    if (Math.Abs(previous[i] - expected[i]) > 8) changed++;
                if (changed < 8)
                    throw new InvalidOperationException($"No visible moving floor shadow at x={x}, GI={gi}.");
                previous = expected;
            }
        }
        Console.WriteLine($"PASS  {gpu.DeviceName} High60 partial shadow redraws with GI off/on");
    }

    private static (Vector3 Red, Vector3 Green) CheckWall(Renderer gpu, int distance, RenderPipelineAsset pipeline)
    {
        bool textured = distance != 6;
        var scene = World.Create(true);
        var env = new EnvironmentComponent
        {
            SunRadiance = new(5), Ambient = .15f, Cascades = textured,
            FogDensity = 0, Bloom = 0, AmbientOcclusion = 0, Vignette = 0
        };
        scene.Objects[1].Components.Add(env);
        var wall = World.Primitive("立方体");
        wall.Position = new(0, 1.5f, -.1f);
        wall.Scale = new(8, 3, .2f);
        wall.Tint = new(.68f, .68f, .68f, 1);
        var floor = World.Primitive("平面");
        floor.Position = new(0, 0, 3);
        floor.Scale = new(.8f, 1, .6f);
        scene.Objects.Add(wall);
        scene.Objects.Add(floor);

        // The entire orthographic frame sees the shaded +Z wall. The sunlit
        // floor is outside the view, so its colour can only arrive indirectly.
        const int w = 128, h = 64;
        var eye = new Vector3(0, 1.2f, distance);
        var frame = new RenderFrame(w, h, Matrix4x4.CreateLookAt(eye, eye-Vector3.UnitZ, Vector3.UnitY),
            Matrix4x4.CreateOrthographic(4, 2, .1f, 80), eye, new(.2f, 1, -.12f), 1, 0, true, false, false, null)
            { Pipeline = pipeline };
        var red = new TextureMap("Red", 1, 1, [0, 0, 255, 255]);
        var green = new TextureMap("Green", 1, 1, [0, 255, 0, 255]);
        if (textured) floor.MaterialSlots[0] = new() { AlphaMode = MaterialAlphaMode.Opaque };
        void SetFloor(bool isRed)
        {
            if (textured) floor.MaterialSlots[0].Albedo = isRed ? red : green;
            else floor.Tint = isRed ? new(1, 0, 0, 1) : new(0, 1, 0, 1);
        }
        static Vector3 WallRgb(byte[] bgra)
        {
            Vector3 sum = default;
            for (int y = h/4; y < 3*h/4; y++)
            for (int x = w/4; x < 3*w/4; x++)
            {
                int i = (y*w + x)*4;
                sum += new Vector3(bgra[i+2], bgra[i+1], bgra[i]);
            }
            return sum / (w*h/4);
        }

        SetFloor(false);
        var legacy = gpu.Render(scene, frame).ToArray();
        SetFloor(true);
        if (!gpu.Render(scene, frame).SequenceEqual(legacy) || gpu.ShadowMapUpdates != 0)
            throw new InvalidOperationException("An opaque colour change invalidated depth-only shadows with GI off.");
        env.GlobalIllumination = 1;
        var warm = gpu.Render(scene, frame).ToArray();
        uint expectedSamples = pipeline.PerformanceMode == RenderPerformance.High60 ? 1u : gpu.MaxSamples;
        if (gpu.Samples != expectedSamples || gpu.InternalWidth != w || gpu.InternalHeight != h ||
            gpu.PassNames.Contains("DeferredLighting") != (pipeline.Path == RenderPath.Deferred))
            throw new InvalidOperationException($"Unexpected GI render path or sampling for {pipeline.Path}.");
        if (!gpu.Render(scene, frame).SequenceEqual(warm) || gpu.ShadowMapUpdates != 0)
            throw new InvalidOperationException("The static scene did not reuse its directional lighting.");
        SetFloor(false);
        var a = WallRgb(warm);
        var b = WallRgb(gpu.Render(scene, frame));
        var noBounce = WallRgb(legacy);
        if (a.X - b.X < 5 || b.Y - a.Y < 5 || a.X <= noBounce.X || b.Y <= noBounce.Y)
            throw new InvalidOperationException($"Missing {pipeline.PerformanceMode} floor bounce at {distance} m. " +
                $"Wall RGB with GI off {noBounce}, red {a}, green {b}.");
        if (textured)
        {
            // The ORM blue channel masks the metallic factor. A perfect
            // conductor should have no diffuse bounce, even with a coloured map.
            var slot = floor.MaterialSlots[0];
            slot.Metallic = 1;
            slot.Orm = new TextureMap("Metal", 1, 1, [255, 255, 255, 255]);
            var conductor = WallRgb(gpu.Render(scene, frame));
            slot.Orm = new TextureMap("Stone", 1, 1, [0, 255, 255, 255]);
            var stone = WallRgb(gpu.Render(scene, frame));
            if (stone.Y - conductor.Y < 5 || Vector3.Distance(stone,b) > 1)
                throw new InvalidOperationException("The metallic map did not control reflected diffuse light.");
            slot.Metallic = 0;
            slot.Orm = null;
        }
        env.GlobalIllumination = 0;
        if (!gpu.Render(scene, frame).SequenceEqual(legacy))
            throw new InvalidOperationException("Disabling GI did not restore the original lighting.");
        SetFloor(true);
        env.GlobalIllumination = 1;
        if (!gpu.Render(scene, frame).SequenceEqual(warm))
            throw new InvalidOperationException("Stale reflected light after re-enabling GI.");
        var dark = frame with { SunIntensity = 0 };
        var night = gpu.Render(scene, dark).ToArray();
        SetFloor(false);
        if (!gpu.Render(scene, dark).SequenceEqual(night))
            throw new InvalidOperationException("The floor reflected sunlight with the sun off.");
        if (pipeline.PerformanceMode == RenderPerformance.High60)
        {
            // Keep the same receiver and change just the offscreen reflector.
            // Compare an entire jitter cycle with the full-disk cut frame.
            scene.Objects[1].Add(new PostProcessVolumeComponent
            {
                TemporalAA = true, Bloom = 0, AmbientOcclusion = 0, Vignette = 0, FogDensity = 0
            });
            Vector3 AverageCycle(int start)
            {
                Vector3 sum = default;
                Vector3 min = new(255), max = default;
                for (int i=0; i<32; i++)
                {
                    var rgb = WallRgb(gpu.Render(scene,frame with { Time = (start+i)/60f }));
                    if (i < 24) continue;
                    min = Vector3.Min(min,rgb);
                    max = Vector3.Max(max,rgb);
                    sum += rgb;
                }
                if (Vector3.Distance(min,max) > 2)
                    throw new InvalidOperationException($"Unstable temporal bounce: {min} to {max}.");
                return sum/8;
            }
            var greenCut = gpu.Render(scene, frame with { Time = 1 }).ToArray();
            var greenMean = AverageCycle(61);
            SetFloor(true);
            var redMean = AverageCycle(93);
            SetFloor(false);
            if (!gpu.Render(scene, frame with { Time = 4 }).SequenceEqual(greenCut) ||
                Vector3.Distance(WallRgb(greenCut),greenMean) > 3 ||
                greenMean.Y < redMean.Y+5 || redMean.X < greenMean.X+5)
                throw new InvalidOperationException($"Temporal GI changed energy, retained a stale reflector or missed a cut: " +
                    $"cut={WallRgb(greenCut)}, green={greenMean}, red={redMean}.");
            Console.WriteLine($"PASS  {gpu.DeviceName} High60 TAA indirect light, cut={WallRgb(greenCut)}, mean={greenMean}");
        }
        Console.WriteLine($"PASS  {gpu.DeviceName} {gpu.Samples}x {pipeline.PerformanceMode} {pipeline.Path} adaptive={pipeline.AdaptiveShading} " +
            $"{distance} m GI, offscreen floor, cache and reset. Wall RGB red {a}, green {b}");
        return (a, b);
    }
}
