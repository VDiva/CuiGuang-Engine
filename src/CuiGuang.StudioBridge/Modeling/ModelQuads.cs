using System.Numerics;
using System.Windows.Controls;
using EdgeId=(int A,int B);

namespace CuiGuang.StudioBridge.Modeling;

// The two rendering triangles of each logical quad keep their original
// indices. A shared diagonal is internal and never participates in a loop.
internal sealed record QuadFace(int F,int G,int A,int B,int C,int D)
{
    public int this[int i] => (i&3) switch{0=>A,1=>B,2=>C,_=>D};
    public EdgeId Side(int i)=>Order(this[i],this[i+1]);
    public static EdgeId Order(int a,int b)=>a<b?(a,b):(b,a);
    public bool Valid(ModelDocument m)
    {
        bool Tri(int face,int a,int b,int c)
        {
            if((uint)face>=m.FaceCount)return false;
            for(int i=0;i<3;i++)
                if(m.Indices[face*3+i]==a && m.Indices[face*3+(i+1)%3]==b && m.Indices[face*3+(i+2)%3]==c)return true;
            return false;
        }
        return Tri(F,A,B,C) && Tri(G,A,C,D);
    }
}
internal sealed partial class ModelDocument
{
    public List<QuadFace> Quads {get;set;}=[];
    public void PairQuads()
    {
        var adjacent=new Dictionary<EdgeId,(int Face,int A,int B,int C)>();
        var candidates=new List<(float,QuadFace)>();
        for(int f=0;f<FaceCount;f++)
        for(int i=0;i<3;i++)
        {
            int a=Indices[3*f+i],b=Indices[3*f+(i+1)%3],c=Indices[3*f+(i+2)%3];
            if(adjacent.TryAdd(Edge(a,c),(f,a,b,c)))continue;
            var other=adjacent[Edge(a,c)];int d=other.B;
            if(other.A!=c || other.C!=a || d==b || FaceMaterials[f]!=FaceMaterials[other.Face])continue;
            var n=FaceNormal(f);
            float dot=Vector3.Dot(n,FaceNormal(other.Face));
            if(dot<.75f)continue;
            var q=new QuadFace(f,other.Face,a,b,c,d);
            float worst=0;
            for(int k=0;k<4;k++)
            {
                var u=Vector3.Normalize(Vertices[q[k+1]]-Vertices[q[k]]);
                var v=Vector3.Normalize(Vertices[q[k-1]]-Vertices[q[k]]);
                if(!(Vector3.Dot(Vector3.Cross(u,v),n)>.05f)){worst=1;break;}
                worst=Math.Max(worst,Math.Abs(Vector3.Dot(u,v)));
            }
            if(worst<.94f)candidates.Add((worst+1-dot,q));
        }
        Quads.Clear();
        var taken=new bool[FaceCount];
        foreach(var polygon in Polygons.Where(p=>p.Valid(this)))Array.Fill(taken,true,polygon.First,polygon.Loop.Length-2);
        foreach(var (_,q) in candidates.OrderBy(x=>x.Item1))
            if(!taken[q.F]&&!taken[q.G]){Quads.Add(q);taken[q.F]=taken[q.G]=true;}
    }
    internal Dictionary<EdgeId,List<(QuadFace Q,int Index)>> QuadSides()
    {
        var map=new Dictionary<EdgeId,List<(QuadFace,int)>>();
        foreach(var q in Quads)
            for(int i=0;i<4;i++)
            {
                var e=q.Side(i);
                if(!map.TryGetValue(e,out var list))map.Add(e,list=[]);
                list.Add((q,i));
            }
        return map;
    }
    public HashSet<EdgeId> SelectLoop(EdgeId seed,bool ring)
    {
        var sides=QuadSides();
        if(!sides.ContainsKey(seed))throw new InvalidOperationException("请先生成四边面并选择外边。");
        var next=new Dictionary<int,List<EdgeId>>();
        if(!ring)foreach(var edge in sides.Keys)
            foreach(int id in new[]{edge.A,edge.B})
            {
                if(!next.TryGetValue(id,out var list))next[id]=list=[];
                list.Add(edge);
            }
        HashSet<EdgeId> result=[seed];
        Queue<EdgeId> queue=new();queue.Enqueue(seed);
        void Push(EdgeId e){if(result.Add(e))queue.Enqueue(e);}
        while(queue.TryDequeue(out var e))
        {
            var faces=sides[e];
            if(ring){foreach(var (q,i) in faces)Push(q.Side(i+2));continue;}
            foreach(int v in new[]{e.A,e.B})
            {
                var possible=next[v].Where(t=>t!=e && !faces.Any(p=>p.Q.Side(p.Index+1)==t || p.Q.Side(p.Index-1)==t)).ToArray();
                if(possible.Length==1)Push(possible[0]);
            }
        }
        return result;
    }
    public EdgeId[] CutLoop(EdgeId seed,float fraction)
    {
        if(!(fraction>0 && fraction<1))throw new InvalidOperationException("环切比例须介于 0 和 1 之间。");
        var sides=QuadSides();
        var split=new Dictionary<EdgeId,int>();
        var removed=new HashSet<QuadFace>();
        var output=new List<QuadFace>();var loop=new List<EdgeId>();
        var queue=new Queue<EdgeId>();
        int Split(int a,int b)
        {
            if(split.TryGetValue(Edge(a,b),out int id))return id;
            id=Vertices.Count;CheckSize(id+1,FaceCount);
            Vertices.Add(Vector3.Lerp(Vertices[a],Vertices[b],fraction));
            UV.Add(Vector2.Lerp(UV[a],UV[b],fraction));Weights.Add(MixWeight(a,b,fraction));
            split.Add(Edge(a,b),id);queue.Enqueue((a,b));return id;
        }
        void Put(int f,int g,int a,int b,int c,int d)
        {
            Indices[f*3]=a;Indices[f*3+1]=b;Indices[f*3+2]=c;
            Indices[g*3]=a;Indices[g*3+1]=c;Indices[g*3+2]=d;
            output.Add(new(f,g,a,b,c,d));
        }
        if(!sides.ContainsKey(seed))throw new InvalidOperationException("请在四边面上选择一条边。");
        var single=new HashSet<EdgeId>();
        var paired=Quads.SelectMany(q=>new[]{q.F,q.G}).ToHashSet();
        for(int f=0;f<FaceCount;f++)if(!paired.Contains(f))
            for(int k=0;k<3;k++)single.Add(Edge(Indices[f*3+k],Indices[f*3+(k+1)%3]));
        Split(seed.A,seed.B);
        while(queue.TryDequeue(out var e))
        {
            var key=Edge(e.A,e.B);
            if(single.Contains(key)||sides[key].Count>2)throw new InvalidOperationException("环线遇到三角面或非流形边，已取消。");
            foreach(var (q,i) in sides[key])
            {
                if(!removed.Add(q))continue;
                int a=q[i],b=q[i+1],c=q[i+2],d=q[i+3];
                int x=split[key],y=a==e.A?Split(d,c):Split(c,d);
                int f=FaceCount;
                CheckSize(Vertices.Count,f+2);
                Indices.AddRange([0,0,0,0,0,0]);
                FaceMaterials.AddRange([FaceMaterials[q.F],FaceMaterials[q.G]]);
                Put(q.F,q.G,a,x,y,d);Put(f,f+1,x,b,c,y);
                loop.Add(Edge(x,y));
            }
        }
        Quads.RemoveAll(removed.Contains);Quads.AddRange(output);
        return [..loop];
    }
    public void SlideLoop(EdgeId seed,float t)
    {
        if(!float.IsFinite(t)||Math.Abs(t)>=1)throw new InvalidOperationException("滑边量须在 -1 到 1 之间。");
        var sides=QuadSides();var loop=SelectLoop(seed,false);
        var pair=sides[seed];
        if(pair.Count!=2)throw new InvalidOperationException("滑边需要两侧都有四边面。");
        var q=pair[t<0?1:0];var toward=new Dictionary<int,int>();
        void Map((QuadFace Q,int Index) side)
        {
            var (f,i)=side;toward[f[i]]=f[i-1];toward[f[i+1]]=f[i+2];
        }
        Map(q);
        var byVertex=loop.SelectMany(e=>new[]{(e.A,e),(e.B,e)}).ToLookup(p=>p.Item1,p=>p.e);
        var seen=new HashSet<EdgeId>{seed};
        var queue=new Queue<int>(toward.Keys);
        while(queue.TryDequeue(out var v))
        foreach(var e in byVertex[v])
        {
            if(!seen.Add(e))continue;
            var same=sides[e].Where(p=>p.Q.Side(p.Index+1)==Edge(v,toward[v])||p.Q.Side(p.Index-1)==Edge(v,toward[v])).ToArray();
            if(same.Length!=1)throw new InvalidOperationException("滑边遇到不连续的拓扑。");
            Map(same[0]);queue.Enqueue(e.A==v?e.B:e.A);
        }
        var moves=toward.Select(k=>(k.Key,P:Vector3.Lerp(Vertices[k.Key],Vertices[k.Value],Math.Abs(t)),
            U:Vector2.Lerp(UV[k.Key],UV[k.Value],Math.Abs(t)),W:MixWeight(k.Key,k.Value,Math.Abs(t)))).ToArray();
        foreach(var m in moves){Vertices[m.Key]=m.P;UV[m.Key]=m.U;Weights[m.Key]=m.W;}
    }
}

internal sealed partial class ModelStudio
{
    EdgeId FirstEdge()=>view.Edges.Count==0?throw new InvalidOperationException("请先选边。"):view.Edges.First();
    void QuadTools()
    {
        Section(inspector,$"四边面  ·  {model.Quads.Count:N0}");
        Duo(inspector,Wrap("自动配对",()=>Edit(()=>{model.PairQuads();view.ClearSelection();},"已按法线与内角配对，未匹配的保留三角面。")),
            Wrap("转三角面",()=>Edit(()=>model.Quads.Clear(),"已拆除四边面配对。")));
        if(model.Quads.Count==0)return;
        void Expand(bool ring)
        {
            var selection=model.SelectLoop(FirstEdge(),ring);
            view.Edges.UnionWith(selection);Refresh();
        }
        Duo(inspector,Wrap("循环边",()=>Expand(false)),Wrap("并排边",()=>Expand(true)));
        var slide=Numeric(inspector,"滑边量 ±",.1f,"loopSlide");
        inspector.Children.Add(Wrap("沿相邻面滑边",()=>Edit(()=>model.SlideLoop(FirstEdge(),slide()),"已滑动循环边。")));
    }
}
