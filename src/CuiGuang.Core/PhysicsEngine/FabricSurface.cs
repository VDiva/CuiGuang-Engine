using System.Numerics;

namespace CuiGuang.Core;

/// <summary>Renderer-facing stream. An immutable frame can be shared by asynchronous render snapshots.</summary>
internal sealed class FabricSurface
{
    public readonly int Slot;
    public readonly Mesh Source;
    public Mesh Current { get; private set; }
    readonly FabricSkin skin;
    readonly Vector3[] normals;
    readonly Vertex[][] buffers=new Vertex[2][];
    readonly Mesh?[] frames=new Mesh?[2];
    int next;

    public FabricSurface(int slot,Mesh source,FabricBinder binder,FabricTopology cage)
    {
        Slot=slot;
        Source=Current=source;
        skin=new(source,binder,cage);
        normals=new Vector3[source.VertexCount];
    }

    public Mesh Update(Vector3[] frozen)
    {
        // Keep both the current and previous streams for velocity rendering. Older
        // handles retain the compact cage and can reconstruct their exact vertices.
        int index=next;
        next^=1;
        frames[index]?.RetirePose();
        var output=buffers[index] ??= GC.AllocateUninitializedArray<Vertex>(Source.VertexCount);
        skin.Write(frozen,output,normals);
        return Current=frames[index]=new Mesh(new FabricPose(skin,frozen),output);
    }
}

internal sealed record FabricPose(FabricSkin Skin, Vector3[] Delta)
{
    public Mesh Source => Skin.Source;

    public Vertex[] Expand()
    {
        var output=GC.AllocateUninitializedArray<Vertex>(Source.VertexCount);
        Skin.Write(Delta,output,new Vector3[output.Length]);
        return output;
    }
}

/// <summary>Immutable binding data shared by successive poses of a surface.</summary>
internal sealed class FabricSkin
{
    public readonly Mesh Source;
    readonly FabricBinding[] coordinates;
    readonly bool strand;
    readonly Vector3[] originalNormals;
    readonly Vector3[] rest;

    public FabricSkin(Mesh source,FabricBinder binder,FabricTopology cage)
    {
        Source=source;
        strand=cage.Strand;
        rest=cage.Rest;
        coordinates=new FabricBinding[source.VertexCount];
        for (int i=0;i<coordinates.Length;i++) coordinates[i]=binder.Bind(source.Vertices[i].Position);
        originalNormals=new Vector3[source.VertexCount];
        if (!strand) GeometricNormals(source.Vertices,originalNormals);
    }

    void GeometricNormals(Vertex[] vertices,Vector3[] result)
    {
        Array.Clear(result);
        var ix=Source.Indices;
        for (int i=0;i+2<ix.Length;i+=3)
        {
            int a=ix[i],b=ix[i+1],c=ix[i+2];
            var n=Vector3.Cross(vertices[b].Position-vertices[a].Position,vertices[c].Position-vertices[a].Position);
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

    public void Write(Vector3[] delta,Vertex[] output,Vector3[] normals)
    {
        var original=Source.Vertices;
        for (int i=0;i<coordinates.Length;i++)
        {
            var binding=coordinates[i];
            var displacement=binding.Sample(delta);
            if (strand)
            {
                var tangent=rest[binding.B]-rest[binding.A];
                var rotation=Rotation(tangent,tangent+delta[binding.B]-delta[binding.A]);
                var offset=original[i].Position-binding.Sample(rest);
                displacement+=Vector3.Transform(offset,rotation)-offset;
                normals[i]=Vector3.Transform(original[i].Normal,rotation);
            }
            output[i]=original[i] with { Position=original[i].Position+displacement };
        }
        if (!strand) GeometricNormals(output,normals);
        for (int i=0;i<output.Length;i++)
        {
            // Rotate artist-authored smooth normals by the change in geometric normal.
            var n=strand ? normals[i] : original[i].Normal.LengthSquared()<1e-12f
                ? (normals[i].LengthSquared()>1e-12f ? Vector3.Normalize(normals[i]) : Vector3.UnitY)
                : Vector3.Transform(original[i].Normal,Rotation(originalNormals[i],normals[i]));
            output[i]=output[i] with { Normal=n };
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
