using System.Diagnostics;
using System.Numerics;
using CuiGuang.Core;
using CuiGuang.Rendering;

internal static class ClusterChecks
{
    static void Check(bool ok, string why)
    {
        if (!ok) throw new InvalidOperationException(why);
    }

    static Mesh Relief(int size)
    {
        int stride = size + 1;
        var vertices = new Vertex[stride * stride];
        var indices = new int[size * size * 6];
        int k = 0;
        for (int y = 0; y <= size; ++y)
        for (int x = 0; x <= size; ++x)
        {
            float u = (float)x / size, v = (float)y / size;
            int a = y * stride + x;
            float z = .055f * MathF.Sin(37 * u) * MathF.Cos(31 * v);
            vertices[a] = new(new Vector3(4 * u - 2, 4 * v - 2, z), Vector3.UnitZ, new(.93f, .2f, .12f, 1), new(u, v));
            if (x == size || y == size) continue;
            indices[k++] = a; indices[k++] = a + 1; indices[k++] = a + stride;
            indices[k++] = a + 1; indices[k++] = a + 1 + stride; indices[k++] = a + stride;
        }
        return new(vertices, indices, new("Relief"));
    }

    static RenderFrame Camera(float z, int width = 513, int height = 385)
    {
        Vector3 eye = new(0, 0, z);
        return new(width, height, Matrix4x4.CreateLookAt(eye, Vector3.Zero, Vector3.UnitY),
            Matrix4x4.CreatePerspectiveFieldOfView(1, (float)width / height, .05f, 500), eye,
            Vector3.Normalize(new Vector3(1, 2, 3)), 1, 0, false, false, false, null);
    }

    static void StaticResidency(Renderer renderer)
    {
        var scene = World.Create(true);
        var view = Camera(6, 32, 32);
        renderer.Render(scene, view);
        var empty = renderer.GetResourceStats();
        var obj = new GameObject("Offscreen") { Position = new(1000, 0, 0) };
        var mesh = Relief(8);
        obj.Meshes.Add(new Mesh(mesh.Vertices, mesh.Indices, mesh.Material)
        {
            BaseColorBgra = [255, 255, 255, 255], TextureWidth = 1, TextureHeight = 1
        });
        scene.AddObject(obj);
        bool Cold()
        {
            var stats = renderer.GetResourceStats();
            return stats.GeometryBytes == empty.GeometryBytes && stats.TextureBytes == empty.TextureBytes;
        }
        bool Resident()
        {
            var stats = renderer.GetResourceStats();
            return stats.GeometryBytes > empty.GeometryBytes && stats.TextureBytes > empty.TextureBytes;
        }
        renderer.Render(scene, view);
        Check(renderer.DrawCalls == 0 && Cold(), "Culled mesh allocated geometry or base colour");
        renderer.Prewarm(obj);
        Check(Resident(), "Explicit static prewarm ignored");
        for (int i = 0; i < 90; i++) renderer.Render(scene, view);
        Check(Resident(), "Prewarmed buffers retired too early");
        renderer.Render(scene, view);
        Check(Cold(), "Culled mesh kept prewarmed resources alive");

        obj.Position = new(8, 0, 0);
        renderer.Render(scene, view with { Shadows = true });
        Check(renderer.VisibleTriangleCount == 0 && renderer.ShadowDrawCalls > 0 && Resident(),
            "Offscreen caster lost its first shadow or alpha mask");
        obj.Position = Vector3.Zero;
        var visible = renderer.Render(scene, view).ToArray();
        Check(renderer.VisibleTriangleCount == mesh.Indices.Length / 3, "First visible frame lost geometry");
        obj.Position = new(1000, 0, 0);
        for (int i = 0; i < 91; i++) renderer.Render(scene, view);
        Check(Cold(), "Culled mesh kept visible resources alive");
        obj.Position = Vector3.Zero;
        Check(renderer.Render(scene, view).SequenceEqual(visible), "Mesh changed after cold upload");

        // Neither the camera nor the sun sees this object. Its first draw belongs
        // exclusively to a spot shadow, collected after the main draw lists.
        var local = new GameObject("LocalCaster") { Position = new(1000, 0, 0) };
        local.Meshes.Add(Relief(4));
        var lamp = new GameObject("Spot") { Position = new(1000, 0, 4) };
        lamp.Add(new LightComponent { Kind = LightKind.Spot, Range = 10, Intensity = 1, CastShadows = true });
        obj.Enabled = false;
        scene.AddObject(local);
        scene.AddObject(lamp);
        renderer.Render(scene, view with { Shadows = true });
        Check(renderer.VisibleTriangleCount == 0 && renderer.LocalShadowUpdates == 1 && renderer.ShadowDrawCalls == 1,
            "Offscreen local shadow caster lost its first draw");
        Console.WriteLine("PASS deferred static upload, prewarm, offscreen shadows and eviction");
    }

    public static void Run(bool million, bool timings)
    {
        var mesh = Relief(million ? 768 : 256);
        var scene = World.Create(true);
        var obj = new GameObject("Relief");
        obj.Meshes.Add(mesh);
        scene.Objects.Add(obj);
        var lod = obj.Add(new LodGroupComponent { MediumDistance = 300, FarDistance = 400 });
        var build = Stopwatch.StartNew();
        VirtualGeometry.PrepareAsync(mesh).GetAwaiter().GetResult();
        Console.WriteLine($"Built {mesh.Indices.Length / 3:N0} triangles in {build.Elapsed.TotalMilliseconds:F0} ms");
        var wall = World.Primitive("立方体");
        wall.Scale = new(12, 12, .1f);
        var near = Camera(4.5f);
        var far = Camera(80);
        foreach (bool software in new[] { false, true })
        {
            using var renderer = new Renderer(software) { EnableGpuProfiling = true };
            StaticResidency(renderer);
            lod.Enabled = true;
            lod.VirtualGeometry = false;
            var original = renderer.Render(scene, near).ToArray();
            Check(renderer.VisibleTriangleCount == mesh.Indices.Length / 3, "Original triangles");
            lod.VirtualGeometry = true;
            renderer.ClusterUploadBudgetBytes = 1;
            renderer.Render(scene, near);
            var initial = renderer.ClusterStats;
            Check(initial.Triangles > 0 && initial.LoadedPages > 0 && renderer.HasPendingGeometry,
                "Streaming fallback must cover a cold view");
            Check(MeanDelta(original, renderer.Render(scene, near)) < 3, "Missing surface while refining");
            renderer.ClusterUploadBudgetBytes = 8L << 20;
            var pixels = Settle(renderer, scene, near).ToArray();
            var close = renderer.ClusterStats;
            Console.WriteLine($"{renderer.DeviceName} {renderer.Samples}x | near {close}");
            Check(close.Meshes == 1 && close.Triangles > 0 && close.ResidentPages > 0, "Compiled tree is active");
            Check(MeanDelta(pixels, original) < 1.5, "Relief image changed excessively");
            Check(renderer.Render(scene, near).SequenceEqual(pixels) && renderer.ClusterStats.LoadedPages == 0,
                "Unchanged view should reuse pages");
            Check(renderer.LastClusterSample?.Triangles == (ulong)close.Triangles, "No false occlusion");
            Settle(renderer, scene, far);
            var distant = renderer.ClusterStats;
            Console.WriteLine($"far {distant}");
            Check(distant.Triangles > 0 && distant.Triangles < close.Triangles && distant.Triangles < distant.SourceTriangles / 2,
                "Far view must have fewer triangles");
            lod.PixelError = .1f;
            Settle(renderer, scene, near);
            Check(renderer.ClusterStats.Triangles > close.Triangles, "Pixel error control");
            lod.PixelError = 1.5f;
            wall.Position = new(0, 0, 1);
            scene.Objects.Add(wall);
            renderer.Render(scene, near);
            int covered = renderer.FrameNumber;
            var wallPixels = renderer.Render(scene, near).ToArray();
            Console.WriteLine($"covered GPU sample {renderer.LastClusterSample}, indirect draws {renderer.ClusterStats.IndirectDraws}");
            Check(renderer.LastClusterSample == (covered, 0UL) && renderer.ClusterStats.IndirectDraws > 0, "Occluded geometry reached IA");
            obj.Enabled = false;
            Check(renderer.Render(scene, near).SequenceEqual(wallPixels), "Hidden surface leaked through");
            obj.Enabled = true;
            wall.Position = new(-6, 0, 1);
            var partial = renderer.Render(scene, near).ToArray();
            renderer.Render(scene, near);
            Check(renderer.LastClusterSample?.Triangles > 0 && renderer.LastClusterSample?.Triangles < (ulong)close.Triangles,
                "Partial occlusion should cull some clusters");
            var deferred = near with { Pipeline = new() { Path = RenderPath.Deferred } };
            Check(MeanDelta(partial, renderer.Render(scene, deferred)) < 2 && renderer.ClusterStats.IndirectDraws > 0,
                "Cluster depth pass did not restore the G-buffer");
            lod.VirtualGeometry = false;
            Check(MeanDelta(partial, renderer.Render(scene, near)) < 1.5, "Occlusion cut a hole");
            scene.Objects.Remove(wall);
            lod.VirtualGeometry = true;
            renderer.Render(scene, Camera(4.5f, 155, 89) with { Wireframe = true, Shadows = true });
            Check(renderer.ShadowDrawCalls > 0, "Shadow casters");
            Check(renderer.Render(scene, near).SequenceEqual(pixels), "Resize or disocclusion changed the image");
            var ortho = near with { Projection = Matrix4x4.CreateOrthographic(6, 6, .1f, 500) };
            renderer.Render(scene, ortho);
            int count = renderer.ClusterStats.Triangles;
            renderer.Render(scene, far with { Projection = ortho.Projection });
            Check(count > 0 && count == renderer.ClusterStats.Triangles, "Orthographic distance independence");
            obj.Position = new(2.8f, 0, 0);
            obj.Scale = new(-1, 1, 1);
            Settle(renderer, scene, ortho);
            Check(renderer.ClusterStats.Triangles > 0 && renderer.ClusterStats.Triangles < count,
                "Mirrored offscreen clusters must be culled");
            obj.Scale = Vector3.One;
            obj.Position = Vector3.Zero;
            var shared = new GameObject("Shared") { Position = new(0, 0, -1) };
            shared.Meshes.Add(mesh);
            scene.Objects.Add(shared);
            Check(MeanDelta(pixels, Settle(renderer, scene, near)) < .1 &&
                renderer.VisibleTriangleCount == close.Triangles + mesh.Indices.Length / 3,
                "Shared mesh must retain both conventional and paged buffers");
            shared.Add(new LodGroupComponent { VirtualGeometry = true });
            Settle(renderer, scene, near);
            Check(renderer.ClusterStats.Meshes == 2 && renderer.ClusterStats.IndirectDraws > 0,
                "Two instances with independent views");
            scene.Objects.Remove(shared);
            lod.CullDistance = 10;
            renderer.Render(scene, far);
            Check(renderer.VisibleTriangleCount == 0, "Explicit culling distance");
            lod.CullDistance = 0;
            obj.MaterialSlots[0] = new MaterialSlot { AlphaMode = MaterialAlphaMode.Blend };
            renderer.Render(scene, near);
            Check(renderer.ClusterStats.Meshes == 0 && renderer.VisibleTriangleCount == mesh.Indices.Length / 3,
                "Blend fallback");
            obj.MaterialSlots.Clear();
            obj.Enabled = false;
            for (int i = 0; i < 92; i++) renderer.Render(scene, Camera(6, 8, 8));
            Check(renderer.ClusterStats.ResidentPages == 0, "Cold pages not evicted");
            obj.Enabled = true;
            Check(Settle(renderer, scene, near).SequenceEqual(pixels), "Reload after eviction");
            Console.WriteLine($"PASS {renderer.DeviceName} | mean channel difference {MeanDelta(original, pixels):F3}");
            if (timings && !renderer.IsSoftware)
                foreach (var view in new[] { Camera(4.5f, 1280, 720), Camera(80, 1280, 720) })
                foreach (bool enabled in new[] { false, true })
                {
                    lod.VirtualGeometry = enabled;
                    Measure(renderer, scene, view, enabled);
                }
            if (renderer.IsSoftware && !software) break;
        }
        // No explicit preparation. The conventional path must remain usable
        // during the asynchronous build and must retire its full buffers later.
        using var automatic = new Renderer(forceSoftware: true);
        var fresh = Relief(96);
        obj.Meshes[0] = fresh;
        lod.VirtualGeometry = true;
        var deadline = Stopwatch.StartNew();
        do
        {
            automatic.Render(scene, near);
            Check(automatic.VisibleTriangleCount > 0, "Cold build lost the mesh");
            if (!automatic.HasPendingGeometry) break;
            if (deadline.Elapsed.TotalSeconds > 30) throw new TimeoutException("Background build");
            Thread.Sleep(2);
        } while (true);
        Check(automatic.ClusterStats.Meshes == 1 && automatic.ClusterStats.Failed == 0, "Background build");
        automatic.Render(scene, near);
        var bytes = automatic.GetResourceStats().GeometryBytes;
        lod.VirtualGeometry = false;
        automatic.Render(scene, near);
        Check(automatic.GetResourceStats().GeometryBytes >= bytes + 48L * fresh.VertexCount + 4L * fresh.Indices.Length,
            "Full vertex/index buffers should only be resident during fallback");
        Console.WriteLine("PASS asynchronous build and conventional buffer retirement");
    }

    static byte[] Settle(Renderer renderer, Scene scene, RenderFrame frame)
    {
        for (int i = 0; i < 60; i++)
        {
            var pixels = renderer.Render(scene, frame);
            if (!renderer.HasPendingGeometry) return pixels;
            Check(renderer.VisibleTriangleCount > 0, "Missing geometry during refinement");
        }
        throw new TimeoutException("Geometry did not converge");
    }

    static void Measure(Renderer renderer, Scene scene, RenderFrame view, bool enabled)
    {
        const int frames = 60;
        var elapsed = new double[frames];
        var opaque = new List<double>();
        // Pipeline queries can themselves stall an immediate context. Collect
        // GPU timestamps and end-to-end wall time in separate, warmed passes.
        foreach (bool profiling in new[] { true, false })
        {
            renderer.EnableGpuProfiling = profiling;
            for (int i = -16; i < frames; i++)
            {
                long start = Stopwatch.GetTimestamp();
                renderer.Render(scene, view);
                if (i < 0) continue;
                if (!profiling) elapsed[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                else if (renderer.TimingFor(renderer.FrameNumber - 1) is { } timing) opaque.Add(timing.Opaque);
            }
        }
        Array.Sort(elapsed);
        opaque.Sort();
        double gpu = opaque.Count == 0 ? double.NaN : opaque[opaque.Count / 2];
        Console.WriteLine($"{view.Width}x{view.Height} distance={view.CameraPosition.Z} clusters={enabled} " +
            $"tris={renderer.VisibleTriangleCount} draws={renderer.DrawCalls} GPU opaque p50={gpu:F3} ms " +
            $"with readback p50={elapsed[29]:F3} p95={elapsed[56]:F3} ms");
    }

    static double MeanDelta(byte[] a, byte[] b)
    {
        long sum = 0;
        for (int i = 0; i < a.Length; i++) sum += Math.Abs(a[i] - b[i]);
        return (double)sum / a.Length;
    }
}
