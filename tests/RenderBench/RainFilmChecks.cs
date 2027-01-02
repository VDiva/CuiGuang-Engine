using System.Numerics;
using CuiGuang.Core;
using CuiGuang.Rendering;

internal static class RainFilmChecks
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

    private static void Check(Renderer gpu)
    {
        var scene = World.Create(true);
        World.FindPrimaryLight(scene)!.Add(new EnvironmentComponent
        {
            Ambient = 0, SunRadiance = Vector3.Zero, GlobalIllumination = 0, Cascades = false,
            FogDensity = 0, AmbientOcclusion = 0, Reflections = 0, Bloom = 0, Vignette = 0
        });
        // With no direct light or coat, motion has to come from refraction of
        // the luminous stripes. A foreground bar must remain completely dry.
        var stripes = new byte[64 * 4];
        for (int i = 0; i < 64; i++)
        {
            byte value = (byte)((i & 1) == 0 ? 245 : 25);
            stripes[i*4] = stripes[i*4+1] = stripes[i*4+2] = value;
            stripes[i*4+3] = 255;
        }
        var wall = World.Primitive("立方体");
        wall.Position = new(0, 0, -1);
        wall.Scale = new(5, 4, .1f);
        wall.MaterialSlots[0] = new()
        {
            Albedo = new("Stripes", 64, 1, stripes), Emission = 1, Tint = Vector4.One
        };
        scene.AddObject(wall);
        var bar = World.Primitive("立方体");
        bar.Position = new(0, 0, .5f);
        bar.Scale = new(.26f, 3, .1f);
        scene.AddObject(bar);

        var pane = new GameObject("Pane");
        Vertex Corner(float x, float y) => new(new(x*1.6f, y*1.1f, 0), Vector3.UnitZ,
            Vector4.One, new((x+1)*.18f, (1-y)*.12f));
        pane.Meshes.Add(new Mesh([Corner(-1,1), Corner(1,1), Corner(1,-1), Corner(-1,-1)],
            [0,2,1,0,3,2], new Material("Glass")));
        pane.MaterialSlots[0] = new()
        {
            AlphaMode = MaterialAlphaMode.Blend, Tint = new(0,0,0,.94f), DoubleSided = true
        };
        var glass = pane.Add(new LayeredMaterialComponent { Thickness = .06f, ClearCoat = 0 });
        scene.AddObject(pane);
        const int width = 240, height = 160;
        var eye = new Vector3(0,0,3);
        var view = new RenderFrame(width, height, Matrix4x4.CreateLookAt(eye, Vector3.Zero, Vector3.UnitY),
            Matrix4x4.CreatePerspectiveFieldOfView(2*MathF.Atan(1f/3), 1.5f, .05f, 20),
            eye, Vector3.UnitY, 0, 0, false, false, false, null);
        foreach (var path in new[] { RenderPath.Deferred, RenderPath.Forward })
        {
            var pipeline = new RenderPipelineAsset(RenderPipelinePreset.HDRP)
            {
                Path = path, PerformanceMode = RenderPerformance.High60, PostProcessing = false
            };
            byte[] Draw(float rain, float t)
            {
                glass.RainFilm = rain;
                return gpu.Render(scene, view with { Pipeline = pipeline, Time = t }).ToArray();
            }
            var dry = Draw(0, 1);
            var wet = Draw(1, 1);
            var later = Draw(1, 1.53f);
            if (!wet.SequenceEqual(Draw(1, 1)) || !dry.SequenceEqual(Draw(0, 2)))
                throw new InvalidOperationException($"{path} rain film depends on frame history or persists after disabling.");
            int refracted = 0, moving = 0;
            for (int y = 2; y < height-2; y++)
            for (int x = 2; x < width-2; x++)
            {
                int pixel = 4*(y*width+x)+1;
                if (Math.Abs(x-width/2) < 6 && (dry[pixel] != wet[pixel] || wet[pixel] != later[pixel]))
                    throw new InvalidOperationException($"{path} rain appeared in front of an opaque bar.");
                if (Math.Abs(wet[pixel]-dry[pixel]) > 4) refracted++;
                if (Math.Abs(wet[pixel]-later[pixel]) > 4) moving++;
            }
            if (refracted < 100 || moving < 100)
                throw new InvalidOperationException($"{path} insufficient animated refraction: {refracted}/{moving} pixels.");
            Console.WriteLine($"PASS {gpu.DeviceName} {path} deterministic rain, {refracted} refracted / {moving} moving pixels");
        }
    }
}
