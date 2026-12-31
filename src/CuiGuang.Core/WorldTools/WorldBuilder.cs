using System.Numerics;
using static CuiGuang.Core.WorldPlan;

namespace CuiGuang.Core;

public static class WorldBuilder
{
    internal const string Part = "world.generated";
    internal const string Rain = "world.precipitation", Cloud = "world.clouds", Bolt = "world.bolt";
    const string Climate = "world.climate";
    static readonly Lazy<Mesh> Cube = new(()=>World.Primitive("立方体").Meshes[0]);
    static readonly Lazy<Mesh> Orb = new(()=>World.Primitive("球体").Meshes[0]);

    public static Scene CreateValleyDemo()
    {
        var village=WorldPlan.Generate(73,9,155,6);
        village.Lines.Add(new(LineKind.Fence,[new(-7,8),new(-4,8.5f),new(-2,9)],1.1f));
        village.Lines.Add(new(LineKind.Fence,[new(2,9),new(4,8),new(7,8)],1.1f));
        village.Lines.Add(new(LineKind.Patrol,[new(-1,9),new(.3f,5),new(0,1),new(-.4f,-6)],1,2));
        var demo=CreateScene(village,new(){Weather=SkyWeather.Clear,Hour=8.5f,DaySeconds=300});
        var camera=World.FindMainCamera(demo)!;
        camera.Position=new(2.5f,6,16);
        camera.Rotation=new(-14,-8,0);
        return demo;
    }

    public static Scene CreateScene(WorldPlan plan, ClimateComponent? sky = null)
    {
        var scene = World.Create(false);
        scene.Objects.RemoveAll(o => o.Source=="平面");
        scene.Name = "松风谷";
        scene.Objects[0].Position = new(0,14,25);
        scene.Objects[0].Rotation = new(-29,0,0);
        scene.Objects[1].Rotation = new(34,26,0);
        Bake(scene,plan,sky);
        return scene;
    }

    /// <summary>Prepare and validate all generated geometry before changing any existing scene object.</summary>
    public static GameObject Bake(Scene scene, WorldPlan plan, ClimateComponent? sky = null, GameObject? target = null)
        => Prepare(scene, plan, sky, target)();

    public static Func<GameObject> Prepare(Scene scene, WorldPlan plan, ClimateComponent? sky = null, GameObject? target = null)
    {
        plan.Validate();
        if (target!=null && (!scene.Objects.Contains(target) || !target.Components.OfType<WorldKitComponent>().Any()))
            throw new ArgumentException("请选择含世界草图的根对象。");
        var light = World.FindPrimaryLight(scene);
        var root = target ?? new GameObject("世界草图");
        var old = new HashSet<GameObject>();
        if (target!=null)
        {
            foreach(var child in scene.ChildrenOf(target).Where(o=>o.Source is Part or Climate))
            {
                old.Add(child);
                foreach(var o in scene.DescendantsOf(child))
                {
                    if (o.Source is not (Part or Rain or Cloud or Bolt))
                        throw new InvalidOperationException("请先将手动添加的子对象移出生成组，避免在重新生成时丢失。");
                    old.Add(o);
                }
            }
        }
        if (sky!=null && scene.Objects.Any(o=>!old.Contains(o) && o.Get<ClimateComponent>()!=null))
            throw new InvalidOperationException("场景已有天气控制器，请关闭草图里的昼夜天气或编辑原有草图。");
        var parts = new List<(GameObject Node, GameObject Parent)>();
        GameObject Child(string name,GameObject parent,string tag=Part)
        {
            var o=new GameObject(name) {Source=tag};
            parts.Add((o,parent));
            return o;
        }
        if (plan.IncludeTerrain) Child("地表",root).Meshes.Add(Terrain(plan));
        if (plan.Plants.Count>0)
        {
            var vegetation=Child("植被",root);
            foreach(var tile in plan.Plants.GroupBy(p=>(p.Kind,(int)((p.At.X+WorldPlan.Half)/12),(int)((p.At.Y+WorldPlan.Half)/12))))
            {
                var batch = new ShapeBatch();
                foreach (var p in tile) batch.PlantMesh(p,plan.Point(p.At));
                if(batch.Empty) continue;
                var o=Child((tile.Key.Kind==Foliage.Fir?"松林":"草甸")+" · "+tile.Count(),vegetation);
                o.Meshes.Add(batch.Finish(new("草木",.89f,Kind:4)));
                o.Add(new LodGroupComponent { MediumDistance=35, FarDistance=70, CullDistance=140 });
            }
        }
        foreach(var line in plan.Lines)
        {
            var path=PathSamples(line.Nodes);
            if (path.Length<2) throw new InvalidOperationException("路径至少需要两个不同的点。");
            var name = line.Kind switch {LineKind.Road=>"石径",LineKind.River=>"溪流", LineKind.Fence=>"栅栏",_=>"巡游光球"};
            var o=Child(name,root);
            if (line.Kind==LineKind.Patrol)
            {
                o.Position=plan.Point(path[0],1);
                o.Scale=new(.48f); o.Tint=new(.99f,.63f,.24f,1);
                o.Meshes.Add(Orb.Value);
                o.MaterialSlots[0]=new() { Emission=1.7f };
                o.Add(new RouteComponent { Samples=path.Select(p=>plan.Point(p,1)).ToArray(),Speed=line.Speed });
            }
            else o.Meshes.Add(line.Kind==LineKind.Fence ? Fence(plan,path,line.Width) : Ribbon(plan,path,line));
            if (line.Kind == LineKind.River)
                o.Add(new WaterFlowComponent { FollowRiver = true, Speed = line.Speed });
        }
        foreach (var block in plan.Blocks)
        {
            var name=block.Kind switch {BlockKind.Room=>"白盒 · 房间",BlockKind.Stairs=>"白盒 · 楼梯",BlockKind.Wall=>"白盒 · 墙体",_=>"谷仓"};
            var o=Child(name,root);
            o.Position=plan.Point(block.At);
            o.Rotation=new(0,block.Yaw,0);
            if(block.Kind==BlockKind.Cabin && block.Size.X>=2 && block.Size.Y>=2.2f && block.Size.Z>=1.5f)
                Child("木窗与梁柱",o).Meshes.Add(ShapeBatch.CabinDetails(block.Size));
            BuildBlock(block,(label,position,size,tint,angle,collision)=>
            {
                var part=Child(label,o);
                part.Position=position; part.Scale=size; part.Tint=new(tint,1); part.Rotation=new(0,0,angle);
                part.Meshes.Add(Cube.Value);
                if(collision) part.Add(new ColliderComponent { Static=true });
            });
        }
        if (sky!=null)
        {
            var o=Child("昼夜天气",root,Climate);
            o.Add((ClimateComponent)sky.Clone());
            for(int i=0;i<3;i++) Child("降水带 "+(i+1),o,Rain);
            Child("流云",o,Cloud);
            Child("闪电",o,Bolt);
        }
        bool addSun = sky != null && light == null;
        if (scene.Objects.Count-old.Count+parts.Count+(target==null?1:0)+(addSun?1:0)>10000)
            throw new InvalidOperationException("生成后对象数量将超过 10000。请减少建筑或楼梯数量。");
        var authored = plan.Copy();
        return () =>
        {
            if (target==null) scene.Objects.Add(root);
            else
            {
                foreach (var obj in old)
                    if (obj.Parent == target) obj.Parent = null;
                scene.Objects.RemoveAll(old.Contains);
            }
            var data=root.Components.OfType<WorldKitComponent>().FirstOrDefault() ?? root.Add(new WorldKitComponent());
            data.Plan=authored;
            foreach (var (node, parent) in parts)
            {
                node.Parent = parent;
                scene.Objects.Add(node);
            }
            if (addSun) light = SceneObjectFactory.Create(scene, "sun");
            if (sky!=null && light != null && !light.Components.OfType<EnvironmentComponent>().Any()) light.Add(new EnvironmentComponent());
            scene.NotifyStructureChanged();
            return root;
        };
    }

    public static Mesh Terrain(WorldPlan plan)
    {
        Vertex[] v=new Vertex[N*N];
        int[] indices=new int[(N-1)*(N-1)*6];
        int k=0;
        for(int z=0;z<N;z++) for(int x=0;x<N;x++)
        {
            int i=z*N+x;
            v[i]=new(plan.Point(At(x,z)),plan.Normal(x,z),plan.Color(i),new Vector2(x,z)/(N-1));
            if (x==N-1 || z==N-1) continue;
            indices[k++]=i; indices[k++]=i+N; indices[k++]=i+1;
            indices[k++]=i+1; indices[k++]=i+N; indices[k++]=i+N+1;
        }
        return new(v,indices,new("混合地表",.9f,Kind:2));
    }

    static Mesh Ribbon(WorldPlan plan,Vector2[] path,WorldLine line)
    {
        bool river=line.Kind==LineKind.River;
        float width=line.Width;
        int across=Math.Clamp((int)MathF.Ceiling(width/.26f),2,64);
        var vertices=new List<Vertex>();
        var indices=new List<int>();
        float length=0;
        for(int i=0;i<path.Length;i++)
        {
            if(i>0) length+=Vector2.Distance(path[i],path[i-1]);
            var direction=path[Math.Min(path.Length-1,i+1)]-path[Math.Max(0,i-1)];
            if(direction.LengthSquared()<1e-8f) direction=path[i]-path[Math.Max(0,i-1)];
            var side=Vector2.Normalize(new Vector2(-direction.Y,direction.X));
            for(int j=0;j<=across;j++)
            {
                float u=j/(float)across;
                var p=path[i]+side*((u-.5f)*width);
                var color=river ? new Vector4(.21f,.56f,.61f,1)
                    : j==0 || j==across ? new Vector4(.38f,.34f,.28f,1) : new Vector4(.76f,.68f,.56f,1);
                int a=vertices.Count;
                vertices.Add(new(plan.Point(p,river?.06f:.042f),Vector3.UnitY,color,new(u,length)));
                if(i==0 || j==0) continue;
                int b=a-across-1;
                indices.AddRange([b-1,b,a-1,a-1,b,a]);
            }
        }
        return new([..vertices],[..indices],river?new("溪流",.13f,Kind:1):new("铺路石",.89f,Kind:2));
    }

    static Mesh Fence(WorldPlan plan,Vector2[] path,float height)
    {
        var batch=new ShapeBatch();
        var previous=plan.Point(path[0]);
        var rise=Vector3.UnitY*height;
        var wood=new Vector3(.52f,.32f,.19f);
        for(int i=0;i<path.Length;i++)
        {
            var p=plan.Point(path[i]);
            if(i>0 && i<path.Length-1 && Vector3.Distance(previous,p)<1.25f) continue;
            batch.Beam(p-Vector3.UnitY*.15f,p+rise,.068f,wood);
            foreach(var h in new[]{rise*.37f,rise*.82f}) batch.Beam(previous+h,p+h,.042f,wood*1.23f);
            previous=p;
        }
        return batch.Finish(new("木栅",.64f,Kind:3));
    }

    static void BuildBlock(WorldBlock b,Action<string,Vector3,Vector3,Vector3,float,bool> add)
    {
        var wall=b.Kind==BlockKind.Cabin ? new Vector3(.88f,.77f,.6f) : new(.79f,.81f,.85f);
        float w=b.Size.X,h=b.Size.Y,d=b.Size.Z;
        if(b.Kind==BlockKind.Wall) { add("墙体",new(0,h/2,0),b.Size,wall,0,true); return; }
        if(b.Kind==BlockKind.Stairs)
        {
            for(int i=0;i<b.Steps;i++)
            {
                float a=h*(i+1)/b.Steps;
                add("踏步 "+(i+1),new(0,a/2,d*(.5f-(i+.5f)/b.Steps)),new(w,a,d/b.Steps),wall,0,true);
            }
            return;
        }
        float thickness=Math.Min(.19f,Math.Min(w,d)*.1f);
        add("地板",new(0,-.08f,0),new(w,.2f,d),wall*.85f,0,true);
        add("背墙",new(0,h/2,-(d-thickness)/2),new(w,h,thickness),wall,0,true);
        float front=(w-Math.Min(w*.52f,1.6f))/2;
        foreach(int s in new[]{-1,1})
        {
            add("侧墙",new(s*(w-thickness)/2,h/2,0),new(thickness,h,d-2*thickness),wall,0,true);
            add("门侧",new(s*(w-front)/2,h/2,(d-thickness)/2),new(front,h,thickness),wall,0,true);
            if(b.Kind==BlockKind.Cabin)
                add("坡顶",new(s*w*.25f,h+w*.13f,0),new(w*.58f+.26f,.17f,d+.5f),new(.29f,.33f,.4f),-s*28,false);
        }
        if(h>2.1f) add("门楣",new(0,(h+2.1f)/2,(d-thickness)/2),new(w-2*front,h-2.1f,thickness),wall,0,true);
    }
}
