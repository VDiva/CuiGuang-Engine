using System.Numerics;
using CuiGuang.Core;

namespace CuiGuang.Rendering;

// A small world-aligned wave tank near the visible water. A renderer owns its
// history, never the mutable scene or the serialized WaterFlowComponent.
internal sealed partial class WaterPatch
{
    internal const int Size = 256;
    internal const float FineCell = .125f;
    internal readonly float Cell;
    bool Outer => Cell > FineCell;
    readonly float laplacian;

    internal WaterPatch(float cell=FineCell)
    {
        Cell=cell;
        // Keep the wave speed in metres/second when the grid spacing changes.
        laplacian=12.15f*(FineCell/cell)*(FineCell/cell);
    }
    const int Count = Size*Size;
    const float Step = 1/60f;
    readonly WaterObstacles obstacles = new();
    float[] levels = [];
    readonly Vector2[] current = new Vector2[Count];
    readonly byte[] solid = new byte[Count];
    readonly byte[] previous = new byte[Count];
    readonly int[] nearest = new int[Count];
    readonly Vector2[] wall = new Vector2[Count];
    readonly Vector2[] transport = new Vector2[Count];
    readonly float[] impact = new float[Count];
    readonly float[] damping = new float[Count];
    readonly float[] height = new float[Count], speed = new float[Count];
    float[] foam = new float[Count], nextFoam = new float[Count];
    internal readonly Vector4[] Samples = new Vector4[Count];
    internal int SampleVersion { get; private set; } = 1;
    internal Vector2 Origin { get; private set; }
    Matrix4x4 transform;
    Mesh? ribbon;
    float time, remainder, tail;
    Vector4 configuration;
    bool initialized;

    static Vector2 XZ(Vector3 p) => new(p.X,p.Z);
    static Vector2 Position(int i) => new(i%Size,i/Size);

    internal bool ContainsWater(in Matrix4x4 world)
    {
        var half=new Vector2(Math.Abs(world.M11)+Math.Abs(world.M31),Math.Abs(world.M13)+Math.Abs(world.M33))*.5f;
        var offset=Vector2.Abs(new Vector2(world.M41,world.M43)-Origin-new Vector2((Size-1)*Cell*.5f));
        var extent=offset+half;
        return Math.Max(extent.X,extent.Y)<(Size-1-32)*Cell*.5f;
    }

    internal float Coverage(Vector2 p)
    {
        var pos=(p-Origin)/Cell;
        var edge=Vector2.Min(pos,new Vector2(Size-1)-pos);
        float u=Math.Clamp((Math.Min(edge.X,edge.Y)-8)/16,0,1);
        return u*u*(3-2*u);
    }

    void ClearWaves()
    {
        ClearSpray();
        fronts.Clear();
        Array.Clear(height); Array.Clear(speed);
        Array.Clear(foam); Array.Clear(nextFoam);
        remainder=tail=0;
    }

    // An integral rebase preserves the world position of the waves. A new
    // strip entering the camera footprint isn't an object falling in.
    static void Shift<T>(T[] a,int dx,int dz,T fill) where T:struct
    {
        int width=Size-Math.Abs(dx), start=Math.Max(0,-dx);
        for(int row=0;row<Size;row++)
        {
            int z=dz>=0 ? row : Size-1-row;
            var dest=a.AsSpan(z*Size,Size);
            if((uint)(z+dz)>=Size) { dest.Fill(fill); continue; }
            a.AsSpan((z+dz)*Size+start+dx,width).CopyTo(dest.Slice(start,width));
            dest[..start].Fill(fill);
            dest[(start+width)..].Fill(fill);
        }
    }

    void SetDomain(GameObject owner, Matrix4x4 world, Mesh? river, Vector2 origin, bool reset)
    {
        int dx=(int)((origin.X-Origin.X)/Cell), dz=(int)((origin.Y-Origin.Y)/Cell);
        if(reset || dx<=-Size || dx>=Size || dz<=-Size || dz>=Size)
        {
            ClearWaves();
            Array.Fill(previous,(byte)2);
        }
        else
        {
            Shift(height,dx,dz,0f); Shift(speed,dx,dz,0f); Shift(foam,dx,dz,0f);
            Array.Clear(nextFoam);
            Shift(previous,dx,dz,(byte)2);
        }
        if (world==transform && river==ribbon && origin==Origin && levels.Length!=0) return;
        (transform,ribbon,Origin)=(world,river,origin);
        levels=new float[Count];
        Array.Fill(levels,float.NaN);
        if (river!=null) { RasterRiver(river); return; }
        if(!Matrix4x4.Invert(owner.World,out var inv)) return;
        var dir=Vector2.Normalize(new(world.M31,world.M33));
        for(int i=0;i<Count;i++)
        {
            var p=Origin+Cell*Position(i);
            var local=Vector3.Transform(new Vector3(p.X,world.M42,p.Y),inv);
            if(MathF.Abs(local.X)>.5f || MathF.Abs(local.Z)>.5f) continue;
            levels[i]=world.M42;
            current[i]=dir;
        }
    }

    // Interpolate ribbons once per rebase. The V derivative follows the actual
    // river around corners, with a different waterline at each grid point.
    void RasterRiver(Mesh mesh)
    {
        static float Cross(Vector2 a,Vector2 b)=>a.X*b.Y-a.Y*b.X;
        var verts=mesh.Vertices;
        var indices=mesh.Indices;
        for(int k=0;k+2<indices.Length;k+=3)
        {
            var a=verts[indices[k]];var b=verts[indices[k+1]];var c=verts[indices[k+2]];
            var p=Vector3.Transform(a.Position,transform);
            var u=Vector3.Transform(b.Position,transform)-p;
            var v=Vector3.Transform(c.Position,transform)-p;
            Vector2 origin=(XZ(p)-Origin)/Cell, du=XZ(u)/Cell,dv=XZ(v)/Cell;
            float det=Cross(du,dv);
            var s=b.UV-a.UV;var t=c.UV-a.UV;
            float uv=Cross(s,t);
            if(Math.Abs(det)<1e-8f || Math.Abs(uv)<1e-10f) continue;
            var dir=Vector2.Normalize((s.X*dv-t.X*du)*Math.Sign(uv));
            var lo=Vector2.Max(Vector2.Zero,origin+Vector2.Min(Vector2.Zero,Vector2.Min(du,dv)));
            var hi=Vector2.Min(new(Size-1),origin+Vector2.Max(Vector2.Zero,Vector2.Max(du,dv)));
            for(int z=(int)lo.Y;z<=hi.Y;z++)
            for(int x=(int)lo.X;x<=hi.X;x++)
            {
                var delta=new Vector2(x,z)-origin;
                float f=Cross(delta,dv)/det,g=Cross(du,delta)/det;
                if(f<-.0001f || g<-.0001f || f+g>1.0001f) continue;
                int i=z*Size+x;
                float y=p.Y+u.Y*f+v.Y*g;
                if(y<=levels[i])continue;
                levels[i]=y; current[i]=dir;
            }
        }
    }

    // Deposit the displaced volume on the wet side of the contact. The
    // leading side pushes water up, the trailing side leaves a trough.
    void Kick(int i,float strength)
    {
        int x=i%Size,z=i/Size;
        if (x<3 || z<3 || x>=Size-3 || z>=Size-3) return;
        for(int j=-2;j<=2;j++)
        for(int k=-2;k<=2;k++)
        {
            int it=i+j*Size+k, d=j*j+k*k;
            if (solid[it]!=0 || d>5 || float.IsNaN(levels[it])) continue;
            float w=1-d*.156f;
            speed[it]=Math.Clamp(speed[it]+strength*w,-1.75f,2.8f);
            foam[it]=Math.Max(foam[it],w*(strength>0 ? .98f : .8f));
        }
    }

    // Sub-cell props can be much narrower than the water grid. Deposit a
    // smooth dipole, pushing the water ahead up and pulling the wake down.
    // Only velocity relative to the water creates drag on the free surface.
    bool FloatWakes(float dt)
    {
        bool active=false;
        foreach (var prop in obstacles.Floaters)
        {
            var motion=prop.Velocity;
            float speedSquared=motion.LengthSquared();
            if (!float.IsFinite(speedSquared) || speedSquared<.0001f) continue;
            var pos=(XZ(prop.Position)-Origin)/Cell;
            float r=Math.Clamp(1+prop.Radius/Cell,1.75f,8);
            if (pos.X<2 || pos.Y<2 || pos.X>Size-3 || pos.Y>Size-3) continue;
            // Scale down the displaced volume of props smaller than one cell.
            float strength=prop.Wake*Math.Min(dt,.1f)*Math.Min(1,prop.Radius/Cell)*4.5f;
            var push=motion/MathF.Sqrt(1+speedSquared);
            for (int z=Math.Max(1,(int)(pos.Y-r));z<=Math.Min(Size-2,pos.Y+r);z++)
            for (int x=Math.Max(1,(int)(pos.X-r));x<=Math.Min(Size-2,pos.X+r);x++)
            {
                int i=z*Size+x;
                if (solid[i]!=0 || float.IsNaN(levels[i])) continue;
                Vector2 d=(new Vector2(x,z)-pos)/r;
                float w=1-d.LengthSquared();
                if (w<=0) continue;
                var impulse=strength*w*w*(3*Vector2.Dot(XZ(push),d)-push.Y);
                speed[i]=Math.Clamp(speed[i]+impulse,-1.75f,2.8f);
                active=true;
            }
        }
        return active;
    }

    void MeasureWalls(float flow,Vector2 wave,float swell)
    {
        fronts.Clear();
        // Two chamfer sweeps propagate nearest boundary coordinates. This
        // supplies a direction and a metric falloff, even at vertical faces.
        void Relax(int i,int j)
        {
            int next=nearest[j], old=nearest[i];
            if(next<0) return;
            if(old<0 || Vector2.DistanceSquared(Position(i),Position(next)) <
                         Vector2.DistanceSquared(Position(i),Position(old))) nearest[i]=next;
        }
        for(int i=0;i<Count;i++)
        {
            nearest[i]=solid[i]!=0 ? i : -1;
            if(i%Size>0)Relax(i,i-1);
            if(i>=Size)Relax(i,i-Size);
        }
        for(int i=Count-1;i>=0;i--)
        {
            if(i%Size<Size-1)Relax(i,i+1);
            if(i<Count-Size)Relax(i,i+Size);
            impact[i]=0;wall[i]=default;transport[i]=default;damping[i]=0;
            if (solid[i]!=0 || float.IsNaN(levels[i])) continue;
            // Edge damping and dry cells only change with a domain or mask update.
            int x=i%Size,z=i/Size;
            int edge=Math.Min(Math.Min(x,Size-1-x),Math.Min(z,Size-1-z));
            damping[i]=Math.Min(1,.85f+.016f*edge);
            var velocity=current[i]*flow;
            int j=nearest[i];
            if(j>=0)
            {
                var delta=Position(i)-Position(j);
                float r=delta.Length();
                if(r<16)
                {
                    var n=delta/r;
                    float fall=Math.Clamp(1-(r-1)*Cell/1.875f,0,1);
                    wall[i]=n*(fall*fall);
                    float approach=Vector2.Dot(velocity,n);
                    // Swell strikes are transient. Only the underlying
                    // current exerts continuous pressure on the boundary.
                    float hit=Math.Max(0,-approach)*.52f;
                    if (swell>0 && r<=1) RegisterFront(i,wave);
                    impact[i]=Math.Min(1.4f,hit)*Math.Max(0,1-(r-1)*Cell*1.76f);
                    velocity-=n*(approach*fall);
                }
            }
            float pixels=velocity.Length()*Step/Cell;
            transport[i]=velocity*(Step/Cell/Math.Max(1,pixels/.94f));
        }
    }

    void Integrate(float seconds, float backwash)
    {
        // Stagger the velocity and displacement steps. c * dt / dx = .45
        // stays below 1/sqrt(2); rigid edges use zero normal flux.
        for(int i=Size+1;i<Count-Size-1;i++)
        {
            int x=i%Size;
            if(solid[i]!=0 || float.IsNaN(levels[i]) || x==0 || x==Size-1) continue;
            float h=height[i];
            float Neighbor(int j)=>solid[j]!=0 || float.IsNaN(levels[j]) ? h : height[j];
            float lap=Neighbor(i-1)+Neighbor(i+1)+Neighbor(i-Size)+Neighbor(i+Size)-4*h;
            float drive=impact[i];
            if(drive>0)
            {
                float phase=seconds*6.2f+.57f*(Origin.X/Cell+x)+.34f*(Origin.Y/Cell+i/Size);
                speed[i]+=.052f*drive*MathF.Sin(phase);
            }
            speed[i]=Math.Clamp(.973f*speed[i]+laplacian*lap-.13f*h,-3,3);
            // Backtrace foam in the deflected local flow, without fetching
            // through a solid diagonal corner.
            var f=transport[i];
            // Once a crest has broken, water draining down the face moves
            // the foam away from the rock against the incident current.
            if (backwash>0 && foam[i]>.03f)
            {
                f+=wall[i]*(backwash*Math.Min(1,foam[i]*2));
                f=Vector2.Clamp(f,new(-.98f),new(.98f));
            }
            int ix=f.X>0?-1:1, iz=f.Y>0?-Size:Size;
            float ax=MathF.Abs(f.X),az=MathF.Abs(f.Y);
            float across=foam[i+ix],along=foam[i+iz];
            float corner=solid[i+ix]==0 && solid[i+iz]==0 ? foam[i+ix+iz] : 0;
            float advected=(foam[i]*(1-ax)+across*ax)*(1-az)+(along*(1-ax)+corner*ax)*az;
            nextFoam[i]=Math.Max(.983f*advected,Math.Min(1,drive*.54f+.25f*Math.Abs(speed[i])));
        }
        // Count is a power of two, exactly divisible by the native SIMD width.
        var lower=new Vector<float>(-.20f);
        var upper=new Vector<float>(.24f);
        for(int i=0;i<Count;i+=Vector<float>.Count)
        {
            var damp=new Vector<float>(damping,i);
            var v=new Vector<float>(speed,i);
            var h=new Vector<float>(height,i)+Step*v;
            (Vector.Min(upper,Vector.Max(lower,h))*damp).CopyTo(height,i);
            (v*damp).CopyTo(speed,i);
            (new Vector<float>(nextFoam,i)*damp).CopyTo(nextFoam,i);
        }
        (foam,nextFoam)=(nextFoam,foam);
    }

    public bool Advance(Scene scene, GameObject owner, WaterFlowComponent flow, RenderFrame frame, WaterPatch? inner=null)
    {
        var world=owner.World;
        var river=flow.FollowRiver ? owner.Meshes[0] : null;
        var forward=new Vector2(-frame.View.M13,-frame.View.M33);
        float radius=Cell*Size/2, snap=radius*.25f;
        var focus=XZ(frame.CameraPosition)+forward*(radius*.5f);
        var center=Origin+new Vector2(radius);
        var origin=initialized && Vector2.DistanceSquared(focus,center)<snap*snap ? Origin :
            new Vector2(MathF.Round(focus.X/snap)*snap-radius,MathF.Round(focus.Y/snap)*snap-radius);
        float dt=frame.Time-time;
        bool reset=!initialized || dt<0 || dt>.5f || world!=transform || river!=ribbon;
        bool rebase=reset || origin!=Origin;
        if(rebase)SetDomain(owner,world,river,origin,reset);
        if(reset)dt=0;
        initialized=true; time=frame.Time;
        float swell=WaterFlow.WaveAmplitude(flow);
        bool occupied=obstacles.Rasterize(scene,owner,Origin,Cell,Size,levels,solid);
        if (swell>0) occupied=SurveyRunup(scene,owner,swell);
        bool waking=dt>0 && FloatWakes(dt);
        // A previously empty tank may have skipped the current/shore pass.
        bool resume=waking && tail<=0 && !occupied;
        if (waking) tail=4;
        bool changed=!previous.AsSpan().SequenceEqual(solid);
        Vector4 config=new(flow.Speed,swell,flow.WaveDirection,flow.WaveLength);
        var heading=WaterFlow.WaveDirection(world,flow.WaveDirection);
        bool invalidate=changed || rebase || config!=configuration || resume;
        UpdateCoast(heading,swell,flow.WaveLength,occupied,invalidate);
        if(invalidate)
        {
            if(dt>0 && changed)
            {
                for(int i=0;i<Count;i++)
                    if(solid[i]!=previous[i] && previous[i]!=2)
                    {
                        Kick(i,solid[i]!=0 ? .64f : -.46f);
                        tail=4;
                    }
            }
            solid.CopyTo(previous,0);
            if (occupied || tail>0)
                MeasureWalls(flow.Speed,heading,swell);
            configuration=config;
        }
        // Retire all residual motion once. A later arrival in the same
        // footprint must not revive a wave left over from an earlier visit.
        if(!occupied && tail<=dt)
        {
            if(tail>0 || changed || rebase)
            {
                ClearWaves();
                Array.Clear(Samples);
                SampleVersion++;
            }
            // A submerged shelf only needs the cached attenuation texture.
            return HasShore;
        }
        tail=Math.Max(0,tail-dt);
        bool breaking=swell>0 && flow.Breaking>0 && flow.Foam>0;
        if (!breaking) ClearSpray();
        var vp=frame.View*frame.Projection;
        remainder+=dt;
        if (!invalidate && remainder<Step-.000001f) return true;
        while(remainder>=Step-.000001f)
        {
            float t=time-remainder+Step;
            if (breaking && (fronts.Count!=0 || sprayCount!=0) &&
                WaterFlow.Volume.TryCreate(owner,flow,t,out var water))
                StepSpray(in water,swell,flow,t,inner,in vp);
            Integrate(t,breaking ? Math.Min(.24f,swell*flow.Breaking*.29f)*(FineCell/Cell) : 0);
            remainder-=Step;
        }
        for(int i=0;i<Count;i++) Samples[i]=new(height[i],Math.Max(foam[i],impact[i]*.4f),wall[i].X,wall[i].Y);
        SampleVersion++;
        return true;
    }
}
