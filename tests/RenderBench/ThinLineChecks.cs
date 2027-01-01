using System.Numerics;
using CuiGuang.Core;
using CuiGuang.Rendering;

// Native-resolution perspective scene. Geometry is specified in projected pixels at rest
// so the same test covers subpixel silhouettes and a more distant, tightly spaced fence.
internal static class ThinLineChecks
{
    const int W = 256, H = 160;
    const float Near = 6, Far = 42;
    static readonly Matrix4x4 Projection = Matrix4x4.CreatePerspectiveFieldOfView(1, (float)W / H, .1f, 100);
    static float PixelSize(float depth) => 2 * depth / (H * Projection.M22);

    public static void Run()
    {
        foreach (bool warp in new[] { true, false })
        {
            using var gpu = new Renderer(warp);
            if (!warp && gpu.IsSoftware) continue;
            Check(gpu);
        }
    }

    static void Check(Renderer gpu)
    {
        var scene = World.Create(true);
        scene.Objects[0].Add(new CameraComponent { ClearColor = new(0, 0, 0, 1) });
        scene.Objects[1].Add(new EnvironmentComponent { Ambient = 0 });
        var volume = scene.Objects[1].Add(new PostProcessVolumeComponent
        {
            TemporalAA = true, Bloom = 0, AmbientOcclusion = 0, Vignette = 0, FogDensity = 0
        });
        GameObject Strip(Vector2 a, Vector2 b, float width, float depth, float emission = 1)
        {
            var d = b - a;
            var n = Vector2.Normalize(new(-d.Y, d.X)) * (width / 2);
            Vertex Point(Vector2 p) => new(new Vector3((p.X - W / 2) * PixelSize(depth),
                (H / 2 - p.Y) * PixelSize(depth), -depth), Vector3.UnitZ, Vector4.One, Vector2.Zero);
            var bar = new GameObject("Strip") { Tint = Vector4.One };
            bar.Meshes.Add(new Mesh([Point(a+n), Point(b+n), Point(b-n), Point(a-n)],
                [0, 1, 2, 2, 3, 0], new Material("Strip", Emission: emission)));
            scene.AddObject(bar);
            return bar;
        }
        // The far bars sit just in front of a dark wall. The near wires have
        // a large depth discontinuity against that same background.
        Strip(new(-8, 80), new(264, 80), 176, Far + .25f, 0);
        Strip(new(18, 11), new(210, 33), .68f, Near);
        Strip(new(18, 35), new(210, 55), 1.1f, Near);
        Strip(new(18, 82), new(210, 62), 1.6f, Near);
        var post = Strip(new(238, 12), new(238, 82), 2.2f, Near);
        for (int j = 0; j < 40; j++)
        {
            float x = 16 + j * 5.5f;
            Strip(new(x, 98), new(x + 7, 150), .78f, Far);
        }

        var high = new RenderPipelineAsset(RenderPipelinePreset.HDRP) { PerformanceMode = RenderPerformance.High60 };
        float[] Draw(int tick, float shift = 0, RenderPipelineAsset? pipeline = null, float zoom = 1)
        {
            var eye = new Vector3(shift * PixelSize(Near), 0, 0);
            var lens = Projection;
            lens.M11 *= zoom;
            lens.M22 *= zoom;
            var frame = new RenderFrame(W, H, Matrix4x4.CreateTranslation(-eye), lens, eye,
                Vector3.UnitZ, 0, 1 + tick / 60f, false, false, false, null) { Pipeline = pipeline ?? high };
            var bgra = gpu.Render(scene, frame);
            var gray = new float[W * H];
            for (int i = 0; i < gray.Length; i++) gray[i] = bgra[4 * i + 1];
            return gray;
        }

        var first = Draw(0);
        if (gpu.Samples != 1 || gpu.InternalWidth != W || gpu.InternalHeight != H)
            throw new InvalidOperationException("Expected native High60 single-sample rendering.");
        var last = first;
        var early = new float[W * H];
        var late = new float[W * H];
        double flicker = 0;
        // Average whole jitter cycles instead of requiring consecutive jittered frames to match.
        for (int i = 1; i <= 40; i++)
        {
            var next = Draw(i);
            if (i > 8)
            {
                var mean = i <= 24 ? early : late;
                for (int k = 0; k < mean.Length; k++) mean[k] += next[k] / 16;
            }
            if (i > 24) flicker += Mae(last, next) / 16;
            last = next;
        }
        double drift = Mae(early, late);
        if (drift > 2 || flicker > 3 || Mae(first, late) == 0)
            throw new InvalidOperationException($"Static TAA failed to settle (windows {drift:F3}, adjacent frames {flicker:F3}).");
        var settled = last;
        var still = Contrast(settled, 0);
        double panDelta = 0;
        for (int i = 1; i <= 24; i++)
        {
            var next = Draw(40 + i, i / 3f);
            panDelta += Mae(last, next) / 24;
            last = next;
        }
        var moving = Contrast(last, 8);
        float displacement = PostCenter(late) - PostCenter(last);
        if (!float.IsFinite(displacement) || Math.Abs(displacement - 8) > .8f)
            throw new InvalidOperationException($"Camera pan left the near post at an unexpected offset: {displacement:F2}px.");
        // A jump in scene time must invalidate reprojection and restart without jitter.
        if (!first.AsSpan().SequenceEqual(Draw(180)))
            throw new InvalidOperationException("Camera cut retained history from the previous view.");
        Draw(181, zoom: 1.6f);
        if (!first.AsSpan().SequenceEqual(Draw(182)))
            throw new InvalidOperationException("Lens cut retained history from the previous view.");
        for (int i = 183; i < 191; i++) Draw(i);
        post.Position = new(-8 * PixelSize(Near), 0, 0);
        var moved = Draw(191);
        if (gpu.MotionVectorInstances != 1 || Math.Abs(PostCenter(moved) - 229.5f) > .8f ||
            moved[48 * W + 238] > moved[48 * W + 220] + 5)
            throw new InvalidOperationException("Moving post left a trail against the newly exposed wall.");
        post.Position = Vector3.Zero;

        Console.WriteLine($"{gpu.DeviceName} High60 TAA gray MAE static={flicker:F3} windows={drift:F3} pan={panDelta:F3} " +
            $"contrast wire/fence static={still.Wire:F1}/{still.Fence:F1} pan={moving.Wire:F1}/{moving.Fence:F1}");
        if (gpu.MaxSamples == 4)
        {
            volume.TemporalAA = false;
            var reference = Draw(192, 0, high with { PerformanceMode = RenderPerformance.Quality });
            if (gpu.Samples != 4) throw new InvalidOperationException("Missing 4x reference.");
            Console.WriteLine($"4x MSAA gray MAE first={Mae(first, reference):F3} settled={Mae(settled, reference):F3} " +
                $"mean16={Mae(late, reference):F3}");
            if (Mae(settled, reference) >= Mae(first, reference))
                throw new InvalidOperationException("Settled thin-line coverage did not improve over a single frame.");
        }
        Console.WriteLine("PASS thin lines, distant fence, camera pan and TAA history reset");
    }

    static double Mae(float[] a, float[] b)
    {
        double sum = 0;
        for (int i = 0; i < a.Length; i++) sum += Math.Abs(a[i] - b[i]);
        return sum / a.Length;
    }

    static float PostCenter(float[] gray)
    {
        float weight = 0, sum = 0;
        // Subtract the exposed wall behind the post before taking its
        // centroid. Otherwise even a dim ambient term biases it towards x=235.
        float wall = (gray[48 * W + 220] + gray[48 * W + 249]) * .5f;
        for (int x = 220; x < 250; x++)
        {
            float value = Math.Max(0, gray[48 * W + x] - wall);
            sum += value * x;
            weight += value;
        }
        return sum / weight;
    }

    static (double Wire, double Fence) Contrast(float[] gray, float shift)
    {
        // Compare the line with its adjacent gap, so a blurred patch cannot
        // pass just by retaining the total brightness of the test pattern.
        double wire = 0, fence = 0;
        for (int x = 30; x < 190; x++)
        {
            int y = (int)(11 + (x + .5f + shift - 18) * 22 / 192);
            int i = y * W + x;
            wire += Math.Max(gray[i], Math.Max(gray[i-W], gray[i+W])) - gray[i+4*W];
        }
        for (int y = 104; y < 144; y++)
        for (int j = 0; j < 40; j++)
        {
            float x = 16 + j * 5.5f + (y + .5f - 98) * 7 / 52 - shift * Near / Far;
            int i = y * W + (int)x;
            fence += Math.Max(gray[i], Math.Max(gray[i-1], gray[i+1])) - gray[y * W + (int)(x + 2.75f)];
        }
        wire /= 160;
        fence /= 1600;
        if (wire < 25 || fence < 25)
            throw new InvalidOperationException($"Thin geometry lost local contrast at pan {shift}: wire={wire:F1} fence={fence:F1}.");
        return (wire, fence);
    }
}
