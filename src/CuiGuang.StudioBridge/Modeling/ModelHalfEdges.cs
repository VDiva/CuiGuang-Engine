using System.Numerics;
using EdgePair=(int A,int B);
using static CuiGuang.StudioBridge.Modeling.QuadFace;

namespace CuiGuang.StudioBridge.Modeling;

// Authored outlines survive serialization. Triangle batches are also kept for
// the renderer. If a traditional triangle tool rewrites a batch, invalidate it.
internal sealed record PolygonFace(int First,int[] Loop,int[] Triangles)
{
    public bool Contains(int f)=>f>=First && f-First<Loop.Length-2;
    public bool Valid(ModelDocument m)
    {
        if(Loop.Length is <3 or >512 || Loop.Length==4 || Triangles.Length!=3*(Loop.Length-2)
            || First<0 || First>m.FaceCount-Triangles.Length/3 || Loop.Distinct().Count()!=Loop.Length)return false;
        var vertices=Loop.ToHashSet();
        for(int i=0;i<Triangles.Length;i++)
            if(!vertices.Contains(Triangles[i]) || m.Indices[3*First+i]!=Triangles[i] ||
                m.FaceMaterials[First+i/3]!=m.FaceMaterials[First])return false;
        return true;
    }
    public IEnumerable<EdgePair> Sides()
    {
        for(int i=0;i<Loop.Length;i++)yield return Order(Loop[i],Loop[(i+1)%Loop.Length]);
    }
}
internal sealed partial class ModelDocument
{
    public List<PolygonFace> Polygons {get;set;}=[];
    internal HashSet<EdgePair> HiddenDiagonals()
    {
        var hidden=Quads.Select(q=>Order(q.A,q.C)).ToHashSet();
        foreach(var p in Polygons)
        {
            var t=p.Triangles;
            for(int i=0;i<t.Length;i+=3)
                for(int j=0;j<3;j++)hidden.Add(Order(t[i+j],t[i+(j+1)%3]));
            hidden.ExceptWith(p.Sides());
        }
        return hidden;
    }
}
internal sealed class HalfEdges
{
    internal sealed record Face(int[] Loop,int Slot);
    internal sealed record Side(int A,int B,int Face,int Next,int Prev)
    {
        public int Twin=-1;
    }
    internal readonly List<Face> Faces=[];
    internal readonly List<Side> Sides=[];
    internal readonly Dictionary<EdgePair,int> Links=[];
    readonly ModelDocument mesh;
    public HalfEdges(ModelDocument m,bool infer=false)
    {
        mesh=m;
        var visited=new bool[m.FaceCount];
        foreach(var p in m.Polygons.Where(p=>p.Valid(m)))
        {
            Faces.Add(new(p.Loop,m.FaceMaterials[p.First]));
            Array.Fill(visited,true,p.First,p.Loop.Length-2);
        }
        if(infer && m.Quads.Count==0 && m.Polygons.Count==0)m.PairQuads();
        foreach(var q in m.Quads)
        {
            if(!q.Valid(m) || visited[q.F] || visited[q.G] || m.FaceMaterials[q.F]!=m.FaceMaterials[q.G])continue;
            visited[q.F]=visited[q.G]=true;
            Faces.Add(new([q.A,q.B,q.C,q.D],m.FaceMaterials[q.F]));
        }
        for(int i=0;i<m.FaceCount;i++)if(!visited[i])Faces.Add(new([m.Indices[i*3],m.Indices[i*3+1],m.Indices[i*3+2]],m.FaceMaterials[i]));
        Link();
    }
    void Link()
    {
        Sides.Clear();Links.Clear();
        for(int f=0;f<Faces.Count;f++)
        {
            int start=Sides.Count;var loop=Faces[f].Loop;int n=loop.Length;
            for(int i=0;i<n;i++)
            {
                int a=loop[i],b=loop[(i+1)%n],idx=Sides.Count;
                if(a==b)throw new InvalidDataException("轮廓含有零长边，请先清理。");
                var h=new Side(a,b,f,start+(i+1)%n,start+(i+n-1)%n);
                if(!Links.TryAdd(Order(a,b),idx))
                {
                    var other=Sides[Links[Order(a,b)]];
                    if(other.Twin>=0 || other.A!=b)throw new InvalidDataException("存在非流形边或反向面，请先修复网格。");
                    other.Twin=idx;h.Twin=Links[Order(a,b)];
                }
                Sides.Add(h);
            }
        }
    }
    // Project onto the dominant plane of the Newell normal, then ear-clip
    // in loop order. This also handles re-entrant (concave) corners.
    internal static int[] Triangulate(IReadOnlyList<Vector3> positions,int[] v)
    {
        if(v.Length is <3 or >512 || v.Distinct().Count()!=v.Length)throw new InvalidDataException("每个多边面需要 3 至 512 个不同顶点。");
        if(v.Length==3)return v;
        Vector3 n=default;
        for(int i=0;i<v.Length;i++)n+=Vector3.Cross(positions[v[i]]-positions[v[0]],positions[v[(i+1)%v.Length]]-positions[v[0]]);
        var abs=Vector3.Abs(n);
        int axis=abs.X>abs.Y && abs.X>abs.Z?0:abs.Y>abs.Z?1:2;
        float eps=abs[axis]*1e-7f;
        if(!(eps>0))throw new InvalidDataException("无法确定面朝向。");
        float Cross(int a,int b,int c)
        {
            var u=positions[b]-positions[a];var w=positions[c]-positions[a];
            return MathF.Sign(n[axis])*Vector3.Cross(u,w)[axis];
        }
        var ids=v.ToList();var tris=new List<int>();
        while(ids.Count>3)
        {
            bool found=false;
            for(int i=0;i<ids.Count;i++)
            {
                int a=ids[i],b=ids[(i+1)%ids.Count],c=ids[(i+2)%ids.Count];
                if(Cross(a,b,c)<=eps || ids.Any(p=>p!=a && p!=b && p!=c && Cross(a,b,p)>=-eps && Cross(b,c,p)>=-eps && Cross(c,a,p)>=-eps))continue;
                tris.AddRange([a,b,c]);ids.RemoveAt((i+1)%ids.Count);found=true;break;
            }
            if(!found)throw new InvalidDataException("面轮廓交叉或退化，请调整选点。");
        }
        if(Cross(ids[0],ids[1],ids[2])<=eps)throw new InvalidDataException("面轮廓交叉或退化。");
        tris.AddRange(ids);
        return [..tris];
    }
    internal void Write()
    {
        Link();
        if(Faces.Sum(f=>(long)f.Loop.Length-2)>ModelDocument.MaxFaces)throw new InvalidDataException("细分超过面数限制。");
        var indices=new List<int>();var slots=new List<int>();var polys=new List<PolygonFace>();var quads=new List<QuadFace>();
        foreach(var (loop,slot) in Faces)
        {
            int first=slots.Count;
            var t=Triangulate(mesh.Vertices,loop);
            if(loop.Length==4)
            {
                quads.Add(new(first,first+1,t[0],t[1],t[2],loop[(Array.IndexOf(loop,t[0])+3)%4]));
            }
            else polys.Add(new(first,loop,t));
            indices.AddRange(t);
            for(int i=2;i<loop.Length;i++)slots.Add(slot);
        }
        mesh.Indices=indices;mesh.FaceMaterials=slots;mesh.Polygons=polys;mesh.Quads=quads;
    }
    internal void Dissolve(EdgePair edge)
    {
        if(!Links.TryGetValue(Order(edge.A,edge.B),out int id) || Sides[id].Twin<0)throw new InvalidOperationException("需要一条连接两个面的边。");
        var a=Sides[id];var b=Sides[a.Twin];
        int slot=Faces[a.Face].Slot;
        if(slot!=Faces[b.Face].Slot)throw new InvalidOperationException("请先统一两侧材质。");
        var ring=new List<int>();
        foreach(int start in new[]{id,a.Twin})
            for(int k=Sides[start].Next;k!=start;k=Sides[k].Next)ring.Add(Sides[k].A);
        Faces[a.Face]=new([..ring],slot);Faces.RemoveAt(b.Face);Write();
    }
    internal void Knife(int a,int b)
    {
        int f=Faces.FindIndex(p=>p.Loop.Contains(a) && p.Loop.Contains(b));
        if(a==b || f<0 || Links.ContainsKey(Order(a,b)))throw new InvalidOperationException("请选择同一个多边面上两个不相邻的点。");
        var (loop,slot)=Faces[f];int i=Array.IndexOf(loop,a),j=Array.IndexOf(loop,b);
        if(i>j)(i,j)=(j,i);
        Faces[f]=new(loop[i..(j+1)],slot);Faces.Add(new([..loop[j..],..loop[..(i+1)]],slot));Write();
    }
    internal List<int[]> Boundaries(IEnumerable<EdgePair> selection)
    {
        var chosen=selection.ToHashSet();
        var open=Sides.Where(s=>s.Twin<0 && (chosen.Count==0 || chosen.Contains(Order(s.A,s.B)))).ToArray();
        if(chosen.Count>0 && open.Length!=chosen.Count)throw new InvalidOperationException("请只选择开放的边界。");
        var arcs=new Dictionary<int,int>();
        foreach(var h in open)if(!arcs.TryAdd(h.B,h.A))throw new InvalidDataException("边界有分叉。");
        var result=new List<int[]>();
        while(arcs.Count!=0)
        {
            int start=arcs.First().Key,current=start;
            var loop=new List<int>();
            do
            {
                loop.Add(current);
                if(!arcs.Remove(current,out current))throw new InvalidDataException("请选择完整闭合的边界。");
            }while(current!=start);
            result.Add([..loop]);
        }
        return result;
    }
    internal void Close(IEnumerable<EdgePair> selection,bool bridge)
    {
        var loops=Boundaries(selection);
        if(!bridge)
        {
            if(loops.Count==0)throw new InvalidDataException("没有可以填充的孔洞。");
            foreach(var loop in loops)Faces.Add(new(loop,Faces[Sides[Links[Order(loop[0],loop[1])]].Face].Slot));
        }
        else
        {
            if(loops.Count!=2 || loops[0].Length!=loops[1].Length)throw new InvalidDataException("桥接需要两个点数相同的边界环。");
            var a=loops[0];var b=loops[1];int count=a.Length;
            Array.Reverse(b);
            int offset=Enumerable.Range(0,count).MinBy(i=>Vector3.DistanceSquared(mesh.Vertices[a[0]],mesh.Vertices[b[i]]));
            for(int i=0;i<count;i++)
            {
                int j=(i+1)%count;
                Faces.Add(new([a[i],a[j],b[(j+offset)%count],b[(i+offset)%count]],Faces[Sides[Links[Order(a[i],a[j])]].Face].Slot));
            }
        }
        Write();
    }

    internal void CatmullClark()
    {
        int count=mesh.Vertices.Count;
        if(count+Links.Count+Faces.Count>ModelDocument.MaxVertices || Sides.Count*2>ModelDocument.MaxFaces)
            throw new InvalidDataException("Catmull-Clark 超过工作台容量。");
        var p=mesh.Vertices;var uv=mesh.UV;var w=mesh.Weights;
        int Mean(int[] ids)
        {
            Vector3 sum=default;Vector2 tex=default;
            var bones=new List<int>();var weights=new List<float>();
            foreach(int i in ids)
            {
                sum+=p[i];tex+=uv[i];
                for(int k=0;k<w[i].Count;k++){bones.Add(w[i].Joint(k));weights.Add(w[i].Weight(k));}
            }
            p.Add(sum/ids.Length);uv.Add(tex/ids.Length);w.Add(ModelWeight.From([..bones],[..weights]));
            return p.Count-1;
        }
        var centers=Faces.Select(f=>Mean(f.Loop)).ToArray();
        var mid=new Dictionary<EdgePair,int>();
        var border=new List<int>?[count];var r=new Vector3[count];var fsum=new Vector3[count];var degree=new int[count];
        foreach(var (edge,index) in Links)
        {
            var h=Sides[index];int a=h.A,b=h.B;
            var center=(p[a]+p[b])*.5f;
            r[a]+=center;r[b]+=center;degree[a]++;degree[b]++;
            if(h.Twin<0)
            {
                mid[edge]=Mean([a,b]);(border[a]??=[]).Add(b);(border[b]??=[]).Add(a);
            }
            else mid[edge]=Mean([a,b,centers[h.Face],centers[Sides[h.Twin].Face]]);
        }
        var output=new List<Face>(Sides.Count);
        foreach(var h in Sides)
        {
            fsum[h.A]+=p[centers[h.Face]];
            output.Add(new([h.A,mid[Order(h.A,h.B)],centers[h.Face],mid[Order(Sides[h.Prev].A,h.A)]],Faces[h.Face].Slot));
        }
        var original=p.ToArray();
        for(int i=0;i<count;i++)
        {
            int n=degree[i];
            if(border[i] is [var left,var right])p[i]=(6*original[i]+original[left]+original[right])/8;
            else if(border[i]==null && n>=3)p[i]=((fsum[i]+2*r[i])/n+(n-3)*original[i])/n;
        }
        Faces.Clear();Faces.AddRange(output);Write();
    }
}
