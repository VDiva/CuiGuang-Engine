using System.Numerics;
using CuiGuang.PlayKit.Effects;

namespace CuiGuang.Core;

public sealed partial class SceneParticles
{
    readonly record struct ImpactEvent(float Time,int ParentId,Matrix4x4 Basis);
    readonly record struct SamplePoint(FxParticle Particle,Matrix4x4 Impact);

    IEnumerable<SamplePoint> SceneHits(FxGraph graph,int layer,FxEmitter child,float seconds,Matrix4x4 root,Scene scene,GameObject? owner)
    {
        var parent=new FxSampler.Emitter(graph,child.ParentOutput);
        float now=seconds-parent.Source.Delay-child.Delay;
        if(now<0)yield break;
        var surfaces=CollisionScene(scene,owner,parent.Motion.CollisionMask);
        if(surfaces.Objects.Count==0)yield break;
        var schedule=new FxSampler.Schedule(parent.Source);
        var basis=AnchorWorld(parent.Source,scene,owner,root);
        var events=new List<ImpactEvent>();
        // Include dead parents whose children can still be visible. Limit
        // collision work independently of burst fanout and timeline age.
        int n=schedule.Count(now);
        int first=Math.Max(schedule.Count(now-parent.Source.Lifetime-child.Lifetime),n-FxSampler.PerOutputLimit);
        for(int id=first;id<n;id++)
        {
            float birth=schedule.Birth(id);
            float age=Math.Min(parent.Source.Lifetime,now-birth);
            float anchor=parent.Source.Delay+birth;
            var sample=parent.Sample(id,birth,age,default) with {AnchorTime=anchor};
            var world=ResolveBirthWorld(sample,basis);
            // Translation tracks are sampled at birth to keep a moving
            // parent from dragging already emitted sparks along its track.
            sample=FxSampler.Animate(graph,anchor,sample);
            sample=EnvironmentVelocity(sample,world,scene,anchor);
            if(!FirstContact(sample,world,surfaces,age,out var hit))continue;
            float time=birth+hit.Age;
            if(time>now || now-time>=child.Lifetime)continue;
            var y=hit.Normal;
            var x=Vector3.Normalize(Vector3.Cross(y,Math.Abs(y.Z)<.99f?Vector3.UnitZ:Vector3.UnitX));
            var z=Vector3.Cross(x,y);
            var pos=hit.Point+y*.002f;
            var transform=new Matrix4x4(x.X,x.Y,x.Z,0, y.X,y.Y,y.Z,0, z.X,z.Y,z.Z,0,pos.X,pos.Y,pos.Z,1);
            events.Add(new(time,id,transform));
        }
        events.Sort(static(a,b)=>a.Time!=b.Time?a.Time.CompareTo(b.Time):a.ParentId.CompareTo(b.ParentId));
        int count=events.Count*child.Children;
        sampleStats.Requested[layer]=count;
        var emitter=new FxSampler.Emitter(graph,layer);
        var track=new FxSampler.Track(graph,layer,seconds);
        for(int i=Math.Max(0,count-FxSampler.PerOutputLimit);i<count;i++)
        {
            var e=events[i/child.Children];
            int id=e.ParentId*child.Children+i%child.Children;
            sampleStats.Live[layer]++;
            yield return new(track.Apply(emitter.Sample(id,e.Time,now-e.Time,default)),e.Basis);
        }
    }
}
