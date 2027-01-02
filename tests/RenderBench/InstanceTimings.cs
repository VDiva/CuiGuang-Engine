using CuiGuang.Rendering;

// Optional probe. Query timestamps arrive asynchronously. Match by frame number
// and leave unresolved GPU values empty instead of charging them to a later frame.
sealed class InstanceTimings(int count)
{
    readonly record struct Sample(int Frame, double Submit, double Wait, double Copy, double Total, RenderEcsStats Stats);
    readonly Sample[] frames = new Sample[count];

    public void Record(Renderer gpu, int i, double submit, double total, double wait)
        => frames[i] = new(gpu.FrameNumber, submit, wait, total - submit - wait, total, gpu.RenderStats);

    public void Report(Renderer gpu, string mode, string? folder)
    {
        var resolved = frames.Select(s => gpu.TimingFor(s.Frame)).ToArray();
        Console.WriteLine($"{mode} GPU timestamps {resolved.Count(x => x.HasValue)}/{frames.Length}, static views {frames.Count(s => s.Stats.StaticViewReused)}");
        static void Show(string name, IEnumerable<double> values)
        {
            var sorted = values.Order().ToArray();
            if (sorted.Length == 0) return;
            double At(double fraction) => sorted[(int)Math.Ceiling(fraction * sorted.Length) - 1];
            Console.WriteLine($"  {name,-18} p50={At(.5):F4} p95={At(.95):F4} ms");
        }
        Show("sync", frames.Select(s => s.Stats.SceneSyncMs));
        Show("visibility", frames.Select(s => s.Stats.VisibilityMs));
        Show("shadow candidates", frames.Select(s => s.Stats.ShadowCandidatesMs));
        Show("sort", frames.Select(s => s.Stats.SortMs));
        Show("instance upload", frames.Select(s => s.Stats.InstanceUploadMs));
        Show("submit", frames.Select(s => s.Submit));
        Show("GPU", resolved.OfType<Renderer.GpuTiming>().Select(t => t.Total));
        Show("GPU shadows", resolved.OfType<Renderer.GpuTiming>().Select(t => t.Shadows));
        Show("GPU geometry", resolved.OfType<Renderer.GpuTiming>().Select(t => t.Geometry));
        Show("GPU post", resolved.OfType<Renderer.GpuTiming>().Select(t => t.Post));
        Show("wait for readback", frames.Select(s => s.Wait));
        Show("map + copy", frames.Select(s => s.Copy));
        if (folder == null) return;
        using var writer = File.CreateText(Path.Combine(folder,mode + "-timings.csv"));
        writer.WriteLine("frame,syncMs,visibilityMs,candidatesMs,sortMs,uploadMs,submitMs,gpuMs,geometryMs,postMs,waitMs,mapCopyMs,totalMs,bytesUploaded,draws,shadowMs");
        for (int i = 0; i < frames.Length; i++)
        {
            var s = frames[i];
            var r = s.Stats;
            var g = resolved[i];
            writer.WriteLine($"{s.Frame},{r.SceneSyncMs},{r.VisibilityMs},{r.ShadowCandidatesMs},{r.SortMs},{r.InstanceUploadMs},{s.Submit},{g?.Total},{g?.Geometry},{g?.Post},{s.Wait},{s.Copy},{s.Total},{r.InstanceUploadBytes},{r.DrawCalls},{g?.Shadows}");
        }
    }
}
