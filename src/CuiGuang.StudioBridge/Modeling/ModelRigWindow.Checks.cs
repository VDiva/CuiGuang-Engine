using System.Numerics;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CuiGuang.Core;
using CuiGuang.PlayKit.Animation;
using SharpGLTF.Schema2;
using Quaternion=System.Numerics.Quaternion;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelRigWindow
{
    // Deliberately different bone lengths and naming conventions. The target
    // starts with no actions and the source has two independently named takes.
    internal static ModelDocument Character(bool source)
    {
        var doc=new ModelDocument();
        doc.Materials[0]=new("关节",new(.025f,.06f,.12f,1));
        doc.Materials.Add(new("护甲",new(.02f,.24f,.34f,1),.23f,.55f));
        doc.Materials.Add(new("头盔",new(.8f,.38f,.08f,1),.15f,.52f));
        float h=source?1:1.25f;
        int Part(int parent,string id,string cn,Vector3 start,Vector3 end,Vector3 size)
        {
            int bone=doc.AddBone(parent,start*h,end*h);
            doc.Bones[bone]=doc.Bones[bone] with { Name=source?"mixamorig:"+id:cn };
            int first=doc.Vertices.Count;
            int face=doc.AddPrimitive("cube",default,1);
            int slot=id=="Head"?2:id=="Spine" || id.EndsWith("Arm") || id.EndsWith("UpLeg")?1:0;
            for(int f=face;f<doc.FaceCount;f++) doc.FaceMaterials[f]=slot;
            for(int i=first;i<doc.Vertices.Count;i++)
            {
                doc.Vertices[i]=(doc.Vertices[i]*size+(start+end)*.5f)*h;
                doc.Weights[i]=ModelWeight.Rigid(bone);
            }
            return bone;
        }
        int hips=Part(-1,"Hips","骨盆",new(0,.9f,0),new(0,1.1f,0),new(.44f,.18f,.25f));
        int spine=Part(hips,"Spine","脊柱",new(0,1.1f,0),new(0,1.65f,0),new(.49f,.52f,.3f));
        Part(spine,"Head","头部",new(0,1.68f,0),new(0,2,0),new(.32f));
        foreach(int s in new[]{1,-1})
        {
            string side=s==1?"Left":"Right",cn=s==1?"左":"右";
            int arm=Part(spine,side+"Arm",cn+"上臂",new(.25f*s,1.55f,0),new(.6f*s,1.55f,0),new(.32f,.15f,.15f));
            int elbow=Part(arm,side+"ForeArm",cn+"前臂",new(.6f*s,1.55f,0),new(.94f*s,1.55f,0),new(.31f,.13f,.13f));
            Part(elbow,side+"Hand",cn+"手",new(.94f*s,1.55f,0),new(1.08f*s,1.55f,0),new(.13f,.16f,.16f));
            int leg=Part(hips,side+"UpLeg",cn+"大腿",new(.14f*s,.9f,0),new(.14f*s,.5f,0),new(.18f,.38f,.19f));
            int knee=Part(leg,side+"Leg",cn+"小腿",new(.14f*s,.5f,0),new(.14f*s,.1f,0),new(.16f,.37f,.17f));
            Part(knee,side+"Foot",cn+"脚",new(.14f*s,.06f,0),new(.14f*s,.06f,.1f),new(.21f,.12f,.31f));
        }
        if(source)
        {
            doc.Clips.Clear();
            foreach(var (name,bone) in new[]{("挥手",4),("抬腿",12)})
            {
                doc.Clips.Add(new() { Name=name,EndFrame=24 });
                doc.ActiveClip=doc.Clips.Count-1;
                var pose=Enumerable.Repeat(Quaternion.Identity,doc.Bones.Count).ToArray();
                doc.SetKey(0,pose);
                doc.SetKey(24,pose);
                pose[bone]=Quaternion.CreateFromAxisAngle(bone==4?Vector3.UnitZ:Vector3.UnitX,1.2f);
                doc.SetKey(12,pose);
            }
        }
        return doc;
    }

    static void Check(string directory)
    {
        if(Path.Exists(directory)) throw new IOException("Rig 检查需要新目录。");
        ModelRig.Check();
        ModelRetargetChecks.Run();
        CheckMotionLinks();
        var db=ProjectDatabase.Create(Path.Combine(Path.GetFullPath(directory),"Rig验证"));
        string FilePath(string name)=>Path.Combine(db.AssetRoot,name+".glb");
        string to=FilePath("目标角色"),from=FilePath("动作来源");
        ModelFiles.Save(Character(false),to);
        ModelFiles.Save(Character(true),from);
        db.Refresh();
        var first=File.ReadAllBytes(to);
        var second=File.ReadAllBytes(from);
        var w=Prewarm(db.Root);
        w.checking=true;
        w.ShowInTaskbar=w.ShowActivated=false;
        w.Width=1240;w.Height=816;
        w.WindowStartupLocation=WindowStartupLocation.Manual;
        w.Left=SystemParameters.VirtualScreenWidth+50;w.Top=0;
        void Complete(Task task)
        {
            if(!task.IsCompleted)
            {
                var loop=new DispatcherFrame();
                task.GetAwaiter().OnCompleted(()=>loop.Continue=false);
                Dispatcher.PushFrame(loop);
            }
            task.GetAwaiter().GetResult();
            w.UpdateLayout();
            w.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
        }
        void Require(bool ok,string what)
        {
            if(!ok) throw new InvalidDataException("Rig 检查失败 · "+what);
            Console.WriteLine("PASS "+what);
        }
        try
        {
            var handle=new WindowInteropHelper(w);
            var id=handle.Handle;
            Require(id!=IntPtr.Zero && !w.IsVisible && w.viewport==null,"prewarm a hidden Rig window without a renderer");
            Complete(w.OpenOrActivate(to));
            Require(w.target.Rig.Humanoid && w.target.Clips.Length==0 && w.viewport!=null,"preview a skinned character without clips");
            w.SaveSettings(w.target);
            Require(ModelInspection.Read(db.Root,to).rig=="Humanoid","inspector reads the saved rig");
            Complete(w.LoadSource(from));
            w.ShowSettings(true);
            w.SaveSettings(w.source!);
            w.ShowSettings(false);
            Require(w.Mapping().Count==15 && w.previewButton.IsEnabled && w.scale.Text=="1.25","match Chinese and Mixamo rigs with different heights");
            Complete(w.Preview());
            for(int i=0;i<80 && w.viewport?.HasFrame!=true;i++) Complete(Task.Delay(100));
            Require(w.viewport?.HasFrame==true && w.viewport.Playing,"preview transferred pose on target");
            Complete(Task.Delay(400));
            var content=(FrameworkElement)w.Content;
            var screenshot=new RenderTargetBitmap((int)content.ActualWidth,(int)content.ActualHeight,96,96,PixelFormats.Pbgra32);
            screenshot.Render(content);
            var png=new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(screenshot));
            using(var file=File.Create(Path.Combine(directory,"Rig.png"))) png.Save(file);
            var original=w.target;
            var preview=w.viewport;
            Complete(w.OpenOrActivate(to));
            Require(w.target==original && w.viewport==preview && w.viewport!.Playing,"repeated open keeps the live preview");
            w.Close();
            Require(!w.IsVisible && !w.closed && w.viewport?.Playing==false,"close hides and pauses the Rig window");
            Complete(w.OpenOrActivate(to));
            Require(w.IsVisible && handle.Handle==id && w.viewport==preview && w.source!=null && w.previewData!=null,
                "reopen reuses the Rig window, source and transferred poses");
            var output=FilePath("动作复用");
            Complete(w.Export(output,true));
            db.Refresh();
            var edited=ModelFiles.Load(output);
            Require(edited.Clips.Count==2 && edited.Bones[4].Name=="左前臂" &&
                MathF.Abs(edited.Sample(12)[4].Z)>.5f && ModelInspection.Read(db.Root,output).rig=="Humanoid",
                "one model with both transferred animations, target bones and reusable settings");
            try { Complete(w.Export(output,false));throw new Exception("overwrote previous model"); }
            catch(IOException) { }
            string motion=Path.Combine(db.AssetRoot,"来源片段.cganim");
            AnimationPanel.CreateClip(motion,"动作.glb",ModelClipExporter.Trim(ModelFiles.ReadSource(from),1,0,1,"测试动作"));
            Complete(w.LoadSource(motion));
            Require(w.previewData==null && w.source!.Clips.Length==1,"changing source invalidates preview");
            Complete(w.Export(FilePath("单段"),false));
            Require(ModelFiles.Load(FilePath("单段")).Clips is [{Name:"测试动作"}],"transfer a cganim clip");
            Require(first.SequenceEqual(File.ReadAllBytes(to)) && second.SequenceEqual(File.ReadAllBytes(from)),"original models intact");
            w.target.Rig.Humanoid=false;
            w.ShowSettings(false);
            Require(!w.previewButton.IsEnabled,"generic mapping rejects unrelated names");
            w.target.Rig.Aliases[w.target.Rig.Slots["RightUpperLeg"]]="mixamorig:RightUpLeg";
            w.ShowSettings(false);
            Require(w.previewButton.IsEnabled,"generic manual alias accepted");
            Complete(w.Export(FilePath("通用匹配"),false));
            w.target.Rig.Humanoid=true;
            w.ShowSettings(false);
            {
                string fbx=Path.Combine(db.AssetRoot,"动作来源.fbx");
                CuiGuang.Modeling.FbxWriter.Write(from,fbx);
                Complete(w.LoadSource(fbx));
                Require(w.source!.Clips.Length==2 && w.source.Rig.Humanoid,"FBX rig and embedded actions");
                Complete(w.Export(FilePath("FBX复用"),false));
                if(Environment.GetEnvironmentVariable("CUIGUANG_TEST_MOTION") is {Length:>0} motionOnly)
                {
                    Complete(w.LoadSource(motionOnly));
                    Require(w.source.Rig.Humanoid && !w.source.HasMesh && w.source.Clips.Length>0,"motion-only FBX");
                    Complete(w.Export(FilePath("纯动作复用"),false));
                }
            }
            Complete(w.OpenOrActivate(from));
            Require(w.file==from && w.target.Clips.Length==2 && w.source==null && w.previewData==null &&
                !w.editSource && !w.rootMotion && w.clipName.Text.Length==0 && handle.Handle==id,
                "switch targets in place without carrying the previous source or action");
            var current=w.target;
            try { Complete(w.OpenOrActivate(FilePath("不存在")));throw new Exception("opened missing target"); }
            catch(IOException) { }
            Require(w.target==current && w.file==from,"a failed switch preserves the current target");
            w.Close();
            File.SetLastWriteTimeUtc(from,File.GetLastWriteTimeUtc(from).AddSeconds(2));
            Complete(w.OpenOrActivate(from));
            Require(w.target!=current && w.file==from && handle.Handle==id,"reload changed target in the same window");
            var external=new RigAsset(db.Root,from);
            external.Rig.Humanoid=false;
            external.Rig.Save();
            Complete(w.OpenOrActivate(from));
            Require(!w.target.Rig.Humanoid,"refresh settings changed by another editor");
            w.target.Rig.Humanoid=true;
            w.Changed();
            w.Close();
            Complete(w.OpenOrActivate(from));
            Require(!w.target.Rig.Humanoid && w.changed.Count==0,"discarded settings are absent when reopening");
            w.Close();
            Require(w.Shutdown() && w.closed && handle.Handle==IntPtr.Zero,"shutdown releases the hidden Rig window");
            var unused=Prewarm(db.Root);
            Require(unused.Shutdown(),"release an unused prewarmed window");
        }
        finally { w.Shutdown(); }
    }
}
