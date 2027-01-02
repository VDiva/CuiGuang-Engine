using Stopwatch = System.Diagnostics.Stopwatch;
using System.Globalization;
using System.Threading.Channels;
using CuiGuang.Core;
using CuiGuang.Rendering;
using Vortice.DXGI;

namespace CuiGuang.Player;

// Hold submissions until their non-blocking GPU queries have completed.
// GPU frame numbers and DXGI Present IDs are separate clocks. Do not attach
// the latest observed display event to a submission with a different ID.
internal sealed class PlayerFrameTrace : IDisposable
{
    const int Delay = 24;
    struct Row
    {
        internal int Epoch, Frame, Width, Height, RasterW, RasterH, BudgetFrame;
        internal long Begin, PresentBegin, End, Wait, Step, Particles, Submit;
        internal bool Ok, Retained, Upscale, TemporalSsr;
        internal uint? PresentId;
        internal FrameStatistics? Display;
        internal PlaySession.StepTimes Phases;
        internal double Cloth, BudgetP90;
        internal string Decision;
        internal RenderEcsStats Cpu;
        internal Renderer.GpuTiming? Gpu;
    }
    readonly Queue<Row> pending = new(Delay+1);
    readonly Channel<Row> rows = Channel.CreateBounded<Row>(new BoundedChannelOptions(1024)
        { SingleReader=true,SingleWriter=true,AllowSynchronousContinuations=false });
    readonly Task writer;
    Renderer? owner;
    long dropped;
    public static PlayerFrameTrace? Open()
    {
        string? path = Environment.GetEnvironmentVariable("CUIGUANG_FRAME_CSV");
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            path = Path.GetFullPath(path.Replace("{pid}",Environment.ProcessId.ToString()));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            return new(new StreamWriter(new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.Read)));
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            Debug.Log($"无法新建帧记录 {path}，请检查输出目录和文件名。{ex.Message}");
            return null;
        }
    }

    PlayerFrameTrace(StreamWriter file) => writer = Task.Run(()=>Write(file));
    public void Record(Renderer gpu,Renderer.WindowOutput output,bool ok,int epoch,int width,int height,
        long wait,long begin,long simulationEnd,long particlesEnd,PlaySession.StepTimes phases,double cloth)
    {
        owner = gpu;
        pending.Enqueue(new()
        {
            Epoch=epoch,Frame=gpu.FrameNumber,Width=width,Height=height,RasterW=gpu.InternalWidth,RasterH=gpu.InternalHeight,
            Begin=begin,PresentBegin=output.PresentStartedQpc,End=output.PresentEndedQpc,Wait=wait,
            Step=simulationEnd-begin,Particles=particlesEnd-simulationEnd,Submit=output.PresentStartedQpc-particlesEnd,
            Ok=ok,PresentId=output.SubmittedPresentId,Display=output.LatestDisplayEvent,
            Cpu=gpu.RenderStats,Phases=phases,Cloth=cloth,Retained=gpu.HistoryRetainedOnResize,
            BudgetFrame=gpu.ResolutionSampleFrame,BudgetP90=gpu.ResolutionP90Milliseconds,Decision=gpu.ResolutionDecision,
            Upscale=gpu.TemporalUpscaleActive,TemporalSsr=gpu.ReflectionHistoryActive
        });
        if (pending.Count>Delay) Publish();
    }
    void Publish()
    {
        var row = pending.Dequeue();
        row.Gpu=owner!.TimingFor(row.Frame);
        if (!rows.Writer.TryWrite(row)) dropped++;
    }
    public void Drain()
    {
        while (pending.Count!=0) Publish();
        owner=null;
    }
    public void Dispose()
    {
        Drain();
        rows.Writer.TryComplete();
        try { writer.GetAwaiter().GetResult(); }
        catch (IOException ex) { Debug.Log($"帧记录写入失败 {ex.Message}"); }
        if (dropped!=0) Debug.Log($"帧记录队列已满，跳过 {dropped} 帧。");
    }
    async Task Write(StreamWriter file)
    {
        CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
        using var output=file;
        await file.WriteLineAsync("device,frame,width,height,internal_width,internal_height,step_begin_qpc,present_begin_qpc,present_end_qpc,qpc_frequency,"+
            "interval_ms,wait_ms,simulation_ms,loading_ms,fixed_physics_ms,scripts_ms,animation_ms,components_ms,cloth_ms,particle_update_ms,render_submit_ms,"+
            "scene_sync_ms,visibility_ms,sort_ms,instance_upload_ms,instance_upload_bytes,pose_upload_bytes,present_ms,present_ok,submitted_present_id,"+
            "displayed_present_id,display_refresh,sync_refresh,sync_qpc,budget_frame,budget_p90_ms,decision,retained_history,temporal_upscale,temporal_ssr,"+
            "gpu_ms,captures_ms,air_ms,shadows_ms,opaque_ms,transparent_ms,post_ms,overlay_ms,particle_draw_gpu_ms,effects_ms,meter_ms,temporal_ms,scale_ms,ui_ms");
        long previous=0;
        double Ms(long ticks) => ticks*1000d/Stopwatch.Frequency;
        await foreach (var r in rows.Reader.ReadAllAsync())
        {
            var t=r.Gpu;
            var s=r.Phases;
            var c=r.Cpu;
            double? interval=previous==0 ? null : Ms(r.End-previous);
            previous=r.End;
            await file.WriteLineAsync($"{r.Epoch},{r.Frame},{r.Width},{r.Height},{r.RasterW},{r.RasterH},{r.Begin},{r.PresentBegin},{r.End},{Stopwatch.Frequency},"+
                $"{interval:F6},{Ms(r.Wait):F6},{Ms(r.Step):F6},{s.loading:F6},{s.fixedPhysics:F6},{s.scripts:F6},{s.animation:F6},{s.components:F6},{r.Cloth:F6},"+
                $"{Ms(r.Particles):F6},{Ms(r.Submit):F6},{c.SceneSyncMs:F6},{c.VisibilityMs:F6},{c.SortMs:F6},{c.InstanceUploadMs:F6},{c.InstanceUploadBytes},{c.PoseUploadBytes},"+
                $"{Ms(r.End-r.PresentBegin):F6},{r.Ok},{r.PresentId},{r.Display?.PresentCount},{r.Display?.PresentRefreshCount},{r.Display?.SyncRefreshCount},{r.Display?.SyncQPCTime},"+
                $"{r.BudgetFrame},{r.BudgetP90:F6},{r.Decision},{r.Retained},{r.Upscale},{r.TemporalSsr},"+
                $"{t?.Total:F6},{t?.Captures:F6},{t?.Air:F6},{t?.Shadows:F6},{t?.Opaque:F6},{t?.Transparent:F6},{t?.Post:F6},{t?.Overlay:F6},{t?.ParticleDraw:F6},"+
                $"{t?.PostEffects:F6},{t?.Meter:F6},{t?.Temporal:F6},{t?.Scale:F6},{t?.Interface:F6}");
            if (r.Frame%120==0) await file.FlushAsync();
        }
    }
}
