using System.Numerics;
using System.Diagnostics;
using CuiGuang.Core;
using CuiGuang.Rendering;

internal static class GraphicsTests
{
    const int Width = 149, Height = 97;
    const int Middle = (Width * Height / 2) * 4;

    static void Require(bool value, string reason)
    {
        if (!value) throw new InvalidOperationException(reason);
    }

    static RenderFrame View(Vector3 eye, bool shadows = false) => new(Width, Height,
        Matrix4x4.CreateLookAt(eye, Vector3.Zero, Vector3.UnitY),
        Matrix4x4.CreatePerspectiveFieldOfView(.9f, (float)Width / Height, .05f, 180), eye,
        Vector3.Normalize(new Vector3(1, 1, 0)), 1, 0, shadows, false, false, null);

    internal static void Run()
    {
        using var renderer = new Renderer(forceSoftware: true);
        CheckDrawing(renderer);
        CheckLights(renderer);
        CheckMaterials(renderer);
        CheckLodAndAnimation(renderer);
        CheckCascades(renderer);
        CheckBatchLimits(renderer);
        CheckEffects(renderer);
        if (Environment.GetEnvironmentVariable("CGE_GRAPHICS_BENCH") == "1") Benchmark();
        Console.WriteLine("PASS  Multi-selection / GPU instances / local lights / material slots / environment / LOD / animation / cascades");
    }

    static void CheckDrawing(Renderer renderer)
    {
        var scene = new Scene();
        var left = World.Primitive("立方体");
        var right = left.Clone();
        left.Position = new(-.85f, 0, 0);
        right.Position = new(.85f, 0, 0);
        var sun = new GameObject("sun") { Source = World.Light };
        var env = new EnvironmentComponent();
        sun.Components.Add(env);
        scene.Objects.AddRange([sun, left, right]);
        var frame = View(new(0, 0, 4));
        var instanced = renderer.Render(scene, frame).ToArray();
        Require(renderer.DrawCalls == 1 && renderer.InstancedObjects == 2, "Share a mesh and material in one draw");
        env.Instancing = false;
        Require(renderer.Render(scene, frame).SequenceEqual(instanced) && renderer.DrawCalls == 2,
            "Instance transforms must match independent draw calls");
        var selected = renderer.Render(scene, frame with { Selection = [left, right] });
        int a = 0, b = 0;
        for (int i = 0; i < selected.Length; i += 4)
        {
            Require(selected[i + 3] == 255, "Selection mask leaked into output opacity");
            if (selected[i] > 32 || selected[i + 1] is < 115 or > 145 || selected[i + 2] < 240) continue;
            if ((i / 4) % Width < Width / 2) ++a;
            else ++b;
        }
        Require(a > 30 && b > 30, "Both visible silhouettes have orange outlines");
        var group = new GameObject("group");
        scene.Objects.Add(group);
        scene.Reparent(left, group); scene.Reparent(right, group);
        var both = selected.ToArray();
        Require(renderer.Render(scene, frame with { Selected = group }).SequenceEqual(both), "Parent highlights descendants");
    }

    static void CheckLights(Renderer renderer)
    {
        var scene = new Scene();
        var point = new PointLightComponent { Color = Vector3.UnitX, Range = 5, Intensity = 12 };
        var lamp = new GameObject("lamp") { Position = new(0, 0, 2) };
        lamp.Components.Add(point);
        scene.Objects.AddRange([World.Primitive("立方体"), lamp]);
        var frame = View(new(0, 0, 4)) with { SunIntensity = 0 };
        var light = renderer.Render(scene, frame);
        Require(light[Middle + 2] > light[Middle] + 80 && renderer.ActiveLightCount == 1, "Point radiance");
        point.Range = .25f;
        var dark = renderer.Render(scene, frame).ToArray();
        lamp.Components.Clear();
        lamp.Components.Add(new SpotLightComponent { Color = Vector3.UnitZ });
        Require(renderer.Render(scene, frame)[Middle] > dark[Middle] + 60, "Spot cone");
        lamp.Rotation = new(0, 180, 0);
        Require(renderer.Render(scene, frame).SequenceEqual(dark), "Behind spot cone");
        lamp.Enabled = false;
        renderer.Render(scene, frame);
        Require(renderer.ActiveLightCount == 0, "Inactive lights do not count");
    }

    static void CheckMaterials(Renderer renderer)
    {
        var scene = World.Create(false);
        scene.Objects.RemoveAt(2);
        var cube = World.Primitive("立方体");
        scene.Objects.Add(cube);
        var env = new EnvironmentComponent();
        scene.Objects[1].Components.Add(env);
        var frame = View(new(0, 0, 4)) with { SunDirection = Vector3.UnitZ };
        var slot = new MaterialSlot { Albedo = new("red", 1, 1, [0, 0, 255, 255]) };
        cube.MaterialSlots.Add(0, slot);
        var red = renderer.Render(scene, frame).ToArray();
        Require(red[Middle + 2] > red[Middle] + 50, "Independent albedo");
        slot.Normal = new("side", 1, 1, [128, 128, 255, 255]);
        Require(!renderer.Render(scene, frame).SequenceEqual(red), "Tangent-space normal texture");
        slot.Orm = new("packed", 1, 1, [255, 100, 200, 255]);
        slot.Metallic = .87f;
        cube.MaterialSlots[0].Offset = new(.2f, .1f);
        var duplicate = cube.Clone();
        duplicate.MaterialSlots[0].Metallic = .1f;
        Require(slot.Metallic == .87f, "Material overrides must not alias the original");
        env.Panorama = new("blue", 2, 1, [255, 0, 0, 255, 255, 0, 0, 255]);
        var sky = renderer.Render(scene, frame).ToArray();
        Require(sky[0] > sky[2] + 140, "Panorama sampling");
        env.Exposure = -3;
        Require(renderer.Render(scene, frame)[0] < sky[0] - 50, "Exposure");
        using var hdr = new MemoryStream();
        hdr.Write("#?RADIANCE\nFORMAT=32-bit_rle_rgbe\n\n-Y 1 +X 8\n"u8);
        hdr.Write([2, 2, 0, 8, 136, 128, 136, 0, 136, 0, 136, 132]); // Red radiance 8.0 across a scanline.
        hdr.Position = 0;
        env.Panorama = RadiancePanorama.Read(hdr, "red.hdr");
        var bright = renderer.Render(scene, frame);
        Require(env.Panorama.Radiance && bright[2] > 180 && bright[0] < 40, "RGBE sky and linear exposure");
        env.FocusDistance = .5f; env.Aperture = 9; env.Temperature = .5f;
        var directory = Directory.CreateTempSubdirectory("CuiGuangMaps-");
        try
        {
            var path = Path.Combine(directory.FullName, "material.cgs");
            SceneFile.Save(scene, path);
            var loaded = SceneFile.Load(path);
            var copy = loaded.Objects.Last().MaterialSlots[0];
            Require(copy.Normal?.Bgra.SequenceEqual(slot.Normal.Bgra) == true && copy.Orm?.Bgra[1] == 100 &&
                copy.Offset == slot.Offset && copy.Metallic == slot.Metallic, "Slot data round trip");
            var expected = renderer.Render(scene, frame).ToArray();
            Require(renderer.Render(loaded, frame).SequenceEqual(expected), "Saved post settings and textures reproduce pixels");
        }
        finally { directory.Delete(recursive: true); }
    }

    static void CheckLodAndAnimation(Renderer renderer)
    {
        var scene = new Scene();
        var sphere = World.Primitive("球体");
        var lod = new LodGroupComponent { MediumDistance = 1, FarDistance = 2 };
        sphere.Components.Add(lod);
        scene.Objects.Add(sphere);
        var view = View(new(0, 0, 4));
        renderer.Render(scene, view);
        Require(renderer.VisibleTriangleCount > 0 && renderer.VisibleTriangleCount < renderer.TriangleCount,
            "Reduced geometry");
        lod.CullDistance = 3;
        renderer.Render(scene, view);
        Require(renderer.VisibleTriangleCount == 0, "LOD culling");
        lod.Enabled = false;
        sphere.Components.Add(new AnimatorComponent { Data = [1] });
        var first = renderer.Render(scene, view).ToArray();
        Require(renderer.AnimatedMeshCount == 1 && renderer.VisibleTriangleCount == renderer.TriangleCount, "Full animation stream");
        var mesh = sphere.Meshes[0];
        var vertices = mesh.Vertices.Select(v => v with { Position = v.Position + Vector3.UnitX }).ToArray();
        sphere.Meshes[0] = new Mesh(vertices, mesh.Indices, mesh.Material);
        Require(!renderer.Render(scene, view).SequenceEqual(first) && renderer.AnimatedMeshCount == 1, "Stream a revised pose");
        scene.Objects.Clear();
        renderer.Render(scene, view);
        Require(renderer.AnimatedMeshCount == 0, "Retire animation resources");
    }

    static void CheckCascades(Renderer renderer)
    {
        var scene = World.Create(false);
        var env = new EnvironmentComponent();
        scene.Objects[1].Components.Add(env);
        var box = World.Primitive("立方体");
        box.Position = new(3, 3, 0);
        scene.Objects.Add(box);
        var view = View(new(0, 8, 35), true);
        byte shaded = renderer.Render(scene, view)[Middle + 2];
        Require(renderer.ShadowMapUpdates == 2, "Two sun cascades");
        renderer.Render(scene, view);
        Require(renderer.ShadowMapUpdates == 0, "Cache unchanged shadow maps");
        env.Cascades = false;
        Require(renderer.Render(scene, view)[Middle + 2] > shaded + 12, "Distant shadow outside near cascade");
    }

    static void CheckBatchLimits(Renderer renderer)
    {
        var scene = new Scene();
        var cube = World.Primitive("立方体");
        var frame = View(new(0, 0, 6));
        for (int i = 0; i < 260; i++)
        {
            var item = cube.Clone();
            item.Position = new Vector3((i % 20 - 10) * .28f, (i / 20 - 6) * .28f, 0);
            item.Scale = new(.19f);
            scene.Objects.Add(item);
        }
        renderer.Render(scene, frame);
        Require(renderer.DrawCalls == 3 && renderer.InstancedObjects == 260, "Bounded instance groups for 260 meshes");
        scene.Objects[0].MaterialSlots.Add(0, new MaterialSlot { Tint = new Vector4(1, 0, 0, 1) });
        renderer.Render(scene, frame);
        Require(renderer.DrawCalls == 4 && renderer.InstancedObjects == 259, "Split independent material batches");

        var sun = new GameObject("sun") { Source = World.Light };
        var environment = new EnvironmentComponent();
        sun.Components.Add(environment);
        scene.Objects.Add(sun);
        var lightFrame = frame with { Shadows = true, Selected = scene.Objects[1] };
        byte[] batched = renderer.Render(scene, lightFrame).ToArray();
        Require(renderer.ShadowMapUpdates == 2 && renderer.ShadowDrawCalls == 6,
            "Two depth passes with three instance groups each, independent of color and selection");
        renderer.Render(scene, lightFrame);
        Require(renderer.ShadowDrawCalls == 0, "No shadow draws on a cache hit");
        environment.Instancing = false;
        // Force both cascades to be regenerated before comparing the independent draws.
        var first = scene.Objects[0];
        var start = first.Position;
        first.Position += Vector3.UnitY;
        renderer.Render(scene, lightFrame);
        first.Position = start;
        Require(renderer.Render(scene, lightFrame).SequenceEqual(batched) && renderer.ShadowDrawCalls == 520,
            "Instanced and sequential shadow maps must agree");
    }

    static void CheckEffects(Renderer renderer)
    {
        var scene = World.Create(false);
        var env = new EnvironmentComponent();
        scene.Objects[1].Components.Add(env);
        var ground = scene.Objects[2];
        ground.Metallic = .95f; ground.Roughness = .1f;
        var box = World.Primitive("立方体");
        box.Tint = new(1, .12f, .08f, 1);
        box.Position = new(0, .5f, 0);
        box.MaterialSlots.Add(0, new MaterialSlot { Emission = 3 });
        scene.Objects.Add(box);
        var view = View(new(0, 1.8f, 4));
        var original = renderer.Render(scene, view).ToArray();
        env.Reflections = 1;
        var reflected = renderer.Render(scene, view);
        Require(!original.AsSpan(Middle).SequenceEqual(reflected.AsSpan(Middle)), "Reflection on glossy floor");
        env.Reflections = 0;
        env.Aperture = 8; env.FocusDistance = .5f;
        Require(!renderer.Render(scene, view).SequenceEqual(original), "Out-of-focus lens blur");
        env.Aperture = 0;
        env.Bloom = 0;
        Require(!renderer.Render(scene, view).SequenceEqual(original), "Bloom on emissive material");
        env.Bloom = 1;
        env.Saturation = 0;
        var gray = renderer.Render(scene, view with { Projection = Matrix4x4.CreateOrthographic(6, 4, .1f, 100) });
        Require(gray[Middle] == gray[Middle + 1] && gray[Middle + 1] == gray[Middle + 2],
            "Orthographic projection and zero saturation");
    }

    // Optional GPU timing captures complete renders including synchronous readback. The editor's
    // --check --motion separately measures asynchronous WPF presentation and actual UI frame pacing.
    static void Benchmark()
    {
        using var renderer = new Renderer();
        if (renderer.IsSoftware) { Console.WriteLine("SKIP  Hardware benchmark unavailable"); return; }
        var scene = World.Create();
        var gate = scene.Objects.Single(o => o.Name == "朱漆山门");
        var cam = new FlyCamera();
        const int width = 1600, height = 900, frames = 120;
        var frame = new RenderFrame(width, height, cam.View, cam.Projection((float)width / height), cam.Position,
            World.Sun(scene.Objects[1]), 1, 0, true, false, false, gate);
        var position = gate.Position;
        var times = new double[frames];
        foreach (string mode in new[] { "Fly", "Drag", "SSR+DoF" })
        {
            if (mode == "SSR+DoF")
                scene.Objects[1].Components.Add(new EnvironmentComponent { Reflections = .85f, Aperture = 4 });
            long bytes = 0;
            int updates = 0;
            for (int i = -24; i < frames; i++)
            {
                float t = i / 60f;
                float s = MathF.Sin(t * MathF.PI);
                cam.Position = new(2.9f*s, 2.15f, 9+2.2f*(MathF.Cos(t*MathF.PI)-1));
                cam.Look(-.43f*s, .095f*MathF.Cos(t*2*MathF.PI));
                gate.Position = mode == "Drag" ? position + Vector3.UnitX * s : position;
                if (i == 0) bytes = GC.GetAllocatedBytesForCurrentThread();
                long start = Stopwatch.GetTimestamp();
                renderer.Render(scene, frame with { CameraPosition = cam.Position, View = cam.View, Time = t });
                if (i < 0) continue;
                times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                updates += renderer.ShadowMapUpdates;
            }
            bytes = (GC.GetAllocatedBytesForCurrentThread() - bytes) / frames;
            Array.Sort(times);
            Console.WriteLine($"BENCH {renderer.DeviceName} {mode} {width}x{height}, {frames} frames, " +
                $"mean {times.Average():F2} ms, p95 {times[(int)(frames*.95)-1]:F2} ms, max {times[^1]:F2} ms, " +
                $">25 ms {times.Count(t => t > 25)}, {bytes} B/frame, {updates} shadow updates");
            Require(bytes < 65536, "Per-frame CPU allocation regression");
            if (mode == "Fly") Require(updates < frames, "Camera movement should reuse cached cascades");
        }
    }
}
