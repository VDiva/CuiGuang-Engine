using System.Numerics;
using CuiGuang.Core;
using CuiGuang.Rendering;

internal static class FrustumTests
{
    internal static void Run()
    {
        using var renderer = new Renderer(forceSoftware: true);
        var scene = new Scene();
        var cube = World.Primitive("立方体");
        scene.Objects.Add(cube);
        const int size = 97;
        var frame = new RenderFrame(size, size, Matrix4x4.Identity,
            Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 2, 1, 1, 10),
            Vector3.Zero, Vector3.Normalize(new Vector3(1, 1, 0)), 1, 0, false, false, false, null);

        void CheckVisible(RenderFrame camera, int expected, string label)
        {
            renderer.Render(scene, camera);
            if (renderer.VisibleTriangleCount != expected)
                throw new InvalidOperationException($"{label}: expected {expected} visible triangles, got {renderer.VisibleTriangleCount}");
        }

        cube.Position = new(0, 0, -5);
        CheckVisible(frame, 12, "Center");
        var eye = new Vector3(15, 0, 0);
        CheckVisible(frame with { CameraPosition = eye, View = Matrix4x4.CreateTranslation(-eye) }, 0, "Camera away");
        CheckVisible(frame, 12, "Camera back");

        cube.Scale = new(.25f);
        Vector3[] outside = [new(-7, 0, -5), new(7, 0, -5), new(0, 7, -5), new(0, -7, -5),
            new(0, 0, -.75f), new(0, 0, -11), new(0, 0, 3)];
        foreach (var position in outside)
        {
            cube.Position = position;
            CheckVisible(frame, 0, $"Outside at {position}");
        }

        // Only the end of the reflected long axis enters the right edge after rotation.
        cube.Position = new(7, 0, -5);
        cube.Scale = new(.4f, -6, .4f);
        CheckVisible(frame, 0, "Narrow axis outside");
        cube.Rotation = new(0, 0, 90);
        CheckVisible(frame, 12, "Rotated mirrored box intersects");

        // The overhead camera sees only the floor. Sunlight from (1,1,0) casts the cube onto its center.
        scene.Objects.Add(World.Primitive("平面"));
        cube.Position = new(3, 3, 0);
        cube.Scale = Vector3.One;
        cube.Rotation = Vector3.Zero;
        eye = new(0, 5, 0);
        var overhead = frame with
        {
            CameraPosition = eye,
            View = Matrix4x4.CreateLookAt(eye, Vector3.Zero, -Vector3.UnitZ),
            Projection = Matrix4x4.CreateOrthographic(3, 3, .1f, 10),
            Shadows = true
        };
        int red = size * size / 2 * 4 + 2;
        byte shaded = renderer.Render(scene, overhead)[red];
        if (renderer.VisibleTriangleCount != 2) throw new InvalidOperationException("Caster must be outside camera");
        cube.Enabled = false;
        if (renderer.Render(scene, overhead)[red] <= shaded + 10)
            throw new InvalidOperationException("Off-screen caster must shadow the visible floor");
        Console.WriteLine("PASS  Frustum / camera return / rotated negative scale / off-screen shadows");
    }
}
