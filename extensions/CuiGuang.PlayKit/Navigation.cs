using System.Numerics;
using System.IO;
using CuiGuang.Core;

namespace CuiGuang.PlayKit;

public enum LinkKind { Floor, Stair, Jump, Lift, Portal }
public readonly record struct NavEdge(int To, float Cost, LinkKind Kind);
public readonly record struct WalkFace(Vector3 A, Vector3 B, Vector3 C)
{
    public Vector3 Center => (A+B+C)/3;
}

// One polygon per triangle. Matching vertices are welded by position, never by their XZ projection.
public sealed class NavSurface
{
    public List<WalkFace> Faces { get; } = [];
    public List<Vector3> Nodes { get; } = [];
    public List<List<NavEdge>> Links { get; } = [];
    public HashSet<int> Blocked { get; } = [];
    public Dictionary<int,float> Costs { get; } = [];
    public int Node(Vector3 point) { Nodes.Add(point); Links.Add([]); return Nodes.Count-1; }
    public void Join(int a,int b,LinkKind kind=LinkKind.Floor,float multiplier=1,bool reverse=true)
    {
        if (!float.IsFinite(multiplier) || multiplier<=0) throw new ArgumentOutOfRangeException(nameof(multiplier));
        float distance = Math.Max(.01f,Vector3.Distance(Nodes[a],Nodes[b]))*multiplier;
        Links[a].Add(new(b,distance,kind));
        if(reverse) Links[b].Add(new(a,distance,kind));
    }
    public int Nearest(Vector3 point) => Nodes.Count==0 ? -1 :
        Enumerable.Range(0,Nodes.Count).MinBy(i=>Vector3.DistanceSquared(Nodes[i],point));

    public static NavSurface Bake(IEnumerable<WalkFace> triangles,float maxSlope=43,float clearance=.1f)
    {
        var nav = new NavSurface();
        var edges = new Dictionary<(Vector3,Vector3),int>();
        static Vector3 Weld(Vector3 v) => new(MathF.Round(v.X,3),MathF.Round(v.Y,3),MathF.Round(v.Z,3));
        foreach(var face in triangles)
        {
            var normal=Vector3.Cross(face.B-face.A,face.C-face.A);
            if (normal.LengthSquared()<1e-9f || Vector3.Normalize(normal).Y<MathF.Cos(maxSlope*MathF.PI/180)) continue;
            int index=nav.Node(face.Center);
            nav.Faces.Add(face);
            foreach(var (a,b) in new[]{(face.A,face.B),(face.B,face.C),(face.C,face.A)})
            {
                if(Vector3.Distance(a,b)<clearance*2) continue;
                var x=Weld(a); var y=Weld(b);
                if(edges.TryGetValue((x,y),out var other) || edges.TryGetValue((y,x),out other))
                    nav.Join(other,index);
                else edges[(x,y)]=index;
            }
        }
        return nav;
    }
    public static NavSurface BakeScene(Scene scene,float maxSlope=43)
    {
        IEnumerable<WalkFace> Meshes()
        {
            foreach(var o in scene.Objects.Where(o=>o.ActiveInHierarchy && o.Get<ColliderComponent>() is {Static:true,Trigger:false}))
            foreach(var mesh in o.Meshes)
            {
                Vector3 V(int n)=>Vector3.Transform(mesh.Vertices[mesh.Indices[n]].Position,o.World);
                for(int i=0;i+2<mesh.Indices.Length;i+=3) yield return new(V(i),V(i+1),V(i+2));
            }
        }
        return Bake(Meshes(),maxSlope);
    }
    // Dijkstra remains admissible when a portal costs less than the geometric distance.
    public int[] Path(int from,int to,Func<int,NavEdge,bool>? permit=null)
    {
        if((uint)from>=Nodes.Count || (uint)to>=Nodes.Count || Blocked.Contains(to)) return [];
        int[] parent=Enumerable.Repeat(-1,Nodes.Count).ToArray();
        float[] price=Enumerable.Repeat(float.PositiveInfinity,Nodes.Count).ToArray();
        var open=new PriorityQueue<int,float>(); open.Enqueue(from,0); price[from]=0;
        while(open.TryDequeue(out int n,out float spent))
        {
            if(n==to)
            {
                List<int> route=[];
                for(int v=n;v>=0;v=parent[v]) route.Add(v);
                route.Reverse();return route.ToArray();
            }
            if(spent>price[n]) continue;
            foreach(var e in Links[n])
            {
                if(Blocked.Contains(e.To) || permit?.Invoke(n,e)==false) continue;
                var next=spent+e.Cost*Math.Max(.01f,Costs.GetValueOrDefault(e.To,1));
                if(next>=price[e.To] || !float.IsFinite(next)) continue;
                parent[e.To]=n;price[e.To]=next;open.Enqueue(e.To,next);
            }
        }
        return [];
    }
    public static Vector3 Avoid(Vector3 position,Vector3 wanted,IEnumerable<Vector3> neighbors,float radius)
    {
        var outVelocity=wanted;
        foreach(var p in neighbors)
        {
            var delta=position-p;
            if(Math.Abs(delta.Y)>radius*2) continue;
            delta.Y=0;
            float d=delta.Length();
            if(d<1e-5f || d>=radius*2) continue;
            outVelocity+=delta/d*(2-d/radius)*Math.Max(1,wanted.Length());
        }
        return outVelocity.Length()>wanted.Length() ? Vector3.Normalize(outVelocity)*wanted.Length() : outVelocity;
    }
}

public readonly record struct Passage(int A,int B)
{
    public bool Matches(int a,int b) => A==a && B==b || A==b && B==a;
}
public sealed record Labyrinth(int Seed,int Width,int Height,Passage[] Paths,Passage Gate,int Key,int End,int Chest,int Trap,int Camp,int Guard)
{
    public const float Span=4;
    public int Count=>Width*Height;
    public Vector3 At(int n,float y=0)=>new((n%Width-(Width-1)*.5f)*Span,y,(n/Width-(Height-1)*.5f)*Span);
    public int Locate(Vector3 p)=> Math.Clamp((int)MathF.Floor(p.X/Span+Width*.5f),0,Width-1)
        +Width*Math.Clamp((int)MathF.Floor(p.Z/Span+Height*.5f),0,Height-1);
    public NavSurface Graph()
    {
        var nav=new NavSurface();
        for(int i=0;i<Count;i++) nav.Node(At(i));
        foreach(var path in Paths) nav.Join(path.A,path.B);
        nav.Costs[Trap]=2.5f;
        return nav;
    }
    public void Validate()
    {
        bool Invalid(int n)=>n<0 || n>=Count;
        if(Width is < 4 or > 16 || Height is < 4 or > 16 || Paths==null || Paths.Length>Count*2
            || new[]{0,End,Key,Chest,Trap,Camp,Guard}.Distinct().Count()!=7
            || new[]{End,Key,Chest,Trap,Camp,Guard}.Any(Invalid)
            || Paths.Any(p=>Invalid(p.A)||Invalid(p.B)|| Math.Abs(p.A%Width-p.B%Width)+Math.Abs(p.A/Width-p.B/Width)!=1))
            throw new InvalidDataException("房间数据异常");
        var g=Graph();
        bool Unlocked(int a,NavEdge b)=>!Gate.Matches(a,b.To);
        if(g.Path(0,Key,Unlocked).Length==0 || g.Path(0,End,Unlocked).Length!=0 ||
            Enumerable.Range(0,Count).Any(i=>g.Path(0,i).Length==0)) throw new InvalidDataException("门锁与钥匙顺序不成立");
    }
    public static Labyrinth Create(int seed,int width=6,int height=5)
    {
        if(width is <4 or >16 || height is <4 or >16) throw new ArgumentOutOfRangeException(nameof(width));
        var random=new Random(seed);
        var edges=new List<Passage>();
        int count=width*height;
        var seen=new HashSet<int>{0};var stack=new Stack<int>(); stack.Push(0);
        IEnumerable<int> Around(int x)
        {
            if(x%width>0) yield return x-1;
            if(x%width+1<width) yield return x+1;
            if(x>=width) yield return x-width;
            if(x+width<count) yield return x+width;
        }
        while(stack.TryPeek(out var a))
        {
            var choice=Around(a).Where(i=>!seen.Contains(i)).ToArray();
            if(choice.Length==0){stack.Pop();continue;}
            int b=choice[random.Next(choice.Length)];
            edges.Add(new(a,b));stack.Push(b);seen.Add(b);
        }
        var plan=new Labyrinth(seed,width,height,edges.ToArray(),default,0,0,0,0,0,0);
        var graph=plan.Graph();
        var longest=Enumerable.Range(1,count-1).Select(i=>graph.Path(0,i)).MaxBy(p=>p.Length)!;
        int cut=longest.Length*2/3;
        var gate=new Passage(longest[cut-1],longest[cut]);
        bool Before(int i)=>graph.Path(0,i,(a,e)=>!gate.Matches(a,e.To)).Length!=0;
        var rooms=Enumerable.Range(1,count-1).Where(n=>n!=longest[^1]).OrderBy(_=>random.Next()).ToList();
        int Take(Func<int,bool> match)
        {
            int index=rooms.FindIndex(x=>match(x));
            if(index<0) index=0;
            int result=rooms[index]; rooms.RemoveAt(index);return result;
        }
        int key=Take(i=>Before(i)&&i!=longest[1]),camp=Take(i=>i==longest[cut-1]);
        int chest=Take(i=>!longest.Contains(i)),trap=Take(i=>i!=longest[1]&&longest.Contains(i)),guard=Take(i=>!Before(i));
        foreach(int a in Enumerable.Range(0,count))
        foreach(int b in Around(a).Where(b=>b>a))
            if(random.NextDouble()<.18 && !edges.Any(e=>e.Matches(a,b)) && Before(a)==Before(b))
                edges.Add(new(a,b));
        plan=plan with {Paths=edges.ToArray(),Gate=gate,Key=key,End=longest[^1],Chest=chest,Trap=trap,Camp=camp,Guard=guard};
        plan.Validate(); return plan;
    }
}
