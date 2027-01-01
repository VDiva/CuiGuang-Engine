using System.Numerics;
using CuiGuang.Core;
using CuiGuang.PlayKit.Effects;
using Vortice.Direct3D11;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    public int LastGpuEmittedParticles { get; private set; }
    public int LastGpuSortedParticles { get; private set; }
    /// <summary>Number of GPU-capable records evaluated on CPU because the compute budget was exhausted.</summary>
    public int LastParticleFallbacks { get; private set; }
    public long ParticleGpuBudgetBytes { get; set; } = 16L*1024*1024;
    /// <summary>Optional target for particle GPU time. Requires timestamp profiling.</summary>
    public double ParticleGpuTimeBudgetMs { get; set; }
    public FxQuality EffectiveParticleQuality { get; private set; }=FxQuality.High;
    int pressure,headroom,qualitySteps,lastMeasuredFrame;
    void AdaptParticleQuality()
    {
        // Never count the same asynchronous result twice. Separate thresholds
        // and recovery windows avoid oscillating on marginal workloads.
        qualitySteps=Math.Clamp(qualitySteps,0,(int)ParticleQuality);
        if(!EnableGpuProfiling || !(ParticleGpuTimeBudgetMs>0))
            pressure=headroom=qualitySteps=0;
        else if(!ParticleOverdraw && LastGpuTiming is {} sample && sample.Frame!=lastMeasuredFrame &&
            (LastParticleGpuMs.HasValue || LastSubmittedParticles==0))
        {
            // A minimum-quality gate may suppress every output. Count empty
            // frames as recovery time so the next tier can be tried again.
            double ms=LastParticleGpuMs??0;
            lastMeasuredFrame=sample.Frame;
            pressure=ms>1.1*ParticleGpuTimeBudgetMs?pressure+1:0;
            headroom=ms<.72*ParticleGpuTimeBudgetMs?headroom+1:0;
            if(pressure>=3){qualitySteps=Math.Min((int)ParticleQuality,qualitySteps+1);pressure=0;}
            if(headroom>=30){qualitySteps=Math.Max(0,qualitySteps-1);headroom=0;}
        }
        EffectiveParticleQuality=(FxQuality)((int)ParticleQuality-qualitySteps);
    }
    /// <summary>Allocated dedicated buffers and refraction surface. Shared texture cache belongs to ResourceStats.</summary>
    public long ParticleGpuBytes => Bytes(particleData)+Bytes(particleHeader)+Bytes(particleSimulated)+
        Bytes(particleMesh)+Bytes(particleGrid)+Bytes(particleTargets)+Bytes(particleOrder)+
        (particleBackground?.Bytes??0);
    static long Bytes(ID3D11Buffer? buffer)=>buffer?.Description.ByteWidth??0;

    void ClearParticleCounts()
    {
        LastGpuEmittedParticles=LastGpuSortedParticles=LastParticleFallbacks=0;
    }
    [Flags]
    enum ParticleBuffers { None=0, Order=1,Mesh=2,Grid=4,Targets=8 }
    bool CanCompute(ParticleTrajectory trajectory,FxOutput? output,ref ParticleBuffers reserved)
    {
        var required=reserved;
        if(output?.SortBackToFront==true)required|=ParticleBuffers.Order;
        if(output?.MeshFaces!=null)required|=ParticleBuffers.Mesh;
        if(trajectory.Field?.Field==FxField.Grid)required|=ParticleBuffers.Grid;
        if(trajectory.Field?.Targets!=null)required|=ParticleBuffers.Targets;
        long needed=ParticleGpuBytes;
        if(particleData==null)needed+=SceneParticles.Capacity*SpriteStride;
        if(particleHeader==null)needed+=HeaderVectors*16;
        if(particleSimulated==null)needed+=SceneParticles.Capacity*SpriteStride;
        if(particleOrder==null && required.HasFlag(ParticleBuffers.Order))needed+=SceneParticles.Capacity*4;
        if(particleMesh==null && required.HasFlag(ParticleBuffers.Mesh))needed+=2048*3*16;
        if(particleGrid==null && required.HasFlag(ParticleBuffers.Grid))needed+=64*64*64*12;
        if(particleTargets==null && required.HasFlag(ParticleBuffers.Targets))needed+=16384*12;
        if(needed>ParticleGpuBudgetBytes)return false;
        reserved=required;
        return true;
    }

    sealed class ParticleDepthOrder(Matrix4x4 vp):IComparer<Particle>
    {
        float Depth(Particle p)
        {
            var clip=Vector4.Transform(new Vector4(p.Position,1),vp);
            return clip.Z/Math.Max(.00001f,clip.W);
        }
        public int Compare(Particle a,Particle b)
        {
            int order=Depth(b).CompareTo(Depth(a));
            return order!=0?order:a.Seed.CompareTo(b.Seed);
        }
    }

    void SortCpuParticles(Matrix4x4 vp)
    {
        ParticleDepthOrder? order=null;
        for(int first=0;first<_visibleParticles.Count;)
        {
            var p=_visibleParticles[first];
            if(p.Trajectory!=null || p.Output?.SortBackToFront!=true){first++;continue;}
            int next=first+1;
            while(next<_visibleParticles.Count && _visibleParticles[next].Output==p.Output &&
                _visibleParticles[next].Trajectory==null)next++;
            _visibleParticles.Sort(first,next-first,order??=new(vp));
            first=next;
        }
    }

    static void ParticleConstants(Span<Vector4> data,in Particle particle,int stride,int sortExtent,bool linear)
    {
        var batch=particle.Trajectory?.Emission;
        data[27]=new(batch==null?0:1,particle.Seed,stride,sortExtent);
        if(batch==null)return;
        var sampler=batch.Sampler;
        var e=sampler.Source;
        var curve=sampler.Curve;
        static Vector4 Color(string hex,float last)
        {
            var c=UiRichText.SceneColor(hex);
            return new(MathF.Round(c.X*255),MathF.Round(c.Y*255),MathF.Round(c.Z*255),last);
        }
        static Vector4 Keys(float[] k)=>new(k[0],k[1],k[2],k[3]);
        data[28]=new(batch.Time,e.Burst,e.Rate,e.Lifetime);
        data[29]=new((int)e.Shape,(int)e.Path,MathF.Cos(MathF.PI*e.Spread/180),e.Speed);
        data[30]=new(e.X,e.Y,e.Z,e.Radius);
        data[31]=Color(curve.Start,BitConverter.Int32BitsToSingle(batch.Seed));
        data[32]=Color(curve.End,sampler.Output.Scale);
        data[33]=Keys(curve.Size);
        data[34]=Keys(curve.Opacity);
        data[35]=Keys(curve.ColorMix);
        data[36]=new(curve.Size[4],curve.Opacity[4],curve.ColorMix[4],0);
        data[37]=new(sampler.Output.Fps,particle.EmissionGain,linear?1:0,0);
    }
}
