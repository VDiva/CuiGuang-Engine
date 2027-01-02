using System.Numerics;
using System.Runtime.InteropServices;

namespace CuiGuang.Core;

internal sealed class FabricBody
{
    readonly FabricComponent settings;
    readonly GameObject owner;
    readonly FabricTopology topology;
    readonly FabricSurface[] surfaces;
    readonly (int Slot,int Columns,int Rows,int Segments,string Follow,Vector3[] Controls) config;
    readonly Vector3[] last, velocity, target, start, localDelta;
    Vector3[]? published;
    readonly float[] mass, restLength, lambda;
    readonly float[] freedom, load, airResponse, drag, travel, bendGain;
    FabricBending? hinges;
    FabricPressure? air;
    int[]? cells;
    readonly int[] next;
    readonly List<FabricCollider> nearby = [];
    public readonly Vector3[] Points;
    bool initialized;
    Matrix4x4 restTransform;

    static (int,int,int,int,string,Vector3[]) Config(FabricComponent f) =>
        (f.MeshIndex, (f as ClothComponent)?.Columns ?? 0, (f as ClothComponent)?.Rows ?? 0,
            (f as StrandComponent)?.Segments ?? 0, f.FollowMeshes, f.ControlPoints);

    public FabricBody(GameObject owner,FabricComponent settings)
    {
        this.owner=owner;
        this.settings=settings;
        config=Config(settings);
        var source=Source(settings.MeshIndex);
        topology=new FabricTopology(source,settings);
        var binder=new FabricBinder(topology);
        var meshes=new List<FabricSurface> { new(settings.MeshIndex,source,binder,topology) };
        foreach (var token in (settings.FollowMeshes ?? "").Split(',',StringSplitOptions.RemoveEmptyEntries))
        {
            if (!int.TryParse(token,out int slot) || meshes.Any(m=>m.Slot==slot))
                throw new InvalidDataException("FollowMeshes requires unique mesh indices.");
            meshes.Add(new(slot,Source(slot),binder,topology));
        }
        surfaces=meshes.ToArray();
        int count=topology.Rest.Length;
        Points=new Vector3[count];
        last=new Vector3[count];
        velocity=new Vector3[count];
        target=new Vector3[count];
        start=new Vector3[count];
        localDelta=new Vector3[count];
        mass=new float[count];
        freedom=new float[count];load=new float[count];airResponse=new float[count];
        drag=new float[count];travel=new float[count];bendGain=new float[topology.Links.Count];
        next=new int[count];
        restLength=new float[topology.Links.Count];
        lambda=new float[restLength.Length];
    }

    Mesh Source(int slot)
    {
        if ((uint)slot>=owner.Meshes.Count) throw new InvalidDataException("Missing fabric mesh.");
        var mesh=owner.Meshes[slot];
        mesh=mesh.RestMesh ?? mesh;
        if (mesh.Pose!=null || mesh.VertexCount==0 || mesh.Indices.Length<3 || mesh.Indices.Length%3!=0 ||
            mesh.Indices.Any(i=>(uint)i>=mesh.VertexCount) ||
            mesh.Vertices.Any(v=>!float.IsFinite(v.Position.LengthSquared())))
            throw new InvalidDataException("Use a non-skinned triangle mesh for fabric.");
        return mesh;
    }

    public bool Matches(GameObject obj)
    {
        if (obj!=owner || config!=Config(settings)) return false;
        foreach (var surface in surfaces)
            if (surface.Slot>=owner.Meshes.Count || owner.Meshes[surface.Slot]!=surface.Current) return false;
        return true;
    }

    public bool Claim(HashSet<(GameObject Owner,int Slot)> claimed)
    {
        foreach (var s in surfaces)
            if (claimed.Contains((owner,s.Slot))) return false;
        foreach (var s in surfaces) claimed.Add((owner,s.Slot));
        return true;
    }

    public void Restore()
    {
        foreach (var s in surfaces)
            if (s.Slot<owner.Meshes.Count && owner.Meshes[s.Slot]==s.Current)
                owner.Meshes[s.Slot]=s.Source;
        if (settings.Body==this) settings.Body=null;
    }

    void Anchor(Scene scene,int i,string? name,Vector3 offset)
    {
        if (string.IsNullOrEmpty(name)) return;
        GameObject? match=null;
        foreach (var obj in scene.Objects)
        {
            if (obj.Name!=name || !obj.ActiveInHierarchy) continue;
            if (match!=null) { match=null; break; }
            match=obj;
        }
        mass[i]=0;
        if (match!=null && float.IsFinite(offset.LengthSquared()))
            target[i]=Vector3.Transform(offset,match.World);
        else settings.SimulationError="Missing or ambiguous strand anchor: "+name;
    }

    static float Limit(float value,float min=0,float max=1) =>
        float.IsFinite(value) ? Math.Clamp(value,min,max) : min;

    void Prepare(Scene scene,FabricSimulation world,Matrix4x4 transform)
    {
        Vector3 min=new(float.MaxValue),max=new(float.MinValue);
        var pins=settings.PinWeights;
        var cloth=settings as ClothComponent;
        var zones=cloth?.Weights;
        for (int i=0;i<Points.Length;i++)
        {
            float pin=settings switch
            {
                ClothComponent {PinTop:true} when topology.Top[i]=>1,
                StrandComponent strand when (i==0 && strand.PinStart) || (i==Points.Length-1 && strand.PinEnd)=>1,
                _=>0
            };
            if (pins!=null && i<pins.Length) pin=Limit(pins[i]);
            load[i]=zones?.Sample(ClothMap.Mass,i)??1;
            drag[i]=zones?.Sample(ClothMap.Damping,i)??1;
            airResponse[i]=zones?.Sample(ClothMap.Wind,i)??1;
            travel[i]=zones?.Sample(ClothMap.Distance,i)??-1;
            freedom[i]=travel[i]==0?0:1-pin;
            mass[i]=freedom[i]/load[i];
            start[i]=target[i];
            target[i]=Vector3.Transform(topology.Rest[i],transform);
            var p=initialized ? Points[i] : target[i];
            min=Vector3.Min(min,Vector3.Min(p,target[i]));
            max=Vector3.Max(max,Vector3.Max(p,target[i]));
        }
        if(cloth!=null)
        {
            for(int k=0;k<bendGain.Length;k++){
                var e=topology.Links[k];
                if(e.Type==FabricTopology.Kind.Bend)
                    bendGain[k]=cloth.BendFactor(e.A,e.B);
            }
        }
        if (settings is StrandComponent chain)
        {
            Anchor(scene,0,chain.StartAnchor,chain.StartOffset);
            Anchor(scene,Points.Length-1,chain.EndAnchor,chain.EndOffset);
        }
        if (!initialized)
        {
            target.CopyTo(start,0);
            target.CopyTo(Points,0);
            initialized=true;
        }
        if (settings is ClothComponent { DihedralStiffness: >0 })
            (hinges??=new(topology)).Prepare(target);
        if (transform!=restTransform)
        {
            restTransform=transform;
            var links=CollectionsMarshal.AsSpan(topology.Links);
            for (int j=0;j<links.Length;j++)
            {
                var edge=links[j];
                var span=topology.Rest[edge.A]-topology.Rest[edge.B];
                restLength[j]=Vector3.TransformNormal(span,transform).Length();
            }
        }
        nearby.Clear();
        if (!settings.Collision) return;
        var margin=new Vector3(.5f+Limit(settings.Thickness,0,1));
        foreach (var c in world.Obstacles)
            if (c.Owner!=owner && scene.WaterLayersInteract(owner.Layer,c.Owner.Layer) &&
                c.Overlaps(min-margin,max+margin)) nearby.Add(c);
    }

    public void Step(Scene scene,FabricSimulation world,float dt,float now)
    {
        var transform=owner.World;
        if (!Matrix4x4.Invert(transform,out var inverse))
        {
            settings.SimulationError="Cannot simulate a mesh with zero scale.";
            return;
        }
        Prepare(scene,world,transform);
        int steps=Math.Clamp((int)MathF.Ceiling(dt*120),1,12);
        float h=dt/steps;
        for (int i=0;i<steps;i++)
            Integrate(scene,world,h,now-(steps-i-1)*h,(i+1)/(float)steps);
        for (int i=0;i<Points.Length;i++)
        {
            localDelta[i]=Vector3.Transform(Points[i],inverse)-topology.Rest[i];
            if (localDelta[i].LengthSquared()<1e-12f) localDelta[i]=default;
        }
        if (published != null && published.AsSpan().SequenceEqual(localDelta)) return;
        published = [..localDelta];
        foreach (var surface in surfaces)
            owner.Meshes[surface.Slot]=surface.Update(published);
    }

    void Integrate(Scene scene,FabricSimulation world,float h,float time,float phase)
    {
        float gravity=Limit(settings.Gravity,-100,100);
        float damping=MathF.Exp(-Limit(settings.Damping,0,100)*h);
        float windScale=Limit(settings.WindInfluence,0,100);
        float waterScale=Limit(settings.WaterInfluence,0,10);
        float radius=Limit(settings.Thickness,.0001f,1);
        var cloth=settings as ClothComponent;
        float pressure=Limit(cloth?.AerodynamicResponse??0);
        bool surfaceWind=pressure>0 && windScale>0 && h>0;
        if (surfaceWind)
            (air??=new(Points.Length)).Sample(topology,Points,velocity,world,time,Limit(cloth!.TangentialDrag));
        for (int i=0;i<Points.Length;i++)
        {
            var p=last[i]=Points[i];
            var anchor=Vector3.Lerp(start[i],target[i],phase);
            if (mass[i]==0) { Points[i]=anchor; continue; }
            if (h==0) continue;
            // Wind is an air velocity, not a translation of the complete mesh.
            var force=-Vector3.UnitY*gravity;
            if (surfaceWind)
            {
                var acceleration=air!.Acceleration(i,windScale*airResponse[i],pressure,h,velocity[i]);
                force+=acceleration/load[i];
                if (world.Air is { FabricFeedback: >0 } region)
                    region.Exchange.React(p,-acceleration*h,air.PointArea(i));
            }
            else if (windScale>0)
            {
                var wind=WindAt(world,p,time);
                if (wind!=Vector3.Zero)
                {
                    var relative=wind-velocity[i];
                    force+=relative*Math.Min(1/h,windScale*airResponse[i]*Math.Min(10,relative.Length())/load[i]);
                }
            }
            if (waterScale>0)
            {
                WaterSample sample=default;
                WaterFlowComponent? flow=null;
                foreach (var water in world.Water)
                {
                    if (!scene.WaterLayersInteract(owner.Layer,water.Owner.Layer) ||
                        !water.Intersect(p,radius,out var hit) || flow!=null && sample.SurfaceY>=hit.SurfaceY) continue;
                    flow=water.Flow;
                    sample=hit;
                }
                if (flow!=null)
                {
                    float immersion=Limit((sample.SurfaceY-p.Y+radius)/(2*radius))*waterScale;
                    force+=Vector3.UnitY*(gravity*flow.Buoyancy*immersion);
                    force+=(sample.Velocity-velocity[i])*Math.Min(1/h,flow.Drag*immersion);
                }
            }
            var attenuation=drag[i]==1?damping:MathF.Exp(-Limit(settings.Damping,0,100)*drag[i]*h);
            var predicted=p+h*attenuation*(velocity[i]+h*force);
            Points[i]=freedom[i]<1 ? Vector3.Lerp(predicted,anchor,1-MathF.Pow(freedom[i],120*h)) : predicted;
        }
        if (h<=0) return;
        if (cloth is {DihedralStiffness: >0})
            hinges!.Solve(Points,mass,Limit(cloth.DihedralStiffness),h,cloth);

        // XPBD: accumulate one multiplier per constraint during the substep.
        float Alpha(float stiffness)
        {
            float k=Limit(stiffness);
            return k==0 ? float.PositiveInfinity : (1-k)*1e-4f/(k*h*h);
        }
        float stretch=Alpha(settings.StretchStiffness), bend=Alpha(settings.BendStiffness);
        float shear=Alpha(cloth?.ShearStiffness ?? 0);
        int count=Math.Clamp(settings.Iterations,1,24);
        var links=CollectionsMarshal.AsSpan(topology.Links);
        Array.Clear(lambda);
        for (int iteration=0;iteration<count;iteration++)
        {
            // Alternate sweep direction to avoid pulling the whole drape to one side.
            for (int k=0;k<links.Length;k++)
            {
                int j=(iteration&1)==0 ? k : links.Length-1-k;
                var edge=links[j];
                float alpha=edge.Type switch
                {
                    FabricTopology.Kind.Stretch=>stretch,
                    FabricTopology.Kind.Shear=>shear,
                    _=>cloth==null||bendGain[j]==1 ? bend: Alpha(settings.BendStiffness*bendGain[j])
                };
                int a=edge.A,b=edge.B;
                float weight=mass[a]+mass[b];
                if (weight<=0 || !float.IsFinite(alpha)) continue;
                var span=Points[b]-Points[a];
                float length=span.Length();
                if (length<1e-7f) continue;
                float delta=(restLength[j]-length-alpha*lambda[j])/(weight+alpha);
                lambda[j]+=delta;
                var push=span*(delta/length);
                Points[a]-=mass[a]*push;
                Points[b]+=mass[b]*push;
            }
            if (settings.SelfCollision && iteration==count-1) Separate(radius*2);
            // Limit motion relative to the moving attachment. Contacts take priority.
            if(cloth?.Weights!=null)
                for(int i=0;i<Points.Length;i++){
                    float reach=travel[i];
                    if(reach<0 || mass[i]==0)continue;
                    var anchor=Vector3.Lerp(start[i],target[i],phase);
                    var d=Points[i]-anchor;
                    if(d.LengthSquared()>reach*reach) Points[i]=anchor+d*(reach/d.Length());
                }
            foreach (var collider in nearby)
            {
                bool sweep=settings.SweepBoxes && collider.Shape==CollisionShape.Box;
                // Short segments cannot cross the nearest-face plane of a thin wall.
                float minStep=radius+Math.Min(collider.Half.X,Math.Min(collider.Half.Y,collider.Half.Z));
                for (int i=0;i<Points.Length;i++)
                {
                    if (mass[i]<=0) continue;
                    if (sweep && Vector3.DistanceSquared(last[i],Points[i])>=minStep*minStep)
                        collider.SweepBox(last[i],ref Points[i],radius);
                    collider.Project(ref Points[i],radius);
                }
            }
        }
        for (int i=0;i<Points.Length;i++)
        {
            if (!float.IsFinite(Points[i].LengthSquared())) Points[i]=target[i];
            var speed=(Points[i]-last[i])/h;
            float squared=speed.LengthSquared();
            velocity[i]=squared>2500 ? speed*(50/MathF.Sqrt(squared)) : speed;
        }
    }

    static Vector3 WindAt(FabricSimulation world,Vector3 p,float time)
    {
        if (world.Air!=null && world.Air.TryGetVelocity(p,out var velocity)) return velocity;
        Vector3 wind=default;
        foreach (var zone in world.Winds)
            wind+=WindField.Evaluate(p,time,zone.Center,zone.Axis,zone.Zone);
        return wind;
    }

    // A triangle receives pressure on either side. Weight its force by current
    // area and divide by the area represented by each point to avoid a change
    // of wind strength when tessellation or triangle winding changes.
    sealed class FabricPressure(int count)
    {
        readonly Vector3[] relative=new Vector3[count], force=new Vector3[count];
        readonly float[] area=new float[count];
        public float PointArea(int i) => area[i]/6; // half cross-product magnitude, shared by 3 corners
        public void Sample(FabricTopology topology,Vector3[] p,Vector3[] speed,FabricSimulation world,
                           float time,float drag)
        {
            Array.Clear(force);
            Array.Clear(area);
            for (int i=0;i<p.Length;i++) relative[i]=WindAt(world,p[i],time)-speed[i];
            foreach (var (a,b,c) in topology.Faces)
            {
                var cross=Vector3.Cross(p[b]-p[a],p[c]-p[a]);
                float size=cross.Length();
                if (!(size>1e-10f)) continue;
                var v=(relative[a]+relative[b]+relative[c])*(1f/3);
                float normal=Vector3.Dot(v,cross)/size;
                var tangent=v-cross*(normal/size);
                var load=cross*(normal*Math.Min(10,MathF.Abs(normal)))+
                         tangent*(size*drag*Math.Min(10,tangent.Length()));
                force[a]+=load; force[b]+=load; force[c]+=load;
                area[a]+=size; area[b]+=size; area[c]+=size;
            }
        }

        public Vector3 Acceleration(int i,float scale,float blend,float h,Vector3 speed)
        {
            var v=relative[i];
            float length=v.Length();
            if (!(length>1e-7f)) return default;
            var legacy=v == -speed ? default : v*Math.Min(1/h,scale*Math.Min(10,length));
            var pressure=area[i]>0 ? force[i]*(scale/area[i]) : default;
            // Limit one step to the local relative speed, even in a narrow gust.
            float max=length/h;
            if (pressure.LengthSquared()>max*max) pressure*=max/pressure.Length();
            return Vector3.Lerp(legacy,pressure,blend);
        }
    }

    // A cell spans two contact distances. Only its nearer neighbour on
    // each axis can contain a contact, giving 8 bucket probes instead of 27.
    // Wrap the grid to bound storage. Exact distances reject remote aliases.
    void Separate(float spacing)
    {
        int side=Points.Length<=128 ? 8 : Points.Length<=1024 ? 16 : 32;
        int mask=side-1;
        var heads=cells??=new int[side*side*side];
        Array.Fill(heads,-1);
        float limit=spacing*spacing;
        for (int i=0;i<Points.Length;i++)
        {
            var p=Points[i]/(2*spacing);
            int x=(int)MathF.Floor(p.X), y=(int)MathF.Floor(p.Y), z=(int)MathF.Floor(p.Z);
            int ax=p.X-x<.5f ? -1 : 1, ay=p.Y-y<.5f ? -1 : 1, az=p.Z-z<.5f ? -1 : 1;
            for (int k=0;k<8;k++)
            {
                int xx=(k&1)==0 ? x : x+ax;
                int yy=(k&2)==0 ? y : y+ay;
                int zz=(k&4)==0 ? z : z+az;
                int bin=(xx&mask)+side*((yy&mask)+side*(zz&mask));
                for (int j=heads[bin];j>=0;j=next[j])
                {
                    float weight=mass[i]+mass[j];
                    var delta=Points[i]-Points[j];
                    float d=delta.LengthSquared();
                    if (weight<=0 || d>=limit || Vector3.DistanceSquared(target[i],target[j])<=limit) continue;
                    float distance=MathF.Sqrt(d);
                    var normal=distance>1e-6f ? delta/distance : Vector3.Normalize(target[i]-target[j]);
                    var push=normal*((spacing-distance)/weight);
                    Points[i]+=push*mass[i];
                    Points[j]-=push*mass[j];
                }
            }
            int cell=(x&mask)+side*((y&mask)+side*(z&mask));
            next[i]=heads[cell];
            heads[cell]=i;
        }
    }
}
