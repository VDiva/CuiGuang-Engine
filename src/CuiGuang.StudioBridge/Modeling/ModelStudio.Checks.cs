using System.Numerics;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Media;
using System.Windows.Threading;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelStudio
{
    // Exercise the engine output, geometry hit test, overlays, gesture history and
    // file codecs without sending desktop input or touching an open project.
    static void Check(string folder)
    {
        folder=Path.GetFullPath(folder);
        if(Directory.Exists(folder) || File.Exists(folder)) throw new IOException("模型检查需要新目录。");
        Directory.CreateDirectory(folder);
        ModelGeometryChecks.Run();
        ModelShapesChecks.Run();
        ModelModifiersChecks.Run();
        ModelFiles.Check(folder);
        var scene=new StudioDocument();
        scene.CreateProject(Path.Combine(folder,"模型项目"));
        string models=Path.Combine(scene.ProjectRoot,"Assets","Models");
        string projectFile=Path.Combine(models,"新零件.fbx");
        void CreateFbx(string directory,string name)
        {
            scene.Change("createAsset",JsonSerializer.SerializeToElement(new {type="fbx",directory,name,id=-1}),new Core.FlyCamera());
        }
        bool dirty=scene.Dirty;
        CreateFbx(models,"新零件");
        var response=JsonSerializer.SerializeToElement(scene.Message("changed","fbx"));
        Require(response.GetProperty("assetPath").GetString()==projectFile && File.Exists(projectFile+".meta")
            && scene.Dirty==dirty && File.ReadAllBytes(projectFile).AsSpan().StartsWith("Kaydara FBX Binary"u8),
            "project creates real FBX with metadata without changing scene");
        var meta=File.ReadAllBytes(projectFile+".meta");
        try {CreateFbx(models,"新零件.FBX");throw new Exception("overwrote FBX");}
        catch(IOException) { Require(File.ReadAllBytes(projectFile+".meta").SequenceEqual(meta),"reject duplicate FBX"); }
        try {CreateFbx(folder,"跳出项目");throw new Exception("escaped project");}
        catch(IOException) { Require(!File.Exists(Path.Combine(folder,"跳出项目.fbx")),"reject external target"); }
        var w=new ModelStudio(scene.ProjectRoot) { checking=true, ShowInTaskbar=false, ShowActivated=false,
            WindowStartupLocation=WindowStartupLocation.Manual, Left=SystemParameters.VirtualScreenWidth+40,
            Top=0,Width=1210,Height=790 };
        static void Require(bool ok,string test)
        {
            if(!ok)throw new InvalidDataException("工作台检查失败 "+test);
            Console.WriteLine("PASS "+test);
        }
        void Layout()
        {
            w.UpdateLayout();
            w.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
        }
        void Complete(Task task)
        {
            if(!task.IsCompleted)
            {
                var frame=new DispatcherFrame();
                task.GetAwaiter().OnCompleted(()=>frame.Continue=false);
                Dispatcher.PushFrame(frame);
            }
            task.GetAwaiter().GetResult();
            Layout();
        }
        void Image(string file)
        {
            Layout();
            w.view.FlushFrame();
            w.UpdateLayout();
            var client=(FrameworkElement)w.Content;
            var image=new RenderTargetBitmap((int)client.ActualWidth,(int)client.ActualHeight,96,96,PixelFormats.Pbgra32);
            image.Render(client);
            var png=new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(image));
            using var output=File.Open(Path.Combine(folder,file+".png"),FileMode.CreateNew);
            png.Save(output);
        }
        var view=w.view;
        void Drag(Point from,Point to)
        {
            w.Begin(from,MouseButton.Left,false);
            w.Move(to);
            w.Finish(false);
        }
        try
        {
            w.Show();Layout();
            w.CheckEnginePreview();
            w.CheckMcpMesh();
            w.CheckMcpMaterials();
            w.CheckMcpRig();
            Complete(w.OpenPath(projectFile));
            Require(w.EditingFbx && w.path==projectFile && w.model.FaceCount==12,"open new FBX in place");
            Image("project-fbx");
            w.SetSky(Path.Combine(folder,"project-fbx.png"));
            try { w.SetSky(Path.Combine(folder,"unknown.png")); throw new Exception("missing panorama accepted"); }
            catch(InvalidDataException) { Require(w.skyFile!=null,"invalid sky keeps previous panorama"); }
            w.SetSky(null);
            view.Reference.SetImage(Path.Combine(folder,"project-fbx.png"));
            view.Reference.Split=true;
            view.Reference.Spacing=.95;
            w.Look(0,0);Layout();
            Require(view.Pick(view.Project(default))!=null && view.Pick(new Point(6,6))==null,"guides don't affect picking");
            view.Reference.SetImage(null);
            w.Look(.60f,.32f);
            Require(!w.Modified && view.Sky.Visibility==Visibility.Visible,"sky is preview only");
            w.SetStage(Stage.Shape);
            Image("shapes");
            w.SetStage(Stage.Mesh);
            w.ChooseSelection();
            view.Fit();Layout();
            var center=view.Project(Vector3.Zero);
            w.Begin(center,MouseButton.Left,false);w.Finish(false);
            Require(view.Face>=0,"pick visible cube face");
            int picked=view.Face;
            w.SetStage(Stage.Material);
            w.NewSlot(RobotModel.Finishes[1]);
            Layout();
            Require(w.model.FaceMaterials.Count(i=>i==1)==2 && view.Pick(center)?.Face==picked,
                "material on selected face group and original hit index");
            var gold=w.CurrentMaterial;
            var goldPixel=w.CenterPixel();
            w.PreviewMaterial(gold with { Metallic=.3f });
            Require(w.CenterPixel()!=goldPixel,"material slider affected the GPU frame before commit");
            Require(w.CurrentMaterial==gold && w.undo.Count==1,"material preview leaves document and undo intact");
            w.ChangeMaterial(gold with { Metallic=.3f });
            w.History(false);
            Require(w.CurrentMaterial==gold && view.Face==picked,"material change undoes independently");
            var pipeline = view.Pipeline;
            view.Configure(Core.RenderPipelineAsset.ForPreset(Core.RenderPipelinePreset.Toon));
            w.RefreshPanel();
            var savedGold = w.CenterPixel();
            var cloth = gold with { Toon = new(Core.ToonMaterialKind.Cloth, Step: 1,
                ShadeColor: "#A8A4CA", DeepShadeColor: "#7B70A3") };
            w.PreviewMaterial(cloth);
            Require(w.CenterPixel()!=savedGold && w.CurrentMaterial==gold,"toon controls preview without commit");
            w.ChangeMaterial(cloth);
            Image("toon-material");
            w.History(false);
            Require(w.CurrentMaterial==gold && w.CenterPixel()==savedGold,"toon material undo restores GPU output");
            view.Configure(pipeline);
            w.RefreshPanel();
            string projectSurface=Path.Combine(folder,"项目材质.cgmat");
            Core.MaterialAsset.Create().Save(projectSurface);
            ModelMaterial.FromAsset(projectSurface,scene.ProjectRoot).Validate();
            w.History(false);
            Require(w.activeSlot==0 && w.model.Materials.Count==1 && !w.Modified,"undo new material assignment");
            w.SetStage(Stage.Mesh);
            w.Extrude();
            Require(w.model.FaceCount==20,"extrude coplanar region");
            Image("mesh");
            w.History(false);
            Require(w.model.FaceCount==12,"undo extrusion");
            w.History(true);
            Require(w.model.FaceCount==20,"redo extrusion");
            w.ChooseSelection(points:true);
            Layout();
            Drag(center,new(center.X+16,center.Y+10));
            Require(view.Vertex>=0 && w.undo.Count==2,"vertex drag creates one undo record");
            w.ChooseSelection(parts:true);
            var original=w.model.Vertices.ToArray();
            w.AddShape("cube");
            Layout();
            var part=view.Project(new(original.Max(v=>v.X)+1.2f,0,0));
            Drag(part,new(part.X,part.Y-18));
            Require(view.Face>=20 && w.model.Vertices.Take(original.Length).SequenceEqual(original)
                && w.model.Vertices[^1].Y>1.01f,"move a separate connected part");
            w.DeleteFace();
            Require(w.model.Vertices.SequenceEqual(original),"delete the added part");
            if(Environment.GetEnvironmentVariable("CUIGUANG_TEST_BLENDER")=="1")
            {
                Complete(w.Save());
                Require(!w.Modified && w.EditingFbx && File.ReadAllBytes(projectFile+".meta").SequenceEqual(meta),
                    "Ctrl+S writes edited FBX and preserves GUID");
                using var reader=new ModelSource(projectFile);
                Require(reader.Load().FaceCount==20,"reimport edited FBX using Blender");
                Complete(w.OpenPath(projectFile));
                Require(w.EditingFbx && w.model.Vertices.SequenceEqual(original),"reopen precise project edit");
            }
            var sphere=new ModelDocument();
            sphere.AddPrimitive("sphere",default);
            w.Replace(sphere,"雕刻球体");w.Subdivide();w.SetStage(Stage.Sculpt);Layout();
            int old=w.undo.Count;
            var positions=sphere.Vertices.ToArray();
            for(int i=0;i<2;i++) Drag(center,new(center.X+16,center.Y+8));
            Require(!positions.SequenceEqual(w.model.Vertices) && w.undo.Count==old+2,"draw brush and stroke history");
            Image("sculpt");
            w.SetStage(Stage.Rig);
            w.Look(0,0); w.drawingBone=true;
            Drag(view.Project(new(0,-.8f,0)),center);
            Drag(center,view.Project(new(0,.8f,0)));
            Require(w.model.Bones.Count==2 && w.model.Bones[1].Parent==0,"draw a two-bone chain");
            w.model.AutoWeights();w.SetStage(Stage.Weight);Layout();
            var weights=w.model.Weights.ToArray();
            Drag(center,new(center.X+12,center.Y+14));
            Require(!weights.SequenceEqual(w.model.Weights),"weight painting");
            Image("weights");
            w.SetStage(Stage.Pose);w.InsertKey();w.Scrub(24);
            var mid=view.Project(new(0,.4f,0));
            Drag(mid,new(mid.X+70,mid.Y));
            Require(w.model.Keys.Count==2 && Math.Abs(w.model.Keys[24][1].Z)>.1,"auto-key bone rotation");
            w.Replace(Demo(),"机械臂");w.ChooseBone(1);w.Scrub(16);Image("animation");
            var target=Path.Combine(folder,"机械臂.glb");
            WriteChecked(w.model,target,File.GetLastWriteTimeUtc(target));
            using var glbSource=new ModelSource(target);
            var imported=glbSource.Load();
            Require(imported.Bones.Count==2 && imported.Keys.Count==3,"arm GLB readback");
            if(Environment.GetEnvironmentVariable("CUIGUANG_TEST_BLENDER")=="1")
            {
                string fbx=Path.Combine(folder,"Arm.fbx");
                WriteChecked(w.model,fbx,File.GetLastWriteTimeUtc(fbx));
                using var fbxSource=new ModelSource(fbx);
                var converted=fbxSource.Load();
                Require(converted.Bones.Count==2 && converted.Keys.Count>=3,"FBX via local Blender");
                var cache=ProjectFbx.CachePath(scene.ProjectRoot,projectFile)!;
                WriteChecked(w.model,projectFile,File.GetLastWriteTimeUtc(projectFile),cache);
                Complete(w.OpenPath(projectFile));
                Require(w.EditingFbx && w.model.Keys.Count==3,"FBX cache preserves hand-keyed animation");
                File.Copy(fbx,projectFile,true);
                if(ProjectFbx.Original(projectFile,cache)!=null) File.AppendAllText(projectFile,"changed");
                Require(ProjectFbx.Original(projectFile,cache)==null,"external edit invalidates FBX cache");
                Complete(w.OpenPath(fbx));
                Require(w.originalFile==fbx && w.path==null && w.model.Bones.Count==2,"external FBX opens as a copy");
                Complete(w.OpenPath(target));
            }
            Require(w.model.Keys.Count==3,"reopen animation GLB");
            w.Scrub(24);w.RemoveKey();w.History(false);
            Require(w.model.Keys.Count==3,"delete key and undo");
            w.TogglePlay();Require(w.Playing,"preview timer");w.Stop();
            string obj=Path.Combine(folder,"External.OBJ");
            ModelFiles.Save(w.model,obj);
            Complete(w.OpenPath(obj));
            Require(w.path==null && w.originalFile==obj && w.model.Bones.Count==0 && w.model.FaceCount>0,
                "external OBJ opens as static copy");
            w.Width=1392;
            w.Height=890;
            Layout();
            w.OpenRobot();
            Image("materials");
            Require(view.EngineBitmap!=null, "engine renderer " + (view.RenderError ?? view.DeviceName));
            w.Look(0,0);view.Fit();Image("robot-front");
            w.Look(MathF.PI/2,0);Image("robot-side");
            w.Look(MathF.PI,0);Image("robot-back");
            string robot=Path.Combine(folder,"发条修理工.glb");
            WriteChecked(w.model,robot,File.GetLastWriteTimeUtc(robot));
            var loaded=ModelFiles.Load(robot);
            var runtime=Core.ModelLoader.Load(robot,out var report);
            Require(loaded.Materials.Count==w.model.Materials.Count && loaded.FaceMaterials.SequenceEqual(w.model.FaceMaterials)
                && loaded.Parts().Length==w.model.Parts().Length
                && loaded.Indices.SequenceEqual(w.model.Indices) && report.MissingImages==0
                && runtime.Meshes.Any(m=>m.Material.Emission>1) && runtime.Meshes.Any(m=>m.BaseColorBgra!=null),
                $"robot GLB, {loaded.Vertices.Count} vertices, {loaded.FaceCount} triangles, {loaded.Materials.Count} materials");
        }
        finally {w.savedVersion=w.version;w.Close();}
    }
}
