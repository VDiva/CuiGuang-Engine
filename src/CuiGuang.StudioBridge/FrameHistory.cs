namespace CuiGuang.StudioBridge;

// Record only successful presents. Rendering includes CPU submission and any Present wait,
// not GPU timestamp queries. Do not count a mode switch or occlusion as a slow frame.
internal sealed class FrameHistory
{
    const int Capacity = 120;
    readonly double[] times=new double[Capacity], simulation=new double[Capacity], render=new double[Capacity];
    double previous=-1, published;
    int count, next;

    public void Reset() { count=next=0; previous=-1; }

    public bool Add(double start, double simulated, double end)
    {
        if (previous<0) { previous=published=end; return false; }
        times[next]=(end-previous)*1000;
        simulation[next]=(simulated-start)*1000;
        render[next]=(end-simulated)*1000;
        previous=end;
        count=Math.Min(count+1,Capacity);
        next=(next+1)%Capacity;
        if (end-published<0.5) return false;
        published=end;
        return true;
    }

    public object Report()
    {
        var samples=Enumerable.Range(0,count).Select(i=>times[(next-count+i+Capacity)%Capacity]).ToArray();
        return new { kind="profile", samples, mean=samples.Average(),
            p95=samples.Order().ElementAt((int)Math.Ceiling(.95*count)-1),
            simulation=simulation.Take(count).Average(), render=render.Take(count).Average() };
    }
}
