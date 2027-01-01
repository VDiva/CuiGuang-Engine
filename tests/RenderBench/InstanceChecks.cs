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

            scene.Objects.RemoveRange(4, 4095);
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
            CheckPoseAndShadowCulling(gpu, view);
            Console.WriteLine($"PASS opaque instance order, overrides and batch split, {gpu.DeviceName}");
        }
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
        if (gpu.LocalShadowFaces != 12 || gpu.RenderStats.LocalShadowTests != 11 * 12)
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
