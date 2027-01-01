using System.Numerics;
using CuiGuang.Core;
using CuiGuang.Rendering;

// Fixed resolution across both presets. Measure the whole post pass using
// completed GPU timestamps, without including readback or file I/O.
internal static class OcclusionBench
{
    public static void Run(Renderer gpu, string? dump)
    {
        const int width = 1920, height = 1080, frames = 96;
        gpu.EnableGpuProfiling = true;
        var scene = Garden.Create();
        var env = scene.Objects[1].Add(new EnvironmentComponent { AmbientOcclusion = 1 });
        var cam = new FlyCamera();
        foreach (var mode in new[] { RenderPerformance.Balanced, RenderPerformance.Performance })
        {
            var asset = new RenderPipelineAsset { PerformanceMode = mode };
            var frame = new RenderFrame(width, height, cam.View, cam.Projection((float)width / height), cam.Position,
                World.Sun(scene.Objects[1]), 1, 0, true, false, false, null) { Pipeline = asset };
            var post = new List<double>(frames);
            int first = gpu.FrameNumber + 25;
            for (int i = -24; i < frames; i++)
            {
                float t = i / 60f, s = MathF.Sin(t * MathF.PI);
                cam.Position = new(2.9f*s, 2.15f, 9+2.2f*(MathF.Cos(t*MathF.PI)-1));
                cam.Look(-.43f*s, .095f*MathF.Cos(t*2*MathF.PI));
                frame = frame with { CameraPosition = cam.Position, View = cam.View, Time = t };
                var pixels = gpu.Render(scene, frame);
                if (dump != null && i is 0 or 32 or 64 or 95)
                    File.WriteAllBytes(Path.Combine(dump, $"{mode}-{i:D3}.bgra"), pixels);
            }
            var final = gpu.Render(scene, frame).ToArray();
            int last = first + frames;
            for (int i = first; i < last; i++)
                if (gpu.TimingFor(i) is { } timing) post.Add(timing.Post);
            if (post.Count < frames * .9) throw new InvalidOperationException("Insufficient GPU timestamp samples");
            post.Sort();
            env.AmbientOcclusion = 0;
            var clear = gpu.Render(scene, frame);
            env.AmbientOcclusion = 1;
            int darkened = 0;
            for (int p = 0; p < final.Length; p += 4)
            {
                if (clear[p+3] != final[p+3]) throw new InvalidOperationException("Occlusion changed alpha.");
                if (clear[p+1] > final[p+1]) darkened++;
            }
            if (darkened < 1000) throw new InvalidOperationException("Missing ambient occlusion.");
            Console.WriteLine($"AO {mode} {width}x{height} samples={post.Count} postP50={post[(post.Count-1)/2]:F3} " +
                $"postP95={post[(int)Math.Ceiling(post.Count*.95)-1]:F3} ms darkened={darkened}");
        }
    }
}
