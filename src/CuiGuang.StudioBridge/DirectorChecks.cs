using System.Numerics;
using System.Text.Json;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge;

static partial class Program
{
    static void CheckVariantStorage(string input,string output)
    {
        var scene=SceneFile.Load(input);
        var names=scene.Direction.Variants.Select(v=>v.Name).ToArray();
        if(names.Length==0)throw new InvalidDataException("没有可迁移的变体。");
        var before=names.Select(n=>LevelVariants.Compare(scene,n)).ToArray();
        LevelVariants.Compact(scene);
        using(var stream=new FileStream(output,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            SceneFile.Write(scene,stream);
        var loaded=SceneFile.Load(output);
        for(int i=0;i<names.Length;i++)
        {
            var delta=LevelVariants.Compare(loaded,names[i]);
            if((delta.Changed,delta.Missing)!=(before[i].Changed,before[i].Missing))throw new InvalidDataException("变体迁移差异不匹配。");
            Console.WriteLine(names[i]+" "+delta);
        }
        foreach(var name in names)
        {
            LevelVariants.Apply(loaded,name);
            var remaining=LevelVariants.Compare(loaded,name);
            if(remaining.Changed!=0)throw new InvalidDataException("变体切换不完整。"+remaining);
        }
        Console.WriteLine($"PASS {new FileInfo(input).Length} -> {new FileInfo(output).Length} bytes, {loaded.Direction.VariantBlocks?.Count ?? 0} shared blocks.");
    }

    static void CheckDirector()
    {
        var doc=new StudioDocument();
        doc.Open("",true);
        void Assert(bool check,string field)
        {
            if(!check)throw new InvalidDataException("Director: "+field);
        }
        JsonElement Report()=>JsonSerializer.SerializeToElement(doc.DirectorStatus());
        void Send(object payload)
        {
            var fields=JsonSerializer.SerializeToNode(payload)!;
            fields["revision"]=doc.EditRevision;
            doc.DirectScene(JsonSerializer.SerializeToElement(fields));
        }
        long Key(GameObject obj)
        {
            var details=JsonSerializer.SerializeToElement(doc.Message("changed","test"));
            return details.GetProperty("nodes")[doc.Scene.Objects.IndexOf(obj)].GetProperty("viewKey").GetInt64();
        }
        GameObject Add(string name)
        {
            var obj=new GameObject(name); doc.Scene.AddObject(obj); return obj;
        }
        var a=Add("台灯 · 散光");
        var b=Add("台灯 · 主灯");
        a.Add(new PointLightComponent{Intensity=10,CastShadows=true});
        b.Add(new SpotLightComponent{Intensity=3,LightGroup="灯具"});
        var floor=SceneObjectFactory.Create(doc.Scene,"cube");
        floor.Position=new(0,-.5f,0);
        floor.Scale=new(40,1,40);
        var spool=SceneObjectFactory.Create(doc.Scene,"cube");
        spool.Name="样本"; spool.Position=new(0,.5f,0);
        var meshRenderer=spool.Get<MeshRendererComponent>() ?? spool.Add(new MeshRendererComponent());
        meshRenderer.LightingChannels=2;
        var baked=spool.Add(new BakedSurfaceComponent{Lightmap=new TextureMap("晴昼",1,1,[64,64,64,255])});
        spool.MaterialSlots[0]=new(){Metallic=.7f};
        spool.MaterialSlots[0].Albedo=new TextureMap("共享",64,64,new byte[64*64*4]);
        Add("线").Parent=spool;
        var world=Add("街道");
        world.Position=new(0,0,4);
        world.Add(new WorldKitComponent()).Plan.Lines.Add(new(LineKind.Patrol,[new(-3,0),new(3,0)],1));
        var camera=doc.MainCamera;
        var cine=camera.Add(new CineCameraComponent{FocalLength=50});
        var vent=Add("窗").Add(new WindZoneComponent{Strength=2});
        var shower=Add("斜雨");
        shower.Add(new ParticlesComponent());
        shower.Enabled=false;
        var ids=new long[][]{[Key(a),0]};
        var all=new long[][]{[Key(a),0],[Key(b),0]};
        var map=Report().GetProperty("lamps");
        Assert(map.GetArrayLength()==2 && map[0].GetProperty("faces").GetInt32()==6 &&
            map[1].GetProperty("group").GetString()=="灯具","groups & shadow costs");
        Send(new{action="capture",slot=0});
        Assert(!doc.CanUndo,"capture changed history");
        Send(new{action="solo",targets=ids});
        Assert(a.Get<PointLightComponent>()!=null && !b.Components[0].Enabled,"solo");
        Send(new{action="unsolo"});
        Assert(b.Components[0].Enabled,"end solo");
        Send(new{action="dim",targets=all});
        Assert(a.Get<PointLightComponent>()!.Intensity==8,"batch");
        cine.FocalLength=35;
        vent.Strength=8;
        shower.Enabled=true;
        meshRenderer.LightingChannels=4;
        baked.Lightmap=new TextureMap("雨夜",1,1,[25,12,10,255]);
        spool.MaterialSlots[0].Metallic=.3f;
        Send(new{action="capture",slot=1});
        Send(new{action="restore",slot=0,scope="weather"});
        Assert(cine.FocalLength==35 && doc.Scene.Objects.First(o=>o.Name=="窗").Get<WindZoneComponent>()!.Strength==2 &&
               a.Get<PointLightComponent>()!.Intensity==8,"scoped restore");
        Send(new{action="restore",slot=0,scope="all"});
        Assert(doc.MainCamera.Get<CineCameraComponent>()!.FocalLength==50 && spool.MaterialSlots[0].Metallic==.7f &&
               a.Get<PointLightComponent>()!.Intensity==10,"all scopes");
        Send(new{action="restore",slot=1,scope="materials"});
        Assert(spool.MaterialSlots[0].Metallic==.3f,"slot B");
        long source=Key(spool), path=Key(world), block=Key(floor);
        doc.History(false);
        Assert(doc.Scene.Objects.Single(o=>o.Name=="样本").MaterialSlots[0].Metallic==.7f,"undo");
        doc.History(true);
        Console.WriteLine("PASS light grouping, solo/restore, shadow cost, look A/B, isolated scope & history");
        int start=doc.Scene.Objects.Count;
        void Scatter(bool line,long[] exclude) => Send(new {
            action="scatter", count=4, spacing=1f, seed=713, ground=true, rotate=true, variation=0f, radius=5,
            center=source,sources=new long[][]{[source,1]},exclude,path=line? new long[]{path,0}:null
        });
        Scatter(false,[]);
        Assert(doc.Scene.Objects.Count==start+9,"tree count");
        Vector3[] Positions()=>doc.Scene.ChildrenOf(doc.Object).Select(c=>c.WorldPosition).ToArray();
        var pos=Positions();
        Assert(pos.All(p=>MathF.Abs(p.Y-.5f)<.01f) && pos.SelectMany(p=>pos.Where(q=>q!=p).Select(q=>Vector3.Distance(p,q))).Min()>=1,
            "ground & spacing");
        doc.History(false);
        Assert(doc.Scene.Objects.Count==start,"scatter undo");
        Scatter(false,[]);
        Assert(Positions().SequenceEqual(pos),"deterministic");
        doc.History(false);
        Send(new{action="scatter",count=12,spacing=.1f,seed=35,ground=true,rotate=false,variation=.5f,
            radius=5f,center=source,sources=new long[][]{[source,1]},exclude=Array.Empty<long>()});
        var mixed=doc.Scene.ChildrenOf(doc.Object).ToArray();
        Assert(mixed.Length==12 && mixed.All(l=>mixed.All(r=>l==r ||
            MathF.Abs(l.Position.X-r.Position.X)>=(l.Scale.X+r.Scale.X)*.5f-.0001f ||
            MathF.Abs(l.Position.Z-r.Position.Z)>=(l.Scale.Z+r.Scale.Z)*.5f-.0001f)),"scaled footprint overlap");
        doc.History(false);
        Scatter(true,[]);
        Assert(Positions().Length==4 && Positions().All(p=>MathF.Abs(p.Z-4)<.001f),"world spline");
        var group=doc.Object;
        var member=doc.Scene.ChildrenOf(group).First();
        var idsBefore=doc.Scene.ChildrenOf(group).Select(o=>o.CollaborationId).ToArray();
        var groupKey=Key(group);
        doc.Selected=doc.Scene.Objects.IndexOf(member);
        Send(new{action="lockInstance",group=groupKey});
        member.WorldPosition=new(-3,.5f,7);
        Send(new{action="regenerate",group=groupKey});
        Assert(doc.Scene.ChildrenOf(group).Select(o=>o.CollaborationId).SequenceEqual(idsBefore) &&
            member.WorldPosition.Z==7 && doc.Scene.Direction.Scatter.Single().Instances.Count(i=>i.Locked)==1,"stable scatter & locked placement");
        using(var output=new MemoryStream())
        {
            SceneFile.Write(doc.Scene,output);output.Position=0;
            var loaded=SceneFile.Read(output);
            Assert(loaded.Direction.Scatter.Single().Instances[0].Locked,"scatter archive");
        }
        doc.History(false);
        doc.History(false);
        doc.History(false);
        long before=doc.EditRevision;
        try { Scatter(false,[block]); throw new Exception("exclusion ignored"); }
        catch(InvalidOperationException) { }
        Assert(doc.EditRevision==before && doc.Scene.Objects.Count==start,"failed scatter atomic");
        Send(new{action="saveVariant",slot=0,name="晴昼"});
        Send(new{action="saveVariant",slot=1,name="雨夜"});
        Assert(doc.Scene.Direction.VariantBlocks?.Count==1,"duplicate texture stored once");
        var trial=doc.Scene.Clone();
        LevelVariants.Remove(trial,"晴昼");
        Assert(trial.Direction.VariantBlocks?.Count==1,"shared texture retained");
        LevelVariants.Remove(trial,"雨夜");
        Assert(trial.Direction.VariantBlocks==null,"orphan blocks discarded");
        var lamp=doc.Scene.Objects.First(o=>o.Name=="台灯 · 散光");
        lamp.Name="台灯 · 移动后";
        Send(new{action="applyVariant",name="晴昼"});
        Assert(lamp.Get<PointLightComponent>()!.Intensity==10 && lamp.Name=="台灯 · 移动后" &&
            !doc.Scene.Objects.Single(o=>o.Name=="斜雨").Enabled &&
            doc.Scene.Objects.Single(o=>o.Name=="样本").Get<BakedSurfaceComponent>()!.Lightmap!.Name=="晴昼","variant stable binding");
        Assert(LevelVariants.Compare(doc.Scene,"雨夜").Changed>0,"variant diff");
        doc.Selected=doc.Scene.Objects.IndexOf(doc.MainCamera);
        Send(new{action="shotKey",seconds=0f,blend=0f});
        doc.MainCamera.Get<CineCameraComponent>()!.FocalLength=70;
        doc.MainCamera.Get<CineCameraComponent>()!.FocusTarget="样本";
        Send(new{action="shotKey",seconds=1f,blend=0f});
        GameObject Alternate(string name,float x)
        {
            var node=Add(name);
            node.Add(new CameraComponent{IsMain=false});
            node.Add(new CineCameraComponent{FocalLength=80});
            node.Position=new(x,1,4);
            return node;
        }
        var needle=Alternate("针脚",2);
        var moon=Alternate("月亮",6);
        ShotTrack.Key(doc.Scene,needle,2);
        ShotTrack.Key(doc.Scene,moon,3,.5f);
        ShotTrack.Key(doc.Scene,doc.MainCamera,4);
        doc.Scene.Objects.Single(o=>o.Name=="样本").Name="线轴";
        Send(new{action="queueShot",job=new ShotJob(0,2,30,96,64,2,1,2,1)});
        using(var output=new MemoryStream())
        {
            SceneFile.WriteText(doc.Scene,output);output.Position=0;
            var loaded=SceneFile.Read(output);
            var half=ShotTrack.Evaluate(loaded,.5f);
            Assert(loaded.Direction.Variants.Length==2 && loaded.Direction.Jobs.Single().Samples==2 &&
                half.Camera.Get<CineCameraComponent>()!.FocalLength==60 && !half.HardCut,"persistent lens interpolation");
            Assert(ShotTrack.Evaluate(loaded,2.03f,1.98f).HardCut && !ShotTrack.Evaluate(loaded,2.04f,2.03f).HardCut,
                "one reset per camera cut");
            var turn=ShotTrack.Evaluate(loaded,3.25f,2.99f);
            Assert(!turn.HardCut && MathF.Abs(turn.Camera.WorldPosition.X-4)<.0001f &&
                ShotTrack.Evaluate(loaded,4,3.9f).HardCut,"smooth change and return");
            var report=LevelVariants.Apply(loaded,"雨夜");
            Assert(report.Missing==0 && loaded.Objects.First(o=>o.Name=="台灯 · 移动后").Get<PointLightComponent>()!.Intensity==8 &&
                loaded.Objects.First(o=>o.Name=="线轴").Get<MeshRendererComponent>()!.LightingChannels==4 &&
                loaded.Objects.First(o=>o.Name=="线轴").Get<BakedSurfaceComponent>()!.Lightmap!.Name=="雨夜" &&
                loaded.Objects.First(o=>o.Name=="线轴").MaterialSlots[0].Metallic==.3f,"persistent variant materials, channels and lamp");
            loaded.RemoveTree(loaded.Objects.First(o=>o.Name=="线轴"));
            Assert(LevelVariants.Compare(loaded,"晴昼").Missing>0,"missing reference warning");
        }
        Console.WriteLine("PASS stable IDs, locked scatter, CGS1/CGS2, named variants, lens curves, cuts, transitions & jobs");
        doc.Open("",true);
        Assert(Report().GetProperty("looks")[0].GetString()=="","scene switch");
        Console.WriteLine("PASS grounded weighted subtree scattering, seed, clearance, transformed spline, exclusion & rollback");
    }

    static void CheckShotOutput(string folder)
    {
        var scene=StudioDocument.Blank();
        var box=SceneObjectFactory.Create(scene,"cube");
        box.Position=Vector3.Zero;
        var camera=World.FindMainCamera(scene)!;
        camera.Position=new(0,0,4);camera.Rotation=Vector3.Zero;
        camera.Add(new CineCameraComponent{FocalLength=40});
        ShotTrack.Key(scene,camera,0);
        camera.Get<CineCameraComponent>()!.FocalLength=52;
        ShotTrack.Key(scene,camera,.1f);
        var job=new ShotJob(0,3,30,128,72,2,2,2,0);
        scene.Direction=scene.Direction with {Jobs=[job,job with {Start=2}]};
        ShotQueue.Run(scene,"",null,folder,true,Console.WriteLine,CancellationToken.None);
        byte[] Frame(int sequence,int frame)=>File.ReadAllBytes(Path.Combine(folder,$"shot-{sequence:D3}",$"{frame:D6}.png"));
        if(!Frame(1,2).SequenceEqual(Frame(2,2)) || !Frame(1,3).SequenceEqual(Frame(2,3)) || Frame(1,0).SequenceEqual(Frame(1,3)))
            throw new InvalidDataException("分段序列帧不连续，或焦距曲线未生效。");
        SceneFile.Save(scene,Path.Combine(folder,"shots.cgs"));
        Console.WriteLine("PASS WARP full and split output frame equivalence");
    }
}
