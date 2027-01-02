using System.Numerics;
using CuiGuang.Core;
using CuiGuang.Rendering;

internal static class MeshOverlayChecks
{
    public static void Run()
    {
        foreach (bool software in new[] { true, false })
        {
            using var gpu = new Renderer(forceSoftware: software);
            if (!software && gpu.IsSoftware) continue;
            Check(gpu);
        }
    }

    static void Check(Renderer gpu)
    {
        const int width = 157, height = 101, size = 16;
        var scene = World.Create(true);
        var wall = World.Primitive("立方体");
        wall.Scale = new(20, 20, .1f);
        wall.Tint = new(0, 0, 0, 1);
        wall.Add(new PostProcessVolumeComponent
        {
            Profile = new()
            {
                FocusDistance = 11, Aperture = 4, TemporalAA = true, MotionBlur = 1,
                ColorFilter = Vector3.UnitY, Exposure = -3, Bloom = 0, FogDensity = 0, FilmGrain = 0
            }
        });
        scene.AddObject(wall);

        // A one-pixel comb with asymmetric end caps exposes filtering, UV
        // flips and jitter. Transparent gaps also check source alpha.
        static bool Ink(int x, int y) => y == 0 || (y == size - 1 ? x == size - 1 : x % 2 == 0);
        var image = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            int p = 4 * (y * size + x);
            image[p + 2] = 255;
            image[p + 3] = Ink(x, y) ? (byte)255 : (byte)0;
        }
        var hud = new GameObject("Comb") { Scale = new((float)size / width, (float)size / height, 1) };
        Vertex Corner(float x, float y) => new(new(x, y, 0), Vector3.UnitZ, Vector4.One, new(x, y));
        hud.Meshes.Add(new Mesh([Corner(0, 0), Corner(1, 0), Corner(1, 1), Corner(0, 1)],
            [0, 1, 2, 0, 2, 3], new Material("Overlay")));
        hud.MaterialSlots[0] = new()
        {
            AlphaMode = MaterialAlphaMode.Overlay, Tint = Vector4.One, Albedo = new("Comb", size, size, image)
        };
        scene.AddObject(hud);
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(.8f, (float)width / height, .1f, 50);
        foreach (var path in new[] { RenderPath.Forward, RenderPath.Deferred })
        foreach (float scale in new[] { 1f, .75f })
        {
            var pipe = new RenderPipelineAsset(RenderPipelinePreset.HDRP)
            {
                Path = path, PerformanceMode = RenderPerformance.High60, RenderScale = scale, PostProcessing = true
            };
            for (int i = 0; i < 9; i++)
            {
                // Also place the mesh outside the 3D frustum and move it
                // while history is active, then disable it without resizing.
                (int left, int top) = i < 2 ? (0, 0) : i < 6 ? (51, 27) : (width - size, height - size);
                hud.Position = new((float)left / width, (float)top / height, 100);
                hud.Enabled = i < 8;
                var eye = new Vector3(.06f * i, -.025f * i, 4);
                var view = Matrix4x4.CreateLookAt(eye, eye - Vector3.UnitZ, Vector3.UnitY);
                var frame = new RenderFrame(width, height, view, projection, eye, Vector3.UnitY, 0,
                    1 + i / 60f, false, false, false, null) { Pipeline = pipe };
                var pixels = gpu.Render(scene, frame);
                if (pixels.Length != width * height * 4 || gpu.InternalWidth != (int)MathF.Round(width * scale)
                    || gpu.InternalHeight != (int)MathF.Round(height * scale))
                    throw new InvalidOperationException($"Overlay dimensions incorrect for {path} at {scale}.");
                for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    bool ink = hud.Enabled && x >= left && x < left + size && y >= top && y < top + size
                        && Ink(x - left, y - top);
                    int red = pixels[4 * (y * width + x) + 2];
                    if (ink ? red < 251 : red > 5)
                        throw new InvalidOperationException(
                            $"{path} scale {scale}, frame {i}, overlay ({x},{y}) red {red}, expected {(ink ? 255 : 0)}.");
                }
            }
            Console.WriteLine($"PASS {gpu.DeviceName} {path} scale {scale} overlay pixels, motion and removal");
        }
    }
}
