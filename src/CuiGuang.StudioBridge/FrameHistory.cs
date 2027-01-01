using CuiGuang.Core;
using CuiGuang.Rendering;

namespace CuiGuang.StudioBridge;

// Record only successful presents. Rendering includes CPU submission and any Present wait,
// not GPU timestamp queries. Do not count a mode switch or occlusion as a slow frame.
internal sealed class FrameHistory
{
    const int Capacity = 120;
    readonly int[] frames=new int[Capacity];
    readonly double[] waits=new double[Capacity];
    readonly long?[] allocated=new long?[Capacity];
    readonly PlaySession.StepTimes[] steps=new PlaySession.StepTimes[Capacity];
    readonly RenderEcsStats?[] renderStats=new RenderEcsStats?[Capacity];
    readonly record struct Extra(double commands, string? command, double longest, double auxiliary, double untracked,
        int gen0, int gen1, int gen2, int pending, double callbackMs);
    readonly Extra[] extras=new Extra[Capacity];
    double commandTime, longest;
    string? worst;
    int gc0, gc1, gc2;
    readonly double[] times=new double[Capacity], simulation=new double[Capacity], render=new double[Capacity];
    double previous=-1, published;
    int count, next;

    void ResetCommands() { commandTime=longest=0; worst=null; }
    public void Reset() { count=next=0; previous=-1; ResetCommands(); }

    public void Command(string op, double ms)
    {
        if (previous<0) return;
        commandTime+=ms;
        if (ms<=longest) return;
        longest=ms;
        worst=op.Length>48 ? op[..48] : op;
    }

    public bool Add(double start, double simulated, double end, int frame=0, double present=0,
        PlaySession.StepTimes step=default, RenderEcsStats? rendering=null, long? stepBytes=null, double auxiliary=0)
    {
        var (prior0,prior1,prior2)=(gc0,gc1,gc2);
        (gc0,gc1,gc2)=(GC.CollectionCount(0),GC.CollectionCount(1),GC.CollectionCount(2));
        if (previous<0) { previous=published=end; ResetCommands(); return false; }
        times[next]=(end-previous)*1000;
        simulation[next]=(simulated-start)*1000;
        render[next]=(end-simulated)*1000;
        extras[next]=new(commandTime,worst,longest,auxiliary,Math.Max(0,(start-previous)*1000-commandTime),
            gc0-prior0,gc1-prior1,gc2-prior2,Runtime.Resources.PendingCallbacks,
            stepBytes.HasValue ? Runtime.Resources.LongestCallbackMs : 0);
        ResetCommands();
        frames[next]=frame;
        waits[next]=present;
        allocated[next]=stepBytes;
        steps[next]=step;
        renderStats[next]=rendering;
        previous=end;
        count=Math.Min(count+1,Capacity);
        next=(next+1)%Capacity;
        if (end-published<0.5) return false;
        published=end;
        return true;
    }

    public object Report(Renderer? renderer = null, BehaviourEcsStats? ecs = null, BehaviourBatchStats? batch = null,
        long audioBytes=0, string? configuration=null)
    {
        var samples=Enumerable.Range(0,count).Select(i=>times[(next-count+i+Capacity)%Capacity]).ToArray();
        var timeline=Enumerable.Range(0,count).Select(k=>{
            int i=(next-count+k+Capacity)%Capacity;
            return new { id=frames[i], simulation=simulation[i], submit=Math.Max(0,render[i]-waits[i]-extras[i].auxiliary), extra=extras[i],
                present=waits[i], step=steps[i], stepBytes=allocated[i], renderStats=renderStats[i], gpu=renderer?.TimingFor(frames[i]) };
        }).ToArray();
        return new { kind="profile", samples, timeline, mean=samples.Average(),
            p95=samples.Order().ElementAt((int)Math.Ceiling(.95*count)-1),
            simulation=simulation.Take(count).Average(), render=render.Take(count).Average(),
            ecs, batch, gpu=renderer?.LastGpuTiming, resources=renderer?.GetResourceStats(), configuration,
            memory=new { managed=GC.GetTotalMemory(false), audio=audioBytes,
                cached=Runtime.Resources.CachedBytes, entries=Runtime.Resources.CachedCount },
            lights=renderer?.ActiveLightCount, shadowed=renderer?.ShadowedLightCount,
            tileMean=renderer?.AverageTileLights, omitted=renderer?.OmittedLightCount };
    }
}
