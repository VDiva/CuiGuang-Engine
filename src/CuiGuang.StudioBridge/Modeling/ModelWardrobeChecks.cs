using System.Numerics;
using System.Text.Json;
using System.Windows.Controls;
using System.Windows.Threading;
using CuiGuang.Core;
using CuiGuang.Editor;
using CuiGuang.Runtime;
using CuiGuang.PlayKit.Animation;
using SharpGLTF.Schema2;

namespace CuiGuang.StudioBridge.Modeling;

internal static class ModelWardrobeChecks
{
    internal static void Verify(bool ok,string title)
    {
        if(!ok)throw new InvalidDataException("角色检查失败 · "+title);
        Console.WriteLine("PASS "+title);
    }

    internal static void Run()
    {
        var body=ModelRigWindow.Character(true);
        var original=body.Clone();
        var donor=ModelRigWindow.Character(false);
        var item=WardrobeBinding.Bind(body,donor,"测试上衣","上装",WardrobeMode.Shared,0);
        body.Wardrobe=ModelWardrobe.Empty.Add(item);
        var dressed=body.ComposeWardrobe(export:true);
        Verify(dressed.FaceCount==body.FaceCount+donor.FaceCount && dressed.Bones.Count==original.Bones.Count &&
            body.Vertices.SequenceEqual(original.Vertices) && body.Weights.SequenceEqual(original.Weights) &&
            item.Weights.SelectMany(w=>Enumerable.Range(0,w.Count).Select(w.Joint)).Distinct().Count()==body.Bones.Count &&
            item.Positions.Zip(body.Vertices).All(pair=>Vector3.Distance(pair.First,pair.Second)<.0002f),
            "中文与 Mixamo 骨骼对齐，不改变身体或复制骨架");
        CheckSurface();
        int[] arm=body.PartFaces(4*12);
        var shell=WardrobeBinding.Shell(body,arm,"上装");
        var closet=body.Wardrobe.Add(shell);
        Verify(closet.Worn("上装")?.Id==shell.Id && closet.Look.Slots.Count(s=>s.Visible)==1,"同一插槽只穿戴一件");
        var prop=new ModelDocument();
        prop.AddPrimitive("cube",default,.12f);
        int hand=WardrobeBinding.SuggestedBone(body,"左手");
        var accessory=WardrobeBinding.Bind(body,prop,"护手","左手",WardrobeMode.Rigid,hand);
        closet=closet.Add(accessory);
        var wear=closet.Worn("上装")!;
        closet=closet.Set(wear with {Hidden=arm,Stamp=body.WardrobeStamp(),Tint=new(.06f,.1f,.7f,1)});
        closet=closet with {Look=closet.Look with {Shape=new(Height:.5f,Legs:.4f,Shoulders:.6f,Jaw:.2f)}};
        body.Wardrobe=closet.SavePreset("旅行");
        var history=body.Clone();
        body.Wardrobe=body.Wardrobe.Equip(item.Id);
        Verify(history.Wardrobe!.Worn("上装")!.Id==shell.Id && body.Wardrobe.Worn("上装")!.Id==item.Id,
            "切换装备不改变撤销快照");
        body.Wardrobe=body.Wardrobe with {Look=body.Wardrobe.Presets[0].Look};
        var preview=body.ComposeWardrobe();
        var exported=body.ComposeWardrobe(true);
        Verify(preview.FaceCount==exported.FaceCount+arm.Length && exported.FaceCount==body.FaceCount+prop.FaceCount &&
            exported.Bones[2].Head.Y>body.Bones[2].Head.Y && exported.Clips.Count==2 &&
            exported.Weights.TakeLast(prop.Vertices.Count).All(w=>w.Joint(0)==hand),
            "体型、遮挡、固定挂点和动作合成");
        exported.ActiveClip=0;
        var rest=exported.Deform(exported.SamplePose(0));
        var moved=exported.Deform(exported.SamplePose(12));
        Verify(Vector3.Distance(rest[^1],moved[^1])>.05f,"动作驱动手部配件");
        var changed=body.Clone();changed.AddPrimitive("cube",new(4,0,0));
        bool blocked=false;
        try{changed.ComposeWardrobe(true);}catch(InvalidOperationException){blocked=true;}
        Verify(blocked,"身体拓扑变化后拒绝错误遮挡");
        var directory=Directory.CreateTempSubdirectory("cuiguang-wardrobe-");
        try{CheckScene(directory.FullName,body,exported);}
        finally{directory.Delete(true);}
    }

    static void CheckSurface()
    {
        var body=new ModelDocument();
        body.AddPrimitive("cube",default);
        body.AddBone(-1,new(-1,0,0),new(-1,1,0));
        body.AddBone(0,new(1,0,0),new(1,1,0));
        for(int i=0;i<body.Vertices.Count;i++)body.Weights[i]=ModelWeight.Rigid(body.Vertices[i].X<0?0:1);
        var surface=new WardrobeSurface(body.Vertices,body.Indices);
        var nearest=surface.Nearest(new(0,0,1.01f));
        Verify(Vector3.Distance(nearest.Point,new(0,0,1))<1e-5f &&
               surface.Intersects(new(-3,0,0),new(3,0,0),new(0,3,0)),"三角面最近点与边穿插");
        var cloth=new ModelDocument
        {
            Vertices=[new(0,0,.98f),new(-.6f,.8f,1.1f),new(.6f,.8f,1.1f)],
            UV=[default,default,default],Indices=[0,2,1],FaceMaterials=[0],
            Weights=[ModelWeight.Rigid(0),ModelWeight.Rigid(0),ModelWeight.Rigid(0)]
        };
        var item=WardrobeBinding.Bind(body,cloth,"衣片","上装",WardrobeMode.Transfer,0);
        Verify(item.Weights[0].Count==2 && Math.Abs(item.Weights[0].Weight(0)-.5f)<.0001f,"身体三角面重心权重传递");
        body.Wardrobe=ModelWardrobe.Empty.Add(item);
        var wear=body.Wardrobe.Worn("上装")!;
        var report=WardrobeReport.Measure(body,wear);
        Verify(report.Penetrating==1 && report.Crossed.Length==1 &&
            WardrobeReport.Measure(body,wear with {Push=report.Push}).Affected.Length==0,"检测穿模并按法线修正");
        var shell=WardrobeBinding.Shell(body,[0,1],"上装");
        body.Wardrobe=body.Wardrobe.Add(shell);
        Verify(WardrobeReport.Covered(body,body.Wardrobe.Worn("上装")!,.03f).SequenceEqual([0,1]),"自动遮挡不吞掉侧面");
        var face=new WardrobeFit(body,new(Nose:1,FaceBase:0));
        var front=new Vector3(0,-.21f,1);
        Verify(face.Warp(front,true).Z>1.1f && face.Warp(front with {Z=-1},true).Z==-1 &&
            face.Warp(front,false)==front,"捏脸局部变形不影响后脑或骨架");
    }

    static void CheckScene(string folder,ModelDocument body,ModelDocument expected)
    {
        var doc=new StudioDocument();
        doc.CreateProject(Path.Combine(folder,"换装项目"));
        var db=ProjectDatabase.Open(doc.ProjectFile);
        string path=Path.Combine(db.AssetRoot,"角色.cgmodel"),glb=Path.Combine(db.AssetRoot,"角色.glb");
        var project=new ModelProject(1,body,[],null,null,7,0,0,default,3,0,0,true,false,false,[]);
        project.Write(path,File.GetLastWriteTimeUtc(path),createOnly:true);
        var read=ModelProject.Read(path).Mesh;
        Verify(read.Wardrobe!.Presets.Single().Name=="旅行" && read.Wardrobe.Items.Length==3 &&
               read.ComposeWardrobe(true).Vertices.SequenceEqual(expected.Vertices),"重开工程保留衣橱、遮挡、体型和预设");
        ModelFiles.Save(expected,glb);
        var native=ModelImports.Native(db.Root,path);
        foreach(var file in new[]{glb,native})
        {
            var schema=ModelRoot.Load(file);
            var mesh=ModelFiles.Load(file);
            Verify(schema.LogicalSkins.Count==1 && schema.LogicalAnimations.Count==2 &&
                mesh.FaceCount==expected.FaceCount && mesh.Bones.Count==expected.Bones.Count,
                "GLB 和原生工程运行时均保持单套骨架及动作");
        }
        db.Refresh();
        doc.Change("import",JsonSerializer.SerializeToElement(new{path}),new FlyCamera());
        string scenePath=Path.Combine(db.AssetRoot,"角色场景.cgs");
        SceneFile.Save(doc.Scene,scenePath);
        var actor=SceneFile.Load(scenePath).Objects.Single(o=>o.GetComponent<AnimatorComponent>()!=null);
        var anim=actor.GetComponent<AnimatorComponent>()!;
        anim.Start(actor);
        anim.Update(actor,0);
        for(int i=0;i<6;i++)anim.Update(actor,.04f);
        Verify(anim.Clips.Length==2 && anim.TryGetBoneLocalMatrix("mixamorig:LeftHand",out _),
            "原生角色拖入场景，重开场景并运行骨骼动画");
    }
}

internal sealed partial class ModelStudio
{
    void CheckWardrobeInput(Action<string> image)
    {
        Replace(ModelRigWindow.Character(true),"角色外观");
        SetStage(Stage.Wardrobe);
        view.Fit();
        view.PartMode=true;
        WardrobePick(12,false);
        WardrobePick(4*12,true);
        ModelWardrobeChecks.Verify(WardrobeFaces().Length==24,"衣片多选");
        MakeGarment();
        var id=Outfit.Worn("上装")!.Id;
        WardrobePick(model.FaceCount,false);
        ModelWardrobeChecks.Verify(view.Face==-1 && wardrobeChoice==id,"选中衣物不会索引到身体以外");
        image("wardrobe");
        SelectOutfit(1);
        var slider=inspector.Children.OfType<Slider>().First();
        slider.Value=.5f;
        Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
        ModelWardrobeChecks.Verify(Outfit.Look.Shape.Height==.5f && undo.Count==2,"角色滑块预览完成后独立撤销");
        History(false);
        ModelWardrobeChecks.Verify(Outfit.Look.Shape.Height==0 && Outfit.Worn("上装")!=null,"撤销体型不影响衣物");
        SelectOutfit(2);image("wardrobe-face");
        SelectOutfit(3);image("wardrobe-fit");
        SetStage(Stage.Pose);
        ModelWardrobeChecks.Verify(dressedCache?.Mesh.FaceCount>model.FaceCount,"姿态页预览已穿戴合成网格");
        SetStage(Stage.Mesh);
        Replace(new ModelDocument(),"新模型");
    }
}
