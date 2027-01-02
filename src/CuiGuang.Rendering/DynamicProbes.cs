using System.Numerics;
using System.Runtime.CompilerServices;
using CuiGuang.Core;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    /// <summary>Shared limit on primary rays. A hit can trace one extra shadow ray to its strongest light.</summary>
    public int DynamicProbeRayBudget { get; set; } = 128;
    public int DynamicProbeRays { get; private set; }
    public int DynamicProbeShadowRays { get; private set; }
    public int DynamicProbeUpdates { get; private set; }

    const int ProbeWidth=32, ProbeHeight=16, CellRays=24;
    sealed class ProbeState
    {
        public Vector3 Center,Size;
        public int Grid,Next;
        public float Range;
        public byte[] Pixels=[];
        public Task<TextureMap>? Pending;
        public TextureMap? Ready;
        public LightSample[] Samples=[];
        public Vector3[]? Clearance;
        public Vector3 Average,X,Y,Z;
        public BakedLightVolume? Volume;
    }
    // Runtime snapshots replace component copies, while the render-world
    // owner remains stable. Never mutate or serialize the authored capture.
    readonly ConditionalWeakTable<GameObject,ProbeState> _dynamicBoxes=new(), _dynamicVolumes=new();

    TextureMap? RefreshReflection(in FrameData frame,GameObject owner,ReflectionProbeComponent probe,
        Vector3 center,int budget)
    {
        float range=Bounded(probe.DynamicRange,.1f,1000,24);
        if (!_dynamicBoxes.TryGetValue(owner,out var state) || state.Center!=center || state.Range!=range)
        {
            state=new(){ Center=center,Range=range,Pixels=new byte[ProbeWidth*ProbeHeight*4] };
            _dynamicBoxes.AddOrUpdate(owner,state);
        }
        if (state.Pending is { } pending)
        {
            if (!pending.IsCompleted) return state.Ready;
            state.Pending=null;
            state.Ready=pending.GetAwaiter().GetResult();
            DynamicProbeUpdates++;
        }
        if (budget==0) return state.Ready;
        LightSampling? sky=_skySource!=null ? new(_skySource,true) : null;
        int end=Math.Min(ProbeWidth*ProbeHeight,state.Next+budget);
        for (;state.Next<end;state.Next++)
        {
            int i=state.Next;
            var (sn,cs)=MathF.SinCos(((i%ProbeWidth+.5f)/ProbeWidth-.5f)*MathF.Tau);
            var (sy,cy)=MathF.SinCos((.5f-(i/ProbeWidth+.5f)/ProbeHeight)*MathF.PI);
            var rgb=ProbeRay(frame,center,new(cs*cy,sy,sn*cy),range,sky);
            float peak=Math.Max(rgb.X,Math.Max(rgb.Y,rgb.Z));
            if (!(peak>1e-15f)) continue;
            int exponent=Math.Clamp(MathF.ILogB(peak)+1,-127,127);
            rgb*=MathF.ScaleB(256,-exponent);
            int offset=i*4;
            for (int j=0;j<3;j++) state.Pixels[offset+j]=(byte)Math.Clamp(rgb[2-j]+.5f,0,255);
            state.Pixels[offset+3]=(byte)(exponent+128);
        }
        if (state.Next==ProbeWidth*ProbeHeight)
        {
            state.Next=0;
            if (state.Ready!=null && state.Pixels.AsSpan().SequenceEqual(state.Ready.Bgra))
                Array.Clear(state.Pixels);
            else
            {
                var result=new TextureMap("动态反射",ProbeWidth,ProbeHeight,state.Pixels){Radiance=true};
                state.Pixels=new byte[ProbeWidth*ProbeHeight*4];
                // Only immutable image bytes go to the worker. GGX convolution
                // must finish before publishing any mip to the render thread.
                state.Pending=Task.Run(()=>{ ImageLighting.Get(result,true); return result; });
            }
        }
        return state.Ready;
    }

    BakedLightVolume? RefreshVolume(in FrameData frame,GameObject owner,LightProbeVolumeComponent volume,
        Vector3 center,int budget)
    {
        int n=volume.Grid, cells=n*n*n;
        float range=Bounded(volume.DynamicRange,.1f,1000,24);
        bool visibility=volume.VisibilityBias>0;
        if (!_dynamicVolumes.TryGetValue(owner,out var state) || state.Center!=center || state.Grid!=n ||
            state.Size!=volume.Size || state.Range!=range || (state.Clearance!=null)!=visibility)
        {
            state=new(){ Center=center,Range=range,Grid=n,Size=volume.Size,Samples=new LightSample[cells],
                Clearance=visibility ? new Vector3[2*cells] : null };
            _dynamicVolumes.AddOrUpdate(owner,state);
        }
        if (budget==0) return state.Volume;
        LightSampling? sky=_skySource!=null ? new(_skySource,true) : null;
        int stride=CellRays+(visibility?6:0);
        int end=Math.Min(cells*stride,state.Next+budget);
        for (;state.Next<end;state.Next++)
        {
            int i=state.Next/stride, k=state.Next%stride;
            Vector3 p=center+volume.Size*(new Vector3(i%n,i/n%n,i/n/n)/(n-1)-new Vector3(.5f));
            if (k>=CellRays)
            {
                int side=k-CellRays;
                float nearest=volume.Size[side/2]/(n-1);
                DynamicProbeRays++;
                TraceDiffuse(p,CubeAxes[side],ref nearest,out _,out _);
                state.Clearance![2*i+side%2][side/2]=nearest;
                continue;
            }
            float h=1-2*(k+.5f)/CellRays;
            var (sin,cos)=MathF.SinCos(k*2.399963f);
            float r=MathF.Sqrt(1-h*h);
            Vector3 d=new(cos*r,h,sin*r);
            var value=ProbeRay(frame,p,d,range,sky);
            state.Average+=value; state.X+=value*d.X; state.Y+=value*d.Y; state.Z+=value*d.Z;
            if (k==CellRays-1)
            {
                const float gain=2f/CellRays;
                state.Samples[i]=new(state.Average/CellRays,state.X*gain,state.Y*gain,state.Z*gain);
                state.Average=state.X=state.Y=state.Z=default;
            }
        }
        if (state.Next==cells*stride)
        {
            state.Next=0;
            state.Volume=new(center,volume.Size,n,state.Samples){Clearance=state.Clearance};
            state.Samples=new LightSample[cells];
            if (visibility) state.Clearance=new Vector3[2*cells];
            DynamicProbeUpdates++;
        }
        return state.Volume;
    }

    // Trace current rigid geometry (including moved instances) and evaluate
    // one diffuse bounce. The strongest shadowed source gets a visibility ray.
    Vector3 ProbeRay(in FrameData frame,Vector3 origin,Vector3 direction,float limit,LightSampling? sky)
    {
        DynamicProbeRays++;
        float distance=limit;
        if (!TraceDiffuse(origin,direction,ref distance,out var normal,out var albedo,out int hit))
            return (sky?.Panorama(direction,MathF.Atan2(frame.Sky.X,frame.Sky.Y)) ??
                Vector3.Lerp(new(.19f,.17f,.16f),new(.58f,.73f,.94f),.5f+.5f*direction.Y))*frame.Sky.Z;
        var item=_items[hit];
        int mask=(item.Owner.Get<MeshRendererComponent>()?.LightingChannels ?? 1)&7;
        Vector3 p=origin+direction*distance+normal*.002f;
        Vector3 sun=new(frame.SunIntensity.X,frame.SunIntensity.Y,frame.SunIntensity.Z);
        Vector3 light=new Vector3(frame.SunColor.X,frame.SunColor.Y,frame.SunColor.Z)*
            (Math.Max(0,Vector3.Dot(normal,sun))*frame.SunIntensity.W/MathF.PI);
        Vector3 blocked=frame.Flags.Y>0 ? light : default;
        Vector3 toward=sun;
        float reach=limit;
        for (int i=0;i<(int)frame.SceneFlags.Y;i++)
        {
            ref readonly var lamp=ref frame.LocalLights[i];
            if (((int)lamp.Filter.X&mask)==0 || lamp.AxisOuter.W==0) continue;
            var lampPos=lamp.PositionRange;
            var offset=new Vector3(lampPos.X,lampPos.Y,lampPos.Z)-p;
            float d2=offset.LengthSquared(), fade=1-d2/(lampPos.W*lampPos.W);
            if (fade<=0 || d2<1e-7f) continue;
            float length=MathF.Sqrt(d2);
            var ray=offset/length;
            var power=lamp.RadianceInner;
            float energy=Math.Max(0,Vector3.Dot(normal,ray))*fade*fade/(MathF.PI*Math.Max(.05f,d2));
            var a=lamp.AxisOuter;
            if (a.W> -1)
            {
                float cosine=-Vector3.Dot(ray,new(a.X,a.Y,a.Z));
                float t=Unit((cosine-a.W)/Math.Max(1e-6f,power.W-a.W));
                energy*=lamp.Shadow.W>0 ? Math.Max(0,cosine) : t*t*(3-2*t);
            }
            var value=new Vector3(power.X,power.Y,power.Z)*energy;
            light+=value;
            if (lamp.Shadow.X>0 && value.LengthSquared()>blocked.LengthSquared())
            {
                blocked=value; toward=ray; reach=length;
            }
        }
        if (blocked.LengthSquared()>1e-8f)
        {
            DynamicProbeShadowRays++;
            if (TraceDiffuse(p,toward,ref reach,out _,out _)) light-=blocked;
        }
        float emission=item.Slot is {Emission:>=0} slot ? slot.Emission : item.Mesh.Source.Material.Emission;
        return Positive(albedo*(light+new Vector3(frame.Sky.W*.12f+emission)));
    }
}
