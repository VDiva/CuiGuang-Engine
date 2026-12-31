using CuiGuang.Core;
using CuiGuang.Rendering;

internal static class ProfileChecks
{
    public static void Run()
    {
        foreach (bool warp in new[] { false, true })
        foreach (var profile in Enum.GetValues<RenderProfile>())
        {
            using var renderer = new Renderer(warp, profile);
            if (!warp && renderer.IsSoftware)
                throw new InvalidOperationException("Hardware D3D11 required to verify both rendering paths.");

            var scene = World.Create(true);
            scene.Objects[1].Components.Add(new EnvironmentComponent
            {
                Reflections = .8f, Aperture = 5, AmbientOcclusion = 1
            });
            var camera = new FlyCamera();
            var frame = new RenderFrame(224, 126, camera.View, camera.Projection(224f / 126),
                camera.Position, World.Sun(scene.Objects[1]), 1, 1, true, false, false, scene.Objects[2]);
            var reference = renderer.Render(scene, frame).ToArray();
            if (reference.Distinct().Count() < 10)
                throw new InvalidOperationException($"{profile}: unexpected blank frame.");

            // Resizes recreate the depth attachments. Neither of these intermediate
            // passes populates the post-processing depth cache.
            renderer.Render(scene, frame with { Time = -8, Width = 124, Height = 70 });
            renderer.Render(scene, frame with { Wireframe = true });
            if (!renderer.Render(scene, frame).SequenceEqual(reference))
                throw new InvalidOperationException($"{profile}: inconsistent frame after viewport resize.");
            Console.WriteLine($"PASS  {renderer.DeviceName} {renderer.Samples}x {profile} resize / preview / wireframe");
        }
    }
}
