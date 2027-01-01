using System.Numerics;
using System.Windows;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelStudio
{
    static void CheckWorkshop(string folder)
    {
        static void Check(bool value,string label)
        {
            if(!value)throw new InvalidDataException("模型工作台优化检查失败 "+label);
            Console.WriteLine("PASS "+label);
        }
        var box=new ModelDocument();
        box.AddPrimitive("cube",Vector3.Zero);
        var stage=box.Clone();
        stage.RingCut((0,1),.5f);stage.Validate();
        var edges=new Dictionary<(int,int),int>();
        for(int k=0;k<stage.Indices.Count;k++)
        {
            var key=Ordered(stage.Indices[k],stage.Indices[3*(k/3)+(k+1)%3]);
            edges[key]=edges.GetValueOrDefault(key)+1;
        }
        Check(stage.FaceCount>12 && edges.Values.All(n=>n==2) &&
            Enumerable.Range(0,stage.FaceCount).All(f=>stage.FaceNormal(f)!=Vector3.Zero),"ring cut stays watertight");
        var doubleBox=box.Clone();
        doubleBox.CopyPart(0,new Vector3(2,0,0));
        doubleBox.Weld(Enumerable.Range(0,16).ToArray(),false);
        doubleBox.Validate();Check(doubleBox.Vertices.Count==12,"weld touching shells");
        var rig=box.Clone();rig.FitHumanoid(false,true);rig.Validate();
        var file=Path.Combine(folder,"自动绑骨.glb");ModelFiles.Save(rig,file);
        var avatar=ModelRig.Load(null,file,ModelFiles.ReadSource(file));
        Check(rig.Bones.Count==52 && avatar.Humanoid && ModelRig.Roles.Where(ModelRig.Required).All(avatar.Slots.ContainsKey),
            "automatic T pose recognizes all mandatory slots and finger chains");
        var a=box.Clone();a.FitHumanoid(true,false);a.Validate();
        Check(a.Bones.Count==22 && a.Bones.Single(b=>b.Name=="LeftHand").Head.Y<rig.Bones.Single(b=>b.Name=="LeftHand").Head.Y,
            "A pose lowers wrists");
        int left=rig.Bones.FindIndex(b=>b.Name=="LeftHand"),right=rig.Bones.FindIndex(b=>b.Name=="RightHand");
        for(int i=0;i<8;i++)rig.Weights[i]=ModelWeight.Rigid(rig.Vertices[i].X>0?left:0);
        var locked=new HashSet<int>{right};
        rig.MirrorWeights(1,new HashSet<int>());rig.RelaxWeights(locked);
        Check(rig.Weights[0].Influence(right)==1,"mirrored skin and locked smoothing");
        int cloth=rig.CopyPart(0,new(.05f,0,0));rig.BindPart(cloth,0);
        rig.TransferClothing(0,cloth,locked);rig.Validate();
        Check(rig.Weights[8].Influence(right)==0,"cloth transfer respects locked channels");
        rig.TransferClothing(0,cloth,new HashSet<int>());rig.Validate();
        Check(rig.Weights[8]==rig.Weights[0],"clothing receives reference skin weights");
        for(int k=0;k<=24;k++)
        {
            var pose=ModelPose.Rest(a.Bones.Count);
            pose.Translations[0]=Vector3.UnitX*k/24;
            a.SetPose(k,pose);
        }
        var remove=RedundantFrames(a.Clips[0]);
        foreach(int frame in remove)a.RemoveKey(frame);
        Check(remove.Length==23 && a.SamplePose(12).Translations[0].X==.5f,"key reduction retains translation and endpoints");
        var target=new ModelExpressions(box);
        box.Vertices[0]+=Vector3.UnitY*.4f;
        target.Store(box,"Blink",1);target.Show(box,-1);
        box.Vertices[1]+=Vector3.UnitX*.3f;
        target.Store(box,"Mouth A",.5f);target.Show(box,-1);
        string path=Path.Combine(folder,"表情口型.glb");File.WriteAllBytes(path,target.Export(box));
        var actor=ModelLoader.Load(path);
        var animator=actor.Get<AnimatorComponent>()!;
        animator.Start(actor);animator.Update(actor,.5f);
        Check(animator.BlendShapeNames.SequenceEqual(new[]{"Blink","Mouth A"}) &&
            Math.Abs(actor.Meshes[0].Vertices[0].Position.Y-box.Vertices[0].Y-.4f)<1e-4f,"animated GLB morph preview");
        animator.SetBlendShape("Blink",0);animator.SetBlendShape("Mouth A",1);animator.Update(actor,0);
        Check(Math.Abs(actor.Meshes[0].Vertices[1].Position.X-box.Vertices[1].X-.3f)<1e-4f &&
            actor.Meshes[0].Vertices[0].Position==box.Vertices[0],"mouth override independent of blink");
        var scene=new Scene();
        var camera=new GameObject("camera");camera.Add(new CameraComponent());
        var distant=ModelLoader.Load(path);distant.Position=new Vector3(0,0,65);
        distant.Add(new LodGroupComponent());scene.Objects.Add(camera);scene.Objects.Add(distant);
        var player=distant.Get<AnimatorComponent>()!;
        scene.Update(.01f);var first=distant.Meshes[0];float progress=player.StateProgress;
        scene.Update(.01f);
        Check(distant.Meshes[0]==first && player.StateProgress>progress,"distant pose holds but time advances");
        for(int i=0;i<9;i++)scene.Update(.01f);
        Check(distant.Meshes[0]!=first,"distant pose updates at a reduced rate");
        player.FullRatePose=true;var held=distant.Meshes[0];scene.Update(.01f);
        Check(distant.Meshes[0]!=held,"full rate override");
    }

    void CheckWorkshopInput(Action<string> image)
    {
        var modelA=new ModelDocument();
        modelA.AddPrimitive("cube",new(-1.5f,0,0));modelA.AddPrimitive("cube",new(1.5f,0,0));
        Replace(modelA,"建模工具");
        Look(0,0);view.Fit();
        ChooseSelection(points:true);
        through=true;
        SelectBox(new Rect(view.Project(new(-2.7f,1.3f,0)),view.Project(new(-.3f,-1.3f,0))));
        if(view.Points.Count!=8)throw new InvalidDataException("框选穿透未选满部件");
        symmetry=true;var p=model.Vertices[0];var q=model.Vertices[9];
        Edit(()=>Translate(new Vector3(.15f,.1f,0)),"X 对称移动");
        if(Math.Abs(model.Vertices[0].X-p.X-.15f)>.0001f || Math.Abs(model.Vertices[9].X-q.X+.15f)>.0001f)
            throw new InvalidDataException("镜像位移异常");
        History(false);symmetry=false;ChooseSelection(parts:true);
        view.SelectFace(0);HideSelection(false);
        if(view.Hidden.Count!=12 || view.Pick(view.Project(new(-1.5f,0,0)))!=null ||
            view.Pick(view.Project(new(1.5f,0,0))) is not { Face:>=12 })throw new InvalidDataException("隐藏部件拾取异常");
        HideSelection(true);ChooseSelection(edges:true);view.Edges.Add((4,5));RefreshPanel();image("edge-tools");
        ApplyOperation("cut",.5f);model.Validate();History(false);
        ChooseSelection(parts:true);view.SelectFace(12);Page(1);var old=model.UV.ToArray();
        ChangeUv(new(.1f,0),Vector2.One,0);
        if(model.UV[0]!=old[0] || model.UV[8]==old[8])throw new InvalidDataException("UV 选区异常");
        image("uv-tools");
        Console.WriteLine("PASS through selection, mirror edit, hidden picking, edge tool and selected UV transform");
        Replace(new ModelDocument(),"新模型");
    }
}
