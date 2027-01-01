using System.Numerics;
using System.Runtime.CompilerServices;
using CuiGuang.PlayKit.Effects;

namespace CuiGuang.Core;

public sealed partial class SceneParticles
{
    internal static bool KeepAtQuality(FxQuality quality,FxOutput output,int id)
    {
        if(quality<output.MinQuality)return false;
        // Stable particle ids avoid random sparkling as quality changes.
        if(id==0 || output.Style is FxStyle.Beam or FxStyle.Screen or FxStyle.Decal)return true;
        return quality switch { FxQuality.Low => (id&3)==0, FxQuality.Medium => (id&1)==0, _=>true };
    }

    static GameObject? Find(Scene? scene,string name)
    {
        if(scene==null || name.Length==0)return null;
        foreach(var obj in scene.Objects)
            if(obj.Name==name && obj.ActiveInHierarchy)return obj;
        return null;
    }

    static Matrix4x4 AnchorWorld(FxEmitter emitter,Scene? scene,GameObject? owner,Matrix4x4 root)
    {
        var source=Find(scene,emitter.Anchor);
        if(emitter.Bone.Length>0)
            for(var obj=source??owner;obj!=null;obj=obj.Parent)
                if(obj.Get<AnimatorComponent>() is {} rig && rig.TryGetBoneWorldMatrix(emitter.Bone,out var pose))
                    return pose;
        return source?.World ?? root;
    }

    // Sample the environmental velocity at birth. Convert it back to the
    // emitter frame so rotation and nonuniform scale do not distort the flow.
    static FxParticle EnvironmentVelocity(FxParticle p,Matrix4x4 world,Scene? scene,float birth)
    {
        var motion=p.Motion;
        if(scene==null || motion.WindInfluence==0 && motion.CurrentInfluence==0 ||
            !Matrix4x4.Invert(world,out var inverse))return p;
        var origin=Vector3.Transform(p.Origin,world);
        Vector3 velocity=default;
        if(motion.WindInfluence>0)
        {
            foreach(var owner in scene.Objects)
            {
                if(!owner.ActiveInHierarchy || owner.Get<WindZoneComponent>() is not {Enabled:true} zone)continue;
                float weight=zone.Radius>0?1-Vector3.Distance(origin,owner.WorldPosition)/zone.Radius:1;
                if(weight<=0)continue;
                var axis=Vector3.TransformNormal(Vector3.UnitX,owner.World);
                if(axis.LengthSquared()<1e-10f)continue;
                float phase=birth*zone.Speed+origin.X*.7f+origin.Z*1.3f;
                float speed=zone.Strength*(1+zone.Turbulence*MathF.Sin(phase));
                velocity+=Vector3.Normalize(axis)*(weight*speed*motion.WindInfluence);
            }
        }
        if(motion.CurrentInfluence>0 && WaterFlow.TrySample(scene,origin,birth,out var water))
            velocity+=water.Velocity*motion.CurrentInfluence;
        return p with {Velocity=p.Velocity+Vector3.TransformNormal(velocity,inverse)};
    }

    // Terrain images are decoded once by the renderer. Reuse its red-channel
    // heights without performing image I/O or touching D3D on the simulation thread.
    sealed class HeightSource { public volatile TextureMap? Image; }
    static readonly ConditionalWeakTable<TerrainRendererComponent,HeightSource> heights = new();
    internal static void TerrainHeightSource(TerrainRendererComponent terrain,TextureMap? texture)
        =>heights.GetOrCreateValue(terrain).Image=texture;

    static Scene CollisionScene(Scene source,GameObject? owner,int mask)
    {
        var query=new Scene();
        foreach(var obj in source.Objects)
            if(obj!=owner && (mask&(1<<obj.Layer))!=0 && obj.ActiveInHierarchy &&
                (obj.Meshes.Count>0 || obj.Get<ColliderComponent>()!=null ||
                obj.Get<TerrainRendererComponent>() is {Enabled:true})) query.Objects.Add(obj);
        return query;
    }

    static bool TerrainHit(GameObject owner,TerrainRendererComponent terrain,Vector3 a,Vector3 b,
        out Vector3 point,out Vector3 normal)
    {
        point=normal=default;
        if(!(terrain.Width>0 && terrain.Depth>0) || !Matrix4x4.Invert(owner.World,out var inverse))return false;
        var p=Vector3.Transform(a,inverse); var q=Vector3.Transform(b,inverse);
        heights.TryGetValue(terrain,out var cache);
        var image=cache?.Image;
        if(image==null && !string.IsNullOrWhiteSpace(terrain.HeightMap))return false;
        float H(float x,float z)
        {
            if(image==null)return 0;
            float u=Math.Clamp(x/terrain.Width+.5f,0,1)*(image.Width-1);
            float v=Math.Clamp(z/terrain.Depth+.5f,0,1)*(image.Height-1);
            int i=(int)u,j=(int)v;
            int l=4*(j*image.Width+i)+2,r=i+1<image.Width?l+4:l;
            int dy=j+1<image.Height?4*image.Width:0;
            var data=image.Bgra;
            return terrain.Height*float.Lerp(float.Lerp(data[l],data[r],u-i),
                float.Lerp(data[l+dy],data[r+dy],u-i),v-j)/255;
        }
        float last=p.Y-H(p.X,p.Z);
        int samples=image==null ? 1 : 8;
        for(int i=1;i<=samples;i++)
        {
            float t=(float)i/samples;
            var end=Vector3.Lerp(p,q,t);
            float next=end.Y-H(end.X,end.Z);
            if(last>0 && next<=0)
            {
                float low=t-1f/samples,high=t;
                for(int j=0;j<10;j++)
                {
                    float mid=(low+high)*.5f;
                    var pos=Vector3.Lerp(p,q,mid);
                    if(pos.Y>H(pos.X,pos.Z))low=mid;else high=mid;
                }
                var hit=Vector3.Lerp(p,q,high);
                if(Math.Abs(hit.X)>terrain.Width*.5f || Math.Abs(hit.Z)>terrain.Depth*.5f)return false;
                point=Vector3.Lerp(a,b,high);
                var n=new Vector3(H(hit.X-.01f,hit.Z)-H(hit.X+.01f,hit.Z),.02f,
                    H(hit.X,hit.Z-.01f)-H(hit.X,hit.Z+.01f));
                normal=Vector3.Normalize(Vector3.TransformNormal(n,Matrix4x4.Transpose(inverse)));
                return true;
            }
            last=next;
        }
        return false;
    }

    static bool Trace(Scene surfaces,int mask, Vector3 a,Vector3 b,out Vector3 point,out Vector3 normal)
    {
        point=normal=default;
        Vector3 dir=b-a;
        float length=dir.Length();
        if(!(length>1e-6f))return false;
        bool found=Physics.Raycast(surfaces,a,dir,out var wall,length,mask,false);
        if(found){point=wall.Point;normal=wall.Normal;length=wall.Distance;}
        if(World.TryPick(surfaces,a,dir,out var hit,.0001f,length) && (mask&(1<<hit.Object.Layer))!=0)
        {
            found=true;point=hit.Position;normal=hit.Normal;length=hit.Distance;
        }
        foreach(var obj in surfaces.Objects)
            if((mask&(1<<obj.Layer))!=0 && obj.Get<TerrainRendererComponent>() is {Enabled:true} terrain &&
                TerrainHit(obj,terrain,a,b,out var pos,out var n) && Vector3.DistanceSquared(a,pos)<=length*length)
            {
                found=true;point=pos;normal=n;length=Vector3.Distance(a,pos);
            }
        return found;
    }

    readonly record struct Contact(float Age,Vector3 Point,Vector3 Normal,Vector3 Incoming);
    static bool FirstContact(FxParticle p,Matrix4x4 world,Scene surfaces,float age,out Contact contact)
    {
        contact=default;
        if(age<=0 || surfaces.Objects.Count==0)return false;
        // Anchor intervals to birth, not the requested time. Frame skips and
        // backward scrubbing therefore replay the same sequence of contacts.
        float step=Math.Max(1f/30,p.Lifetime/120);
        Vector3 At(float t)=>Vector3.Transform(p.Position(p.Age-t),world);
        var a=At(0);
        for(float time=0;time<age;time+=step)
        {
            float end=Math.Min(age,time+step);
            var b=At(end);
            if(Trace(surfaces,p.Motion.CollisionMask,a,b,out var hit,out var n))
            {
                float ratio=Math.Clamp(Vector3.Distance(a,hit)/Vector3.Distance(a,b),0,1);
                float when=float.Lerp(time,end,ratio);
                float before=Math.Max(0,when-.001f),after=Math.Min(p.Lifetime,when+.001f);
                contact=new(when,hit,n,(At(after)-At(before))/(after-before));
                return true;
            }
            a=b;
        }
        return false;
    }

    static Vector3 TraceResponse(FxParticle p, Matrix4x4 world,Scene surfaces,Contact hit,float age,
        ref Vector3 velocity)
    {
        var m=p.Motion;
        var force=Vector3.TransformNormal(new Vector3(m.Wind,m.Gravity,0),world);
        var position=hit.Point;
        for(int count=0;;count++)
        {
            var normal=hit.Normal;
            position=hit.Point+.001f*normal;
            if(m.Collision==FxCollision.Stick || count>=m.MaxContacts)
            {
                velocity=default;
                return position;
            }
            float normalSpeed=Vector3.Dot(hit.Incoming,normal);
            var tangent=hit.Incoming-normal*normalSpeed;
            bool slide=m.Collision==FxCollision.Slide || Math.Abs(normalSpeed)*m.Bounce<.05f;
            velocity=tangent*(1-m.Friction)+(slide?default:normal*(Math.Abs(normalSpeed)*m.Bounce));
            var accel=slide?force-normal*Math.Min(0,Vector3.Dot(force,normal)):force;
            float drag=m.Drag+(slide?m.Friction*4:0);
            float t=hit.Age;
            if(t>=age)return position;
            while(t<age)
            {
                float dt=Math.Min(age-t,Math.Max(1f/30,p.Lifetime/120));
                // Closed form damped ballistic motion between contacts.
                float decay=drag<.001f?1:MathF.Exp(-drag*dt);
                float travel=drag<.001f?dt:(1-decay)/drag;
                float inertia=drag<.001f?.5f*dt*dt:(dt-travel)/drag;
                var target=position+velocity*travel+accel*inertia;
                if(Trace(surfaces,m.CollisionMask,position,target,out var next,out var n))
                {
                    float f=Math.Clamp(Vector3.Distance(position,next)/Vector3.Distance(position,target),0,1);
                    hit=new(t+dt*f,next,n,Vector3.Lerp(velocity,velocity*decay+accel*travel,f));
                    break;
                }
                velocity=velocity*decay+accel*travel;
                position=target;
                if(dt>=age-t)return position;
                t+=dt;
                if(t>=age)return position;
            }
        }
    }

    static bool ResolveCollision(FxParticle p, Matrix4x4 world, Scene surfaces,
        ref Vector3 position, ref Vector3 planeX,ref Vector3 planeZ,ref Vector3 velocity,ref Vector3? tail)
    {
        var m=p.Motion;
        if(m.Collision!=FxCollision.None && FirstContact(p,world,surfaces,p.Age,out var contact))
        {
            if(m.Collision==FxCollision.Kill)return false;
            position=TraceResponse(p,world,surfaces,contact,p.Age,ref velocity);
            if(p.Output.Style is FxStyle.Streak or FxStyle.Lightning && p.Age-p.Output.Tail>=contact.Age)
            {
                Vector3 previousSpeed=default;
                tail=TraceResponse(p,world,surfaces,contact,p.Age-p.Output.Tail,ref previousSpeed);
            }
        }
        if(p.Output.Style==FxStyle.Decal && p.Output.ProjectDistance>0)
        {
            if(!Trace(surfaces,m.CollisionMask,position+Vector3.UnitY*.01f,
                position-Vector3.UnitY*p.Output.ProjectDistance,out var hit,out var n))return false;
            position=hit+n*.002f;
            var tilt=Vector3.Cross(n,Math.Abs(n.Z)<.99f?Vector3.UnitZ:Vector3.UnitX);
            planeX=Vector3.Normalize(tilt);
            planeZ=Vector3.Cross(planeX,n);
        }
        return true;
    }

    // A bounded spatial hash avoids testing all pairs. Apply pressure and
    // cohesion simultaneously so iteration order cannot bias the positions.
    readonly Dictionary<(int X,int Y,int Z),int> cells=[];
    int[] nextNeighbour=[];
    Vector3[] correction=[];
    // The workshop has no world transform. Share the actual neighbourhood pass
    // and attach its offsets to local samples without evaluating the graph twice.
    internal void CorrectLocalPreview(IList<FxParticle> samples,FxStats? stats=null)
    {
        particles.Clear();
        for(int index=0;index<samples.Count;)
        {
            var sample=samples[index];
            int start=index++;
            while(index<samples.Count && samples[index].Layer==sample.Layer)index++;
            if(index-start<2 || sample.Motion.Interaction==FxInteraction.None && sample.Output.Style!=FxStyle.Fluid)continue;
            long begin=System.Diagnostics.Stopwatch.GetTimestamp();
            for(int i=start;i<index;i++)
            {
                var p=samples[i];
                particles.Add(new(p.Position(),p.Velocity,p.Age,p.Lifetime,p.Radius,""){Output=p.Output});
            }
            Interact(0,index-start,sample.Motion);
            for(int i=start;i<index;i++) samples[i]=samples[i] with {LocalCorrection=correction[i-start]};
            particles.Clear();
            if(stats!=null)stats.Milliseconds[sample.Layer]+=System.Diagnostics.Stopwatch.GetElapsedTime(begin).TotalMilliseconds;
        }
    }
    void Interact(int start,int count,FxMotion motion)
    {
        var mode=motion.Interaction;
        if(mode==FxInteraction.None && particles[start].Output?.Style==FxStyle.Fluid)mode=FxInteraction.Fluid;
        if(mode==FxInteraction.None)return;
        if(nextNeighbour.Length<count){nextNeighbour=new int[count];correction=new Vector3[count];}
        cells.Clear();
        float radius=motion.NeighbourRadius;
        (int X,int Y,int Z) Cell(Vector3 p)=>((int)MathF.Floor(p.X/radius),(int)MathF.Floor(p.Y/radius),(int)MathF.Floor(p.Z/radius));
        for(int i=0;i<count;i++)
        {
            var key=Cell(particles[start+i].Position);
            nextNeighbour[i]=cells.GetValueOrDefault(key,-1);
            cells[key]=i;
        }
        for(int i=0;i<count;i++)
        {
            var p=particles[start+i];var at=Cell(p.Position);
            int neighbours=0;
            Vector3 delta=default;
            for(int z=-1;z<=1 && neighbours<48;z++)
            for(int y=-1;y<=1 && neighbours<48;y++)
            for(int x=-1;x<=1 && neighbours<48;x++)
            {
                int j=cells.GetValueOrDefault((at.X+x,at.Y+y,at.Z+z),-1);
                for(;j>=0 && neighbours<48;j=nextNeighbour[j])
                {
                    if(i==j)continue;
                    var other=particles[start+j];
                    var d=other.Position-p.Position;
                    float length=d.Length();
                    if(length>=radius)continue;
                    var dir=length>1e-6f ? d/length :
                        new Vector3(MathF.Cos(i*2.4f),0,MathF.Sin(i*2.4f));
                    float weight=1-length/radius;
                    delta+=mode switch
                    {
                        FxInteraction.Attract=>d*weight,
                        FxInteraction.Repel=>-dir*weight*radius,
                        FxInteraction.Flock=>(d*.5f+(other.Speed-p.Speed)*.15f-dir*weight*weight*radius)*weight,
                        _=>(dir*(length-.55f*radius)+(other.Speed-p.Speed)*(.15f*motion.Viscosity))*weight
                    };
                    neighbours++;
                }
            }
            correction[i]=delta*(Math.Min(p.Age,.5f)*motion.InteractionStrength/Math.Max(1,neighbours));
        }
        for(int i=0;i<count;i++)
        {
            var p=particles[start+i];
            var tail=p.Output?.Style==FxStyle.Ribbon && i>0 ? particles[start+i-1].Position : p.Tail;
            particles[start+i]=p with {Position=p.Position+correction[i],Tail=tail};
        }
    }
}
