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
            Console.WriteLine($"PASS opaque instance order, overrides and batch split, {gpu.DeviceName}");
        }
    }
}
