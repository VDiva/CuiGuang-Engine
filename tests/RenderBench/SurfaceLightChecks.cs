using System.Numerics;
using CuiGuang.Core;
using CuiGuang.Rendering;

internal static class SurfaceLightChecks
{
    public static void Run()
    {
        foreach (bool warp in new[] { true, false })
        {
            using var gpu = new Renderer(warp);
            if (!warp && gpu.IsSoftware) continue;
            Check(gpu);
        }
    }

    private static void Check(Renderer gpu)
    {
        var scene = World.Create(true);
        var env = scene.Objects[1].Add(new EnvironmentComponent
        {
            Ambient = 0, SunRadiance = Vector3.Zero, GlobalIllumination = 0, Cascades = false,
            Bloom = 0, Vignette = 0, Reflections = 0, FogDensity = 0
        });
        var wall = World.Primitive("立方体");
        wall.Position = new(0, 0, -.1f);
        wall.Scale = new(4, 2, .2f);
        wall.Tint = new(.65f, .65f, .65f, 1);
        var material = new MaterialSlot { Roughness = .8f, Metallic = 0, Emission = .55f };
        wall.MaterialSlots[0] = material;
        scene.AddObject(wall);

        // The left half protrudes 14 cm towards the camera. Keep it out of
        // the sun map so that the screen-space contact test has a lit receiver.
        var ledge = World.Primitive("立方体");
        ledge.Position = new(-1, 0, .07f);
        ledge.Scale = new(2, 2, .14f);
        ledge.Add(new MeshRendererComponent { CastShadows = false });
        scene.AddObject(ledge);

        const int w = 192, h = 96;
        var eye = new Vector3(0, 0, 3);
        var frame = new RenderFrame(w, h, Matrix4x4.CreateLookAt(eye, Vector3.Zero, Vector3.UnitY),
            Matrix4x4.CreatePerspectiveFieldOfView(2*MathF.Atan(.25f), 2, .1f, 30),
            eye, new(-.8f, 0, .6f), 1, 0, true, false, false, null);
        var high = new RenderPipelineAsset(RenderPipelinePreset.HDRP) { PerformanceMode = RenderPerformance.High60 };
        var forward = high with { Path = RenderPath.Forward };
        var contact = high with { ContactShadows = true };

        // At z=0, 64 pixels span one metre. Measure wall pixels 3–7 pixels
        // from the step, clear of its silhouette and the final edge filter.
        float Draw(RenderPipelineAsset pipeline, float ao = 0)
        {
            env.AmbientOcclusion = ao;
            var pixels = gpu.Render(scene, frame with { Pipeline = pipeline });
            if (gpu.Samples != 1 || gpu.InternalWidth != w || gpu.InternalHeight != h ||
                gpu.PassNames.Contains("DeferredLighting") != (pipeline.Path == RenderPath.Deferred))
                throw new InvalidOperationException($"Unexpected High60 surface lighting path for {pipeline.Path}.");
            int sum = 0;
            for (int y = h/4; y < 3*h/4; y++)
            for (int x = w/2+3; x <= w/2+7; x++)
                sum += pixels[(y*w+x)*4+1];
            return sum / (5f*h/2);
        }

        static void Stable(string name, float off, float on)
        {
            if (off < 25 || off > 245 || MathF.Abs(off-on) > 1)
                throw new InvalidOperationException($"{name} should be unaffected: green {off:F2} -> {on:F2}.");
        }

        static float Darker(string name, float off, float on)
        {
            if (off-on < 2)
                throw new InvalidOperationException($"{name} should darken the wall: green {off:F2} -> {on:F2}.");
            return off-on;
        }

        const float strength = 1.5f;
        float emitted = Draw(high);
        Stable("Emission without ambient light", emitted, Draw(high, strength));
        // With zero scene ambient the old post pass also capped AO at zero.
        // Leave ambient enabled globally but suppress it on the receiver with
        // a black occlusion channel. Its emission must still pass unchanged.
        env.Ambient = 1;
        material.Orm = new TextureMap("No indirect light", 1, 1, [0, 255, 0, 255]);
        Stable("Material occlusion on emission", emitted, Draw(high));
        Stable("Screen AO on emission", emitted, Draw(high, strength));
        Stable("Contact shadow on emission", emitted, Draw(contact));

        // A separate emissive map forces a forward result inside the G-buffer.
        // It must not cause the deferred wall to receive occlusion twice.
        var black = new TextureMap("Black", 1, 1, [0, 0, 0, 255]);
        ledge.MaterialSlots[0] = new MaterialSlot { EmissionMap = black, Emission = 1 };
        Stable("Mixed path emission", emitted, Draw(high, strength));
        ledge.MaterialSlots.Remove(0);

        material.Emission = 0;
        var source = new GameObject("Local light") { Position = new(.15f, 0, 1) };
        var lamp = source.Add(new PointLightComponent { Range = 3, Intensity = 2, Color = Vector3.One });
        scene.AddObject(source);
        Stable("Screen AO on point light", Draw(high), Draw(high, strength));
        Stable("Contact shadow on point light", Draw(high), Draw(contact));
        lamp.Enabled = false;
        var fog = source.Add(new LocalFogVolumeComponent
        {
            Size = new(4, 3, 1), Density = .65f, Color = new(.5f), Noise = 0, LightScattering = 0
        });
        Stable("Screen AO on local fog", Draw(high), Draw(high, strength));
        fog.Enabled = false;

        material.Orm = null;
        float aoDrop = Darker("Indirect light AO", Draw(high), Draw(high, strength));
        float forwardDrop = Darker("Forward AO", Draw(forward), Draw(forward, strength));
        material.EmissionMap = black;
        material.Emission = 1;
        float mixedDrop = Darker("Forward receiver in deferred view", Draw(high), Draw(high, strength));
        if (MathF.Abs(mixedDrop-forwardDrop) > 1)
            throw new InvalidOperationException($"Forward fallback AO {mixedDrop:F2} vs forward {forwardDrop:F2}.");
        material.EmissionMap = null;
        material.Emission = 0;
        env.Ambient = 0;
        env.SunRadiance = new Vector3(2.5f);
        float direct = Draw(high);
        Stable("Screen AO on direct sunlight", direct, Draw(high, strength));
        float contactDrop = Darker("Direct sun contact", direct, Draw(contact));

        // A perfectly flat normal rules out geometric normal variance. Only
        // changes to roughness should trigger filtering on this receiver.
        var bands = new byte[128*4];
        for (int x = 0; x < 128; x++)
        {
            bands[4*x+1] = (byte)((x&1) == 0 ? 48 : 142);
            bands[4*x+2] = bands[4*x+3] = 255;
        }
        material.Orm = new TextureMap("Roughness bands", 128, 1, bands);
        var glossFrame = frame with { SunDirection = Vector3.Normalize(new(.22f,0,1)), Shadows = false };
        byte[] Gloss(bool aa, SceneViewMode mode) => gpu.Render(scene, glossFrame with
        {
            Pipeline = high with { SpecularAA = aa, PostProcessing = false }, ViewMode = mode
        }).ToArray();
        if (Gloss(false,SceneViewMode.Lit).SequenceEqual(Gloss(true,SceneViewMode.Lit)) ||
            !Gloss(false,SceneViewMode.Roughness).SequenceEqual(Gloss(true,SceneViewMode.Roughness)))
            throw new InvalidOperationException("Gloss filtering must affect light only, not authored roughness.");
        Console.WriteLine($"PASS  {gpu.DeviceName} High60 surface light isolation, green drop " +
            $"AO {aoDrop:F2}, forward {forwardDrop:F2}, mixed {mixedDrop:F2}, contact {contactDrop:F2}");
    }
}
