using System.Numerics;
using CuiGuang.Core;

internal static class BounceChecks
{
    const int Size=16;
    static void Require(bool condition,string label)
    {
        if (!condition) throw new InvalidOperationException(label);
        Console.WriteLine("PASS "+label);
    }

    sealed class CancelOnFirstMap(CancellationTokenSource source) : IProgress<int>
    {
        public void Report(int value)
        {
            if (value>0 && value<100) source.Cancel();
        }
    }

    static GameObject Panel(string name,float z,Vector3 normal)
    {
        var panel=new GameObject(name) { Position=new(0,0,z) };
        Vertex V(float x,float y) => new(new(x,y,0),normal,Vector4.One,Vector2.Zero);
        panel.Meshes.Add(new Mesh([V(-500,-500),V(500,-500),V(500,500),V(-500,500)],
            [0,1,2,2,3,0],new Material(name)));
        panel.MaterialSlots[0]=new();
        return panel;
    }

    // Optional slow check. Stall once between the last map and probe generation
    // to cross the deadline reproducibly even on a fast machine.
    sealed class DelayedProgress : IProgress<int>
    {
        public void Report(int value)
        {
            if (value==90) Thread.Sleep(1050);
        }
    }

    public static void Run(bool testTimeout)
    {
        // Parallel walls are much wider than the longest continuation. The probe looks
        // at a white receiver, with a uniform red emitter behind the probe. Sky and sun
        // are black, so the only way red can reach this pixel is via a reflected path.
        var scene=World.Create(true);
        var sun=World.FindPrimaryLight(scene)!;
        sun.Add(new EnvironmentComponent
        {
            SunRadiance=Vector3.Zero, Panorama=new TextureMap("Night",1,1,[0,0,0,255])
        });
        var wall=Panel("White",0,Vector3.UnitZ);
        var emitter=Panel("Red",3,-Vector3.UnitZ);
        emitter.MaterialSlots[0].EmissionMap=new TextureMap("Red",1,1,[0,0,255,255]);
        emitter.MaterialSlots[0].Emission=1;
        scene.AddObject(wall);
        scene.AddObject(emitter);
        var anchor=new GameObject("Probe") { Position=Vector3.UnitZ };
        var probe=anchor.Add(new ReflectionProbeComponent());
        var volume=anchor.Add(new LightProbeVolumeComponent { Grid=2, Size=Vector3.One });
        scene.AddObject(anchor);
        var legacy=new BakeSettings(BakeQuality.Preview,ProbeGrid:0);
        BakeStatistics Bake(int n) => LightBaker.Bake(scene,legacy with { DiffuseBounces=n });
        Vector3 Pixel()
        {
            var map=probe.Capture!.Reflection;
            int i=4*(map.Width/4+map.Width*(map.Height/2));
            var bytes=map.Bgra;
            return new Vector3(bytes[i+2],bytes[i+1],bytes[i])*MathF.ScaleB(1,bytes[i+3]-136);
        }
        byte[] Lightmap() => emitter.Get<BakedSurfaceComponent>()!.Lightmap!.Bgra;

        var initial=LightBaker.Bake(scene,legacy);
        var oldMap=Lightmap();
        var oldReflection=probe.Capture!.Reflection.Bgra;
        var oldSample=volume.Capture!.Samples[0];
        var single=Bake(1);
        Require(initial.SecondaryRays==0 && single.SecondaryRays==0 && oldMap.SequenceEqual(Lightmap()) &&
            oldReflection.SequenceEqual(probe.Capture.Reflection.Bgra) && oldSample==volume.Capture.Samples[0] &&
            Vector3.Distance(Pixel(),new Vector3(.16f))<.003f,"one bounce keeps legacy ambient and launches no secondary rays");
        var second=Bake(2);
        var two=Pixel();
        int center=((Size+Size/2)*Size*3+2*Size+Size/2)*4;
        var sh=volume.Capture.Samples[0].Average;
        Require(Vector3.Distance(two,new Vector3(.64f,0,0))<.01f && sh.X>.7f && sh.Y==0 && sh.Z==0 &&
            Lightmap()[center+2] is >=102 and <=107 && Lightmap()[center]==0,
            "two bounces carry emissive colour into HDR reflections, diffuse SH and the light atlas");
        var fourth=Bake(4);
        var four=Pixel();
        Require(Math.Abs(four.X-(.64f+.64f*.64f*.64f))<.012f && four.Y==0 && four.Z==0 &&
            second.SecondaryRays>0 && fourth.SecondaryRays<=3*second.SecondaryRays,
            "indirect energy decays geometrically and ray counts grow at most linearly");
        var map4=Lightmap();
        var hdr4=probe.Capture.Reflection.Bgra;
        var samples4=volume.Capture.Samples;
        Require(Bake(4).SecondaryRays==fourth.SecondaryRays && map4.SequenceEqual(Lightmap()) &&
            hdr4.SequenceEqual(probe.Capture.Reflection.Bgra) && samples4.SequenceEqual(volume.Capture.Samples),
            "multi-bounce baking is repeatable across parallel workers");

        wall.MaterialSlots[0].Metallic=1;
        var metal=Bake(4);
        Require(Pixel()==Vector3.Zero && metal.SecondaryRays<fourth.SecondaryRays,
            "perfect conductors stop diffuse continuations");
        wall.MaterialSlots[0].Metallic=0;
        var blocker=Panel("Opaque blocker",2,-Vector3.UnitZ);
        blocker.Tint=new(0,0,0,1);
        scene.AddObject(blocker);
        LightBaker.Bake(scene,legacy with { DiffuseBounces=4, Shadows=false });
        Require(Pixel()==Vector3.Zero,"intervening geometry blocks indirect light even with direct shadows disabled");
        var before=probe.Capture;
        var existing=Lightmap();
        foreach (int invalid in new[]{0,BakeSettings.MaxDiffuseBounces+1})
        {
            try { Bake(invalid); throw new InvalidOperationException("invalid bounce count accepted"); }
            catch (ArgumentOutOfRangeException) { }
        }
        using var cancel=new CancellationTokenSource();
        try
        {
            LightBaker.Bake(scene,legacy with { DiffuseBounces=4 },cancel.Token,new CancelOnFirstMap(cancel));
            throw new InvalidOperationException("cancelled bake completed");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        Require(ReferenceEquals(existing,Lightmap()) && ReferenceEquals(before,probe.Capture),
            "invalid settings and cancellation during baking preserve installed results");
        if (testTimeout)
        {
            try
            {
                LightBaker.Bake(scene,legacy with { DiffuseBounces=4,TimeLimitSeconds=1 },progress:new DelayedProgress());
                throw new InvalidOperationException("timed out bake completed");
            }
            catch (OperationCanceledException) { }
            Require(ReferenceEquals(existing,Lightmap()) && ReferenceEquals(before,probe.Capture),
                "the wall-clock limit cancels baking before publishing any partial maps or probes");
        }
    }
}
