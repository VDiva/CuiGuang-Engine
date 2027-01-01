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
    readonly double[] times=new double[Capacity], simulation=new double[Capacity], render=new double[Capacity];
    double previous=-1, published;
    int count, next;

    public void Reset() { count=next=0; previous=-1; }

    public bool Add(double start, double simulated, double end, int frame=0, double present=0,
        PlaySession.StepTimes step=default, RenderEcsStats? rendering=null, long? stepBytes=null)
    {
        if (previous<0) { previous=published=end; return false; }
        times[next]=(end-previous)*1000;
        simulation[next]=(simulated-start)*1000;
        render[next]=(end-simulated)*1000;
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

    public object Report(Renderer? renderer = null, BehaviourEcsStats? ecs = null, BehaviourBatchStats? batch = null)
    {
        var samples=Enumerable.Range(0,count).Select(i=>times[(next-count+i+Capacity)%Capacity]).ToArray();
        var timeline=Enumerable.Range(0,count).Select(k=>{
            int i=(next-count+k+Capacity)%Capacity;
            return new { id=frames[i], simulation=simulation[i], submit=Math.Max(0,render[i]-waits[i]),
                present=waits[i], step=steps[i], stepBytes=allocated[i], renderStats=renderStats[i], gpu=renderer?.TimingFor(frames[i]) };
        }).ToArray();
        return new { kind="profile", samples, timeline, mean=samples.Average(),
            p95=samples.Order().ElementAt((int)Math.Ceiling(.95*count)-1),
            simulation=simulation.Take(count).Average(), render=render.Take(count).Average(),
            ecs, batch, gpu=renderer?.LastGpuTiming, resources=renderer?.GetResourceStats(),
            lights=renderer?.ActiveLightCount, shadowed=renderer?.ShadowedLightCount,
            tileMean=renderer?.AverageTileLights, omitted=renderer?.OmittedLightCount };
    }
}
