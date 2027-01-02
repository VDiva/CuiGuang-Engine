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
    readonly Dictionary<(int X,int Y,int Z),int> cells = [];
    readonly int[] next;
    readonly List<FabricCollider> nearby = [];
    public readonly Vector3[] Points;
    bool initialized;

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
        for (int i=0;i<Points.Length;i++)
        {
            float pin=settings switch
            {
                ClothComponent {PinTop:true} when topology.Top[i]=>1,
                StrandComponent strand when (i==0 && strand.PinStart) || (i==Points.Length-1 && strand.PinEnd)=>1,
                _=>0
            };
            if (pins!=null && i<pins.Length) pin=Limit(pins[i]);
            mass[i]=1-pin;
            start[i]=target[i];
            target[i]=Vector3.Transform(topology.Rest[i],transform);
            var p=initialized ? Points[i] : target[i];
            min=Vector3.Min(min,Vector3.Min(p,target[i]));
            max=Vector3.Max(max,Vector3.Max(p,target[i]));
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
        var links=CollectionsMarshal.AsSpan(topology.Links);
        for (int j=0;j<links.Length;j++)
        {
            var edge=links[j];
            var span=topology.Rest[edge.A]-topology.Rest[edge.B];
            restLength[j]=Vector3.TransformNormal(span,transform).Length();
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
        for (int i=0;i<Points.Length;i++)
        {
            var p=last[i]=Points[i];
            var anchor=Vector3.Lerp(start[i],target[i],phase);
            if (mass[i]==0) { Points[i]=anchor; continue; }
            if (h==0) continue;
            Vector3 wind=default;
            if (windScale>0)
                foreach (var zone in world.Winds)
                    wind+=WindField.Evaluate(p,time,zone.Center,zone.Axis,zone.Zone);
            // Wind is an air velocity, not a translation of the complete mesh.
            var force=-Vector3.UnitY*gravity;
            if (wind!=Vector3.Zero)
            {
                var relative=wind-velocity[i];
                force+=relative*Math.Min(1/h,windScale*Math.Min(10,relative.Length()));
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
            var predicted=p+h*damping*(velocity[i]+h*force);
            Points[i]=mass[i]<1 ? Vector3.Lerp(predicted,anchor,1-MathF.Pow(mass[i],120*h)) : predicted;
        }
        if (h<=0) return;

        // XPBD: accumulate one multiplier per constraint during the substep.
        float Alpha(float stiffness)
        {
            float k=Limit(stiffness);
            return k==0 ? float.PositiveInfinity : (1-k)*1e-4f/(k*h*h);
        }
        float stretch=Alpha(settings.StretchStiffness), bend=Alpha(settings.BendStiffness);
        float shear=Alpha((settings as ClothComponent)?.ShearStiffness ?? 0);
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
                    _=>bend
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
            foreach (var collider in nearby)
                for (int i=0;i<Points.Length;i++)
                    if (mass[i]>0) collider.Project(ref Points[i],radius);
        }
        for (int i=0;i<Points.Length;i++)
        {
            if (!float.IsFinite(Points[i].LengthSquared())) Points[i]=target[i];
            var speed=(Points[i]-last[i])/h;
            float squared=speed.LengthSquared();
            velocity[i]=squared>2500 ? speed*(50/MathF.Sqrt(squared)) : speed;
        }
    }

    // Uniform bins bound the candidate set for control-point self contacts.
    void Separate(float spacing)
    {
        cells.Clear();
        for (int i=0;i<Points.Length;i++)
        {
            var p=Points[i]/spacing;
            int x=(int)MathF.Floor(p.X), y=(int)MathF.Floor(p.Y), z=(int)MathF.Floor(p.Z);
            for (int dx=-1;dx<=1;dx++)
            for (int dy=-1;dy<=1;dy++)
            for (int dz=-1;dz<=1;dz++)
            {
                if (!cells.TryGetValue((x+dx,y+dy,z+dz),out int head)) continue;
                for (int j=head;j>=0;j=next[j])
                {
                    float weight=mass[i]+mass[j];
                    var delta=Points[i]-Points[j];
                    float d=delta.LengthSquared();
                    if (weight<=0 || d>=spacing*spacing || Vector3.DistanceSquared(target[i],target[j])<=spacing*spacing) continue;
                    float distance=MathF.Sqrt(d);
                    var normal=distance>1e-6f ? delta/distance : Vector3.Normalize(target[i]-target[j]);
                    var push=normal*((spacing-distance)/weight);
                    Points[i]+=push*mass[i];
                    Points[j]-=push*mass[j];
                }
            }
            next[i]=cells.GetValueOrDefault((x,y,z),-1);
            cells[(x,y,z)]=i;
        }
    }
}
