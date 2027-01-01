using System.Diagnostics;
using System.Numerics;
using CuiGuang.Core;

static class UiProjectionBench
{
    public static void Check()
    {
        var (scene, scroll, _) = FrameBudgetBench.ListScene(200);
        var canvas = scene.Objects[0].Get<CanvasComponent>()!;
        scene.Objects[6].Enabled = false;
        scene.Objects[14].Rotation = new Vector3(0,0,25);
        scene.Objects[75].Scale = new Vector3(2);
        foreach (var (mode,width,height) in new[] {
            (RenderMode.ScreenSpaceOverlay,800,600), (RenderMode.ScreenSpaceOverlay,393,242),
            (RenderMode.WorldSpace,800,600), (RenderMode.ScreenSpaceCamera,800,600) })
        {
            canvas.RenderMode = mode;
            canvas.ScaleFactor = width == 393 ? .75f : 1;
            var view = UiView.Game(scene,width,height);
            foreach (float offset in new[] { 0, 29.25f, 1400, 1e6f, 200, -10 })
            {
                scroll.ScrollOffset = new(0,offset);
                var projector = new UiView.HudProjector(view);
                for (int i=2; i<scene.Objects.Count; i++)
                {
                    var item = scene.Objects[i];
                    bool expected = view.TryProject(item,out var full) && full.Visible;
                    bool actual = projector.TryVisible(item,item.Get<RectTransformComponent>()!,out var fast);
                    if (actual != expected || actual && (fast.A != full.A || fast.C != full.C ||
                        fast.TryHit((full.A+full.C)/2,out _) != full.TryHit((full.A+full.C)/2,out _)))
                        throw new InvalidDataException($"UI projection differs at {mode} {width} scroll={offset} row={i}");
                }
                if (mode == RenderMode.ScreenSpaceOverlay ? projector.Culled < 100 : projector.Culled != 0)
                    throw new InvalidDataException($"Unexpected scroll culling in {mode}: {projector.Culled}");
            }
        }
    }

    public static void Run()
    {
        const int n = 200;
        foreach (int rows in new[] { 1000,5000 })
        {
            var (scene,scroll,_) = FrameBudgetBench.ListScene(rows);
            var view = UiView.Game(scene,800,600);
            var totals = 0;
            foreach (bool reference in new[] { true,false })
            {
                var times = new double[n];
                long bytes = 0;
                int visible = 0, projected = 0;
                for (int step=-50; step<n; step++)
                {
                    scroll.ScrollOffset = new(0,Math.Abs(step) * 57.5f);
                    var before = GC.GetAllocatedBytesForCurrentThread();
                    long start = Stopwatch.GetTimestamp();
                    var projector = new UiView.HudProjector(view);
                    int count = 0;
                    for (int i=2; i<scene.Objects.Count; i++)
                    {
                        var item = scene.Objects[i];
                        var rect = item.Get<RectTransformComponent>()!;
                        if (reference ? view.TryProject(item,out var q) && q.Visible : projector.TryVisible(item,rect,out _))
                            count++;
                    }
                    if (step < 0) continue;
                    times[step] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    bytes += GC.GetAllocatedBytesForCurrentThread() - before;
                    visible += count;
                    projected += rows - projector.Culled;
                }
                if (reference) totals = visible;
                else if (visible == 0 || totals != visible || projected > n*100)
                    throw new InvalidDataException("Unexpected visible rows or projection count");
                Array.Sort(times);
                string name = reference ? "Reference" : "Projection";
                Console.WriteLine($"{name} {rows} rows n={n} p50={times[n/2]:F4}ms p95={times[n*95/100-1]:F4}ms " +
                    $"alloc={bytes/n}B/step visible={visible/n} projected={projected/n}");
            }
        }
    }
}
