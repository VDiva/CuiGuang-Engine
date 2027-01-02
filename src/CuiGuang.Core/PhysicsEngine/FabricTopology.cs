using System.Numerics;

namespace CuiGuang.Core;

/// <summary>A constraint cage is independent of the render topology and seams.</summary>
internal sealed class FabricTopology
{
    public const int MaxPoints = 8192;
    public enum Kind { Stretch, Shear, Bend }
    public readonly record struct Link(int A,int B,Kind Type);
    public readonly record struct Face(int A,int B,int C);
    public readonly List<Link> Links = [];
    public readonly List<Face> Faces = [];
    public readonly Vector3[] Rest;
    public readonly bool[] Top;
    public readonly bool Strand;
    public readonly Dictionary<Vector3,int> Weld = [];

    public FabricTopology(Mesh source,FabricComponent component)
    {
        var authored = component.ControlPoints ?? [];
        if (authored.Length > MaxPoints || authored.Any(p => !float.IsFinite(p.LengthSquared())))
            throw new InvalidDataException("Invalid control points or too many controls.");
        Strand = component is StrandComponent;
        if (component is StrandComponent cord)
        {
            Rest = authored.Length > 0 ? [..authored] : Centerline(source,cord.Segments);
            for (int i=1;i<Rest.Length;i++)
            {
                Links.Add(new(i-1,i,Kind.Stretch));
                if (i>=2) Links.Add(new(i-2,i,Kind.Bend));
                Faces.Add(new(i-1,i,i));
            }
            Top = new bool[Rest.Length];
        }
        else if (component is ClothComponent grid && (authored.Length > 0 || grid.Columns!=0 || grid.Rows!=0))
        {
            int w = grid.Columns, h = grid.Rows;
            if (w < 2 || h < 2 || (long)w*h > MaxPoints || authored.Length!=0 && w*h != authored.Length)
                throw new InvalidDataException("Cloth columns and rows must match the control points.");
            Rest = authored.Length!=0 ? [..authored] : Panel(source,w,h);
            Top = new bool[Rest.Length];
            for (int y=0;y<h;y++)
            for (int x=0;x<w;x++)
            {
                int i=y*w+x;
                Top[i]=y==0;
                if (x>0) Links.Add(new(i-1,i,Kind.Stretch));
                if (y>0) Links.Add(new(i-w,i,Kind.Stretch));
                if (x>1) Links.Add(new(i-2,i,Kind.Bend));
                if (y>1) Links.Add(new(i-2*w,i,Kind.Bend));
                if (x==0 || y==0) continue;
                Links.Add(new(i-w-1,i,Kind.Shear));
                Links.Add(new(i-w,i-1,Kind.Shear));
                Faces.Add(new(i-w-1,i-1,i));
                Faces.Add(new(i-w-1,i,i-w));
            }
        }
        else
        {
            // Split normals and UV islands often duplicate a geometric position.
            // Connect each unique edge once, plus opposite vertices across adjacent faces.
            var map = new int[source.VertexCount];
            var positions = new List<Vector3>();
            for (int i=0;i<map.Length;i++)
            {
                var point=source.Vertices[i].Position;
                if (!Weld.TryGetValue(point,out int index))
                {
                    if (positions.Count >= MaxPoints)
                        throw new InvalidDataException("Dense cloth needs a lower-resolution control grid.");
                    Weld[point] = index = positions.Count;
                    positions.Add(point);
                }
                map[i]=index;
            }
            Rest = positions.ToArray();
            Top = new bool[Rest.Length];
            float top = Rest.Max(p=>p.Y), span = top-Rest.Min(p=>p.Y);
            // A horizontal sheet has no top edge in Y. Use the back edge instead.
            bool flat = span < 1e-5f;
            if (flat) { top=Rest.Max(p=>p.Z); span=top-Rest.Min(p=>p.Z); }
            for (int i=0;i<Rest.Length;i++)
                Top[i]=top-(flat ? Rest[i].Z : Rest[i].Y) <= Math.Max(.00001f,.01f*span);
            Dictionary<(int,int),int> edges = [];
            HashSet<(int,int)> bend = [];
            void Edge(int a,int b,int far)
            {
                var key = a<b ? (a,b) : (b,a);
                if (edges.TryAdd(key,far)) Links.Add(new(a,b,Kind.Stretch));
                else if (edges[key] != far) bend.Add((Math.Min(far,edges[key]),Math.Max(far,edges[key])));
            }
            var ix=source.Indices;
            for (int i=0;i+2<ix.Length;i+=3)
            {
                int a=map[ix[i]], b=map[ix[i+1]], c=map[ix[i+2]];
                if (a==b || b==c || a==c) continue;
                Faces.Add(new(a,b,c));
                Edge(a,b,c); Edge(b,c,a); Edge(c,a,b);
            }
            foreach (var pair in bend)
                if (!edges.ContainsKey(pair)) Links.Add(new(pair.Item1,pair.Item2,Kind.Bend));
        }
        if (Faces.Count==0) throw new InvalidDataException("Fabric needs connected geometry.");
    }

    // The UI can specify just the two cage dimensions for a vertical curtain or horizontal sheet.
    // Binding applies offsets to the original mesh, so sculpted folds are retained at rest.
    static Vector3[] Panel(Mesh mesh,int columns,int rows)
    {
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        foreach (var v in mesh.Vertices) { min=Vector3.Min(min,v.Position); max=Vector3.Max(max,v.Position); }
        var span=max-min;
        int width=span.X>=span.Z ? 0 : 2;
        int height=span.Y<Math.Min(span.X,span.Z) ? 2-width : 1;
        if (Math.Min(span[width],span[height])<=1e-6f)
            throw new InvalidDataException("Cloth cage needs a two-dimensional surface.");
        var points=new Vector3[columns*rows];
        for (int y=0;y<rows;y++)
        for (int x=0;x<columns;x++)
        {
            var p=(min+max)*.5f;
            p[width]=min[width]+span[width]*x/(columns-1);
            p[height]=max[height]-span[height]*y/(rows-1);
            points[y*columns+x]=p;
        }
        return points;
    }

    static Vector3[] Centerline(Mesh mesh,int segments)
    {
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        foreach (var v in mesh.Vertices) { min=Vector3.Min(min,v.Position); max=Vector3.Max(max,v.Position); }
        var span = max-min;
        int axis = span.Y >= Math.Max(span.X,span.Z) ? 1 : span.X >= span.Z ? 0 : 2;
        Vector3 start=(min+max)*.5f, end=start;
        start[axis]=axis==1 ? max.Y : min[axis];
        end[axis]=axis==1 ? min.Y : max[axis];
        segments = Math.Clamp(segments,1,MaxPoints-1);
        var points = new Vector3[segments+1];
        for (int i=0;i<=segments;i++) points[i]=Vector3.Lerp(start,end,i/(float)segments);
        return points;
    }
}

/// <summary>Closest rest-triangle barycentric coordinates. A degenerate face represents a strand span.</summary>
internal readonly record struct FabricBinding(int A,int B,int C,float U,float V)
{
    public Vector3 Sample(Vector3[] values) => values[A]+(values[B]-values[A])*U+(values[C]-values[A])*V;
}

// Only needed at bind time. Bounds skip all distant panels when mapping a dense render mesh.
internal sealed class FabricBinder
{
    readonly record struct Node(Vector3 Min,Vector3 Max,int Left,int Right,int Begin,int End)
    {
        public float Distance(Vector3 p) => Vector3.DistanceSquared(p,Vector3.Clamp(p,Min,Max));
    }
    readonly List<Node> nodes = [];
    readonly FabricTopology topology;
    readonly Vector3[] rest;
    readonly FabricTopology.Face[] faces;
    readonly Dictionary<Vector3,FabricBinding> cache = [];

    public FabricBinder(FabricTopology cage)
    {
        topology=cage;
        rest=cage.Rest;
        faces=cage.Faces.ToArray();
        Build(0,faces.Length);
    }

    int Build(int begin,int end)
    {
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        for (int i=begin;i<end;i++)
        {
            var f=faces[i];
            min=Vector3.Min(min,Vector3.Min(rest[f.A],Vector3.Min(rest[f.B],rest[f.C])));
            max=Vector3.Max(max,Vector3.Max(rest[f.A],Vector3.Max(rest[f.B],rest[f.C])));
        }
        int index=nodes.Count;
        nodes.Add(default);
        int left=-1,right=-1;
        if (end-begin>8)
        {
            var span=max-min;
            int axis=span.X>span.Y ? span.X>span.Z ? 0 : 2 : span.Y>span.Z ? 1 : 2;
            float Center(FabricTopology.Face f) => rest[f.A][axis]+rest[f.B][axis]+rest[f.C][axis];
            Array.Sort(faces,begin,end-begin,Comparer<FabricTopology.Face>.Create((a,b)=>Center(a).CompareTo(Center(b))));
            int middle=(begin+end)/2;
            left=Build(begin,middle);
            right=Build(middle,end);
        }
        nodes[index]=new(min,max,left,right,begin,end);
        return index;
    }

    public FabricBinding Bind(Vector3 p)
    {
        if (topology.Weld.TryGetValue(p,out var id)) return new(id,id,id,0,0);
        if (cache.TryGetValue(p,out var hit)) return hit;
        float best=float.PositiveInfinity;
        Find(0,p,ref hit,ref best);
        cache[p]=hit;
        return hit;
    }

    void Find(int index,Vector3 point,ref FabricBinding hit,ref float best)
    {
        var node=nodes[index];
        if (node.Distance(point)>=best) return;
        if (node.Left>=0)
        {
            int a=node.Left,b=node.Right;
            if (nodes[b].Distance(point)<nodes[a].Distance(point)) (a,b)=(b,a);
            Find(a,point,ref hit,ref best);
            Find(b,point,ref hit,ref best);
            return;
        }
        for (int i=node.Begin;i<node.End && best>0;i++)
        {
            var f=faces[i];
            var v=rest[f.A];
            var ab=rest[f.B]-v;
            var ac=rest[f.C]-v;
            var ap=point-v;
            if (!topology.Strand)
            {
                var n=Vector3.Cross(ab,ac);
                float length=n.LengthSquared();
                if (length>1e-20f)
                {
                    float u=Vector3.Dot(Vector3.Cross(ap,ac),n)/length;
                    float w=Vector3.Dot(Vector3.Cross(ab,ap),n)/length;
                    if (u>=0 && w>=0 && u+w<=1)
                    {
                        float dist=(ap-ab*u-ac*w).LengthSquared();
                        if (dist<best) { best=dist; hit=new(f.A,f.B,f.C,u,w); }
                        continue;
                    }
                }
            }
            Edge(f.A,f.B,point,ref hit,ref best);
            if (topology.Strand) continue;
            Edge(f.B,f.C,point,ref hit,ref best);
            Edge(f.C,f.A,point,ref hit,ref best);
        }
    }

    void Edge(int a,int b,Vector3 p,ref FabricBinding hit,ref float best)
    {
        var v=rest[b]-rest[a];
        float u=Math.Clamp(Vector3.Dot(p-rest[a],v)/Math.Max(v.LengthSquared(),1e-20f),0,1);
        float d=(p-rest[a]-v*u).LengthSquared();
        if (d<best) { best=d; hit=new(a,b,b,u,0); }
    }
}
