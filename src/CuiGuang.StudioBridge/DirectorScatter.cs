using System.Numerics;
using System.Collections.Immutable;
using System.Text.Json;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge;

internal sealed partial class StudioDocument
{
    // Work in world metres, including for sketches under rotated or scaled parents.
    static IEnumerable<(Vector3 Point,float Yaw)> AlongPath(GameObject root,int index,float spacing)
    {
        var plan=root.Get<WorldKitComponent>()?.Plan;
        if (plan==null || (uint)index>=plan.Lines.Count)
            throw new InvalidOperationException("找不到这条样条，请刷新列表。");
        var points=WorldPlan.PathSamples(plan.Lines[index].Nodes);
        var previous=Vector3.Transform(plan.Point(points[0]),root.World);
        double remainder=0;
        foreach (var local in points.Skip(1))
        {
            var end=Vector3.Transform(plan.Point(local),root.World);
            var delta=end-previous;
            float length=delta.Length();
            if (!float.IsFinite(length)) throw new InvalidDataException("样条坐标超出范围。");
            if (length>1e-6f)
            {
                float yaw=MathF.Atan2(delta.X,delta.Z);
                while (remainder<=length)
                {
                    yield return (previous+delta*(float)(remainder/length),yaw);
                    remainder+=spacing;
                }
                remainder-=length;
            }
            previous=end;
        }
    }

    readonly record struct Footprint(Vector3 Low,Vector3 High)
    {
        public bool Overlap(Footprint other) =>
            Low.X < other.High.X-.00001f && High.X > other.Low.X+.00001f &&
            Low.Z < other.High.Z-.00001f && High.Z > other.Low.Z+.00001f;

        // Conservative axis-aligned bounds after yaw and uniform scale. Include
        // off-centre pivots, all meshes and children, not only the root origin.
        public Footprint Place(Vector3 at,float scale,Quaternion yaw)
        {
            var mid=at+Vector3.Transform((Low+High)*(.5f*scale),yaw);
            var half=(High-Low)*(.5f*scale);
            var x=Vector3.Abs(Vector3.Transform(Vector3.UnitX*half.X,yaw));
            var z=Vector3.Abs(Vector3.Transform(Vector3.UnitZ*half.Z,yaw));
            var extent=x+z+Vector3.UnitY*half.Y;
            return new(mid-extent,mid+extent);
        }
    }

    Footprint Bounds(GameObject root)
    {
        var lo=new Vector3(float.PositiveInfinity); var hi=new Vector3(float.NegativeInfinity);
        foreach(var child in Scene.DescendantsOf(root).Prepend(root))
        {
            var world=child.World;
            foreach(var mesh in child.Meshes)
                foreach(ref readonly var vertex in mesh.Vertices.AsSpan())
                {
                    var p=Vector3.Transform(vertex.Position,world)-root.WorldPosition;
                    lo=Vector3.Min(lo,p);hi=Vector3.Max(hi,p);
                }
        }
        return float.IsFinite(lo.LengthSquared()+hi.LengthSquared()) ? new(lo,hi) : new(Vector3.Zero,Vector3.Zero);
    }

    string UpdateScatter(JsonElement data)
    {
        long key=data.GetProperty("group").GetInt64();
        var group=Scene.Objects.Single(n=>InspectorKey(n)==key);
        var rule=Scene.Direction.Scatter.Single(r=>r.Group==group.CollaborationId);
        long Key(Guid id)=>InspectorKey(SceneDirection.Resolve(Scene,id) ?? throw new InvalidOperationException("散布引用已丢失，检查样本、区域中心或样条。"));
        if(data.GetProperty("action").GetString()=="lockInstance")
        {
            var instance=rule.Instances.Single(i=>i.Id==Object.CollaborationId && Object.Parent==group);
            var replacement=rule with {Instances=rule.Instances.Replace(instance,instance with {Locked=!instance.Locked})};
            Scene.Direction=Scene.Direction with {Scatter=Scene.Direction.Scatter.Replace(rule,replacement)};
            return instance.Locked?"已解锁所选样本":"已锁定所选样本，重新生成时保留手动调整";
        }
        if(data.TryGetProperty("sources",out _)) return ScatterObjects(data,rule);
        return ScatterObjects(JsonSerializer.SerializeToElement(new {
            center=Key(rule.Center),sources=rule.Sources.Select(s=>new long[]{Key(s.Id),s.Weight}),
            path=rule.Path==Guid.Empty ? null : new long[]{Key(rule.Path),rule.Line},
            exclude=rule.Exclude.Select(Key),count=rule.Count,seed=rule.Seed,spacing=rule.Spacing,radius=rule.Radius,
            variation=rule.Variation,ground=rule.Ground,rotate=rule.Rotate
        }),rule);
    }

    string ScatterObjects(JsonElement data,ScatterRule? previous=null)
    {
        var map=Scene.Objects.ToDictionary(InspectorKey);
        GameObject Resolve(long key) => map.GetValueOrDefault(key) ?? throw new InvalidOperationException("对象已变更，请重新选择。");
        int seed=data.GetProperty("seed").GetInt32();
        int count=data.GetProperty("count").GetInt32();
        float spacing=data.GetProperty("spacing").GetSingle();
        float radius=data.GetProperty("radius").GetSingle();
        float variation=data.GetProperty("variation").GetSingle();
        bool ground=data.GetProperty("ground").GetBoolean();
        bool rotate=data.GetProperty("rotate").GetBoolean();
        if (count is <1 or >256 || !(spacing is >=.01f and <=50f) || !(radius is >=.1f and <=200f) ||
            !(variation is >=0 and <=.9f)) throw new InvalidDataException("散布参数超出范围。");

        var sources=data.GetProperty("sources").EnumerateArray().Select(e=>
            (Node:Resolve(e[0].GetInt64()),Weight:e[1].GetInt32())).ToArray();
        if (sources.Length is 0 or >32 || sources.Any(p=>p.Weight is <1 or >100) ||
            sources.Select(p=>p.Node).Distinct().Count()!=sources.Length)
            throw new InvalidDataException("请在大纲中选择 1 到 32 个模型或预制体作为样本。");

        var excluded=new HashSet<GameObject>();
        foreach (var (node,_) in sources)
        {
            bool mesh=false;
            foreach(var child in Scene.DescendantsOf(node).Prepend(node))
            {
                if (!excluded.Add(child) || child.Source is World.Camera or World.Light ||
                    child.Components.Any(c=>c is CameraComponent or WorldKitComponent or RectTransformComponent or AirFlowComponent))
                    throw new InvalidOperationException("请选择不重叠的普通 3D 模型或预制体，避免摄像机、UI、气流域和世界草图。");
                mesh |= child.Meshes.Count>0;
            }
            if (!mesh) throw new InvalidOperationException($"「{node.Name}」没有三维网格。");
        }
        var group=previous==null ? new GameObject("布景") :
            SceneDirection.Resolve(Scene,previous.Group) ?? throw new InvalidOperationException("找不到散布组。");
        if(previous!=null && (group.World!=Matrix4x4.Identity || excluded.Contains(group)))
            throw new InvalidOperationException("请先还原布景组的整体变换，避免将本组作为样本。");
        var occupied=new List<Footprint>();
        Footprint WorldBox(GameObject node)=>Bounds(node).Place(node.WorldPosition,1,Quaternion.Identity);
        var obstacles=data.GetProperty("exclude").EnumerateArray().Select(e=>Resolve(e.GetInt64())).ToArray();
        foreach(var obstacle in obstacles) occupied.Add(WorldBox(obstacle));
        var templates=sources.ToDictionary(s=>s.Node,s=>Bounds(s.Node));
        foreach(var (node,box) in templates)occupied.Add(box.Place(node.WorldPosition,1,Quaternion.Identity));
        var old=new Dictionary<int,(GameObject Node,ScatterInstance Instance)>();
        var instances=new List<ScatterInstance>();
        var placed=new List<Vector2>();
        if(previous!=null)
        {
            var children=Scene.ChildrenOf(group).ToArray();
            foreach(var child in children)
            {
                var prior=previous.Instances.FirstOrDefault(i=>i.Id==child.CollaborationId);
                if(prior==null || prior.Locked)
                {
                    occupied.Add(WorldBox(child));
                    placed.Add(new(child.WorldPosition.X,child.WorldPosition.Z));
                    if(prior!=null)instances.Add(prior);
                }
                else old.Add(prior.Candidate,(child,prior));
            }
            if(Scene.DescendantsOf(group).Any(excluded.Contains)) throw new InvalidOperationException("本组的生成物不能作为本组的样本。");
            excluded.UnionWith(Scene.DescendantsOf(group));
        }
        var surface=new Scene();
        if (ground)
            surface.Objects.AddRange(Scene.Objects.Where(o=>!excluded.Contains(o) && o.Meshes.Count!=0 && o.ActiveInHierarchy));
        var anchor=Resolve(data.GetProperty("center").GetInt64());
        var center=anchor.WorldPosition;
        var random=new Random(seed);
        IEnumerable<(Vector3 Point,float Yaw)> Area()
        {
            for(int i=0;i<count*30;i++)
            {
                float angle=random.NextSingle()*MathF.Tau;
                float distance=radius*MathF.Sqrt(random.NextSingle());
                yield return (center+new Vector3(MathF.Cos(angle)*distance,0,MathF.Sin(angle)*distance),angle);
            }
        }
        bool spline=data.TryGetProperty("path",out var path) && path.ValueKind==JsonValueKind.Array;
        var candidates=spline ? AlongPath(Resolve(path[0].GetInt64()),path[1].GetInt32(),spacing) : Area();
        int total=sources.Sum(s=>s.Weight);
        if(previous==null)
        {
            group.Name=spline ? $"样条布景 · {seed}" : $"区域布景 · {seed}";
            Scene.AddObject(group);
        }
        var locked=instances.Select(i=>i.Candidate).ToHashSet();
        var samples=0;
        int created=0,moved=0;
        foreach (var (p,yaw) in candidates)
        {
            if (++samples>count*1000 || instances.Count>=count) break;
            if(locked.Contains(samples)) continue;
            if (!float.IsFinite(p.LengthSquared())) throw new InvalidDataException("对象坐标超出范围。");
            var xz=new Vector2(p.X,p.Z);
            // Independent random stream per candidate. A rejected sample never
            // changes source selection, yaw or size further along the spline.
            var pick=new Random(unchecked(seed*16777619^samples));
            int ticket=pick.Next(total);
            var source=sources.First(s=>(ticket-=s.Weight)<0).Node;
            var rotation=rotate ? Quaternion.CreateFromAxisAngle(Vector3.UnitY,spline?yaw:pick.NextSingle()*MathF.Tau) : Quaternion.Identity;
            float factor=1+variation*(2*pick.NextSingle()-1);
            var box=templates[source].Place(p,factor,rotation);
            if (placed.Any(v=>Vector2.DistanceSquared(v,xz)<spacing*spacing*(spline?.98f:1)) ||
                occupied.Any(box.Overlap)) continue;
            Vector3 at=p;
            if (ground)
            {
                if (!World.TryPick(surface,p+Vector3.UnitY,-Vector3.UnitY,out var hit,.001f,256)) continue;
                at=hit.Position-Vector3.UnitY*(templates[source].Low.Y*factor);
            }
            Guid template=SceneDirection.Bind(source);
            GameObject copy;
            if(old.TryGetValue(samples,out var found) && found.Instance.Source==template)
            {
                copy=found.Node;
                old.Remove(samples);
            }
            else
            {
                if (Scene.Objects.Count+1+Scene.DescendantsOf(source).Count()>10000)
                    throw new InvalidOperationException("散布后将超过场景的 10000 个对象上限。请减小数量。");
                copy=Scene.DuplicateTree(source);
                if (!Scene.Reparent(copy,group,true)) throw new InvalidOperationException("样本的父对象产生剪切，无法保留变换。");
                created++;
            }
            if(!Matrix4x4.Decompose(source.World,out var scale,out var orient,out _))
                throw new InvalidOperationException("样本的变换无法分解。");
            orient=rotation*orient; scale*=factor;
            if(copy.Scale!=scale || copy.LocalRotation!=orient || copy.Position!=at)
            {
                copy.Scale=scale;copy.LocalRotation=orient;copy.Position=at;
                moved++;
            }
            instances.Add(new(SceneDirection.Bind(copy),template,samples,false));
            occupied.Add(box);
            placed.Add(xz);
        }
        if (instances.Count==0) throw new InvalidOperationException("没有可用落点。请检查占地、禁放范围、贴地、路径或间距。");
        foreach(var stale in old.Values) Scene.RemoveTree(stale.Node);
        var rule=new ScatterRule(SceneDirection.Bind(group),SceneDirection.Bind(anchor),
            spline ? SceneDirection.Bind(Resolve(path[0].GetInt64())):Guid.Empty,spline ? path[1].GetInt32():-1,
            sources.Select(s=>new ScatterSource(SceneDirection.Bind(s.Node),s.Weight)).ToImmutableArray(),
            obstacles.Select(o=>SceneDirection.Bind(o)).ToImmutableArray(),count,seed,spacing,radius,variation,ground,rotate,[..instances]);
        var rules=Scene.Direction.Scatter.Where(r=>r!=previous && SceneDirection.Resolve(Scene,r.Group)!=null).ToImmutableArray();
        Scene.Direction=Scene.Direction with {Scatter=rules.Add(rule)};
        Selected=Scene.Objects.IndexOf(group);
        return $"放置 {instances.Count} / {count}，新建 {created}，更新 {Math.Max(0,moved-created)}，保留锁定 {locked.Count}。Ctrl+Z 撤销。";
    }
}
