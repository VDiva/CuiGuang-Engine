using System.Numerics;
using System.Runtime.InteropServices;
using CuiGuang.Core;

namespace CuiGuang.Rendering;

internal sealed partial class WaterPatch
{
    // One source per wet boundary cell. Fit a normal over the local
    // neighbourhood, avoiding the four axis directions of the raster mask.
    readonly record struct Front(int CellIndex, Vector2 Normal, float Facing);
    readonly List<Front> fronts = [];
    internal const int Capacity = 8192;

    [StructLayout(LayoutKind.Sequential)]
    internal struct Spray
    {
        public Vector3 Position;
        public float Radius;
        public Vector3 Velocity;
        public float Age;
        public float Kind, Life, Seed, Opacity;
    }

    Spray[] spray = [];
    int sprayCount;
    internal ReadOnlySpan<Spray> Airborne => spray.AsSpan(0,sprayCount);

    void ClearSpray() => sprayCount = 0;

    void RegisterFront(int i, Vector2 wave)
    {
        int x=i%Size, z=i/Size;
        if (x<7 || z<7 || x>=Size-7 || z>=Size-7) return;
        Vector2 n=default;
        for(int a=-2;a<=2;a++)
        for(int b=-2;b<=2;b++)
            if ((a!=0 || b!=0) && solid[i+a*Size+b]!=0)
                n-=new Vector2(b,a)/(a*a+b*b);
        if (n.LengthSquared()<.01f) return;
        n=Vector2.Normalize(n);
        float facing=-Vector2.Dot(n,wave);
        // The wave spectrum spans both sides of the dominant direction.
        // Leave oblique faces for the instantaneous velocity test below.
        if (facing>-.6f) fronts.Add(new(i,n,facing));
    }

    int Index(Vector2 point)
    {
        var cell=(point-Origin)/Cell;
        int x=(int)MathF.Round(cell.X), z=(int)MathF.Round(cell.Y);
        return (uint)x<Size && (uint)z<Size ? z*Size+x : -1;
    }

    // A fraction of the reflected flow stays on the surface. Give the run-up
    // a finite width on the wet side, stopping before another outcrop.
    void Runup(int i, Vector2 n, float intensity)
    {
        foam[i]=Math.Max(foam[i],intensity);
        speed[i]=Math.Min(2.4f,speed[i]+.24f*intensity);
        int previousCell=i;
        for (int r=1;r<=5;r++)
        {
            int j=i+(int)MathF.Round(n.X*r)+Size*(int)MathF.Round(n.Y*r);
            if (j==previousCell) continue;
            if (solid[j]!=0 || !float.IsFinite(levels[j])) break;
            float spread=intensity*(1-.17f*r);
            foam[j]=Math.Max(foam[j],spread);
            speed[j]=Math.Min(1.9f,speed[j]+.065f*spread);
            previousCell=j;
        }
    }

    // Repeatable per world-space contact and fixed tick, including a camera
    // rebase. No global random state or dependence on mesh iteration order.
    static float Random01(ref uint state)
    {
        state ^= state << 13;
        state ^= state >> 17;
        state ^= state << 5;
        return (state >> 8)*(1f/16777216);
    }

    void StepSpray(in WaterFlow.Volume water, float amplitude, WaterFlowComponent flow, float t,
        WaterPatch? inner, in Matrix4x4 vp)
    {
        var top=obstacles.Top;
        // Return falling droplets to the actual moving surface. Mist loses
        // momentum more rapidly. Coherent jets separate into smaller drops.
        int write=0;
        for (int j=0;j<sprayCount;j++)
        {
            var d=spray[j];
            d.Age+=Step;
            if (d.Age>=d.Life) continue;
            bool mist=d.Kind==2;
            d.Velocity*=mist ? .965f : d.Kind==1 ? .995f : .998f;
            d.Velocity.Y-=(mist ? 1.65f : 9.81f)*Step;
            var p=d.Position+d.Velocity*Step;
            int k=Index(XZ(p));
            if(k<0 || !float.IsFinite(levels[k])) continue;
            if (top[k]>=p.Y)
            {
                // Shed horizontal energy on a second rock. Once a falling
                // drop reaches the stone it can no longer strike the water.
                if (d.Velocity.Y<0 || mist) continue;
                d.Velocity.X*=-.38f; d.Velocity.Z*=-.38f;
                d.Velocity.Y*=.66f;
                p=d.Position+d.Velocity*Step;
                k=Index(XZ(p));
                if (k<0 || top[k]>=p.Y) continue;
            }
            if (d.Velocity.Y<=0 && p.Y<=levels[k]+amplitude+.5f &&
                water.Surface(p,out var surface,out _,out _) &&
                p.Y<=levels[k]+(surface-levels[k])*WaveScale(k,flow.Interaction)+height[k]*flow.Interaction)
            {
                if (!mist && solid[k]==0)
                {
                    float impulse=Math.Min(.35f,-d.Velocity.Y*d.Radius);
                    speed[k]=Math.Max(-1.6f,speed[k]-.60f*impulse);
                    foam[k]=Math.Min(1,foam[k]+2.7f*impulse);
                }
                continue;
            }
            d.Position=p;
            spray[write++]=d;
        }
        sprayCount=write;
        float frequency=MathF.Sqrt(9.81f*MathF.Tau/flow.WaveLength);
        var heading=WaterFlow.WaveDirection(transform,flow.WaveDirection);
        foreach (var front in fronts)
        {
            int i=front.CellIndex;
            var source=Origin+Cell*Position(i);
            var n=front.Normal;
            // Only a rising face carries incident energy into the cliff.
            if (!water.Evaluate(new(source.X,levels[i],source.Y),out float level,out _,out var motion)
                || motion.Y<=0 || level<=levels[i]+amplitude*.055f) continue;
            float rise=motion.Y;
            float inward=-Vector2.Dot(n,XZ(motion))/(amplitude*frequency*.64f);
            float facing=Math.Max(front.Facing,Math.Clamp(inward*1.85f,0,1));
            // On a shoal the wave slows and bends towards the beach. Estimate
            // the change in incidence from the depth one metre offshore.
            // A directly receding wave cannot generate a windward impact.
            int probe=Index(source+n);
            float depth=probe>=0 ? levels[i]-runup!.Bed[probe] : float.PositiveInfinity;
            float shallows=Math.Clamp(1-Math.Max(0,depth)/(.16f*flow.WaveLength),0,1);
            float onshore=Math.Clamp((front.Facing+.48f)*2,0,1);
            facing=Math.Max(facing,.69f*shallows*onshore*Math.Clamp(1+inward*2,0,1));
            if(facing<=.07f) continue;
            // Measure the incident head along the incoming ray. Keep the
            // phase gate dimensionless: shelter reduces the available head
            // once, without also shortening the pulse and cutting its peak.
            var incident=Vector2.Normalize(Vector2.Lerp(-n,heading,Math.Clamp(front.Facing,0,1)));
            int upstream=i-(int)MathF.Round(incident.X*4)-Size*(int)MathF.Round(incident.Y*4);
            float received=WaveScale(upstream,flow.Interaction);
            float crest=(level-levels[i])/amplitude;
            float lift=rise/(amplitude*frequency);
            float pulse=Math.Clamp((crest-.055f)*3,0,1)*Math.Min(1,1.75f*lift);
            rise*=received;
            float local=WaveScale(i,flow.Interaction);
            float uprush=Math.Max(local,received*shallows*onshore);
            level=levels[i]+(level-levels[i])*uprush;
            float floor=Math.Max(levels[i],top[i]);
            if (level<=floor) continue;
            float steep=0;
            for (int r=1;r<=5;r++)
            {
                int sample=i-(int)MathF.Round(n.X*r)-Size*(int)MathF.Round(n.Y*r);
                float y=top[sample]-floor;
                steep=Math.Max(steep,y/(.19f+Cell*(r-.55f)));
            }
            // A beach dissipates a breaker along the sand. A tall abrupt
            // face instead turns the normal component into a vertical jet.
            float wallFactor=Math.Clamp((steep-.17f)*1.45f,0,1);
            float head=amplitude*received*facing*wallFactor;
            if(floor>levels[i]) head*=Math.Clamp((level-floor)/(.18f*amplitude),0,1);
            float force=pulse*head*flow.Breaking;
            if (force<=.006f) continue;
            float intensity=Math.Min(1,force*2.65f);
            Runup(i,n,intensity);
            // Maintain surface history everywhere, but reserve airborne
            // particles for the visible shore. Include a flight margin.
            if (inner!=null)
            {
                if (inner.Coverage(source)>=1) continue;
                var clip=Vector4.Transform(new Vector4(source.X,level,source.Y,1),vp);
                if(clip.W<=0 || Math.Abs(clip.X)>clip.W*1.15f+2 || Math.Abs(clip.Y)>clip.W*1.15f+3) continue;
            }
            uint rng=unchecked((uint)(int)(source.X/Cell)*0x8da6b343u ^
                (uint)(int)(source.Y/Cell)*0xd8163841u ^ (uint)(int)MathF.Round(t/Step)*0xcb1ab31fu) | 1;
            if (sprayCount>=Capacity || Random01(ref rng)>.86f*intensity*flow.Interaction) continue;
            var tangent=new Vector2(n.Y,-n.X);
            var shear=heading-n*Vector2.Dot(n,heading);
            float runupSpeed=MathF.Sqrt(2*9.81f*head*flow.Interaction);
            float jet=Math.Min(8.5f,runupSpeed*(.81f+.63f*Random01(ref rng))+.72f*rise);
            var velocity=jet*(n*(.06f+.23f*Random01(ref rng))+shear*.23f+tangent*((Random01(ref rng)-.5f)*.36f));
            var origin=source+tangent*((Random01(ref rng)-.5f)*Cell)-n*(Cell*.45f);
            float y0=level+Math.Max(0,height[i])*flow.Interaction;
            if (spray.Length==0) spray=new Spray[Capacity];
            // A shared launch vector gives each fragment a common root.
            // Larger sheets, finer drops and aerated mist separate in flight.
            for(int m=0;m<(Outer ? 12 : 20) && sprayCount<Capacity;m++)
            {
                int kind=m<2 ? 2 : m<7 ? 1 : 0;
                float jitter=Random01(ref rng);
                var planar=velocity+jet*(tangent*((jitter-.5f)*.39f)+n*Random01(ref rng)*.19f);
                var point=origin+planar*(.023f*Random01(ref rng));
                float scale=(.48f+.52f*Math.Min(1,jet*.21f))*(Outer ? 1.6f : 1);
                float r=Random01(ref rng);
                float speedY=jet*(kind==2 ? .54f+.5f*r : .47f+Random01(ref rng)*.77f);
                spray[sprayCount++]=new Spray
                {
                    Position=new(point.X,y0,point.Y),
                    Velocity=new(planar.X,speedY,planar.Y),
                    Radius=scale*(kind==2 ? .16f+.19f*r : kind==1 ? .054f+.075f*r : .0025f+.005f*r*r),
                    Life=kind==2 ? .50f+.42f*jitter : 2.6f,
                    Kind=kind, Seed=Random01(ref rng),
                    Opacity=Math.Min(1,.36f+intensity)*flow.Foam*flow.Breaking
                };
            }
        }
    }
}
