using System.Numerics;
using CuiGuang.Core;
using CuiGuang.Rendering;

internal static class RadianceChecks
{
    public static void Run()
    {
        foreach (bool warp in new[] { true, false })
        {
            using var gpu = new Renderer(warp);
            if (!warp && gpu.IsSoftware) continue;
            Check(gpu, RenderPath.Deferred);
            Check(gpu, RenderPath.Forward);
        }
    }

    static void Check(Renderer gpu, RenderPath path)
    {
        const int w = 192, h = 128;
        var scene = World.Create(true);
        var camera = scene.Objects[0];
        camera.Add(new CameraComponent { SolidBackground = true, ClearColor = new(0,0,0,1) });
        scene.Objects[1].Add(new EnvironmentComponent
        {
            Ambient = 0, SunRadiance = Vector3.Zero, GlobalIllumination = 0, Cascades = false,
            Bloom = 0, Vignette = 0, Reflections = 0, FogDensity = 0, AmbientOcclusion = 0
        });
        var eye = new Vector3(0,0,5);
        var pipeline = new RenderPipelineAsset(RenderPipelinePreset.HDRP)
            { PerformanceMode = RenderPerformance.High60, Path = path };
        var frame = new RenderFrame(w, h, Matrix4x4.CreateLookAt(eye, Vector3.Zero, Vector3.UnitY),
            Matrix4x4.CreatePerspectiveFieldOfView(2*MathF.Atan(.4f), (float)w/h, .1f, 30),
            eye, Vector3.UnitY, 1, 0, true, false, false, null) { Pipeline = pipeline, CameraOverride = camera };

        GameObject Box(Vector3 p, Vector3 scale, Vector4 tint)
        {
            var obj = World.Primitive("立方体");
            obj.Position = p;
            obj.Scale = scale;
            obj.Tint = tint;
            obj.MaterialSlots[0] = new MaterialSlot { Roughness = .85f, Metallic = 0, Emission = 0 };
            scene.AddObject(obj);
            return obj;
        }
        void Require(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException($"{path} radiance: {message} " +
                $"(emission {gpu.ActiveEmissionLights}, bounce {gpu.ActiveBounceLights})");
        }
        byte[] Draw(float time = 0)
        {
            var pixels = gpu.Render(scene, frame with { Time = time }).ToArray();
            Require(gpu.PassNames.Contains("DeferredLighting") == (path == RenderPath.Deferred)
                && gpu.InternalWidth == w && gpu.InternalHeight == h, "unexpected render path");
            return pixels;
        }
        // Wall spans 32 pixels per metre at z=0. Sample 6x6 patches clear of the light meshes.
        static Vector3 Read(byte[] img, int dx = 0, int dy = 0)
        {
            Vector3 sum = default;
            for (int y = h/2-dy-3; y < h/2-dy+3; y++)
            for (int x = w/2+dx-3; x < w/2+dx+3; x++)
            {
                int i = (y*w+x)*4;
                sum += new Vector3(img[i+2], img[i+1], img[i]);
            }
            return sum/36;
        }
        var wall = Box(new(0,0,-.1f), new(6,4,.2f), new(.65f,.65f,.65f,1));
        // The swatch sits between a displaced bulb and the wall, but
        // outside the camera's line of sight to the measured patch.
        var bulb = new GameObject("Fabric light") { Position = new(-1,0,2) };
        var probe = bulb.Add(new PointLightComponent
            { Intensity = 17, Range = 5, CastShadows = true, Color = Vector3.One });
        scene.AddObject(bulb);
        var swatch = Box(new(-.5f,0,1),new(.33f,1.7f,.02f),Vector4.One);
        var fabric = swatch.MaterialSlots[0];
        fabric.AlphaMode = MaterialAlphaMode.Blend;
        fabric.Tint = new(1,1,1,.55f);
        float fullLight = Read(Draw()).X;
        fabric.Finish = new MaterialFinish { FiberScatter = .9f };
        float woven = Read(Draw()).X;
        float repeated = Read(Draw()).X;
        fabric.AlphaMode = MaterialAlphaMode.Opaque;
        float shadow = Read(Draw()).X;
        Require(gpu.LocalShadowFaces == 6 && woven > shadow+5 && fullLight > woven+5 && Math.Abs(repeated-woven)<1,
            $"fabric shadow {fullLight:F1} -> {woven:F1}/{repeated:F1} -> {shadow:F1}");
        Console.WriteLine($"PASS {gpu.DeviceName} {path} clear {fullLight:F1}, fabric {woven:F1}/{repeated:F1}, opaque {shadow:F1}");
        probe.Enabled = false;
        swatch.Enabled = false;
        var thin = wall.Add(new LayeredMaterialComponent
            { Slot = 0, ClearCoat = 0, ScatterColor = new(1,.1f,.01f), Absorption = new(3) });
        var lamp = Box(new(1.2f,0,1), new(.1f), Vector4.One);
        var glow = lamp.Add(new RadianceComponent { Flux = 3, Range = 4, BounceStrength = 0, Color = Vector3.UnitY });
        var dark = Read(Draw());
        Require(gpu.ActiveEmissionLights == 0, "non-emissive slot emitted light");
        lamp.MaterialSlots[0].Emission = 1.5f;
        var right = Read(Draw(), 28);
        Require(gpu.ActiveEmissionLights == 1 && right.Y > dark.Y+25 && right.Y > right.X+20,
            $"green emitter failed {dark} -> {right}");
        lamp.Position = new(-1.2f,0,1);
        var moved = Draw();
        Require(Read(moved,-28).Y > Read(moved,28).Y+20 && right.Y > Read(moved,28).Y+20,
            $"emitter did not move: {right} -> {Read(moved,28)} / {Read(moved,-28)}");
        lamp.MaterialSlots[0].Animation = new SurfaceAnimation(Vector2.Zero, PulseHz: 1);
        var trough = Read(Draw(.5f),-28);
        var peak = Read(Draw(1),-28);
        Require(trough.Y < dark.Y+3 && peak.Y > trough.Y+20, $"emission pulse did not propagate {trough} -> {peak}");
        glow.Flux = 0;
        Require(Read(Draw(),-28).Y < dark.Y+3 && gpu.ActiveEmissionLights == 0, "zero flux retained light");
        lamp.MaterialSlots[0].Emission = 0;
        lamp.MaterialSlots[0].Animation = null;

        var source = new GameObject("Lamp") { Position = new(0,0,1) };
        var point = source.Add(new PointLightComponent { Range = 4, Intensity = 3, Color = Vector3.One });
        scene.AddObject(source);
        var front = Read(Draw());
        source.Position = new(0,0,-1);
        var opaque = Read(Draw());
        thin.Backlight = 1;
        var back = Read(Draw());
        thin.Thickness = 2;
        var thick = Read(Draw());
        thin.Thickness = 0;
        thin.Slot = 1;
        var other = Read(Draw());
        Require(front.X > opaque.X+30 && back.X > opaque.X+25 && back.X > back.Z+20 &&
            thick.X < back.X-20 && Math.Abs(other.X-opaque.X) < 3,
            $"front {front}, opaque {opaque}, thin {back}, thick {thick}, wrong slot {other}");
        point.Enabled = false;

        // A narrow cone parallel to the receiver cannot directly reach the sampled patches.
        // Its single deterministic ray hits the side panel. Only the diffuse bounce lights the wall.
        var panel = Box(new(.65f,0,1), new(.1f,3,1.8f), new(1,0,0,1));
        var spot = new GameObject("Spot") { Position = new(-.6f,-.65f,1), Rotation = new(0,-90,0) };
        spot.Add(new SpotLightComponent { InnerAngle = 8, OuterAngle = 14, Intensity = 5, Range = 4, Color = Vector3.One });
        var bounce = spot.Add(new RadianceComponent
            { EmissionSlot = -1, BounceStrength = 0, BounceSamples = 1, BounceRadius = 2.4f });
        scene.AddObject(spot);
        var off = Read(Draw(), 8,-21);
        bounce.BounceStrength = 1.6f;
        var below = Read(Draw(), 8,-21);
        Require(gpu.ActiveBounceLights == 1 && below.X > off.X+20 && below.X > below.Y+20,
            $"no red bounce {off} -> {below}");
        spot.Position = new(-.6f,.65f,1);
        var above = Draw();
        Require(Read(above,8,21).X > Read(above,8,-21).X+15 && below.X > Read(above,8,-21).X+15,
            $"bounce stayed put {below} -> {Read(above,8,-21)} / {Read(above,8,21)}");
        panel.Tint = Vector4.One;
        panel.MaterialSlots[0].Albedo = new TextureMap("Green", 1, 1, [0,255,0,255]);
        var nearPanel = Draw();
        var green = Read(nearPanel,8,21);
        Require(green.Y > green.X+20, $"bounce ignored albedo {green}");
        // Move the panel along the beam while the lamp stays still. The brightest
        // patch must switch sides even though the second hit receives less light.
        panel.Position = new(1.7f,0,1);
        var farPanel = Draw();
        var shifted = Read(farPanel,42,21);
        Require(green.Y > Read(nearPanel,42,21).Y+15 && shifted.Y > Read(farPanel,8,21).Y+15,
            $"bounce ignored panel position {green}/{Read(nearPanel,42,21)} -> {Read(farPanel,8,21)}/{shifted}");
        panel.MaterialSlots[0].Metallic = 1;
        Require(Read(Draw(),42,21).Y < shifted.Y-20 && gpu.ActiveBounceLights == 0,
            "full metal retained diffuse bounce");
        panel.MaterialSlots[0].Metallic = 0;
        Require(Read(Draw(),42,21).Y > shifted.Y-3 && gpu.ActiveBounceLights == 1,
            "diffuse bounce failed to resume");
        panel.Position = new(.65f,6,1);
        var miss = Read(Draw(),8,21);
        Require(gpu.ActiveBounceLights == 0 && miss.Y < green.Y-20, $"bounce survived ray miss {miss}");
        Console.WriteLine($"Radiance {(gpu.IsSoftware ? "WARP" : "GPU")} {path}: direct G {dark.Y:F1}->{right.Y:F1}, " +
            $"front/opaque/thin/thick R {front.X:F1}/{opaque.X:F1}/{back.X:F1}/{thick.X:F1}, " +
            $"bounce R {off.X:F1}->{below.X:F1}->{Read(above,8,-21).X:F1}, G {green.Y:F1}->{miss.Y:F1}");
    }
}
