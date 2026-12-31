using System.IO;
using System.Numerics;
using System.Windows.Media;

namespace CuiGuang.Editor;

partial class Studio
{
    sealed class MotionStats
    {
        public int Ticks, BitmapBusy, GpuBusy, QueueFull;
    }
    MotionStats? motionStats;

    // Run the same moving camera and a high-rate gizmo drag against the live WPF render loop.
    // Measure completed viewport updates, not how often the compositor calls us.
    async Task CheckMotion(string dir)
    {
        var log = new List<string> { renderer.DeviceName };
        SetTool(2);
        var start = selected.Position;
        var origin = camera.Position;
        var yaw = camera.Yaw;
        var pitch = camera.Pitch;
        async Task Measure(string name, bool drag)
        {
            var intervals = new List<double>();
            var stats = new MotionStats();
            var uiTime = new List<double>();
            var begin = timer.Elapsed.TotalSeconds;
            double lastFrame = 0, firstFrame = 0, prevX = 0;
            long alloc = 0;
            axis = 0; along = new(1, 0);
            mouseAction = drag ? "edit" : "";
            moved = false;
            void Simulate(object? sender, EventArgs e)
            {
                double t = (timer.Elapsed.TotalSeconds - begin) * 1.7;
                float s = (float)Math.Sin(t);
                if (drag)
                {
                    // Eight substeps approximate several pointer samples per refresh.
                    var target = 55 * s;
                    for (int i = 0; i < 8; i++) ApplyPointerDelta(new((target - prevX) / 8, 0));
                    prevX = target;
                }
                else
                {
                    camera.Position = origin + new Vector3(2.9f * s, 0, 2.2f * ((float)Math.Cos(t) - 1));
                    camera.Look(yaw - .43f * s, pitch + .095f * (float)Math.Cos(t * 2));
                }
            }
            void Done()
            {
                var now = timer.Elapsed.TotalSeconds;
                if (now - begin < .8) return;
                if (lastFrame > 0)
                {
                    intervals.Add((now - lastFrame) * 1000);
                    uiTime.Add((now - previous) * 1000);
                }
                else { firstFrame = now; alloc = GC.GetAllocatedBytesForCurrentThread(); motionStats = stats; }
                lastFrame = now;
            }
            CompositionTarget.Rendering += Simulate;
            OnFrame += Done;
            try { await Task.Delay(4800); }
            finally
            {
                motionStats = null;
                OnFrame -= Done;
                CompositionTarget.Rendering -= Simulate;
                mouseAction = "";
            }
            if (intervals.Count < 2) throw new InvalidOperationException("No motion frames");
            var perFrame = (GC.GetAllocatedBytesForCurrentThread() - alloc) / intervals.Count;
            intervals.Sort(); uiTime.Sort();
            double P95(List<double> samples) => samples[(int)Math.Ceiling(.95 * samples.Count) - 1];
            log.Add($"{name} {frameBitmap!.PixelWidth}x{frameBitmap.PixelHeight}: {intervals.Count / (lastFrame - firstFrame):F1} fps, " +
                $"p95 {P95(intervals):F2} ms, max {intervals[^1]:F2} ms, >25ms {intervals.Count(x => x > 25)}/{intervals.Count}, " +
                $"UI draw p95 {P95(uiTime):F2} ms, {perFrame} bytes/frame (UI thread), " +
                $"{CuiGuang.Core.NativeEngine.Backend} readback, ticks={stats.Ticks} bitmapBusy={stats.BitmapBusy} gpuBusy={stats.GpuBusy} queueFull={stats.QueueFull}");
            if (drag && selected.Position == start) throw new InvalidOperationException("Gizmo didn't move");
            selected.Position = start;
            camera.Position = origin; camera.Look(yaw, pitch);
            File.WriteAllLines(Path.Combine(dir, "motion.txt"), log);
        }
        await Measure("Fly", false);
        await Measure("Drag", true);
        Expand();
        var dpi = VisualTreeHelper.GetDpi(screen);
        Width = 1920 / dpi.DpiScaleX + 2; Height = 1080 / dpi.DpiScaleY + 141;
        await Measure("Fly", false);
        await Measure("Drag", true);
        File.AppendAllText(Path.Combine(dir, "motion.txt"), "All checks passed.\n");
    }
}
