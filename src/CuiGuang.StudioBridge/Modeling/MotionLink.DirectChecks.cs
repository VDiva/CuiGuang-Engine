using System.Numerics;
using System.Text.Json;
using CuiGuang.Core;
using CuiGuang.Editor;
using CuiGuang.Runtime;
using CuiGuang.PlayKit.Animation;
using SharpGLTF.Schema2;
using Scene=CuiGuang.Core.Scene;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelRigWindow
{
    static void CheckDirect(string folder)
    {
        static void Check(bool condition,string step)
        {
            if(!condition) throw new InvalidDataException("直接引用动作失败 · "+step);
            Console.WriteLine("PASS "+step);
        }
        var doc=new StudioDocument();
        doc.CreateProject(Path.Combine(folder,"直接引用"));
        var db=ProjectDatabase.Open(doc.ProjectFile);
        string Asset(string name)=>Path.Combine(db.AssetRoot,name);
        string hero=Asset("剑士.glb"), input=Asset("动作源.glb"), other=Asset("骑士.glb");
        var animation=Character(true);
        ModelFiles.Save(Character(false),hero);
        ModelFiles.Save(Character(false),other);
        ModelFiles.Save(animation,input);
        db.Refresh();
        var from=new RigAsset(db.Root,input);
        var to=new RigAsset(db.Root,hero);
        var sourceId=db.At(input)!.Id;
        var original=File.ReadAllBytes(hero);
        var controller=Asset("引用控制器.cgstate");
        new StateMachineAsset {Clip=0,Layers=[new AnimationLayer {Clip=1,Weight=0,RootBoneMask="mixamorig:LeftArm"}]}
            .Save(controller);
        var stride=to.Rig.LegLength/from.Rig.LegLength;
        var link=MotionLink.Reference(to,from,0,true,"",false,stride,controller,true,plantFeet:true);
        Check(Math.Abs(stride-1.25f)<.001f && link.Direct?.Feet is [{Bone:"左脚"},{Bone:"右脚"}] &&
            ModelInspection.Read(db.Root,hero).motionSource.Contains("动作源.glb"),"按腿长适配位移，设置双脚贴地并在检查器显示来源");
        MotionLink.Reference(new RigAsset(db.Root,other),from,0,false,"招手",false,1,null,false);
        Check(Directory.GetFiles(db.AssetRoot,"*.glb",SearchOption.AllDirectories).Length==3 &&
            File.ReadAllBytes(hero).SequenceEqual(original),"直接引用不写目标和额外 GLB");
        var expected=ModelRoot.ParseGLB(to.Transfer(from,[0],to.Rig.Match(from.Rig),false,1,"挥手",alignArms:true));
        var hand=expected.LogicalNodes.Single(n=>n.Name=="左手");
        var expectedPoint=hand.GetWorldMatrix(expected.LogicalAnimations[0],.25f).Translation;
        void Import(string path)=>doc.Change("import",JsonSerializer.SerializeToElement(new{path}),new FlyCamera());
        Import(hero); Import(other);
        GameObject[] Actors(Scene scene)=>scene.Objects.Where(o=>o.GetComponent<AnimatorComponent>()?.MotionLibrary!=null).ToArray();
        void Verify(Scene scene,string step,float seconds=.25f)
        {
            var actors=Actors(scene);
            Check(actors.Length==2 && actors.All(a=>a.GetComponent<AnimatorComponent>()!.MotionLibrary!.Asset==sourceId) &&
                actors[0].GetComponent<AnimatorComponent>()!.Clips.Length>=2 &&
                actors[0].GetComponent<AnimatorComponent>()!.MotionLibrary!.Feet?.Length==2 &&
                actors[0].GetComponent<AnimatorComponent>()!.Layers.Single().RootBoneMask=="左上臂" &&
                actors[1].GetComponent<AnimatorComponent>()!.Clips.Single().Contains("招手"),step+" · 同源两角色");
            foreach (var item in actors)
            {
                var actor=(GameObject)item.Clone();
                var animator=actor.GetComponent<AnimatorComponent>()!;
                animator.Start(actor);
                animator.Update(actor,0);
                for(int i=0;i<10;i++) animator.Update(actor,seconds/10);
                if (!animator.TryGetBoneLocalMatrix("左手",out var wrist) ||
                    Vector3.Distance(wrist.Translation,expectedPoint)>.001f)
                    throw new InvalidDataException($"{step} 左手姿势不符 · {wrist.Translation} / {expectedPoint}");
            }
        }
        Verify(doc.Scene,"运行时直接采样");
        var stage=new Scene();
        var walker=Actors(doc.Scene)[0].Clone();
        var floor=new GameObject("地面");
        floor.Add(new ColliderComponent {Shape=CollisionShape.Box,Size=new(6,.2f,6),Static=true});
        stage.Objects.Add(walker);
        stage.Objects.Add(floor);
        using(var play=new PlaySession(stage))
        {
            play.Start();
            var actor=walker.GetComponent<AnimatorComponent>()!;
            actor.Update(walker,1f/60f);
            Check(actor.TryGetBoneLocalMatrix("左脚",out var foot) && foot.Translation.Y>.12f &&
                foot.Translation.Y<.2f,"运行时双脚匹配地面碰撞体");
        }
        var sceneFile=Asset("引用场景.cgs");
        SceneFile.Save(doc.Scene,sceneFile);
        var json=File.ReadAllText(sceneFile);
        Check(json.Contains("MotionLibrary") && !json.Contains(Convert.ToBase64String(original)),
            "场景保存骨骼与片段引用，不内嵌原始模型");
        Verify(SceneFile.Load(sceneFile),"重新打开场景");
        animation.Clips.Reverse();
        animation.Clips[1].Fps=12;
        var additional=animation.Clips[0].Clone();
        additional.Name="新片段";
        animation.Clips.Insert(0,additional);
        File.WriteAllBytes(input,ModelFiles.BuildGlb(animation).WriteGLB().ToArray());
        Check(doc.RefreshLinkedAssets([input]).Length==2,"变速、重排后同时刷新两个角色");
        Verify(doc.Scene,"重排后保持顺序",.5f);
        Check(Actors(doc.Scene)[0].GetComponent<AnimatorComponent>()!.Clips is [_,_,var appended] &&
            appended.Contains("新片段"),"引用全部自动追加片段");
        var moved=Asset("已移动动作源.glb");
        File.Move(input,moved);
        File.Move(input+".meta",moved+".meta");
        db.Refresh();
        var reopened=SceneFile.Load(sceneFile);
        Verify(reopened,"来源改名按 GUID 找回",.5f);
        var package=Directory.CreateDirectory(Path.Combine(folder,"引用打包")).FullName;
        GameFiles.Build(reopened,db.Root,package,null);
        using var mount=GameFiles.Mount(package);
        Verify(SceneFile.Load(Path.Combine(package,"Game.cgs")),"归档挂载直接播放",.5f);
        var extracted=Asset("独立片段.cganim");
        AnimationPanel.CreateClip(extracted,"来源.glb",ModelClipExporter.Trim(ModelFiles.ReadSource(moved),2,0,1,"招手"));
        var external=MotionLink.Reference(to,new RigAsset(db.Root,extracted),0,false,"独立片段",false,1,null,false,link);
        var isolated=ModelLoader.Load(hero);
        external.AttachReference(db.Root,isolated);
        Check(isolated.GetComponent<AnimatorComponent>()!.Clips.Single().Contains("独立片段"),
            "独立 .cganim 片段可直接引用");
    }
}
