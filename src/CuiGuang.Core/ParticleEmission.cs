using System.Numerics;
using CuiGuang.PlayKit.Effects;

namespace CuiGuang.Core;

/// <summary>Immutable snapshot of an analytically seekable emitter. CPU consumers
/// can request individual live records without reading the GPU stream back.</summary>
internal sealed class ParticleEmission
{
    public readonly FxSampler.Emitter Sampler;
    public readonly int Seed;
    public readonly float Time;
    public static bool Supported(FxGraph graph,int layer)
    {
        var row=graph.Layers[layer];
        var draw=row.Draw;
        var life=graph.Layers[draw.From].Life;
        var motion=graph.Layers[life.From].Move;
        var emitter=graph.Layers[motion.From].Emit;
        return emitter.ParentOutput<0 && emitter.Bursts.Count==0 && emitter.Shape!=FxShape.Mesh &&
            emitter.Path!=FxPath.Spline && motion.Collision==FxCollision.None && motion.Updates.Count==0 &&
            motion.WindInfluence==0 && motion.CurrentInfluence==0 &&
            motion.Interaction==FxInteraction.None && draw.ProjectDistance<=0 && draw.CullDistance<=0 &&
            draw.Style is not (FxStyle.Ribbon or FxStyle.Beam or FxStyle.Fluid or FxStyle.Screen) &&
            draw.LightPower<=0 && row.Keys.Count==0 && life.Shapes.Count==0 && life.Gradient.Count==0 &&
            life.Easing==FxEasing.Linear && life.SizeTimes==null && life.SpeedTimes==null &&
            life.OpacityTimes==null && life.ColorTimes==null && life.Size.Length==5 && life.Speed.Length==5 &&
            life.ColorMix.Length==5 && life.Opacity.Length==5 &&
            (draw.MaterialPath.Length==0 || draw.MaterialResponse is null or
                { Fade:0, SpeedGlow:0, ColorVariation:0, PulseHz:0 });
    }

    public ParticleEmission(FxGraph graph,FxParticle first,float seconds)
    {
        var life=first.Curve;
        var emitter=graph.Layers[first.Motion.From].Emit;
        var row=new FxLayer
        {
            Emit=emitter.Snapshot(),Move=first.Motion.Snapshot(),Draw=first.Output.Copy(),
            Life=new FxLife{ From=life.From,Size=[..life.Size],Opacity=[..life.Opacity],
                Speed=[..life.Speed],ColorMix=[..life.ColorMix],Start=life.Start,End=life.End }
        };
        // Keep source indices intact: they also select the random stream.
        var copy=new FxGraph{Seed=graph.Seed};
        for(int i=0;i<graph.Layers.Count;i++)copy.Layers.Add(row);
        Sampler=new FxSampler.Emitter(copy,first.Layer);
        Time=seconds-emitter.Delay;
        Seed=unchecked(graph.Seed*37+first.Motion.From*2753);
    }

    public Particle Evaluate(in Particle slot,ParticleTrajectory motion)
    {
        var e=Sampler.Source;
        float birth=slot.Seed<e.Burst ? 0 : (slot.Seed-e.Burst+1)/e.Rate;
        var p=Sampler.Sample(slot.Seed,birth,Time-birth,default);
        return slot with
        {
            Position=Vector3.Transform(p.Position(),motion.World),
            Speed=Vector3.TransformNormal(p.Velocity,motion.World),
            Tail=motion.Tail<0?null:Vector3.Transform(p.Position(motion.Tail),motion.World),
            Color=$"#{p.Color:X6}",Size=p.Radius*10,Opacity=p.Opacity,
            Age=p.Age,Trajectory=null
        };
    }
}

public sealed partial class SceneParticles
{
    void ReserveSlots(FxGraph graph,FxParticle first,float seconds,ParticleTrajectory trajectory,int sourceLayer,
        Vector3 x,Vector3 z)
    {
        var batch=new ParticleEmission(graph,first,seconds);
        trajectory=trajectory with {Emission=batch};
        int end=first.Id+sampleStats.Live[first.Layer];
        for(int id=first.Id;id<end;id++)
        {
            if(!KeepAtQuality(Quality,first.Output,id)){LodCulled++;continue;}
            if(particles.Count>=Capacity){BudgetExceeded=true;break;}
            // No per-particle random generation, curves, atlas, colors or trajectory evaluation here.
            particles.Add(new(default,default,0,first.Lifetime,0,"#FFFFFF")
            {
                Layer=first.Layer,SourceLayer=sourceLayer,Seed=id,Output=first.Output,Trajectory=trajectory,
                PlaneX=x,PlaneZ=z,EmissionGain=1+first.Output.Emission
            });
        }
    }
}
