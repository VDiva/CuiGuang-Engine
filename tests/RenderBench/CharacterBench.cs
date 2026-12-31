using System.Diagnostics;
using System.Numerics;
using CuiGuang.Core;
using CuiGuang.Rendering;

static class CharacterBench
{
    const float Step = 1f / 60;

    public static void Run(string path, bool prewarm)
    {
        long start = Stopwatch.GetTimestamp();
        var source = ModelLoader.Load(Path.GetFullPath(path), out var report);
        Console.WriteLine($"Import {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F2}ms {report}");
        var animator = source.Get<AnimatorComponent>() ?? throw new InvalidDataException("模型需要至少一个动画片段。");
        int walk = Array.FindIndex(animator.Clips, x => x.Contains(" Walk ", StringComparison.OrdinalIgnoreCase));
        animator.Clip = Math.Max(0, walk);
        Console.WriteLine(animator.Clips[animator.Clip]);
        var (center, radius) = source.Bounds();
        var scene = World.Create(true);
        var actors = new GameObject[4];
        for (int i = 0; i < actors.Length; i++)
        {
            var actor = actors[i] = source.Clone();
            actor.Position = new Vector3((i - 1.5f) * radius * 1.5f, 0, 0) - center;
            scene.AddObject(actor);
        }

        long bytes = GC.GetAllocatedBytesForCurrentThread();
        start = Stopwatch.GetTimestamp();
        scene.Start();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - bytes;
        Console.WriteLine($"Start {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F2}ms allocated={allocated/1048576d:F2}MiB");
        foreach (int active in new[] { 0, 1, 4 })
        {
            for (int i = 0; i < actors.Length; i++) actors[i].GetComponent<AnimatorComponent>()!.Enabled = i < active;
            for (int i = 0; i < 35; i++) scene.Update(Step);
            double[] times = new double[120];
            bytes = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < times.Length; i++)
            {
                start = Stopwatch.GetTimestamp();
                scene.Update(Step);
                times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            }
            allocated = GC.GetAllocatedBytesForCurrentThread() - bytes;
            Array.Sort(times);
            Console.WriteLine($"Update active={active} alloc={allocated/times.Length}B/frame P50={times[59]:F2} P95={times[113]:F2}ms");
        }
        foreach (var actor in actors) _ = actor.Bounds();
        scene.Update(Step);
        bytes = GC.GetAllocatedBytesForCurrentThread();
        start = Stopwatch.GetTimestamp();
        foreach (var actor in actors) _ = actor.Bounds();
        allocated = GC.GetAllocatedBytesForCurrentThread() - bytes;
        Console.WriteLine($"Four fresh Bounds {allocated}B {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F2}ms");
        if (!OperatingSystem.IsWindows()) return;

        using var gpu = new Renderer();
        Console.WriteLine($"{gpu.DeviceName} MSAA={gpu.Samples}x");
        if (prewarm)
        {
            start = Stopwatch.GetTimestamp();
            foreach (var actor in actors)
            {
                actor.Add(new LodGroupComponent());
                int next = 0;
                while (next < actor.Meshes.Count) next = gpu.Prewarm(actor, next, 4);
            }
            Console.WriteLine($"Prewarm {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F2}ms");
        }
        var camera = new FlyCamera { Position = new Vector3(0,0,radius*4.5f) };
        camera.Look(0,0);
        var pixels = new byte[1920 * 1080 * 4];
        var frame = new RenderFrame(1920,1080,camera.View,camera.Projection(1920f/1080),camera.Position,
            World.Sun(scene.Objects[1]),1,0,true,false,false,null);
        foreach (var (count, detail) in new[] { (1,0), (4,0), (4,1), (4,2), (4,0), (4,1) })
        {
            for (int i = 0; i < actors.Length; i++)
            {
                var actor = actors[i];
                actor.Enabled = i < count;
                var lod = actor.GetComponent<LodGroupComponent>() ?? actor.Add(new LodGroupComponent());
                lod.MediumDistance = detail == 0 ? radius * 100 : radius;
                lod.FarDistance = detail == 2 ? radius * 2 : radius * 200;
            }
            double[] times = new double[60];
            for (int i = -18; i < times.Length; i++)
            {
                bytes = GC.GetAllocatedBytesForCurrentThread();
                start = Stopwatch.GetTimestamp();
                scene.Update(Step);
                if (!gpu.TrySubmit(scene, frame with { Time=(i+20)*Step })) throw new Exception("Submit failure");
                while (!gpu.TryReadLatest(pixels, 1920*4, out _))
                {
                    Thread.SpinWait(40);
                    if (Stopwatch.GetElapsedTime(start).TotalSeconds > 8) throw new TimeoutException();
                }
                double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if (i == -18)
                {
                    allocated = GC.GetAllocatedBytesForCurrentThread() - bytes;
                    Console.WriteLine($"First n={count} detail={detail} {elapsed:F2}ms {allocated/1048576d:F2}MiB");
                }
                if (i >= 0) times[i] = elapsed;
            }
            Array.Sort(times);
            Console.WriteLine($"1080p update+gpu+readback n={count} detail={detail} tris={gpu.VisibleTriangleCount} " +
                $"draws={gpu.DrawCalls} gpuSkins={gpu.GpuSkinnedMeshCount} bindings={gpu.CachedSkinBindingCount} " +
                $"P50={times[29]:F2} P95={times[56]:F2}ms");
        }
    }
}
