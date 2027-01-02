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
        CheckTintedInstances(renderer);
        CheckSceneChanges(renderer);
        CheckIncrementalTransforms(renderer);
        CheckMeshRenderer(renderer);
        CheckLights(renderer);
        CheckBackgroundAndProfiler(renderer);
        CheckLocalShadows(renderer);
        CheckMaterials(renderer);
        CheckSurfaces(renderer);
        CheckClearSea(renderer);
        CheckTransparency(renderer);
        CheckBlockTextures(renderer);
        CheckGpuSkinning(renderer);
        CheckLodAndAnimation(renderer);
        CheckCascades(renderer);
        CheckBatchLimits(renderer);
        CheckEffects(renderer);
        using (var device = new Renderer())
        {
            if (!device.IsSoftware)
            {
                CheckTintedInstances(device);
                CheckMeshRenderer(device);
                CheckClearSea(device);
                CheckBackgroundAndProfiler(device);
                CheckThreadedProfiler();
                CheckLocalShadows(device);
                CheckBlockTextures(device);
                CheckGpuSkinning(device);
            }
        }
        if (Environment.GetEnvironmentVariable("CGE_GRAPHICS_BENCH") == "1") Benchmark();
        Console.WriteLine("PASS  MeshRenderer / GPU instancing and skinning / local lights / alpha modes / BC1 and BC3 / HDR / LOD / cascades / eviction");
    }

    static void CheckClearSea(Renderer renderer)
    {
        var sea = World.Primitive("水流");
        sea.Scale = new(18, 1, 22);
        sea.Rotation = new(0, 12, 0);
        var flow = new WaterFlowComponent { Speed = 0, WaveHeight = .14f, WaveLength = 4, Interaction = 0 };
        sea.Add(flow);
        var floor = World.Primitive("立方体");
        floor.Position = new(0, -1.1f, 0);
        floor.Scale = new(20, .2f, 20);
        var scene = new Scene();
        scene.AddObject(sea);
        scene.AddObject(floor);
        const float time = 2.25f;
        Vector3[] points = [Vector3.Zero, new(1, 0, -2), new(99, 0, 99)];
        Span<Vector4> samples = stackalloc Vector4[3];
        Require(flow.Clarity == 0 && flow.FluidChannel == -1 &&
                !WaterFlow.SampleSurface(sea, time, points, samples[..2]) &&
                WaterFlow.SampleSurface(sea, time, points, samples) && float.IsNaN(samples[2].W),
            "Water sampling bounds or legacy defaults");
        for (int i = 0; i < 2; i++)
        {
            var p = points[i] with { Y = samples[i].W };
            Require(WaterFlow.TrySample(scene, p, time, out var hit) &&
                    Vector4.Distance(samples[i], new Vector4(hit.Velocity, hit.SurfaceY)) < .0001f,
                "Buoyancy and batch sampling disagree");
        }
        var frame = View(new(0, 3, 3)) with { Time = time, Pipeline = new() { PostProcessing = false, Weather = false } };
        var original = renderer.Render(scene, frame).ToArray();
        flow.Clarity = 5;
        flow.Caustics = 0;
        var plain = renderer.Render(scene, frame).ToArray();
        flow.Caustics = 1;
        var focused = renderer.Render(scene, frame).ToArray();
        int changed = 0;
        for (int i = 0; i < plain.Length; i += 4)
            if (Math.Abs(plain[i+1] - focused[i+1]) > 2) changed++;
        Require(changed > Width * Height / 10, $"Missing underwater light projection ({changed} pixels)");
        flow.Caustics = 0;
        Require(renderer.Render(scene, frame).SequenceEqual(plain), "Stale caustic map");
        flow.Clarity = 0;
        Require(renderer.Render(scene, frame).SequenceEqual(original), "Clear water leaked into legacy water");

        // Two identical flow fields, only the first has been driving surface waves.
        // Switch between them at a frozen clock to isolate the extra height state.
        flow.Clarity = 5;
        flow.Breaking = 0;
        flow.Foam = 0;
        flow.FluidChannel = 1;
        for (int channel = 1; channel <= 2; channel++)
        {
            var field = new GameObject("Patch " + channel);
            field.Add(new FluidFieldComponent { Channel = channel, Size = 6, Resolution = 64,
                Display = FluidDisplay.Hidden, UpdateRate = 60, Readback = false });
            scene.AddObject(field);
            var source = new GameObject("Jet " + channel);
            source.Add(new FluidEmitterComponent { Channel = channel, Velocity = new(3,0,0),
                Radius = 1, Force = 38, Density = 0 });
            scene.AddObject(source);
        }
        for (int step = 0; step < 8; step++)
            renderer.Render(scene, frame = frame with { Time = frame.Time + 1f/30 });
        var driven = renderer.Render(scene, frame).ToArray();
        flow.FluidChannel = 2;
        var still = renderer.Render(scene, frame).ToArray();
        Require(renderer.FluidSteps == 0 && renderer.ActiveFluidFields == 2 && !driven.SequenceEqual(still),
            "Free surface did not retain the jet impulse");
        flow.FluidChannel = 1;
        Require(renderer.Render(scene, frame).SequenceEqual(driven), "Paused wave state changed");
        flow.Foam = 1;
        for (int step = 0; step < 5; step++)
            renderer.Render(scene, frame = frame with { Time = frame.Time + 1f/30 });
        var froth = renderer.Render(scene, frame).ToArray();
        flow.Foam = 0;
        Require(!renderer.Render(scene, frame).SequenceEqual(froth), "Compressed water produced no foam");
        flow.Foam = 1;
        Require(renderer.Render(scene, frame).SequenceEqual(froth), "Paused foam changed with the clock stopped");

        // A stationary dye source has neither shear nor compression.
        var ink = new GameObject("Dye only");
        ink.Add(new FluidFieldComponent { Channel = 3, Size = 6, Resolution = 64,
            Display = FluidDisplay.Hidden, Current = Vector3.Zero, Lift = 0 });
        scene.AddObject(ink);
        var paint = new GameObject("Paint");
        paint.Add(new FluidEmitterComponent { Channel = 3, Velocity = Vector3.Zero, Radius = 2,
            Density = 12, Force = 0, Swirl = 0 });
        scene.AddObject(paint);
        flow.FluidChannel = 3;
        for (int step = 0; step < 5; step++)
            renderer.Render(scene, frame = frame with { Time = frame.Time + 1f/30 });
        var dyed = renderer.Render(scene, frame).ToArray();
        flow.Foam = 0;
        Require(renderer.Render(scene, frame).SequenceEqual(dyed), "Dye was rendered as white water");
    }

    static void CheckMeshRenderer(Renderer renderer)
    {
        var scene = World.Create(true);
        var left = World.Primitive("立方体");
        var right = left.Clone();
        left.Position = new(-.8f, 0, 0);
        right.Position = new(.8f, 0, 0);
        scene.Objects.AddRange([left, right]);
        scene.Reparent(right, left);
        var frame = View(new(0, 0, 4), shadows: true);
        var legacy = renderer.Render(scene, frame).ToArray();
        var control = left.Add(new MeshRendererComponent());
        Require(renderer.Render(scene, frame).SequenceEqual(legacy) && renderer.InstancedObjects == 2 &&
            renderer.ShadowMapUpdates == 0, "Adding default mesh renderer preserves legacy rendering and shadow cache");
        control.CastShadows = false;
        renderer.Render(scene, frame);
        Require(renderer.DrawCalls == 1 && renderer.InstancedObjects == 2 && renderer.ShadowMapUpdates > 0 &&
            renderer.ShadowDrawCalls > 0, "Mixed shadow casting stays batched and keeps the other caster");
        var childControl = right.Add(new MeshRendererComponent { CastShadows = false });
        renderer.Render(scene, frame);
        Require(renderer.ShadowMapUpdates > 0 && renderer.ShadowDrawCalls == 0, "Remove final caster from cached depth");
        renderer.Render(scene, frame);
        Require(renderer.ShadowMapUpdates == 0, "Reuse empty shadow maps");
        control.Enabled = false;
        left.Add(new PointLightComponent());
        var hidden = renderer.Render(scene, frame).ToArray();
        Require(renderer.DrawCalls == 1 && renderer.InstancedObjects == 0 && renderer.ActiveLightCount == 1 &&
            right.ActiveInHierarchy && renderer.VisibleTriangleCount == right.Meshes[0].Indices.Length / 3,
            "Hiding the parent mesh preserves child meshes and the parent's local light");
        var snapshot = new RenderSnapshot();
        snapshot.Capture(scene);
        control.Enabled = childControl.CastShadows = true;
        renderer.Render(scene, frame);
        Require(renderer.InstancedObjects == 2 && renderer.ShadowDrawCalls > 0, "Re-enable mesh and child shadows");
        Require(renderer.Render(snapshot.Scene, frame).SequenceEqual(hidden) && renderer.ShadowDrawCalls == 0,
            "Frozen mesh renderer settings survive changes to the live scene");
        var folder = Directory.CreateTempSubdirectory("CuiGuangMeshRenderer-");
        try
        {
            string path = Path.Combine(folder.FullName, "renderer.cgs");
            SceneFile.SaveText(snapshot.Scene, path);
            var restored = SceneFile.Load(path);
            Require(File.ReadAllText(path).Contains("\"meshRenderer\"") &&
                restored.Objects[^2].GetComponent<MeshRendererComponent>() is { Enabled:false, CastShadows:false } &&
                renderer.Render(restored, frame).SequenceEqual(hidden), "Mesh renderer scene round trip");
        }
        finally { folder.Delete(recursive: true); }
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

    static void CheckTintedInstances(Renderer renderer)
    {
        var scene = new Scene();
        var sun = new GameObject("sun") { Source = World.Light };
        var env = sun.Add(new EnvironmentComponent { Bloom = 0, FogDensity = 0, SunRadiance = new Vector3(3) });
        var left = World.Primitive("立方体");
        var right = left.Clone();
        left.Position = new(-.8f, 0, 0);
        right.Position = new(.8f, 0, 0);
        left.Tint = new(1, .08f, .04f, 1);
        right.Tint = new(.05f, .1f, 1, 1);
        scene.Objects.AddRange([sun, left, right]);
        var frame = View(new(0, 0, 4)) with { SunDirection = Vector3.Normalize(new(.8f, .5f, 1)) };
        var colors = renderer.Render(scene, frame).ToArray();
        Require(renderer.DrawCalls == 1 && renderer.InstancedObjects == 2, "Share opaque geometry across RGB tints");
        const int a = Middle - 20 * 4, b = Middle + 20 * 4;
        Require(colors[a + 2] > colors[a] + 60 && colors[b] > colors[b + 2] + 60,
            "Left instance must be red and right instance blue");
        env.Instancing = false;
        Require(renderer.Render(scene, frame).SequenceEqual(colors) && renderer.DrawCalls == 2 && renderer.InstancedObjects == 0,
            "Instance colors must match independent draws pixel for pixel");
        env.Instancing = true;
        right.MaterialSlots[0] = new MaterialSlot { Tint = right.Tint };
        right.Tint = Vector4.One;
        Require(renderer.Render(scene, frame).SequenceEqual(colors) && renderer.DrawCalls == 1 && renderer.InstancedObjects == 2,
            "Material slot tint overrides the instance color without splitting the batch");
    }

    static void CheckSceneChanges(Renderer renderer)
    {
        // Direct list writes do not bump Scene.StructureVersion. Keep the scene and view
        // identical across renders so an old visibility or component cache is observable.
        var scene = new Scene();
        var frame = View(new(0, 0, 4));
        var parent = new GameObject("parent") { Position = new(100, 0, 0) };
        var cube = World.Primitive("立方体");
        var child = cube.Clone();
        child.Position = parent.Position;
        var hidden = new MeshRendererComponent { Enabled = false };
        scene.Objects.Add(parent);
        var empty = renderer.Render(scene, frame).ToArray();
        scene.Objects.Add(cube);
        var visible = renderer.Render(scene, frame).ToArray();
        Require(!visible.SequenceEqual(empty) && renderer.VisibleTriangleCount == 12, "Added cube enters visibility");
        scene.Objects[1] = child;
        Require(renderer.Render(scene, frame).SequenceEqual(empty) && renderer.VisibleTriangleCount == 0,
            "Object replacement at the same index invalidates the old bounds");
        child.Position = Vector3.Zero;
        Require(renderer.Render(scene, frame).SequenceEqual(visible), "Moved replacement re-enters the frustum");
        child.Scale = new(.3f, 1, 1);
        var thin = renderer.Render(scene, frame).ToArray();
        child.LocalRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);
        Require(!thin.SequenceEqual(visible) && !renderer.Render(scene, frame).SequenceEqual(thin), "Scale and rotation refresh the pose");
        child.Scale = Vector3.One;
        child.LocalRotation = Quaternion.Identity;
        Require(scene.Reparent(child, parent, false) && renderer.Render(scene, frame).SequenceEqual(empty),
            "New parent moves child outside the frustum");
        parent.Position = Vector3.Zero;
        Require(renderer.Render(scene, frame).SequenceEqual(visible), "Parent movement refreshes child bounds");
        parent.Enabled = false;
        Require(renderer.Render(scene, frame).SequenceEqual(empty), "Inactive parent hides child");
        Require(scene.Reparent(child, null, false) && renderer.Render(scene, frame).SequenceEqual(visible),
            "Unparented child becomes visible again");

        child.Components.Add(hidden);
        Require(renderer.Render(scene, frame).SequenceEqual(empty) && renderer.TriangleCount == 0,
            "Directly added disabled mesh renderer suppresses geometry");
        child.Components[0] = new PointLightComponent();
        renderer.Render(scene, frame);
        Require(renderer.ActiveLightCount == 1 && renderer.VisibleTriangleCount == 12,
            "Replacing a component at the same index restores geometry and adds a light");
        child.Components.Clear();
        Require(renderer.Render(scene, frame).SequenceEqual(visible) && renderer.ActiveLightCount == 0,
            "Removing the light restores the original pixels");
        child.Meshes[0] = World.Primitive("四边形").Meshes[0];
        Require(!renderer.Render(scene, frame).SequenceEqual(visible) && renderer.VisibleTriangleCount == 2,
            "Replacing a mesh at the same index refreshes geometry");
    }

    static void CheckIncrementalTransforms(Renderer renderer)
    {
        var scene = new Scene();
        var parent = new GameObject("parent");
        var child = World.Primitive("立方体");
        var other = child.Clone();
        other.Position = new(1.1f, 0, 0);
        scene.Objects.AddRange([parent, child, other]);
        Require(scene.Reparent(child, parent, false), "Parent mesh for render world");
        var frame = View(new(0, 0, 4));
        var first = renderer.Render(scene, frame).ToArray();
        Require(renderer.RenderStats is (2, 2, 2, 2, 1) { InstanceUploads: 1 }, "Initial render component columns");
        Require(renderer.Render(scene, frame).SequenceEqual(first) &&
            renderer.RenderStats is { TransformUpdates: 0, NormalUpdates: 0 }, "Reuse stationary transforms");
        parent.Position = new(-.75f, 0, 0);
        _ = child.World; // Simulate a script that already resolved the parent's change this tick.
        var moved = renderer.Render(scene, frame).ToArray();
        Require(!moved.SequenceEqual(first) && renderer.RenderStats is { TransformUpdates: 1, NormalUpdates: 0 },
            "Ancestor translation refreshes only the child and preserves the normal matrix");
        var snapshot = new RenderSnapshot();
        snapshot.Capture(scene);
        Require(renderer.Render(snapshot.Scene, frame).SequenceEqual(moved) &&
            renderer.RenderStats.TransformUpdates == 2, "Snapshot has independent transform columns");
        snapshot.Capture(scene);
        Require(renderer.Render(snapshot.Scene, frame).SequenceEqual(moved) &&
            renderer.RenderStats.TransformUpdates == 0, "Recapturing unchanged local rotations is stable");
        Require(renderer.Render(scene, frame).SequenceEqual(moved) &&
            renderer.RenderStats.TransformUpdates == 0, "Switching views retains the source columns");
        parent.Scale = new(0, 1, 1);
        renderer.Render(scene, frame);
        Require(renderer.RenderStats is { TransformUpdates: 1, NormalUpdates: 1, InstancedObjects: 0 } &&
            renderer.VisibleTriangleCount == 12, "Skip non-invertible mesh transforms");
        parent.Scale = Vector3.One;
        Require(renderer.Render(scene, frame).SequenceEqual(moved) &&
            renderer.RenderStats is { TransformUpdates: 1, NormalUpdates: 1, InstancedObjects: 2 },
            "Restoring a valid basis restores the mesh and its batch");
        Console.WriteLine("PASS  Render ECS / instance tint / incremental parent transforms / snapshot isolation");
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
        lamp.Enabled = true;
        lamp.Components.Clear();
        var component = lamp.Add(new LightComponent { Kind = LightKind.Point, Intensity = 12, Range = 5, Color = Vector3.UnitX });
        Require(renderer.Render(scene, frame)[Middle+2] > dark[Middle+2]+60, "Native point light");
        component.Kind = LightKind.Spot;
        Require(renderer.Render(scene, frame).SequenceEqual(dark), "Native spotlight facing away");
        component.Kind = LightKind.Directional;
        component.CastShadows = false;
        lamp.Add(new EnvironmentComponent { Ambient = 0, Bloom = 0 });
        var directional = frame with { SunDirection = Vector3.UnitZ, SunIntensity = 1, Shadows = true };
        var red = renderer.Render(scene, directional);
        Require(red[Middle+2] > red[Middle]+60 && renderer.ShadowMapUpdates == 0, $"Native sunlight color and cast shadows {red[Middle+2]} / {red[Middle]} / {renderer.ShadowMapUpdates}");
    }

    static void CheckBackgroundAndProfiler(Renderer renderer)
    {
        var scene = World.CreateEditorScene(true);
        var camera = World.FindMainCamera(scene)!.Get<CameraComponent>()!;
        var frame = View(new(0, 0, 4));
        var sky = renderer.Render(scene, frame).ToArray();
        camera.SolidBackground = true;
        Require(!renderer.Render(scene, frame).SequenceEqual(sky), "Explicit solid background replaces the sky");
        camera.ClearColor = new(1, 0, 0, 1);
        var snapshot = new RenderSnapshot();
        snapshot.Capture(scene);
        camera.ClearColor = new(0, 0, 1, 1);
        var red = renderer.Render(snapshot.Scene, frame).ToArray();
        var blue = renderer.Render(scene, frame);
        Require(red[Middle+2] > red[Middle]+90 && blue[Middle] > blue[Middle+2]+90, "Camera clear color and snapshot");
        camera.SolidBackground = false;
        using var stream = new MemoryStream();
        SceneFile.WriteText(scene, stream);
        stream.Position = 0;
        Require(renderer.Render(SceneFile.Read(stream), frame).SequenceEqual(sky), "Restore sky after editing background");
        renderer.EnableGpuProfiling = true;
        for (int i=0;i<8;i++) renderer.Render(scene, frame);
        var gpu = renderer.LastGpuTiming;
        Require(gpu is { Frame: > 0, Total: >= 0 } && double.IsFinite(gpu.Value.Total),
            "Read nonblocking D3D11 timestamp queries on completed frames");
        var stats = renderer.GetResourceStats();
        Require(stats.GeometryBytes > 0 && stats.TargetBytes > 0 && stats.EstimatedBytes >= stats.TargetBytes,
            "Resource accounting includes render targets and geometry");
        Console.WriteLine($"PASS  {renderer.DeviceName} GPU {gpu.GetValueOrDefault().Total:F3} ms, scene estimate {stats.EstimatedBytes/1048576d:F1} MiB");
        renderer.EnableGpuProfiling = false;
        renderer.Render(scene, frame);
        Require(renderer.LastGpuTiming == null, "Stop GPU query collection");
    }

    static void CheckThreadedProfiler()
    {
        using var frames = new Renderer.DirectFrames { EnableGpuProfiling = true };
        var scene = World.CreateEditorScene(true);
        scene.Objects.Add(World.Primitive("立方体"));
        var view = View(new(0,0,4));
        Renderer.DirectFrames.Output Next()
        {
            frames.Submit(scene,view);
            var timer=Stopwatch.StartNew();
            while (timer.ElapsedMilliseconds < 5000)
            {
                if (frames.Peek(out var ready))
                {
                    frames.Presented();
                    return ready;
                }
                Thread.Sleep(1);
            }
            throw new TimeoutException("No frame from GPU presentation thread");
        }
        var output=Next();
        for (int i=0;i<8 && output.Timing==null;i++) output=Next();
        Require(output.Timing is { Frame: > 0, Total: >= 0 } && output.Resources is { Meshes: > 0, TargetBytes: > 0 },
            "Read GPU and resource data from the presentation thread");
        var still = Next();
        Require(still.RenderStats is { Entities: > 0, TransformUpdates: 0, NormalUpdates: 0 } stats &&
            stats.DrawCalls == still.Draws, "Direct view reports the render columns for the presented frame");
        scene.Objects[^1].Position += Vector3.UnitX;
        Require(Next().RenderStats is { TransformUpdates: 1, NormalUpdates: 0 },
            "A translated snapshot reuses the normal matrix on the render thread");
        frames.EnableGpuProfiling = false;
        Require(Next() is { Timing: null, Resources: null }, "Disable threaded GPU profiling");
        Console.WriteLine("PASS  D3D11 shared surface / GPU timestamps and resource reporting on render thread");
    }

    static void CheckLocalShadows(Renderer renderer)
    {
        var scene = World.CreateEditorScene(true);
        var sun = World.FindPrimaryLight(scene)!;
        sun.Get<LightComponent>()!.CastShadows = false;
        sun.Add(new EnvironmentComponent { Ambient = 0, Bloom = 0, FogDensity = 0 });
        var frame = View(new(0,0,4), true) with { SunIntensity = 0 };
        var wall = World.Primitive("四边形");
        wall.Scale = new(3);
        var box = World.Primitive("立方体");
        box.Position = new(1,0,1.5f);
        box.Scale = new(.6f);
        var caster = box.Add(new MeshRendererComponent());
        var source = new GameObject("local") { Position = new(2,0,3) };
        var light = source.Add(new LightComponent { Kind = LightKind.Point, Range = 9, Intensity = 50,
            InnerAngle = 75, OuterAngle = 90, CastShadows = true });
        scene.Objects.AddRange([wall, box, source]);
        foreach (var kind in new[] { LightKind.Point, LightKind.Spot })
        {
            light.Kind = kind;
            var dark = renderer.Render(scene, frame)[Middle+2];
            Require(renderer.LocalShadowFaces == (kind == LightKind.Point ? 6 : 1) &&
                renderer.ShadowedLightCount == 1 && renderer.LocalShadowUpdates > 0, "Allocate complete local shadow maps");
            renderer.Render(scene, frame);
            Require(renderer.LocalShadowUpdates == 0, "Reuse static local shadows");
            caster.CastShadows = false;
            var bright = renderer.Render(scene, frame)[Middle+2];
            Require(bright > dark+40 && renderer.LocalShadowUpdates > 0, $"{kind} caster toggle {dark} -> {bright}");
            caster.CastShadows = true;
            box.MaterialSlots[0] = new MaterialSlot { AlphaMode = MaterialAlphaMode.Mask,
                Albedo = new TextureMap("clear", 1, 1, [255,255,255,0]) };
            Require(renderer.Render(scene, frame)[Middle+2] > dark+40, "Local shadow mask follows alpha");
            box.MaterialSlots.Clear();
            box.Position += Vector3.UnitY;
            Require(renderer.Render(scene, frame)[Middle+2] > dark+40, "Local shadows follow moving casters");
            box.Position -= Vector3.UnitY;
            light.CastShadows = false;
            Require(renderer.Render(scene, frame)[Middle+2] > dark+40 && renderer.LocalShadowFaces == 0,
                "Disable shadow for a single light");
            light.CastShadows = true;
        }
        source.Components.Clear();
        for (int i=0;i<Renderer.MaxLocalLights+3;i++)
            source.Add(new PointLightComponent { CastShadows = true, Intensity = 1 });
        renderer.Render(scene, frame);
        Require(renderer.ActiveLightCount == 64 && renderer.LocalShadowFaces == Renderer.MaxLocalShadowFaces &&
            renderer.ShadowedLightCount == 2, "Local light and cube slice budgets");
        renderer.Render(scene, frame with { Shadows = false });
        Require(renderer.LocalShadowFaces == 0 && renderer.ShadowDrawCalls == 0, "Global local shadow switch");
    }

    static void CheckSurfaces(Renderer renderer)
    {
        var scene = new Scene();
        var sun = new GameObject("sun") { Source = World.Light };
        var env = sun.Add(new EnvironmentComponent { SunRadiance = new Vector3(6, 0, 0), Ambient = 0, Bloom = 0 });
        var cube = World.Primitive("立方体");
        var slot = cube.MaterialSlots[0] = new MaterialSlot();
        scene.Objects.AddRange([sun, cube]);
        var frame = View(new(0, 0, 4)) with { SunDirection = Vector3.UnitZ };
        var red = renderer.Render(scene, frame).ToArray();
        env.SunRadiance = new Vector3(0, 0, 6);
        var blue = renderer.Render(scene, frame).ToArray();
        Require(red[Middle+2] > blue[Middle+2]+80 && blue[Middle] > red[Middle]+80, "Authored HDR sun radiance");
        slot.Surface = new() { Model = SurfaceModel.Wood };
        var grain = renderer.Render(scene, frame).ToArray();
        Require(!grain.SequenceEqual(blue), "Slot model overrides the mesh surface");
        slot.Surface = slot.Surface with { GrainStrength = 0 };
        Require(renderer.Render(scene, frame).SequenceEqual(blue), "Custom grain override");
        slot.Surface = slot.Surface with { Transmission = new Vector3(6, 0, 0) };
        Require(renderer.Render(scene, frame)[Middle+2] > blue[Middle+2]+60, "Surface transmission override");
        var other = cube.Clone();
        scene.Objects.Add(other);
        other.Position = Vector3.UnitX;
        other.MaterialSlots[0].Surface = slot.Surface with { Transmission = Vector3.Zero };
        renderer.Render(scene, frame);
        Require(renderer.DrawCalls == 2, "Distinct surface settings cannot share an instance batch");
        other.Enabled = false;
        slot.Surface = null;
        env.SunRadiance = Vector3.Zero;
        env.Exposure = -4;
        slot.Emission = 2;
        byte dim = renderer.Render(scene,frame)[Middle+2];
        slot.Emission = 12;
        Require(renderer.Render(scene,frame)[Middle+2] > dim+50, "Retain values above 1 until the HDR exposure pass");
    }

    static void CheckTransparency(Renderer renderer)
    {
        var scene = new Scene();
        var frame = View(new(0, 0, 4));
        var empty = renderer.Render(scene, frame).ToArray();
        var front = World.Primitive("四边形");
        var back = front.Clone();
        front.Tint = new(1, 0, 0, .55f);
        back.Tint = new(0, 0, 1, .55f);
        front.Position = new(0, 0, .2f);
        scene.Objects.AddRange([front, back]);
        var layered = renderer.Render(scene, frame).ToArray();
        Require(renderer.DrawCalls == 2 && renderer.InstancedObjects == 0,
            "Transparent layers with different RGB tints retain separate draws");
        scene.Objects.Reverse();
        Require(renderer.Render(scene, frame).SequenceEqual(layered), "Blending sorts by camera depth");
        var middle = front.Clone();
        middle.Position = new(0, 0, .1f);
        middle.Tint = new(0, 1, 0, .55f);
        scene.Objects.Insert(1, middle);
        var sorted = renderer.Render(scene, frame).ToArray();
        scene.Objects.Clear();
        scene.Objects.AddRange([front, back, middle]);
        Require(!sorted.SequenceEqual(layered) && renderer.Render(scene, frame).SequenceEqual(sorted),
            "Three-way permutation preserves all transparent layers and their blending order");
        scene.Objects.Remove(middle);
        back.Enabled = false;
        Require(!renderer.Render(scene, frame).SequenceEqual(layered), "Second layer visible through front");
        front.Tint = Vector4.One;
        var slot = front.MaterialSlots[0] = new MaterialSlot
        {
            AlphaMode = MaterialAlphaMode.Mask, AlphaCutoff = .7f, Albedo = new("mask", 1, 1, [0,0,255,128])
        };
        Require(renderer.Render(scene, frame).SequenceEqual(empty), "Discard below alpha cutoff");
        slot.AlphaCutoff = .25f;
        var solid = renderer.Render(scene, frame).ToArray();
        Require(!solid.SequenceEqual(empty), "Keep above alpha cutoff");
        slot.AlphaMode = MaterialAlphaMode.Blend;
        var blended = renderer.Render(scene, frame).ToArray();
        Require(!blended.SequenceEqual(solid) && !blended.SequenceEqual(empty), "Texture alpha blending without tint");
        slot.AlphaMode = MaterialAlphaMode.Opaque;
        Require(renderer.Render(scene, frame).SequenceEqual(solid), "Explicit opaque ignores texture alpha");
        slot.DoubleSided = false;
        front.Rotation = new(0, 180, 0);
        Require(renderer.Render(scene, frame).SequenceEqual(empty), "Cull single-sided back face");
        slot.DoubleSided = true;
        Require(!renderer.Render(scene, frame).SequenceEqual(empty), "Render double-sided back face");
    }

    static void CheckBlockTextures(Renderer renderer)
    {
        var folder = Directory.CreateTempSubdirectory("CuiGuangTexture-");
        try
        {
            var scene = World.Create(false);
            scene.Objects.RemoveAt(2);
            var quad = World.Primitive("四边形");
            scene.Objects.Add(quad);
            var slot = quad.MaterialSlots[0] = new() { AlphaMode = MaterialAlphaMode.Blend };
            var frame = View(new(0,0,4));
            foreach (byte opacity in new byte[] { 255, 128 })
            {
                var original = new TextureMap("red", 12, 8, Bgra:
                    Enumerable.Range(0, 12*8).SelectMany(_ => new byte[] { 0, 0, 255, opacity }).ToArray());
                slot.Albedo = original;
                var reference = renderer.Render(scene, frame).ToArray();
                var encoded = slot.Albedo = original.Compress();
                var mode = opacity == 255 ? TextureCompression.BC1 : TextureCompression.BC3;
                Require(encoded.Valid && encoded.Compression == mode && encoded.StoredByteCount == (opacity == 255 ? 80 : 160),
                    "Complete BC mip chain including odd-sized intermediate levels");
                Require(encoded.Pixels == null && encoded.Bgra.SequenceEqual(original.Bgra), "CPU preview from compressed data");
                var (_, w, h, pixels) = encoded;
                var replaced = encoded with { Bgra = pixels };
                Require(w == 12 && h == 8 && replaced.Valid && replaced.Compression == TextureCompression.None,
                    "Replacing BGRA pixels clears stale compression metadata");
                Require(renderer.Render(scene,frame).SequenceEqual(reference), "BC texture shader sampling matches BGRA");
                string mat = Path.Combine(folder.FullName, "block.cgmat");
                MaterialAsset.Capture(quad).Save(mat);
                Require(MaterialAsset.Load(mat).Slots[0].Albedo?.Compression == mode, "Material preserves BC format");
                string path = Path.Combine(folder.FullName, "block.cgs");
                SceneFile.SaveText(scene,path);
                Require(!File.ReadAllText(path).Contains("\"Bgra\""), "Serialized BC texture excludes decoded preview");
                var restored = SceneFile.Load(path);
                Require(restored.Objects.Last().MaterialSlots[0].Albedo?.Compression == mode &&
                    renderer.Render(restored,frame).SequenceEqual(reference), "CGS2 BC texture render round trip");
                SceneFile.SaveBinary(scene,path);
                Require(renderer.Render(SceneFile.Load(path),frame).SequenceEqual(reference), "Packed scene BC texture render round trip");
            }
            byte[] texels = Enumerable.Range(0,16).SelectMany(i =>
                new byte[] { 0, (byte)(i%2*255), (byte)((i+1)%2*255), (byte)(i/8*255) }).ToArray();
            Require(new TextureMap("pattern",4,4,texels).Compress().Bgra.SequenceEqual(texels), "BC3 color and alpha indices");
            var malformed = System.Text.Json.JsonSerializer.Deserialize<TextureMap>(
                """{"Name":"bad","Width":4,"Height":4,"Blocks":"AA==","Compression":"BC3"}""");
            Require(malformed is { Valid:false }, "Reject incomplete compressed texture chain");
        }
        finally { folder.Delete(recursive:true); }
    }

    static void CheckGpuSkinning(Renderer renderer)
    {
        var folder = Directory.CreateTempSubdirectory("CuiGuangSkin-");
        try
        {
            string path = AnimationTests.Model(folder.FullName);
            var gltf = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!;
            var mat = gltf["materials"]![0]!;
            mat["alphaMode"] = "MASK";
            mat["alphaCutoff"] = .35f;
            mat["doubleSided"] = true;
            File.WriteAllText(path, gltf.ToJsonString());
            var obj = ModelLoader.Load(path);
            Require(obj.MaterialSlots[0] is { AlphaMode: MaterialAlphaMode.Mask, AlphaCutoff: .35f, DoubleSided:true },
                "glTF alpha mode, cutoff and sidedness");
            var scene = new Scene();
            scene.Objects.Add(obj);
            var clone = obj.Clone();
            var animation = obj.Get<AnimatorComponent>()!;
            animation.Start(obj);
            animation.Update(obj,.25f);
            var frame = View(new(0, 0, 4), shadows:true);
            var snapshot = new RenderSnapshot();
            snapshot.Capture(scene);
            int initial = renderer.CachedSkinBindingCount;
            int next = renderer.Prewarm(obj, maxMeshes: 1);
            Require(next == 1 && renderer.Prewarm(obj, next) == obj.Meshes.Count, "Incremental skin uploads");
            var first = renderer.Render(scene, frame).ToArray();
            Require(renderer.GpuSkinnedMeshCount == 2 && renderer.VisibleTriangleCount > 0, "Skin and rigid node GPU streams");
            animation.Update(obj,.5f);
            var revised = renderer.Render(scene, frame).ToArray();
            Require(!revised.SequenceEqual(first) && renderer.ShadowMapUpdates > 0, "Joint palette update invalidates shadow map");
            animation.Update(obj,.05f);
            Require(renderer.Render(snapshot.Scene, frame).SequenceEqual(first), "Frozen pose after multiple animator updates");
            var frozen = snapshot.Scene.Objects[0];
            for (int i = 0; i < frozen.Meshes.Count; i++)
            {
                var mesh = frozen.Meshes[i];
                frozen.Meshes[i] = new(mesh.Vertices, mesh.Indices, mesh.Material);
            }
            Require(renderer.Render(snapshot.Scene, frame).SequenceEqual(first) && renderer.GpuSkinnedMeshCount == 0,
                "CPU deformation and vertex shader skinning match pixel for pixel");
            var other = clone.Get<AnimatorComponent>()!;
            other.Start(clone);
            other.Update(clone,.1f);
            scene.Objects.Add(clone);
            renderer.Render(scene, frame);
            Require(renderer.GpuSkinnedMeshCount == 4 && renderer.CachedSkinBindingCount == initial + 2,
                "Independent palettes must share immutable skin geometry");
            scene.Objects.Clear();
            var empty = frame with { Width = 64, Height = 64, Shadows = false };
            for (int i = 0; i < 92; i++) renderer.Render(scene, empty);
            Require(renderer.CachedSkinBindingCount == 0 && renderer.CachedAnimatedMeshCount == 0,
                "Skin bindings outlived the final stream");
            scene.Objects.Add(clone);
            renderer.Render(scene, frame);
            Require(renderer.ShadowMapUpdates > 0 && renderer.GpuSkinnedMeshCount == 2, "Re-upload after scene change");
            CheckAnimatorConfig(path, folder.FullName);
        }
        finally { folder.Delete(recursive:true); }
    }

    static void CheckAnimatorConfig(string modelPath, string directory)
    {
        var scene = World.Create(false);
        var actor = ModelLoader.Load(modelPath);
        scene.Objects.Add(actor);
        var animator = actor.Get<AnimatorComponent>()!;
        animator.BlendTree = new() { Nodes = [new(1, 1), new(0, 0)], Value = .5f };
        animator.Layers.Add(new() { BoneMask = ["Tip"], Clip = 1, Weight = .5f });
        animator.IkTargets.Add(new() { TipBone = "Tip", TargetWorldPosition = Vector3.UnitZ, Enabled = false });
        animator.AttachSocket(new("grip", "Tip", Matrix4x4.CreateTranslation(Vector3.UnitZ)));
        var copy = actor.Clone();
        var clone = copy.Get<AnimatorComponent>()!;
        clone.BlendTree!.Nodes[0] = new(0, 1);
        clone.Layers[0].BoneMask!.Clear();
        clone.IkTargets[0].TargetWorldPosition = Vector3.Zero;
        clone.RemoveSocket("grip");
        Require(animator.BlendTree.Nodes[0].Clip == 1 && animator.Layers[0].BoneMask!.Contains("Tip") &&
            animator.IkTargets[0].TargetWorldPosition == Vector3.UnitZ, "Animation clone isolation");
        string path = Path.Combine(directory, "config.cgs");
        SceneFile.SaveText(scene, path);
        var loaded = SceneFile.Load(path).Objects.Last();
        var restored = loaded.Get<AnimatorComponent>()!;
        Require(restored.BlendTree?.Nodes.Length == 2 && restored.Layers.Count == 1 &&
            restored.Layers[0].BoneMask!.Contains("Tip") && restored.IkTargets.Count == 1 &&
            restored.IkTargets[0].TargetWorldPosition == Vector3.UnitZ, "Animation settings survive scene serialization");
        restored.Start(loaded);
        restored.Update(loaded,.5f);
        Require(restored.TryGetSocketWorldMatrix("grip", out var grip) &&
            Vector3.Distance(grip.Translation, new(.25f, 1.75f, 1)) < .0001f,
            "Socket follows synchronized tree and masked layer after reload");

        var parent = new GameObject("moving platform");
        scene.Objects.Add(parent);
        scene.Reparent(actor, parent);
        parent.LocalRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
        parent.Scale = new Vector3(2);
        parent.Position = new Vector3(3, 1, 2);
        animator.BlendTree = null;
        animator.Layers.Clear();
        animator.ExtractRootMotion = animator.ApplyRootMotionToOwner = true;
        animator.RootMotionBone = "Tip";
        animator.Start(actor);
        var origin = actor.World;
        float distance = 0;
        foreach (float step in new float[] { .25f, .9f, 2, -.25f, -2.5f })
        {
            animator.Speed = Math.Sign(step);
            animator.Update(actor, MathF.Abs(step));
            distance += 2 * step;
            var delta = Vector3.TransformNormal(new(2 * step, 0, 0), origin);
            var world = Vector3.Transform(new Vector3(distance, 0, 0), origin);
            Require(Vector3.Distance(actor.WorldPosition, world) < .0001f &&
                Vector3.Distance(animator.RootMotionDeltaPosition, delta) < .0001f,
                "Continuous root motion under a parent including reverse and multiple loop crossings");
            Require(animator.TryGetSocketWorldMatrix("grip", out grip) &&
                Vector3.Distance(grip.Translation, Vector3.Transform(new Vector3(distance, 1, 1), origin)) < .0001f,
                "Root translation reaches sockets precisely once");
        }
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
        slot.Surface = new() { Model = SurfaceModel.Stone, GrainStrength = .2f, GrainScale = new(3,5) };
        env.SunRadiance = new(3,2,1);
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
                copy.Offset == slot.Offset && copy.Metallic == slot.Metallic && copy.Surface == slot.Surface &&
                loaded.Objects[1].Get<EnvironmentComponent>()?.SunRadiance == env.SunRadiance, "Slot and light data round trip");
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
        int mixedCount = renderer.VisibleTriangleCount + renderer.TriangleCount;
        var full = sphere.Clone();
        full.Components.Clear();
        sphere.Position = new(-.8f, 0, 0);
        full.Position = new(.8f, 0, 0);
        scene.Objects.Add(full);
        renderer.Render(scene, view);
        Require(renderer.DrawCalls == 2 && renderer.InstancedObjects == 0 && renderer.VisibleTriangleCount == mixedCount,
            "Full and reduced index buffers of the same mesh cannot share a draw");
        scene.Objects.Remove(full);
        sphere.Position = Vector3.Zero;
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
        int before = renderer.CachedBaseColorCount;
        byte[] pixels = [0, 0, 255, 255, 0, 255, 0, 255];
        Mesh Textured(byte[] bytes, int width) => new(vertices, mesh.Indices, mesh.Material)
        {
            BaseColorBgra = bytes, TextureWidth = width, TextureHeight = 2 / width
        };
        sphere.Meshes[0] = Textured(pixels, 2);
        sphere.Meshes.Add(Textured(pixels.ToArray(), 2));
        sphere.Meshes.Add(Textured(pixels, 1));
        renderer.Render(scene, view);
        Require(renderer.CachedBaseColorCount == before + 2, "Share equal texels only at matching dimensions");
        scene.Objects.Clear();
        var tiny = view with { Width = 12, Height = 8 };
        for (int i = 0; i < 90; ++i) renderer.Render(scene, tiny);
        Require(renderer.AnimatedMeshCount == 0 && renderer.CachedAnimatedMeshCount == 3 &&
            renderer.CachedBaseColorCount == 2, "Inactive streams and maps remain warm for 90 frames");
        renderer.Render(scene, tiny);
        Require(renderer.CachedAnimatedMeshCount == 0 && renderer.CachedBaseColorCount == 0,
            "Evict expired streams and textures at the same time");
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
        var control = box.Add(new MeshRendererComponent { CastShadows = false });
        Require(renderer.Render(scene, view)[Middle+2] > shaded+12 && renderer.ShadowMapUpdates == 1,
            "A non-casting distant mesh no longer shadows the floor");
        control.CastShadows = true;
        Require(renderer.Render(scene, view)[Middle+2] == shaded && renderer.ShadowMapUpdates == 1,
            "Re-enable distant shadows without moving the mesh");
        box.MaterialSlots[0] = new() { AlphaMode = MaterialAlphaMode.Mask, Albedo = new("clear", 1, 1, [255,255,255,0]) };
        byte clear = renderer.Render(scene, view)[Middle+2];
        Require(clear > shaded+12 && renderer.ShadowMapUpdates == 1,
            $"Cutout opacity invalidates only the distant shadow map ({shaded}, {clear}, {renderer.ShadowMapUpdates})");
        box.MaterialSlots.Clear();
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
        Require(renderer.DrawCalls == 1 && renderer.InstancedObjects == 260, "Structured instance buffer for 260 meshes");
        scene.Objects[0].MaterialSlots.Add(0, new MaterialSlot { Tint = new Vector4(1, 0, 0, 1) });
        renderer.Render(scene, frame);
        Require(renderer.DrawCalls == 1 && renderer.InstancedObjects == 260, "Slot tint alone keeps the full instance group");
        scene.Objects[0].MaterialSlots[0].Roughness = .2f;
        renderer.Render(scene, frame);
        Require(renderer.DrawCalls == 2 && renderer.InstancedObjects == 259, "Split independent material batches");

        var sun = new GameObject("sun") { Source = World.Light };
        var environment = new EnvironmentComponent();
        sun.Components.Add(environment);
        scene.Objects.Add(sun);
        var lightFrame = frame with { Shadows = true, Selected = scene.Objects[1] };
        byte[] batched = renderer.Render(scene, lightFrame).ToArray();
        Require(renderer.ShadowMapUpdates == 2 && renderer.ShadowDrawCalls == 2,
            "One instance group per depth pass, independent of color and selection");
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
        environment.Instancing = true;
        first.MaterialSlots.Clear();
        // Keep runs of the same key on both sides of a cutout in depth and
        // scene order. The main pass and both cascades must rejoin those runs.
        var cutout = scene.Objects[130];
        first.Position += Vector3.UnitZ * .2f;
        scene.Objects[1].Position += Vector3.UnitZ * .2f;
        cutout.Position += Vector3.UnitZ * .1f;
        cutout.MaterialSlots[0] = new MaterialSlot
        {
            AlphaMode = MaterialAlphaMode.Mask, Albedo = new("cutout", 1, 1, [255, 255, 255, 0])
        };
        renderer.Render(scene, frame with { Shadows = true });
        Require(renderer.DrawCalls == 2 && renderer.InstancedObjects == 259 && renderer.ShadowDrawCalls == 4,
            "Repeated opaque and shadow batch keys rejoin across a cutout");
        cutout.MaterialSlots.Clear();
        while (scene.Objects.Count < 4099) scene.Objects.Add(cube.Clone());
        renderer.Render(scene, frame);
        Require(renderer.DrawCalls == 2 && renderer.InstancedObjects == 4098,
            "Split batches above the 4096-instance stream limit");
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
        var scene = Garden.Create();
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
