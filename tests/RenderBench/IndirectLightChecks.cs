using System.Numerics;
using CuiGuang.Core;
using CuiGuang.Rendering;

internal static class IndirectLightChecks
{
    public static void Run()
    {
        foreach (bool warp in new[] { true, false })
        {
            using var gpu = new Renderer(warp);
            if (!warp && gpu.IsSoftware) continue;
            CheckWall(gpu, 6, textured: false);
            CheckWall(gpu, 42, textured: true);
        }
    }

    private static void CheckWall(Renderer gpu, float distance, bool textured)
    {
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
            Matrix4x4.CreateOrthographic(4, 2, .1f, 80), eye, new(.2f, 1, -.12f), 1, 0, true, false, false, null);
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
        if (!gpu.Render(scene, frame).SequenceEqual(warm) || gpu.ShadowMapUpdates != 0)
            throw new InvalidOperationException("The static scene did not reuse its directional lighting.");
        SetFloor(false);
        var a = WallRgb(warm);
        var b = WallRgb(gpu.Render(scene, frame));
        if (a.X - b.X < 5 || b.Y - a.Y < 5)
            throw new InvalidOperationException($"Missing floor bounce at {distance} m. Wall RGB with red {a}, green {b}.");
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
        Console.WriteLine($"PASS  {gpu.DeviceName} {distance} m GI, offscreen floor, cache and reset. Wall RGB red {a}, green {b}");
    }
}
