using System.Numerics;

namespace CuiGuang.Core;

/// <summary>Renderer-facing stream. An immutable frame can be shared by asynchronous render snapshots.</summary>
internal sealed class FabricSurface
{
    public readonly int Slot;
    public readonly Mesh Source;
    public Mesh Current { get; private set; }
    readonly FabricSkin skin;
    readonly FabricSkin.Workspace workspace;
    readonly Vertex[][] buffers=new Vertex[2][];
    readonly Mesh?[] frames=new Mesh?[2];
    int next;

    public FabricSurface(int slot,Mesh source,FabricBinder binder,FabricTopology cage)
    {
        Slot=slot;
        Source=Current=source;
        skin=new(source,binder,cage,out workspace);
    }

    public Mesh Update(Vector3[] frozen)
    {
        // Keep both the current and previous streams for velocity rendering. Older
        // handles retain the compact cage and can reconstruct their exact vertices.
        int index=next;
        next^=1;
        frames[index]?.RetirePose();
        var output=buffers[index] ??= GC.AllocateUninitializedArray<Vertex>(Source.VertexCount);
        skin.Write(frozen,output,workspace);
        return Current=frames[index]=new Mesh(new FabricPose(skin,frozen),output);
    }
}

internal sealed record FabricPose(FabricSkin Skin, Vector3[] Delta)
{
    public Mesh Source => Skin.Source;

    public Vertex[] Expand()
    {
        var output=GC.AllocateUninitializedArray<Vertex>(Source.VertexCount);
        Skin.Write(Delta,output,Skin.CreateWorkspace());
        return output;
    }
}

/// <summary>Immutable binding data shared by successive poses of a surface.</summary>
internal sealed class FabricSkin
{
    public readonly Mesh Source;
    readonly FabricBinding[] coordinates;
    readonly Vector3[] originalNormals=[];
    readonly Vector3[] strandCenters=[];
    readonly Vector3[] tangents=[];

    // Live updates reuse one workspace. A retired pose may be expanded concurrently
    // so the shared binding must never hold the deformed positions or rotations.
    public readonly record struct Workspace(Vector3[] Positions,Vector3[] Normals,Quaternion[] Rotations);

    public Workspace CreateWorkspace() => tangents.Length!=0
        ? new([],[],new Quaternion[tangents.Length])
        : new(new Vector3[coordinates.Length],new Vector3[coordinates.Length],[]);

    public FabricSkin(Mesh source,FabricBinder binder,FabricTopology cage,out Workspace workspace)
    {
        Source=source;
        var vertices=source.Vertices;
        coordinates=new FabricBinding[source.VertexCount];
        if (cage.Strand)
        {
            tangents=new Vector3[cage.Rest.Length-1];
            for (int i=0;i<tangents.Length;i++) tangents[i]=cage.Rest[i+1]-cage.Rest[i];
            strandCenters=new Vector3[coordinates.Length];
        }
        workspace=CreateWorkspace();
        for (int i=0;i<coordinates.Length;i++)
        {
            var p=vertices[i].Position;
            coordinates[i]=binder.Bind(p);
            if (cage.Strand) strandCenters[i]=coordinates[i].Sample(cage.Rest);
            else workspace.Positions[i]=p;
        }
        if (!cage.Strand)
        {
            originalNormals=new Vector3[coordinates.Length];
            GeometricNormals(workspace.Positions,originalNormals);
        }
    }

    void GeometricNormals(Vector3[] positions,Vector3[] result)
    {
        Array.Clear(result);
        var ix=Source.Indices;
        for (int i=0;i+2<ix.Length;i+=3)
        {
            int a=ix[i],b=ix[i+1],c=ix[i+2];
            var n=Vector3.Cross(positions[b]-positions[a],positions[c]-positions[a]);
            result[a]+=n;
            result[b]+=n;
            result[c]+=n;
        }
    }

    static Quaternion Rotation(Vector3 a,Vector3 b)
    {
        float length=MathF.Sqrt(a.LengthSquared()*b.LengthSquared());
        if (length<1e-20f) return Quaternion.Identity;
        float w=length+Vector3.Dot(a,b);
        if (w<=1e-6f*length)
        {
            var axis=Vector3.Cross(a,Math.Abs(a.X)<Math.Abs(a.Y) ? Vector3.UnitX : Vector3.UnitY);
            return new(Vector3.Normalize(axis),0);
        }
        return Quaternion.Normalize(new(Vector3.Cross(a,b),w));
    }

    public void Write(Vector3[] delta,Vertex[] output,Workspace workspace)
    {
        var original=Source.Vertices;
        if (tangents.Length!=0)
        {
            // Every strand binding addresses consecutive controls (A, A+1).
            // Reuse the same rotation for all vertices around that segment.
            var rotations=workspace.Rotations;
            for (int i=0;i<tangents.Length;i++)
                rotations[i]=Rotation(tangents[i],tangents[i]+delta[i+1]-delta[i]);
            for (int i=0;i<coordinates.Length;i++)
            {
                var binding=coordinates[i];
                var rotation=rotations[binding.A];
                ref readonly var v=ref original[i];
                var offset=v.Position-strandCenters[i];
                var displacement=binding.Sample(delta);
                displacement+=Vector3.Transform(offset,rotation)-offset;
                output[i]=new(v.Position+displacement,Vector3.Transform(v.Normal,rotation),v.Color,v.UV);
            }
            return;
        }

        // Keep triangle gathers on the compact position stream, then emit each
        // complete render vertex once after all adjacent normals are known.
        var positions=workspace.Positions;
        var normals=workspace.Normals;
        for (int i=0;i<coordinates.Length;i++)
            positions[i]=original[i].Position+coordinates[i].Sample(delta);
        GeometricNormals(positions,normals);
        for (int i=0;i<output.Length;i++)
        {
            // Rotate artist-authored smooth normals by the change in geometric normal.
            ref readonly var v=ref original[i];
            var n=v.Normal.LengthSquared()<1e-12f
                ? (normals[i].LengthSquared()>1e-12f ? Vector3.Normalize(normals[i]) : Vector3.UnitY)
                : Vector3.Transform(v.Normal,Rotation(originalNormals[i],normals[i]));
            output[i]=new(positions[i],n,v.Color,v.UV);
        }
    }
}

internal readonly record struct FabricCollider(GameObject Owner, CollisionShape Shape,
    Vector3 Center, Vector3 Half, Quaternion Rotation)
{
    public static bool TryCreate(GameObject owner,ColliderComponent col,out FabricCollider result)
    {
        if (col.Shape is not (CollisionShape.Sphere or CollisionShape.Box or CollisionShape.Capsule))
        {
            result=default;
            return false;
        }
        result=Physics.FabricObstacle(owner,col);
        return true;
    }

    public bool Overlaps(Vector3 min,Vector3 max) =>
        Vector3.DistanceSquared(Center,Vector3.Clamp(Center,min,max))<=Half.LengthSquared();

    // Clip the segment against a box expanded by the control point radius.
    // Keep the tangential component so hitting a window does not pin the cloth.
    public void SweepBox(Vector3 start,ref Vector3 end,float radius)
    {
        var inverse=Quaternion.Conjugate(Rotation);
        var a=Vector3.Transform(start-Center,inverse);
        var b=Vector3.Transform(end-Center,inverse);
        var extents=Half+new Vector3(radius);
        float enter=0,exit=1;
        int normal=-1;
        for (int i=0;i<3;i++)
        {
            float lo=-extents[i], hi=extents[i];
            if ((a[i]>hi && b[i]>hi) || (a[i]<lo && b[i]<lo)) return;
            float d=b[i]-a[i];
            if (MathF.Abs(d)<1e-9f) continue;
            float near=((d>0 ? lo : hi)-a[i])/d;
            float far=((d>0 ? hi : lo)-a[i])/d;
            if (near>=enter) {enter=near;normal=i;}
            exit=Math.Min(exit,far);
            if (enter>exit) return;
        }
        if (normal<0) return; // Starts inside. The penetration projection handles it.
        b[normal]=MathF.CopySign(extents[normal]+1e-5f,a[normal]);
        end=Center+Vector3.Transform(b,Rotation);
    }

    public void Project(ref Vector3 point,float radius)
    {
        var p=Vector3.Transform(point-Center,Quaternion.Conjugate(Rotation));
        if (Shape==CollisionShape.Box)
        {
            var overlap=Half+new Vector3(radius)-Vector3.Abs(p);
            if (overlap.X<=0 || overlap.Y<=0 || overlap.Z<=0) return;
            int axis=overlap.X<overlap.Y ? overlap.X<overlap.Z ? 0 : 2 : overlap.Y<overlap.Z ? 1 : 2;
            p[axis]=MathF.CopySign(Half[axis]+radius,p[axis]);
        }
        else
        {
            float r=Shape==CollisionShape.Sphere ? Half.X : Math.Min(Half.Y,Math.Max(Half.X,Half.Z));
            float extent=Half.Y-r;
            var closest=new Vector3(0,Math.Clamp(p.Y,-extent,extent),0);
            var direction=p-closest;
            float d=direction.LengthSquared();
            if (d>=(r+radius)*(r+radius)) return;
            p=closest+(d>1e-14f ? direction/MathF.Sqrt(d) : Vector3.UnitX)*(r+radius);
        }
        point=Center+Vector3.Transform(p,Rotation);
    }
}

public sealed partial class Physics
{
    internal static FabricCollider FabricObstacle(GameObject owner,ColliderComponent col)
    {
        ExtractColliderTransform(owner,col,out var center,out var half,out var rotation,out _);
        return new(owner,col.Shape,center,half,rotation);
    }
}
