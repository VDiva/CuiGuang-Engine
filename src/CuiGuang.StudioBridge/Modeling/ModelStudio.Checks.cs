using System.Numerics;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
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
        ModelWardrobeChecks.Run();
        ModelShapesChecks.Run();
        CheckFiberGeometry();
        ModelModifiersChecks.Run();
        ModelMeshExchange.CheckBuiltIn();
        ModelMeshBoolean.CheckBuiltIn();
        ModelFiles.Check(folder);
        ModelMaterialEditor.Check();
        CheckWorkshop(folder);
        CheckCreation(folder);
        var topology=new ModelDocument();
        topology.AddPrimitive("cube",default);
        topology.PairQuads();
        Require(topology.Quads.Count==6,"auto-pair 6 quads");
        var cut=topology.CutLoop((4,5),.35f);
        topology.Validate();
        Require(cut.Length==4 && topology.Quads.Count==10 && topology.SelectLoop(cut[0],false).Count==4,"cut quad strip, select 4-edge loop");
        topology.SlideLoop(cut[0],.25f);topology.Validate();
        var voxels=topology.VoxelSurface(8,true);
        Require(voxels.Quads.Count==384 && voxels.FaceCount==768,"voxel reconstruction and relaxed quads");
        int countBefore=topology.Vertices.Count;
        topology.RefineBrush(topology.Vertices[0],.4f,false);
        topology.Validate();Require(topology.Vertices.Count>countBefore,"adaptive brush split");
        topology.ShapeStroke(topology.Vertices[0],default,.5f,1,"mask",false);
        var protectedPoint=topology.Vertices[0];
        topology.Sculpt(protectedPoint,.5f,.1f,"inflate");
        Require(topology.Vertices[0]==protectedPoint,"sculpt mask");
        for(int template=0;template<4;template++)
        {
            var rig=new ModelDocument();rig.AddPrimitive("sphere",default);rig.FitTemplate(template);rig.Validate();
            Require(rig.Bones.Count>=6 && rig.SuspiciousWeights().Count<=rig.Vertices.Count,"rig template "+template);
        }
        var plane=new ModelDocument();plane.AddPrimitive("plane",default);
        var surface=plane.BakeSurface(plane,0,48);
        Require(surface.Normal!=null && surface.Occlusion!=null && plane.RasterUv(96).Overlap.Count==0,"normal and AO ray bake");
        plane.AddPrimitive("plane",Vector3.UnitY);
        Require(plane.RasterUv(96).Overlap.Count==4,"overlap detection");
        plane.ObjectParts();plane.Reparent(1,plane.Objects[0].Id);
        Require(plane.Family(plane.Objects[0].Id).Count==2,"parenting");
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
            w.PrepareForReuse();
            var helper=new WindowInteropHelper(w);
            var hwnd=helper.Handle;
            Require(hwnd!=0 && !w.IsVisible && w.endpoint==null && view.DeviceName!=null && view.EngineBitmap==null,
                "hidden workbench warms the device without rendering or opening MCP");
            Complete(w.OpenOrActivate(null));
            w.CheckEnginePreview();
            w.CheckMcpMesh();
            w.CheckMcpMaterials();
            w.CheckMcpRig();
            w.CheckWorkshopInput(Image);
            w.CheckWardrobeInput(Image);
            Complete(w.OpenOrActivate(projectFile));
            Require(w.EditingFbx && w.path==projectFile && w.model.FaceCount==12,"open new FBX in place");
            var cube=w.model;
            w.AddShape("cube");
            Complete(w.OpenOrActivate(projectFile));
            Complete(w.OpenOrActivate(null));
            Complete(w.OpenOrActivate(Path.Combine(folder,"unused.obj")));
            w.Close(); // The check harness always declines discarding changes.
            Require(w.IsVisible && w.model==cube && w.Modified && w.undo.Count==1,
                "repeat, cancelled file switch and cancelled close keep the edits");
            w.History(false);
            w.ChooseSelection();
            view.Fit();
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
            var clothPaint=SurfacePaint.Start(gold).Add();
            clothPaint=clothPaint.Change(0,clothPaint.Layers[0] with { Dabs=[new(new(.5f,.5f),.08f,1,0,Vector3.UnitX,1)] });
            var painted=clothPaint.Render(gold);
            foreach(var kind in Enum.GetValues<TextileKind>())
            {
                var finish=ModelTextile.Apply(gold,kind);
                var layered=ModelTextile.Apply(painted,kind);
                Require(finish.Albedo!=null && finish.Normal!=null && finish.BaseColor==gold.BaseColor &&
                    layered.Paint?.Color==finish.Albedo && layered.Paint.Normal==finish.Normal &&
                    layered.Paint.Layers.SequenceEqual(clothPaint.Layers) && layered.Paint.Tint==gold.BaseColor &&
                    layered.Albedo!=finish.Albedo && layered.Metallic==0,"textile preserves tint and paint · "+kind);
            }
            w.ChangeMaterial(ModelTextile.Apply(gold,TextileKind.Plush));
            w.History(false);
            Require(w.CurrentMaterial==gold,"textile preset undoes in one step");
            var knit=ModelTextile.Apply(gold,TextileKind.Knit);
            w.ChangeMaterial(knit);
            var lit=w.CenterPixel();
            w.PreviewMaterial(knit.WithFiberScatter(0));
            Require(lit!=w.CenterPixel() && w.CurrentMaterial.FiberScatter>0,"fiber scatter changes engine lighting without mutating the slot");
            w.fiberSelection=true;
            w.BakeRelief(TextileKind.Knit,.01f,2);
            int clothFaces=w.model.FaceCount;
            Require(clothFaces>12 && w.FiberFaces(true).Length==clothFaces-10 &&
                w.FiberFaces(true).All(f=>w.model.FaceMaterials[f]==1),"subdivided textile keeps selected face patch");
            w.BakeFuzz(60,.03f,.004f,77);
            Require(w.model.FaceCount==clothFaces+480 && w.model.FaceMaterials.Count(m=>m==0)==10 &&
                w.FiberFaces(true).Length==w.model.FaceCount-10,"fuzz applies to the full patch only");
            w.History(false);
            Require(w.model.FaceCount==clothFaces && w.FiberFaces(true).Length==clothFaces-10,"fuzz undo restores patch");
            w.History(true);
            Require(w.model.FaceCount==clothFaces+480,"redo fiber geometry");
            w.History(false);w.History(false);
            w.fiberSelection=false;
            Require(w.model.FaceCount==12 && w.FiberFaces(true).Length==2 && w.CurrentMaterial==knit,"undo geometry preserves the knit material");
            w.History(false);
            Require(w.CurrentMaterial==gold,"fiber finish and maps undo together");
            string projectSurface=Path.Combine(folder,"项目材质.cgmat");
            Core.MaterialAsset.Create().Save(projectSurface);
            ModelMaterial.FromAsset(projectSurface,scene.ProjectRoot).Validate();
            w.CheckMaterialAssets(folder);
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
            {
                Complete(w.Save());
                Require(!w.Modified && w.EditingFbx && File.ReadAllBytes(projectFile+".meta").SequenceEqual(meta),
                    "Ctrl+S writes edited FBX and preserves GUID");
                using var reader=new ModelSource(projectFile);
                Require(reader.Load().FaceCount==20,"reimport edited FBX without the project cache");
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
            w.CheckRigOverlay();
            var target=Path.Combine(folder,"机械臂.glb");
            WriteChecked(w.model,target,File.GetLastWriteTimeUtc(target));
            using var glbSource=new ModelSource(target);
            var imported=glbSource.Load();
            Require(imported.Bones.Count==2 && imported.Keys.Count==3,"arm GLB readback");
            {
                string fbx=Path.Combine(folder,"Arm.fbx");
                WriteChecked(w.model,fbx,File.GetLastWriteTimeUtc(fbx));
                using var fbxSource=new ModelSource(fbx);
                var converted=fbxSource.Load();
                Require(converted.Bones.Count==2 && converted.Keys.Count>=3 &&
                    converted.Bones.Select(b=>b.Name).SequenceEqual(w.model.Bones.Select(b=>b.Name)) &&
                    Math.Abs(Quaternion.Dot(converted.Sample(24)[1],w.model.Sample(24)[1]))>.999f,
                    "built-in FBX preserves joint names, animation and pose");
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
            // The single-file workflow must keep edits on other clips, including
            // across a switch during playback and an undo/redo after trimming.
            w.CreateAction("前臂片段",6,38,true);
            Require(w.model.ActiveClip==1 && w.endFrame==32 && w.model.Keys.Keys.SequenceEqual([0,18,32]),
                "trim adds two boundary poses and preserves interior keys");
            var boundary=w.model.Sample(0)[1];
            w.SwitchAction(0);
            Require(Math.Abs(Quaternion.Dot(boundary,w.model.Sample(6)[1]))>.99999f && w.endFrame==48,
                "clip starts with the interpolated source pose");
            w.History(false);
            Require(!w.Modified && w.model.Clips.Count==1,"undo embedded clip creation");
            w.History(true);
            Require(w.model.Clips.Count==2,"redo embedded clip creation");
            w.SwitchAction(1);
            w.Edit(()=>{w.model.Fps=32;w.frame=11;w.RotateBone(new(15,0,0));},"test");
            var editedPose=w.model.Keys[11][1];
            var revision=w.version;
            w.TogglePlay();
            var selector=(System.Windows.Controls.StackPanel)w.BuildActionSelector();
            ((System.Windows.Controls.ListBox)selector.Children[0]).SelectedIndex=0;
            Require(w.Playing && w.model.ActiveClip==0 && w.frame==0 && w.model.Fps==24 && w.endFrame==48 &&
                w.model.Keys.Count==3 && w.version==revision,"switch actions during playback without dirtying the model");
            w.SwitchAction(1);
            w.Stop();
            Require(w.model.Fps==32 && w.endFrame==32 && w.model.Keys[11][1]==editedPose,
                "switching back preserves independent edits and time ranges");
            string combined=Path.Combine(folder,"全部动作.glb");
            WriteChecked(w.model,combined,File.GetLastWriteTimeUtc(combined));
            w.savedVersion=w.version;
            Complete(w.OpenPath(combined));
            Require(w.model.Clips.Count==2 && w.model.ActiveClip==0 && w.stage==Stage.Pose,
                "double-click path opens the full model in pose mode");
            w.SwitchAction(1);
            Require(!w.Modified && w.model.Fps==32 && w.CurrentAction.Name=="前臂片段" &&
                Math.Abs(Quaternion.Dot(w.model.Keys[11][1],editedPose))>.99999f,"read back edited second clip");
            var animated=w.model;
            w.TogglePlay();
            w.Close();Layout();
            Require(!w.IsVisible && !w.Playing && helper.Handle==hwnd && view.DeviceName!=null && w.endpoint==null,
                "close pauses playback and keeps the hidden workbench and device");
            try { w.ExecuteModelMcp("model_get",JsonSerializer.SerializeToElement(new {}),0); throw new Exception("hidden model accepted MCP"); }
            catch(InvalidOperationException) { }
            Complete(w.OpenOrActivate(combined));
            Require(w.IsVisible && w.model==animated && w.model.ActiveClip==1 && helper.Handle==hwnd,
                "same-file reopen restores the selected clip without reloading");
            Image("actions");
            var complex=ModelFiles.BuildGlb(w.model);
            complex.LogicalAnimations[1].CreateTranslationChannel(complex.DefaultScene.CreateNode("Independent motion"),
                new Dictionary<float,Vector3> { [0]=default,[1]=Vector3.UnitX },true);
            var advanced=Path.Combine(folder,"含位移动作.glb");
            complex.SaveGLB(advanced);
            Complete(w.OpenOrActivate(advanced));
            var preview=w.actionPreview??throw new InvalidDataException("未进入只读预览。");
            preview.Toggle();
            preview.Select(1);
            Require(preview.Playing && preview.SelectedClip==1 && preview.ClipCount==2,
                "runtime preview retains mixed tracks and switches while playing");
            w.Close();Layout();
            Require(!w.IsVisible && !preview.Playing,"close pauses read-only animation playback");
            Complete(w.OpenOrActivate(advanced));
            Require(w.actionPreview==preview && preview.SelectedClip==1,"reuse read-only animation preview");
            var timeout=System.Diagnostics.Stopwatch.StartNew();
            while(!preview.HasFrame && timeout.ElapsedMilliseconds<8000) { Layout();Thread.Sleep(10); }
            Image("complex-actions");
            Require(preview.HasFrame,"runtime animation preview rendered "+preview.RenderStatus);
            var preserved=Path.Combine(folder,"另存全部动作.glb");
            ModelActionPreview.Read(advanced)!.Save(preserved);
            Require(ModelFiles.ReadSource(preserved).LogicalAnimations[1].Channels.Count==3,
                "runtime copy retains the translation track");
            Complete(w.OpenOrActivate(combined));
            Require(w.actionPreview==null && w.IsEnabled && w.view.IsEnabled && w.model.Clips.Count==2,
                "return to editable animation");
            var beforeReload=w.model;
            File.SetLastWriteTimeUtc(combined,w.savedTime.AddSeconds(2));
            Complete(w.OpenOrActivate(combined));
            Require(w.model!=beforeReload && w.savedTime==File.GetLastWriteTimeUtc(combined),
                "same file changed externally is reloaded in the existing workbench");
            {
                var multiFbx=Path.Combine(folder,"AllActions.fbx");
                WriteChecked(w.model,multiFbx,File.GetLastWriteTimeUtc(multiFbx));
                Complete(w.OpenPath(multiFbx));
                Require((w.actionPreview?.ClipCount??w.model.Clips.Count)==2,"single FBX retains both actions");
                Complete(w.OpenPath(combined));
            }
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
            Complete(w.OpenGallery());
            w.CheckSurfaceLibrary(folder,Image,Complete);
            w.OpenFox(false);
            int baseVertices=w.model.Vertices.Count;
            var baseFox=Path.Combine(folder,"狐狸基础网格.cgmodel");
            w.ProjectSnapshot().Write(baseFox,File.GetLastWriteTimeUtc(baseFox));
            w.OpenFox();
            Require(w.model.Vertices.Count>baseVertices && ModelFiberFuzz.Capacity(w.model)>0 &&
                Enumerable.Range(0,w.model.FaceCount).All(f=>w.model.FaceNormal(f)!=Vector3.Zero),
                $"fiber fox {baseVertices} to {w.model.Vertices.Count} vertices, {w.model.FaceCount} triangles, no degenerate faces");
            Image("fox-front");
            Require(view.EngineBitmap!=null && view.RenderError==null && w.smooth,"plush fox engine preview");
            var beforeViews=view.Project(Vector3.UnitX);
            var sheet=view.Turnaround();
            Require(sheet.PixelWidth==2304 && sheet.PixelHeight==1152 &&
                Enumerable.Range(0,3).All(i=>SamplePixel(sheet,384+768*i,576)!=SamplePixel(sheet,0,576)) &&
                view.Project(Vector3.UnitX)==beforeViews
                && !w.Modified && view.RenderError==null,"three orthographic renders preserve the workbench camera and document");
            var png=new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(sheet));
            using(var output=File.Create(Path.Combine(folder,"fox-views.png"))) png.Save(output);
            string fox=Path.Combine(folder,"橡果小游侠.glb");
            WriteChecked(w.model,fox,File.GetLastWriteTimeUtc(fox));
            var plush=ModelFiles.Load(fox);
            var foxRuntime=Core.ModelLoader.Load(fox,out var foxReport);
            Require(foxReport.MissingImages==0 && plush.Indices.SequenceEqual(w.model.Indices) &&
                plush.FaceMaterials.SequenceEqual(w.model.FaceMaterials) &&
                foxRuntime.MaterialSlots.Values.Any(m=>m.Finish?.FiberScatter>0) &&
                plush.Materials.Select(m=>m.FiberScatter).SequenceEqual(w.model.Materials.Select(m=>m.FiberScatter)) &&
                plush.Materials.Count(m=>m.Normal!=null && m.Albedo!=null)>=3 &&
                plush.UV.SequenceEqual(w.model.UV),"textile maps, repeating UVs and material assignments in fox GLB");
            var project=Path.Combine(folder,"橡果小游侠.cgmodel");
            w.ProjectSnapshot().Write(project,File.GetLastWriteTimeUtc(project));
            var reopened=ModelProject.Read(project).Mesh;
            Require(reopened.Objects.SequenceEqual(w.model.Objects) && reopened.Objects.Any(o=>o.Parent!=0) &&
                reopened.Materials[0].FiberScatter==w.model.Materials[0].FiberScatter,
                "fox part hierarchy in editable project");
            w.Look(MathF.PI/2,0);Image("fox-side");
            w.Look(MathF.PI,0);Image("fox-back");
            Complete(w.OpenPath(project));
            w.fiberToolsOpen=true;
            w.RefreshPanel();Layout();
            w.leftScroll.ScrollToVerticalOffset(570);
            view.Center=new(0,1.20f,0);view.Span=1.47f;
            w.Look(.25f,.035f);
            Image("fox-fibers");
            Require(view.EngineBitmap!=null && view.RenderError==null && !w.Modified &&
                w.stage==Stage.Material && w.CurrentMaterial.FiberScatter>0,
                "reopen editable fiber project in engine and inspect the material");
            var closeup=new PngBitmapEncoder();
            closeup.Frames.Add(BitmapFrame.Create(view.EngineBitmap!));
            using(var output=File.Create(Path.Combine(folder,"fox-detail.png"))) closeup.Save(output);
            w.fiberToolsOpen=false;
            w.OpenRobot();
            w.CheckPhysics(folder);
            w.CheckTimeline(folder);
            w.CheckCreationPanels(Image);
            w.ResetDocument();w.ChooseSelection(parts:true);view.SelectFace(0);
            w.Refresh();w.FourViews();Layout();Image("four-views");
            Require(w.secondary.Count==3 && w.secondary.All(v=>v.ActualWidth>80),"orthographic reference views");
            w.FourViews();Layout();view.Fit();w.Projection();Layout();
            var projectionCenter=view.Project(Vector3.Zero);
            Require(view.Pick(projectionCenter)!=null,"perspective hit testing");
            w.Projection();
            w.FlipPanels();w.FlipPanels();w.FullView();w.FullView();Layout();
            var inputStart=w.model.Vertices[0];
            w.drag=Gesture.Move;w.before=w.Capture();w.modalTransform=true;w.axis=2;
            w.TypeTransform(Key.D2);w.TypeTransform(Key.OemPeriod);w.TypeTransform(Key.D5);w.Finish(false);
            Require(w.model.Vertices[0]==inputStart+Vector3.UnitY*2.5f,"precise modal Y input");
            w.History(false);w.SetStage(Stage.Material);w.painting=true;w.Refresh();Layout();view.Fit();
            w.Begin(view.Project(Vector3.Zero),MouseButton.Left,false);w.Finish(false);
            Require(w.CurrentMaterial.Paint?.Layers.Single().Dabs.Length>0,"brush paints actual model");
            Image("surface-paint");
            w.SetStage(Stage.Mesh);w.Page(1);w.uvHeat=true;w.RefreshPanel();Image("density");
            w.SetStage(Stage.Sculpt);Image("sculpt-detail");
            w.SetStage(Stage.Rig);Image("bind-options");
            w.Width=970;w.Height=640;w.SetStage(Stage.Mesh);w.ChooseSelection(edges:true);
            w.model.PairQuads();w.Refresh();Image("small-layout");
            w.Width=1360;w.Height=850;Layout();
            w.Replace(Demo(),"机械臂工程");
            var native=Path.Combine(models,"可编辑.cgmodel");
            w.stackSteps.Add(new("subdivision",1));
            var paint=SurfacePaint.Start(w.CurrentMaterial).Add();
            paint=paint.Change(0,paint.Layers[0] with{Dabs=[new(new(.5f,.5f),.1f,1,0,Vector3.UnitX,1)]});
            w.model.Materials[0]=paint.Render(w.CurrentMaterial);
            var pixels=Core.ImageDecoder.Decode(w.CurrentMaterial.Albedo!.Data,out int width,out int height)!;
            Require(pixels[(256*width+256)*4+2]==255 && pixels[(256*width+256)*4]==0,"paint layer composite");
            w.model.PairQuads();
            w.model.ObjectParts();w.model.Reparent(1,w.model.Objects[0].Id);
            w.expressions=new(w.model);
            w.model.Vertices[0]+=Vector3.UnitY;
            w.expressions.Store(w.model,"眨眼",.25f);
            w.expressions.Show(w.model,-1);
            w.view.Reference.SetImage(Path.Combine(folder,"robot-front.png"));
            w.CurrentAction.Events.Add(new(2,"step"));
            w.CurrentAction.Expressions["眨眼"]=new(){{3,.5f}};
            w.model.Poses.Add(new("抬臂",w.model.SamplePose(12)));
            w.CurrentAction.Track(0,SharpGLTF.Schema2.PropertyPath.rotation).Tangents[0]=(Vector4.UnitX,Vector4.UnitZ);
            Complete(w.SaveProject(target:native));
            Complete(w.SaveProject());
            w.ResetDocument();Complete(w.OpenPath(native));
            Require(w.NativeProject && w.CurrentMaterial.Paint?.Layers.Length==1 && w.model.Quads.Count>0 && w.model.Objects[1].Parent!=0 && w.expressions?.Count==1 && w.stackSteps.Count==1 && w.model.Bones.Count==2 &&
                w.CurrentAction.Events.Single().Frame==2 && w.CurrentAction.Expressions["眨眼"][3]==.5f && w.model.Poses.Count==1 &&
                w.CurrentAction.Tracks.Values.Single().Tangents[0].Out==Vector4.UnitZ && w.view.Reference.Source!=null &&
                Directory.GetFiles(w.HistoryFolder,"*.cgmodel").Length>0,"editable project roundtrip, expressions, stack, image, poses, curves, events and version history");
            w.Edit(()=>w.stackSteps.Add(new("mirror",0)),"改变堆栈");
            Complete(w.RecoverPoint(true));
            var recovery=Directory.GetFiles(w.HistoryFolder,"自动恢复-*.cgmodel").Single();
            Require(ModelProject.Read(recovery).Modifiers.Length==2 && ModelProject.Read(native).Modifiers.Length==1,"automatic backup isolates edits");
            w.History(false);Require(!w.Modified && w.stackSteps.Count==1,"stack undo after reopen");
            Complete(w.OpenPath(recovery,recover:true));
            Require(w.path==null && w.Modified && w.stackSteps.Count==2,"recovery opens a copy");
            w.savedVersion=w.version;
            w.Close();
            Require(w.Shutdown() && helper.Handle==0 && view.DeviceName==null,"shutdown releases the hidden workbench");
        }
        finally {w.savedVersion=w.version;w.Shutdown();}
    }
}
