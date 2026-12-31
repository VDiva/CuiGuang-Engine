using System.Numerics;
using CuiGuang;
using CuiGuang.Core;
using CuiGuang.Runtime;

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
    var snapshot = new RenderSnapshot();
    snapshot.Capture(loaded);
    Check(ClimateComponent.Find(snapshot.Scene) is { Weather: SkyWeather.Snow, UsesWeatherMeshes:true, DriveSun:true },
        "草图天气快照保留几何降水标记，避免重复渲染");
    climate.Weather=SkyWeather.Fog;game.Step(.05f);
    var sky=World.FindPrimaryLight(loaded)!.Get<EnvironmentComponent>()!;
    var bolt=loaded.Objects.Single(o=>o.Name=="闪电");
    Check(sky.FogDensity>5 && drops.Meshes.Count==0 && bolt.Meshes.Count==0 && !bolt.Enabled && climate.Flash==0,
        "雾天增加雾密度并清除降水和闪电");
    climate.Weather=SkyWeather.Thunderstorm;climate.Density=0;game.Step(.04f);
    Check(climate.Flash==0 && drops.Meshes.Count==0 && bolt.Meshes.Count==0 && !bolt.Enabled,
        "雷暴强度为零时无降水和闪电");
    climate.Density=1;
    climate.Weather=SkyWeather.Clear;climate.DaySeconds=0;climate.Hour=12;game.Step(.05f);
    Check(loaded.SunIntensity>.9f && drops.Meshes.Count==0 && climate.CurrentHour==12 && Equal(sky.FogDensity,.7f),"固定晴昼");
    climate.DriveSun=false;game.Step(.05f);
    Check(!climate.UsesWeatherMeshes && clouds.Meshes.Count==0,"改用独立天气后移除旧云层");
}
finally{if(File.Exists(file))File.Delete(file);}
Check(ClimateComponent.Lightning(2.14f)==1 && ClimateComponent.Lightning(2.25f)==0 &&
    ClimateComponent.Lightning(2.34f) is >0 and <1 && Equal(ClimateComponent.Lightning(9.84f),1),"闪电双脉冲与重复周期");
{
    var standalone=World.Create(true);
    var sun=World.FindPrimaryLight(standalone)!;
    var rotation=sun.LocalRotation;
    standalone.SunIntensity=.54f;
    var env=sun.Add(new EnvironmentComponent { FogDensity=.81f, SkyBrightness=.66f, SkyRotation=61, Ambient=.37f });
    var owner=new GameObject("天气");
    standalone.AddObject(owner);
    var controller=owner.Add(ClimateComponent.CreateWeather());
    controller.Weather=SkyWeather.Fog;
    try
    {
        SceneFile.SaveBinary(standalone,file);
        Check(ClimateComponent.Find(SceneFile.Load(file)) is { Weather: SkyWeather.Fog, DriveSun:false, DaySeconds:0 },
            "独立天气二进制场景读写");
    }
    finally{if(File.Exists(file))File.Delete(file);}
    var second=sun.Add(new ClimateComponent { Weather=SkyWeather.Rain, Enabled=false });
    using var play=new PlaySession(standalone);
    play.Start();play.Step(.05f);
    var capture=new RenderSnapshot();
    capture.Capture(standalone);
    controller.Weather=SkyWeather.Thunderstorm;
    for(int i=0;i<42;i++)play.Step(.05f);
    Check(controller.Flash>0 && !controller.UsesWeatherMeshes && standalone.Objects.Count==3 &&
        sun.LocalRotation==rotation && standalone.SunIntensity==.54f &&
        env is { FogDensity:.81f, SkyBrightness:.66f, SkyRotation:61, Ambient:.37f },
        "独立天气不改动日光、环境和场景对象");
    Check(ClimateComponent.Find(capture.Scene) is { Weather:SkyWeather.Fog, UsesWeatherMeshes:false },
        "渲染快照隔离天气状态");
    capture.Capture(standalone);
    Check(ClimateComponent.Find(capture.Scene)?.Flash==controller.Flash,"渲染快照更新闪电亮度");
    second.Enabled=true;
    Check(ClimateComponent.Find(standalone)==second,"启用多个控制器时使用首个");
    second.Enabled=false;owner.Enabled=false;
    capture.Capture(standalone);
    Check(ClimateComponent.Find(standalone)==null && ClimateComponent.Find(capture.Scene)==null,"跳过已禁用的天气和对象");
}
{
    var project=Directory.CreateTempSubdirectory("climate-");
    try
    {
        var initial=World.Create(true);
        World.FindPrimaryLight(initial)!.Add(ClimateComponent.CreateWeather());
        var snowy=World.Create(true);
        World.FindPrimaryLight(snowy)!.Add(ClimateComponent.CreateWeather()).Weather=SkyWeather.Snow;
        var assets=project.CreateSubdirectory("Assets");
        SceneFile.Save(snowy,Path.Combine(assets.FullName,"Winter.cgs"));
        using var play=new PlaySession(initial);
        play.Start(projectRoot:project.FullName);
        SceneManager.LoadScene("Winter",LoadSceneMode.Additive);
        play.Step(.02f);
        var capture=new RenderSnapshot();
        capture.Capture(initial);
        Check(ClimateComponent.Find(capture.Scene)?.Weather==SkyWeather.Rain &&
            SceneManager.SetActiveScene(SceneManager.GetSceneByName("Winter")),"叠加加载保留当前场景天气");
        capture.Capture(initial);
        Check(ClimateComponent.Find(initial)?.Weather==SkyWeather.Snow &&
            ClimateComponent.Find(capture.Scene)?.Weather==SkyWeather.Snow,"切换活动场景后快照使用新天气");
    }
    finally { project.Delete(true); }
}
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
WaterFlowChecks.Run(Check);
var archiveFile = Path.Combine(Path.GetTempPath(), $"coop-{Guid.NewGuid():N}.cga");
try
{
    var regions = new Scene();
    regions.Objects.Add(new GameObject("camera") { Source=World.Camera });
    regions.Objects.Add(new GameObject("light") { Source=World.Light });
    var points = new Vector3[] { new(-.1f,0,0), new(25,0,0), new(80,0,0), new(50,0,0) };
    for (int i=0;i<points.Length;i++) regions.Objects.Add(new GameObject($"zone{i}") {Position=points[i]});
    await WorldArchive.BakeAsync(regions,archiveFile,10);
    var stream = await new WorldArchive(archiveFile).OpenAsync();
    await stream.MoveManyAsync([points[0],points[1],points[0]], [points[1],points[2]], radius:0);
    var shared = stream.Scene.Objects.Single(o=>o.Name=="zone1");
    Check(stream.LoadedCount==3 && stream.Scene.Objects.Any(o=>o.Name=="zone0") &&
        stream.Scene.Objects.Any(o=>o.Name=="zone2") && !stream.Scene.Objects.Any(o=>o.Name=="zone3"),
        "多人分区合并、负坐标、落点预加载与重复焦点去重");
    try { await stream.MoveManyAsync([points[3]],token:new CancellationToken(true)); throw new Exception("未取消"); }
    catch (OperationCanceledException) { Check(stream.LoadedCount==3,"取消加载后保留当前分区"); }
    await stream.MoveAsync(points[1],0);
    Check(stream.LoadedCount==1 && stream.Scene.Objects.Contains(shared),"共享分区保留对象实例");
    await stream.MoveManyAsync([]);
    Check(stream.LoadedCount==0 && !stream.Scene.Objects.Contains(shared),"玩家离开后释放分区");
}
finally { if (File.Exists(archiveFile)) File.Delete(archiveFile); }
if (args is ["--example",var destination])
{
    var demo=WorldBuilder.CreateValleyDemo();
    if (File.Exists(destination)) throw new IOException("请指定新文件名。");
    SceneFile.Save(demo,destination);
    Console.WriteLine("示例  "+Path.GetFullPath(destination));
}
Console.WriteLine("WorldTools OK");
