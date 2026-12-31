using System.Numerics;
using CuiGuang;
using CuiGuang.Core;

static void Check(bool value,string name)
{
    if (!value) throw new InvalidOperationException(name);
    Console.WriteLine("通过  "+name);
}
static void Reject<T>(Action action,string name) where T:Exception
{
    try {action();}
    catch(T) {Check(true,name);return;}
    throw new InvalidOperationException(name);
}
static bool Equal(float x,float y,float tolerance=.0001f) => Math.Abs(x-y)<tolerance;
static GameObject Root(Scene s) => s.Objects.Single(o=>o.Get<WorldKitComponent>()!=null);
static void Meshes(Scene s)
{
    var all=s.Objects.SelectMany(o=>o.Meshes).Distinct().ToArray();
    Check(all.Length>0 && all.All(m=>m.Indices.Length>0 && m.Indices.Length%3==0 &&
        m.Indices.All(i=>(uint)i<m.Vertices.Length) && m.Vertices.All(v=>float.IsFinite(v.Position.LengthSquared()) &&
        float.IsFinite(v.Color.LengthSquared()) && Equal(v.Normal.Length(),1,.001f))),"网格顶点、索引、法线");
}
var edit=new WorldPlan();
edit.Brush(GroundTool.Raise,default,2,1);
Check(Equal(edit.Height(default),1) && Equal(edit.Height(new(3,3)),0),"半径及抬升");
edit.Brush(GroundTool.Lower,default,2,.25f);
Check(Equal(edit.Height(default),.75f),"降低");
edit.Brush(GroundTool.Smooth,default,2,1);
Check(edit.Height(default) is >0 and <.75f,"平滑");
edit.Brush(GroundTool.Level,default,2,1,2);
edit.Brush(GroundTool.Snow,default,2,.5f);
Check(Equal(edit.Height(default),2) && edit.Layers[WorldPlan.N*WorldPlan.N/2]==new Vector4(.5f,0,0,.5f),"整平和绘制地表");
var testSurface=WorldBuilder.CreateScene(edit);
var hitAt=new Vector2(.16f,.33f);
Check(World.TryPick(testSurface,new(hitAt.X,20,hitAt.Y),-Vector3.UnitY,out var hit)
    && Equal(hit.Position.Y,edit.Height(hitAt)),"地形拾取与高度查询一致");
var world=WorldPlan.Generate(73);
var identical=WorldPlan.Generate(73);
var other=WorldPlan.Generate(555);
Check(world.Heights.SequenceEqual(identical.Heights) && world.Plants.SequenceEqual(identical.Plants)
    && !world.Heights.SequenceEqual(other.Heights),"固定种子生成与差异");
Check(world.Plants.Any(p=>p.Kind==Foliage.Fir) && world.Plants.Any(p=>p.Kind==Foliage.Grass)
    && world.Plants.Select(p=>p.Scale).Distinct().Count()>20 && world.Plants.Select(p=>p.Yaw).Distinct().Count()>20,"随机松林和草甸");
world.Blocks.Add(new(BlockKind.Room,new(12,5),new(5,3,4),0));
world.Blocks.Add(new(BlockKind.Wall,new(7,7),new(3,2,.15f),45));
world.Blocks.Add(new(BlockKind.Stairs,new(-8,8),new(2,2,4),0,9));
world.Lines.Add(new(LineKind.Fence,[new(-7,1),new(-7,1),new(-7,-5),new(-4,-5)],1.2f));
world.Lines.Add(new(LineKind.Patrol,[new(0,3),new(-1,0),new(0,-3)],1,2));
var scene=WorldBuilder.CreateScene(world,new() { Weather=SkyWeather.Thunderstorm,Hour=23,DaySeconds=24 });
Meshes(scene);
var root=Root(scene);
Check(scene.Objects.Count(o=>o.Name.StartsWith("踏步 ") && o.Get<ColliderComponent>()?.Static==true)==9 &&
    scene.Objects.Any(o=>o.Name=="白盒 · 房间") && scene.Objects.Any(o=>o.Name=="白盒 · 墙体"),"楼梯、房间、墙体");
Check(scene.Objects.Any(o=>o.Name=="栅栏") && scene.Objects.Any(o=>o.Name=="石径") &&
    scene.Objects.Any(o=>o.Meshes.Any(m=>m.Material.Kind==1)),"样条道路、围栏和水面");
var copy=scene.Clone();
var clone=Root(copy).Get<WorldKitComponent>()!.Plan;
clone.Heights[0]=22;
clone.Lines[0].Nodes[0]=new(14,10);
var original=root.Get<WorldKitComponent>()!.Plan;
Check(original.Heights[0]!=22 && original.Lines[0].Nodes[0]!=clone.Lines[0].Nodes[0],"克隆隔离撤销数据");
var file=Path.Combine(Path.GetTempPath(),"world-"+Guid.NewGuid().ToString("N")+".cgs");
try
{
    SceneFile.Save(scene,file);
    var loaded=SceneFile.Load(file);
    var restored=Root(loaded).Get<WorldKitComponent>()!.Plan;
    restored.Validate();
    Check(restored.Layers.SequenceEqual(world.Layers) && restored.Lines[0].Nodes.SequenceEqual(world.Lines[0].Nodes) &&
        restored.Blocks.SequenceEqual(world.Blocks) && restored.Plants.SequenceEqual(world.Plants),"CGS 存储和还原草图");
    using var game=new PlaySession(loaded);
    game.Start();
    var climate=loaded.Objects.Select(o=>o.Get<ClimateComponent>()).Single(c=>c!=null)!;
    var mover=loaded.Objects.Single(o=>o.Get<RouteComponent>()!=null);
    var initial=mover.Position;
    var drops=loaded.Objects.First(o=>o.Name=="降水带 1");
    var clouds=loaded.Objects.First(o=>o.Name=="流云");
    var p=drops.Position;var q=clouds.Position;
    bool flash=false;
    for(int i=0;i<45;i++){game.Step(.05f);flash|=climate.Flash>0;}
    Check(flash && Equal(climate.CurrentHour,1.25f,.01f) && loaded.SunIntensity<.1f,"跨午夜运行、闪电和夜间光照");
    Check(!Equal(Vector3.Distance(mover.Position,initial),0) && !Equal(Vector3.Distance(q,clouds.Position),0)
        && !Equal(Vector3.Distance(p,drops.Position),0),"雨丝、云层、巡游路径移动");
    climate.Weather=SkyWeather.Snow;game.Step(.05f);
    Check(drops.Meshes[0].Material.Name=="飞雪","动态切换雪景");
    Meshes(loaded);
    climate.Weather=SkyWeather.Clear;climate.DaySeconds=0;climate.Hour=12;game.Step(.05f);
    Check(loaded.SunIntensity>.9f && drops.Meshes.Count==0 && climate.CurrentHour==12,"固定晴昼");
}
finally{if(File.Exists(file))File.Delete(file);}
string source = Path.ChangeExtension(file, ".cgworld");
try
{
    new WorldAsset(world, new ClimateComponent { Weather = SkyWeather.Snow, Hour = 17 }).Save(source);
    var asset = WorldAsset.Load(source);
    Check(asset.Plan.Layers.SequenceEqual(world.Layers) && asset.Plan.Lines[0].Nodes.SequenceEqual(world.Lines[0].Nodes)
        && asset.Sky is { Weather: SkyWeather.Snow, Hour: 17 }, "世界资源还原图层、样条和天气");
    var preview = World.Create(false);
    var generated = asset.Apply(preview, preview.Objects[0]);
    var before = preview.Objects.Count;
    var update = WorldBuilder.Prepare(preview, asset.Plan, asset.Sky, generated);
    Check(preview.Objects.Count == before && update() == generated && preview.Objects.Count == before, "世界资源更新复用根节点");
    asset.Plan.Heights[0] = 100;
    Reject<InvalidDataException>(() => asset.Save(source), "不写入无效世界草图");
    Check(generated.Get<WorldKitComponent>()!.Plan.Heights[0] == WorldAsset.Load(source).Plan.Heights[0], "草图源与场景隔离");
}
finally { if (File.Exists(source)) File.Delete(source); }
var count=scene.Objects.Count;
Reject<InvalidOperationException>(()=>WorldBuilder.Bake(scene,new(),new()),"拒绝第二套全局天气");
Check(count==scene.Objects.Count,"失败不改原场景");
var manual=World.Primitive("立方体");scene.Objects.Add(manual);
scene.Reparent(manual,scene.ChildrenOf(root).First(),false);
Reject<InvalidOperationException>(()=>WorldBuilder.Bake(scene,new(),null,root),"保护附在生成组中的手工对象");
scene.Reparent(manual,root,false);root.Position=new(4,1,2);
WorldBuilder.Bake(scene,new(),null,root);
Check(scene.Objects.Contains(manual) && root.Position==new Vector3(4,1,2) && scene.Objects.All(o=>o.Get<RouteComponent>()==null),"重建保留根变换、自定义对象");
Reject<InvalidDataException>(()=>WorldBuilder.CreateScene(new WorldPlan {Heights=[1]}),"拒绝无效草图");
var physics=WorldBuilder.CreateScene(new());
var ball=World.Primitive("球体");
ball.Position=new(0,4,0);ball.Add(new RigidBodyComponent());ball.Add(new ColliderComponent{Shape=CollisionShape.Sphere});ball.Add(new CharacterComponent());
physics.Objects.Add(ball);
using(var session=new PlaySession(physics))
{
    session.Start();
    for(int i=0;i<120;i++)session.Step(1f/60);
    Check(Equal(ball.Position.Y,.5f) && ball.Get<RigidBodyComponent>()!.Grounded,"直立地表支持刚体");
    Input.Sample(["Space"]);session.Step(1f/60);Input.Sample([]);
    Check(ball.Position.Y>.54f,"地表起跳");
}
if (args is ["--example",var destination])
{
    var demo=WorldBuilder.CreateValleyDemo();
    if (File.Exists(destination)) throw new IOException("请指定新文件名。");
    SceneFile.Save(demo,destination);
    Console.WriteLine("示例  "+Path.GetFullPath(destination));
}
Console.WriteLine("WorldTools OK");
