using System.Numerics;
using CuiGuang.Core;
using CuiGuang.Rendering;

internal static class InstanceChecks
{
    public static void Run()
    {
        foreach (bool software in new[] { true, false })
        {
            using var gpu = new Renderer(software);
            if (!software && gpu.IsSoftware) continue;
            var scene = World.Create(true);
            var env = scene.Objects[1].Add(new EnvironmentComponent { Bloom = 0, FogDensity = 0 });
            var eye = new Vector3(0, 0, 5);
            var view = new RenderFrame(128, 96, Matrix4x4.CreateLookAt(eye, Vector3.Zero, Vector3.UnitY),
                Matrix4x4.CreatePerspectiveFieldOfView(.9f, 4f / 3, .05f, 60), eye,
                Vector3.Normalize(new(.4f, .7f, .8f)), 1, 1, false, false, false, null);
            var far = World.Primitive("立方体");
            far.Position = new(-1, 0, 0);
            far.Tint = new(.08f, .1f, 1, 1);
            var near = far.Clone();
            near.Position = new(1, 0, 1);
            near.Tint = new(1, .08f, .04f, 1);
            near.Scale = new(.7f, 1.2f, .9f);
            scene.Objects.AddRange([far, near]);

            // The nearest instance comes last in scene order. With 4097 items,
            // reverse linking leaves it alone in the non-instanced draw.
            env.Instancing = false;
            byte[] reference = gpu.Render(scene, view).ToArray();
            env.Instancing = true;
            for (int i = 1; i < 4096; i++) scene.Objects.Add(far.Clone());
            if (!gpu.Render(scene, view).SequenceEqual(reference) || gpu.DrawCalls != 2 ||
                gpu.InstancedObjects != 4096 || gpu.VisibleTriangleCount != 4097 * 12)
                throw new InvalidOperationException("Split instance group lost the nearest transform or tint.");
            if (gpu.RenderStats is not { InstanceUploadBytes: 4096 * 144, SceneSyncMs: 0, VisibilityMs: 0,
                                         InstanceUploadMs: 0, SortMs: 0, ShadowCandidatesMs: 0 })
                throw new InvalidOperationException($"Unexpected cold page or profiling cost: {gpu.RenderStats}");
            gpu.EnableGpuProfiling = true;
            if (!gpu.Render(scene, view).SequenceEqual(reference) ||
                gpu.RenderStats is not { InstanceUploads: 0, InstanceUploadBytes: 0, StaticInstanceReuses: 4096,
                                         SceneSyncMs: > 0, VisibilityMs: > 0, SortMs: 0, StaticViewReused: true, InstanceUploadMs: 0 })
                throw new InvalidOperationException($"Static page replay: {gpu.RenderStats}");
            var replay = gpu.RenderStats;
            var moved = scene.Objects[20];
            moved.Position = Vector3.Zero;
            moved.Tint = new(.05f, .95f, .07f, 1);
            var changed = gpu.Render(scene, view).ToArray();
            var partial = gpu.RenderStats;
            if (changed.SequenceEqual(reference) ||
                partial is not { InstanceUploads: 1, InstanceUploadBytes: 144, StaticInstanceReuses: 4095 })
                throw new InvalidOperationException($"Single pose update: {partial}");
            if (software) Console.WriteLine($"instances staticUploadedBytes={replay.InstanceUploadBytes} " +
                $"staticReuses={replay.StaticInstanceReuses} movedUploadedBytes={partial.InstanceUploadBytes} " +
                $"movedReuses={partial.StaticInstanceReuses}");
            // A second scene has matching depth keys and the same mesh, but
            // different transforms. A resized, angled view changes their order.
            var other = World.Create(true);
            var otherEnv = other.Objects[1].Add(new EnvironmentComponent { Bloom = 0, FogDensity = 0, Instancing = false });
            var otherFar = far.Clone();
            otherFar.Position = new(-.55f, .9f, 0);
            var otherNear = near.Clone();
            other.Objects.AddRange([otherFar, otherNear]);
            var oblique = new Vector3(-1.5f, .25f, 5);
            var tilted = view with { Width = 144, Height = 108, CameraPosition = oblique,
                View = Matrix4x4.CreateLookAt(oblique, Vector3.Zero, Vector3.UnitY) };
            var otherImage = gpu.Render(other, view).ToArray();
            var tiltedImage = gpu.Render(other, tilted).ToArray();
            for (int i = 1; i < 4096; i++) other.Objects.Add(otherFar.Clone());
            otherEnv.Instancing = true;
            if (!gpu.Render(other, view).SequenceEqual(otherImage) || !gpu.Render(other, tilted).SequenceEqual(tiltedImage) ||
                !gpu.Render(scene, view).SequenceEqual(changed))
                throw new InvalidOperationException("Cached instance poses leaked across scenes or viewports.");
            scene.Objects.RemoveAt(scene.Objects.Count - 1);
            var selected = view with { Selected = near };
            var mixed = gpu.Render(scene, selected).ToArray();
            if (!gpu.Render(scene, selected).SequenceEqual(mixed) || gpu.RenderStats.StaticInstanceReuses != 4095)
                throw new InvalidOperationException("A selected object should not invalidate the other instances.");
            scene.Objects.Add(far.Clone());

            scene.Objects.RemoveRange(4, 4095);
            scene.Objects.Add(moved);
            env.Instancing = false;
            if (!gpu.Render(scene, view).SequenceEqual(changed) || !gpu.Render(scene, selected).SequenceEqual(mixed))
                throw new InvalidOperationException("Partial page update disagrees with independent draws.");
            scene.Objects.Remove(moved);
            var middle = far.Clone();
            middle.Position = new(0, 0, .5f);
            middle.Tint = new(.05f, .95f, .07f, 1);
            scene.Objects.Add(middle);
            void Compare(int draws)
            {
                env.Instancing = false;
                byte[] expected = gpu.Render(scene, view).ToArray();
                env.Instancing = true;
                if (!gpu.Render(scene, view).SequenceEqual(expected) || gpu.DrawCalls != draws)
                    throw new InvalidOperationException("Sorted instances disagree with independent draws.");
            }
            Compare(1);
            middle.Roughness = .15f;
            Compare(2);
            middle.Roughness = far.Roughness;
            middle.Scale = new(-1, 1, 1);
            Compare(2);
            middle.Scale = Vector3.One;
            middle.Add(new HighlightComponent { Intensity = 3 });
            Compare(2);
            middle.Components.Clear();
            view = view with { Selected = near };
            Compare(2);
            view = view with { Selected = null };
            middle.Roughness = .12f;
            var upper = middle.Clone();
            upper.Position = new(0, 1.2f, 0);
            upper.Tint = new(1,.8f,.1f,1);
            scene.Objects.Add(upper);
            Compare(2);
            if (gpu.RenderStats.InstanceUploads != 1 || gpu.InstancedObjects != 4)
                throw new InvalidOperationException("Distinct materials should share one instance upload.");
            CheckSimpleSlots(gpu, view);
            CheckPoseAndShadowCulling(gpu, view);
            CheckShadowGroups(gpu, view with { Shadows = true });
            CheckPageBoundaries(gpu, view);
            CheckSparseUploads(gpu, view);
            CheckStaticView(gpu, view with { Shadows = true });
            CheckMovingQueue(gpu, view with { Shadows = true });
            CheckDepthRelations(gpu, view);
            Console.WriteLine($"PASS opaque instance order, overrides and batch split, {gpu.DeviceName}");
        }
    }

    private static void CheckSparseUploads(Renderer gpu, RenderFrame view)
    {
        var scene = World.Create(true);
        var env = scene.Objects[1].Add(new EnvironmentComponent { FogDensity = 0, Bloom = 0, Instancing = true });
        var mesh = World.Primitive("立方体");
        mesh.Scale = new(.15f);
        var actors = new GameObject[4096];
        // Give every pose a distinct depth so scene slots remain adjacent in the sorted page.
        for (int i = 0; i < actors.Length; i++)
        {
            scene.AddObject(actors[i] = mesh.Clone());
            actors[i].Position = new(0, 0, i / 4096f);
        }
        var baseline = gpu.Render(scene, view).ToArray();
        void Change(int[] slots, int calls, int uploaded)
        {
            for (int i = 0; i < slots.Length; i++)
                actors[slots[i]].Position = new(-1.4f + (i % 8) * .4f, .5f, slots[i] / 4096f);
            var image = gpu.Render(scene, view).ToArray();
            var stats = gpu.RenderStats;
            if (stats.InstanceUploads != calls || stats.InstanceUploadBytes != 144 * uploaded ||
                stats.StaticInstanceReuses != 4096 - uploaded || image.SequenceEqual(baseline))
                throw new InvalidOperationException($"Unexpected sparse upload: {stats}");
            if (!gpu.Render(scene, view).SequenceEqual(image) || gpu.RenderStats.InstanceUploads != 0)
                throw new InvalidOperationException("Sparse instance replay lost a range");
            foreach (int slot in slots) actors[slot].Position = new(0, 0, slot / 4096f);
            if (!gpu.Render(scene, view).SequenceEqual(baseline) || gpu.RenderStats.InstanceUploads != calls ||
                gpu.RenderStats.InstanceUploadBytes != uploaded * 144)
                throw new InvalidOperationException("Sparse instance reset lost a range");
            Console.WriteLine($"Sparse page {slots.Length} poses, {calls} transfers, {stats.InstanceUploadBytes} bytes");
        }
        Change([0,4095], 2, 2);
        Change([10,11,15], 1, 6);
        Change([0,150,600,1400,4095], 4, 154);
        Change(Enumerable.Range(0,4096).ToArray(), 1, 4096);
        Change([0,128,257], 2, 130); // 127 unchanged slots, then 128.
        actors[0].Position = new(-1, .4f, 0);
        actors[^1].Position = new(1, -.4f, 4095 / 4096f);
        var expected = gpu.Render(scene, view).ToArray();
        env.Instancing = false;
        scene.Objects.RemoveRange(3, actors.Length - 3);
        if (!gpu.Render(scene, view).SequenceEqual(expected))
            throw new InvalidOperationException("Sparse update differs from independent draws");
    }

    private static void CheckStaticView(Renderer gpu, RenderFrame view)
    {
        var scene = World.Create(true);
        var env = scene.Objects[1].Add(new EnvironmentComponent { FogDensity = 0, Bloom = 0, Instancing = true });
        var mesh = World.Primitive("立方体");
        for (int i = 0; i < 144; ++i)
        {
            var clone = mesh.Clone();
            clone.Position = new((i % 12 - 5.5f) * .23f, (i / 12 - 5.5f) * .23f, 0);
            clone.Scale = new(.19f);
            scene.AddObject(clone);
        }
        var obj = scene.Objects[72];
        var renderer = obj.Add(new MeshRendererComponent());
        void Prime()
        {
            var first = gpu.Render(scene, view).ToArray();
            if (!gpu.Render(scene, view).SequenceEqual(first) || !gpu.Render(scene, view).SequenceEqual(first) ||
                !gpu.RenderStats.StaticViewReused || gpu.ShadowMapUpdates != 0)
                throw new InvalidOperationException($"Unstable static view: {gpu.RenderStats}");
        }
        void Invalidate(string edit)
        {
            var next = gpu.Render(scene, view).ToArray();
            if (gpu.RenderStats.StaticViewReused)
                throw new InvalidOperationException($"Static view ignored {edit}");
            env.Instancing = false;
            if (!gpu.Render(scene, view).SequenceEqual(next))
                throw new InvalidOperationException($"Static view disagreed with individual draws after {edit}");
            env.Instancing = true;
        }
        Prime();
        var origin = obj.Position;
        var scale = obj.Scale;
        void Move(int step)
        {
            obj.Position = step == 1 ? new(250, 0, 0) : origin + new Vector3(.12f * step, 0, .03f * step);
            obj.Scale = step switch { 3 => -scale, 4 => Vector3.Zero, _ => scale };
            obj.LocalRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, .2f * step);
        }
        var frames = new byte[6][];
        for (int i = 0; i < frames.Length; i++)
        {
            Move(i + 1);
            frames[i] = gpu.Render(scene, view).ToArray();
            if (gpu.RenderStats.StaticViewReused)
                throw new InvalidOperationException($"Static view reused after move {i + 1}");
        }
        env.Instancing = false;
        for (int i = 0; i < frames.Length; i++)
        {
            Move(i + 1);
            if (!gpu.Render(scene, view).SequenceEqual(frames[i]))
                throw new InvalidOperationException($"Moving instance disagreed with individual draws at {i + 1}");
        }
        env.Instancing = true;
        Move(0);
        Prime();
        obj.Tint = new(1,.2f,.1f,1);
        Invalidate("tint");
        Prime();
        renderer.CastShadows = false;
        Invalidate("shadow toggle");
        Prime();
        var plain = scene.Objects[73];
        plain.Components.Add(new MeshRendererComponent { CastShadows = false });
        Invalidate("plain mesh gained renderer");
        Prime();
        plain.Components.Clear();
        Invalidate("plain mesh lost renderer");
        Prime();
        var parent = new GameObject("Static parent");
        scene.AddObject(parent);
        if (!scene.Reparent(obj, parent, false)) throw new InvalidOperationException("Cannot set static parent.");
        Prime();
        parent.Position = new(.05f, .12f, 0);
        _ = obj.World;
        Invalidate("parent moved before world read");
        Prime();
        view = view with { Selection = [parent] };
        Invalidate("parent selection");
        Prime();
        view = view with { Selection = null };
        Invalidate("deselection");
        Prime();
        view = view with { Selected = obj };
        Invalidate("selection");
        Prime();
        obj.MaterialSlots[0] = new MaterialSlot { Roughness = .35f };
        Invalidate("material slot");
        obj.MaterialSlots.Clear();
        Prime();
        obj.Meshes[0] = World.Primitive("平面").Meshes[0];
        Invalidate("mesh replacement");
        Prime();
        obj.Components[0] = new MeshRendererComponent { Enabled = false };
        Invalidate("same-count component replacement");
        Prime();
        view = view with { Shadows = false };
        Invalidate("pass change");
    }

    private static void CheckMovingQueue(Renderer gpu, RenderFrame view)
    {
        var scene = World.Create(true);
        var env = scene.Objects[1].Add(new EnvironmentComponent { FogDensity = 0, Bloom = 0, Instancing = true });
        var mesh = World.Primitive("立方体");
        mesh.Scale = new(.18f);
        var cubes = new GameObject[192];
        for (int i = 0; i < cubes.Length; i++)
        {
            scene.AddObject(cubes[i] = mesh.Clone());
            cubes[i].Position = new((i % 16 - 7.5f) * .21f, (i / 16 - 5.5f) * .21f, 0);
            cubes[i].Tint = new(i / 192f, .4f, .65f, 1);
        }
        // Make the indices for camera, near and far lists differ. Exercise a
        // command head, a singleton selection and a shared-pose entry together.
        cubes[1].Add(new MeshRendererComponent { CastShadows = false });
        cubes[6].Position = new(4, 0, 0);
        cubes[12].Position = new(80, 0, 0);
        view = view with { Selected = cubes[91], Pipeline = new RenderPipelineAsset
            { PerformanceMode = RenderPerformance.High60, PostProcessing = false } };
        foreach (float bounce in new[] { 0, .5f })
        {
            env.GlobalIllumination = bounce;
            gpu.Render(scene, view);
            for (int step = 0; step < 5; step++)
            {
                int count = step switch { 2 => 32, 3 => 33, _ => 3 };
                for (int j = 0; j < count; j++)
                {
                    var cube = cubes[j switch { 0 => 0, 1 => 91, 2 => 191, _ => j + 18 }];
                    cube.Position += new Vector3(.013f, -.01f, step == 0 ? 0 : (j % 3 - 1) * .015f);
                    cube.LocalRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, .1f * (1 + step));
                }
                var actual = gpu.Render(scene, view).ToArray();
                if (gpu.RenderStats.StaticViewReused || gpu.PartialShadowUpdates == 0)
                    throw new InvalidOperationException($"Missed partial shadow redraw at step {step}");
                if (!gpu.Render(scene, view).SequenceEqual(actual) || !gpu.RenderStats.StaticViewReused)
                    throw new InvalidOperationException("Replaying patched shadow or instance poses changed the frame.");
                // Clear the shadow lists and force the opaque queue through a full rebuild.
                gpu.Render(scene, view with { Shadows = false });
                if (!gpu.Render(scene, view).SequenceEqual(actual))
                    throw new InvalidOperationException($"Patched queue differed from a full rebuild at {step}, GI={bounce}.");
            }
        }
        Console.WriteLine("PASS moving opaque queue, mixed camera/shadow masks, 32/33 moves and GI partial redraw");
    }

    private static void CheckDepthRelations(Renderer gpu, RenderFrame view)
    {
        var scene = World.Create(true);
        scene.Objects[1].Add(new EnvironmentComponent { FogDensity = 0, Bloom = 0, Instancing = true });
        var source = World.Primitive("立方体");
        source.Scale = new(.14f);
        var cubes = new GameObject[192];
        for (int i = 0; i < cubes.Length; i++)
        {
            scene.AddObject(cubes[i] = source.Clone());
            cubes[i].Position = new((i % 16 - 7.5f) * .19f, (i / 16 - 5.5f) * .19f, 0);
        }
        void At(int index, float z) => cubes[index].Position = cubes[index].Position with { Z = z };
        void Check(bool reused, string step)
        {
            gpu.Render(scene, view);
            if (gpu.RenderStats.StaticViewReused || gpu.RenderStats.OpaqueSortReused != reused)
                throw new InvalidOperationException($"Depth order at {step}: {gpu.RenderStats}");
        }
        At(0, 1);
        At(191, -1);
        At(94, .5f);
        At(95, .5f);
        gpu.Render(scene, view);
        At(0, .9f);
        At(191, -.8f);
        Check(true, "both ends");
        At(94, .4f);
        At(95, .4f);
        Check(true, "move tie together");
        At(94, .35f);
        Check(false, "break tie");
        At(94, .45f);
        Check(false, "swap neighbors");
        At(94, .4f);
        Check(false, "create tie");
        At(94, .6f);
        At(95, .6f);
        Check(true, "repeat tie after sort");
        var actual = gpu.Render(scene, view).ToArray();
        // A selection change rebuilds the draw list with the same depths.
        gpu.Render(scene, view with { Selected = cubes[94] });
        if (!gpu.RenderStats.OpaqueSortReused || !gpu.Render(scene, view).SequenceEqual(actual))
            throw new InvalidOperationException("Depth cache diverged from the patched order.");
        // Cross and split several tied groups in the same patch. Compare the
        // entire permutation with a fresh key/value sort, including occluded
        // members whose order cannot be checked by comparing pixels alone.
        const System.Reflection.BindingFlags fields = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var permutation = typeof(Renderer).GetField("_sortPermutation", fields)!;
        var inverse = typeof(Renderer).GetField("_sortScratch", fields)!;
        var depths = typeof(Renderer).GetField("_sortDepths", fields)!;
        int[] Order() => ((int[])permutation.GetValue(gpu)!).AsSpan(0,cubes.Length).ToArray();
        for (int step = 0; step < 8; step++)
        {
            for (int i = 0; i < 32; i++)
                At(8 + i * 5, ((step * 3 + i) % 7 - 3) * .22f);
            Check(false, "cross multiple groups");
            var order = Order();
            var positions = (int[])inverse.GetValue(gpu)!;
            var submitted = (float[])depths.GetValue(gpu)!;
            for (int i = 0; i < order.Length; i++)
            {
                var cube = cubes[order[i]];
                float z = -Vector3.Transform(cube.Position, view.View).Z;
                if (positions[order[i]] != i || submitted[order[i]] != z)
                    throw new InvalidOperationException("Invalid sparse depth cache after crossing.");
            }
            var pixels = gpu.Render(scene, view).ToArray();
            var changed = view.View;
            changed.M43 -= .1f;
            gpu.Render(scene, view with { View = changed });
            if (!gpu.Render(scene, view).SequenceEqual(pixels) || !Order().SequenceEqual(order) ||
                gpu.RenderStats.OpaqueSortReused)
                throw new InvalidOperationException("Sparse permutation disagrees with the complete sort.");
        }
        Console.WriteLine("PASS depth edits, ties, neighbor crossing and full replay");
    }

    private static void CheckSimpleSlots(Renderer gpu, RenderFrame view)
    {
        var scene = World.Create(true);
        var env = scene.Objects[1].Add(new EnvironmentComponent { Bloom = 0, FogDensity = 0, AmbientOcclusion = 0 });
        var cube = World.Primitive("立方体");
        var cubes = new[] { cube, cube.Clone(), cube.Clone() };
        for (int i = 0; i < cubes.Length; ++i)
        {
            cubes[i].Position = new(i - 1, 0, 0);
            cubes[i].Scale = new(.75f);
            cubes[i].MaterialSlots[0] = new MaterialSlot();
            scene.AddObject(cubes[i]);
        }
        // Final GPU draw counts alone do not distinguish one shared CPU
        // command from three identical commands merged during batching.
        var commands = typeof(Renderer).GetField("_draws",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        void Compare(string label, int draws)
        {
            env.Instancing = false;
            byte[] expected = gpu.Render(scene, view).ToArray();
            env.Instancing = true;
            if (!gpu.Render(scene, view).AsSpan().SequenceEqual(expected) || gpu.DrawCalls != draws)
                throw new InvalidOperationException($"Slot {label} changed pixels or draw count ({gpu.DrawCalls})");
            if (draws == 1 && ((System.Collections.ICollection)commands.GetValue(gpu)!).Count != 1)
                throw new InvalidOperationException($"Slot {label} rebuilt identical CPU commands");
        }
        Compare("default", 1);
        var white = new TextureMap("white", 1, 1, [255,255,255,255]);
        foreach (var obj in cubes) obj.MaterialSlots[0].Albedo = white;
        Compare("shared albedo", 1);
        var middle = cubes[1].MaterialSlots[0];
        middle.Albedo = new TextureMap("red", 1, 1, [255,0,0,255]);
        Compare("different albedo", 2);
        middle.Albedo = white;
        middle.Offset = new(.25f, 0);
        Compare("UV override", 2);
        middle.Offset = Vector2.Zero;
        var cutout = new TextureMap("cutout", 1, 1, [255,0,0,0]);
        foreach (var obj in cubes) obj.MaterialSlots[0].Albedo = cutout;
        middle.AlphaMode = MaterialAlphaMode.Opaque;
        Compare("opaque override", 2);
        middle.AlphaMode = MaterialAlphaMode.Auto;
        middle.AlphaCutoff = 0;
        Compare("cutoff override", 2);
        middle.AlphaCutoff = .5f;
        Compare("restored", 1);
    }

    static void CheckShadowGroups(Renderer gpu, RenderFrame view)
    {
        var scene = World.Create(true);
        var env = scene.Objects[1].Add(new EnvironmentComponent { Instancing = true, Bloom = 0 });
        var source = World.Primitive("立方体");
        source.Scale = new(.12f);
        for (int i=0;i<192;i++)
        {
            var item=source.Clone();
            item.Position=new((i%16-8)*.2f,(i/16-6)*.2f,0);
            scene.Objects.Add(item);
        }
        var subject=scene.Objects[59];
        void Expect(int groups, int? bytesPerMap = null)
        {
            gpu.Render(scene,view);
            if (gpu.ShadowMapUpdates==0 || gpu.ShadowDrawCalls!=gpu.ShadowMapUpdates*groups)
                throw new InvalidOperationException($"Expected {groups} shadow batches per map, got {gpu.ShadowDrawCalls} draws in {gpu.ShadowMapUpdates} maps");
            if (bytesPerMap != null && gpu.RenderStats.ShadowInstanceUploadBytes != gpu.ShadowMapUpdates * bytesPerMap)
                throw new InvalidOperationException($"Unexpected shadow write: {gpu.RenderStats}");
        }
        Expect(1, 192 * 144);
        gpu.Render(scene,view);
        var idle = gpu.RenderStats.ShadowInstanceUploadBytes;
        if (gpu.ShadowMapUpdates != 0 || idle != 0 || gpu.RenderStats.ShadowCandidates != 384)
            throw new InvalidOperationException("Static cascades still submitted shadow batches.");
        subject.Position+=Vector3.UnitZ*.25f;
        Expect(1, 144);
        var moved = gpu.RenderStats.ShadowInstanceUploadBytes;
        if (gpu.IsSoftware) Console.WriteLine($"shadow staticBytes={idle} movedBytes={moved}");
        // A new light projection redraws depth but the poses are unchanged.
        var sun = view.SunDirection;
        view = view with { SunDirection = Vector3.Normalize(new(.2f, .95f, .6f)) };
        Expect(1, 0);
        view = view with { SunDirection = sun };
        Expect(1, 0);
        subject.MaterialSlots[0]=new MaterialSlot { AlphaMode=MaterialAlphaMode.Mask,
            Albedo=new TextureMap("mask",2,1,[255,255,255,255,255,255,255,0]) };
        Expect(2);
        subject.Position+=Vector3.UnitZ*.25f;
        Expect(2);
        scene.Objects.Remove(subject);
        Expect(1);
        scene.Objects.Add(subject);
        Expect(2);
        subject.MaterialSlots.Clear();
        Expect(1);
        // Enable the full material path, then return to simple depth. Sparse
        // mask indices and the retained instance page must invalidate independently.
        env.GlobalIllumination = .8f;
        Expect(1);
        subject.Tint = new(.2f,.6f,.4f,1);
        Expect(2);
        subject.Tint = source.Tint;
        Expect(1);
        env.GlobalIllumination = 0;
        Expect(1);
        subject.Position += Vector3.UnitX * .12f;
        Expect(1, 144);
        var batched = gpu.Render(scene, view).ToArray();
        env.Instancing = false;
        gpu.Render(scene, view with { Shadows = false });
        if (!gpu.Render(scene, view).SequenceEqual(batched))
            throw new InvalidOperationException("Retained cascades disagree with a fresh non-instanced draw.");
        Console.WriteLine("PASS shadow groups survive motion and invalidate on mask, removal and append");
    }

    static void CheckPageBoundaries(Renderer gpu, RenderFrame view)
    {
        var scene = World.Create(true);
        scene.Objects[1].Add(new EnvironmentComponent { Bloom = 0, FogDensity = 0, AmbientOcclusion = 0 });
        var source = World.Primitive("立方体");
        source.Scale = new(.08f);
        void Fill(int size)
        {
            for (int i = scene.Objects.Count - 2; i < size; i++)
            {
                var cube = source.Clone();
                cube.Position = new((i % 128 - 63.5f) * .1f, (i / 128 - 31.5f) * .1f, 0);
                scene.Objects.Add(cube);
            }
        }
        view = view with { Width = 320, Height = 180, Projection = Matrix4x4.CreateOrthographic(16,9,.05f,20) };
        Fill(4097);
        var subject = scene.Objects[35];
        var selected = view with { Selected = subject };
        var first = gpu.Render(scene, selected).ToArray();
        if (!gpu.Render(scene, selected).SequenceEqual(first) ||
            gpu.RenderStats is not { StaticInstanceReuses: 4096, InstanceUploadBytes: 0, OpaqueSortReused: true })
            throw new InvalidOperationException("An isolated selection displaced a complete mixed page.");
        int selectedBytes = gpu.RenderStats.InstanceUploadBytes;
        subject.Roughness = .17f;
        var edited = gpu.Render(scene, view).ToArray();
        if (edited.SequenceEqual(first) || !gpu.Render(scene, view).SequenceEqual(edited) ||
            gpu.RenderStats is not { StaticInstanceReuses: 4096, InstanceUploadBytes: 0, OpaqueSortReused: true })
            throw new InvalidOperationException("Material override or equal-depth permutation replay failed.");
        int materialBytes = gpu.RenderStats.InstanceUploadBytes;
        // One dynamic page precedes a retained page; exercise different offsets
        // and equal-depth ties beyond the old 8192-record threshold.
        Fill(8193);
        var large = gpu.Render(scene, view).ToArray();
        if (gpu.RenderStats.OpaqueSortReused || !gpu.Render(scene, view).SequenceEqual(large) ||
            gpu.RenderStats is not { StaticInstanceReuses: 4096, InstanceUploadBytes: 4096 * 144, OpaqueSortReused: true })
            throw new InvalidOperationException($"Unexpected 8193-item page packing: {gpu.RenderStats}");
        if (gpu.IsSoftware)
            Console.WriteLine($"mixed selectedBytes={selectedBytes} materialBytes={materialBytes} sortReused8193=1");
        subject.Position += Vector3.UnitZ * .3f;
        gpu.Render(scene, view);
        if (gpu.RenderStats.OpaqueSortReused)
            throw new InvalidOperationException("A depth edit replayed a stale permutation.");
        subject.Position -= Vector3.UnitZ * .3f;
        if (!gpu.Render(scene, view).SequenceEqual(large))
            throw new InvalidOperationException("Original mixed page not restored after depth change.");
        Console.WriteLine("PASS static 4097 selection, two-page material splits and 8193-item sort invalidation");
    }

    static void CheckPoseAndShadowCulling(Renderer gpu, RenderFrame view)
    {
        var scene = new Scene();
        var template = World.Primitive("立方体");
        var mesh = template.Meshes[0];
        for (int i = 0; i < 100; ++i)
        {
            var actor = template.Clone();
            actor.Add(new AnimatorComponent { Data = [1] });
            actor.Position = new(i < 10 ? (i - 5) * .4f : 1000 + i, 0, 0);
            scene.Objects.Add(actor);
        }
        gpu.Render(scene, view);
        if (gpu.AnimatedMeshCount != 100 || gpu.RenderStats.PoseUploads != 10)
            throw new InvalidOperationException("Culled animation stream uploaded on first draw.");
        var shifted = mesh.Vertices.Select(v => v with { Position = v.Position + Vector3.UnitY }).ToArray();
        foreach (var actor in scene.Objects)
            actor.Meshes[0] = new Mesh(shifted, mesh.Indices, mesh.Material);
        var ten = gpu.Render(scene, view).ToArray();
        if (gpu.RenderStats.PoseUploads != 10 || gpu.RenderStats.PoseUploadBytes != 10 * shifted.Length * 48)
            throw new InvalidOperationException("A revised hidden pose reached the device.");
        scene.Objects[10].Position = new(0, -2, 0);
        if (gpu.Render(scene, view).SequenceEqual(ten) || gpu.RenderStats.PoseUploads != 1)
            throw new InvalidOperationException("Latest hidden pose missing on re-entry.");
        for (int i = 0; i < 2; ++i)
        {
            var light = new GameObject("Point") { Position = new(i, 2, 1) };
            light.Add(new PointLightComponent { Range = 8, CastShadows = true });
            scene.Objects.Add(light);
        }
        view = view with { Shadows = true };
        gpu.Render(scene, view);
        if (gpu.LocalShadowFaces != 12 || gpu.RenderStats.LocalShadowTests != 11 * 12 ||
            gpu.RenderStats is not { ShadowCandidates: > 0, ShadowCandidatesMs: > 0 })
            throw new InvalidOperationException("Point shadow volume did not reject distant casters.");
        gpu.Render(scene, view);
        if (gpu.LocalShadowUpdates != 0 || gpu.RenderStats.PoseUploads != 0)
            throw new InvalidOperationException("Static shadow or pose cache invalidated.");
        scene.Objects[100].Position = scene.Objects[99].Position + Vector3.UnitZ * 2;
        gpu.Render(scene, view);
        if (gpu.LocalShadowUpdates == 0 || gpu.RenderStats.PoseUploads == 0)
            throw new InvalidOperationException("Shadow-only animation did not upload after light moved.");
        Console.WriteLine("PASS changed poses 10/100 uploaded, 132/1200 local shadow face tests and shadow-only wakeup");
    }
}
