using System.Diagnostics;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CuiGuang.Editor;
using Microsoft.Win32;
using static CuiGuang.Editor.Kit;
using Vector = System.Windows.Vector;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelStudio : Window
{
    enum Stage { Mesh, Shape, Sculpt, Material, Rig, Weight, Pose }
    readonly ModelView view = new();
    ModelDocument model = new();
    Stage stage;
    int frame, endFrame=48, activeSlot;
    bool SelectsFaces => stage is Stage.Mesh or Stage.Material or Stage.Shape;
    string? path;
    string? originalFile;
    readonly string? projectRoot;
    bool EditingFbx => string.Equals(Path.GetExtension(path),".fbx",StringComparison.OrdinalIgnoreCase);
    string stem="新模型";
    DateTime savedTime;
    readonly string assets;
    bool pointMode, drawingBone, smooth, mirrorX;
    string brush="draw";
    double radius=.55, power=.38, extrusion=.35;
    int axis;
    long version, savedVersion, serial;
    record Snapshot(ModelDocument Model, long Version, int Face, int Vertex, int Bone, int Frame, int EndFrame, bool PartMode, bool PointMode, int Slot);
    readonly List<Snapshot> undo=[], redo=[];
    readonly DispatcherTimer timer=new() {Interval=TimeSpan.FromMilliseconds(16)};
    readonly Stopwatch playTime=new();
    int firstFrame;
    Quaternion[]? clipboard;
    bool busy,checking,remoteOpening;
    bool Playing => timer.IsEnabled;
    bool Modified => version != savedVersion;

    public static int Run(string[] args)
    {
        bool test=args[0]=="--check-model-studio";
        bool remote=args[0]=="--mcp-workbench";
        if(Console.IsOutputRedirected) Console.OutputEncoding=new System.Text.UTF8Encoding(false);
        int exit=0;
        var thread=new Thread(() =>
        {
            try
            {
                // The standalone STA does not own a WPF Application. Keep all
                // model load/save continuations on its dispatcher even at startup.
                SynchronizationContext.SetSynchronizationContext(
                    new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                if(test) { Check(args[1]); return; }
                var root=args.ElementAtOrDefault(1) ?? "";
                string? file=args.ElementAtOrDefault(2);
                if(args[0]=="--create-fbx")
                {
                    if(args.Length!=4) throw new ArgumentException("请选择项目、文件夹和模型名称。");
                    file=ProjectFbx.Create(Core.ProjectDatabase.Open(root),args[2],args[3]);
                    Console.WriteLine("created:"+file);
                    Console.Out.Flush();
                }
                var window = new ModelStudio(root) {remoteOpening=remote};
                using var endpoint=new McpSession(window.EnqueueMcp,model:true);
                window.Loaded += async (_,_) =>
                {
                    try
                    {
                        if(remote && args[3]=="empty") window.Replace(new(),"新模型");
                        if(remote && args[3]=="robot") window.OpenRobot();
                        if(remote && args[3]=="arm") window.Replace(Demo(),"机械臂");
                        if(!string.IsNullOrEmpty(file)) await window.OpenPath(file,remote && args[3]=="static");
                        if(!window.IsLoaded) return;
                        endpoint.Refresh();
                        window.remoteOpening=false;
                        if(remote)
                        {
                            if(!endpoint.Active) throw new IOException("模型工作台未能启动 MCP，请检查首选项。");
                            ModelReady(window.McpModelStatus());
                        }
                    }
                    catch(Exception e)
                    {
                        exit=1;
                        if(remote) ModelReady(new {error=e.Message});
                        else MessageBox.Show(window,e.Message,"模型工作台",MessageBoxButton.OK,MessageBoxImage.Warning);
                        window.Close();
                    }
                };
                window.Activated+=(_,_)=> { if(window.IsLoaded && !window.remoteOpening) endpoint.Refresh(); };
                window.ShowDialog();
            }
            catch(Exception e)
            {
                exit=1;
                if(remote) ModelReady(new {error=e.Message});
                else if(test) Console.Error.WriteLine(e);
                else MessageBox.Show(e.GetBaseException().Message,"无法打开模型工作台",MessageBoxButton.OK,MessageBoxImage.Error);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return exit;
    }

    ModelStudio(string root)
    {
        if(root.Length>0 && Directory.Exists(Path.Combine(root,"Assets"))) projectRoot=Path.GetFullPath(root);
        var settings=ProjectRendering.LoadSettings(projectRoot);
        view.Configure(settings?.RenderPipeline);
        view.Shadows=settings?.Shadows??true;
        view.RenderFailed+=error=>
        {
            RefreshPanel();
            Tell("引擎预览失败，已切换到简易显示。"+error,true);
        };
        assets = projectRoot!=null ? Path.Combine(projectRoot,"Assets") : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        Width=Math.Min(SystemParameters.WorkArea.Width*.95,1392);
        Height=Math.Min(SystemParameters.WorkArea.Height*.94,890);
        MinWidth=960; MinHeight=580;
        WindowStartupLocation=WindowStartupLocation.CenterScreen;
        Background=B("#181B20");
        Foreground=B(Fg);
        FontFamily=new("Microsoft YaHei UI");
        FontSize=12.5;
        UseLayoutRounding=true;
        foreach(var resource in new[]{"Styles.xaml","Settings/Controls.xaml"})
            Resources.MergedDictionaries.Add(new ResourceDictionary
            { Source=new Uri($"/CuiGuang.StudioBridge;component/{resource}",UriKind.Relative) });
        Build();
        HookInput();
        timer.Tick+=(_,_) =>
        {
            int n=(firstFrame+(int)(playTime.Elapsed.TotalSeconds*model.Fps))%(endFrame+1);
            if(n!=frame) Seek(n);
        };
        Closing+=(_,e)=> { Stop(); e.Cancel=busy || !MayDiscard(); };
        var box=new ModelDocument();
        box.AddPrimitive("cube",default);
        Replace(box,"新模型");
        Loaded+=(_,_)=> { view.Fit(); view.Focus(); };
    }

    void Tell(string text, bool failed=false)
    {
        status.Text=text;
        status.ToolTip=text;
        status.Foreground=B(failed ? "#FFB382" : "#AFD4E1");
    }
    void Guard(Action action)
    {
        if (busy) return;
        try { action(); }
        catch(Exception e) { Tell(e.GetBaseException().Message,true); }
    }
    bool MayDiscard()=>!Modified || MessageBox.Show(this,"放弃当前模型尚未保存的修改？","模型工作台",
        MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes;
    Snapshot Capture()=>new(model.Clone(),version,view.Face,view.Vertex,view.Bone,frame,endFrame,view.PartMode,pointMode,activeSlot);
    void Restore(Snapshot saved)
    {
        model=saved.Model;
        version=saved.Version;
        view.PartMode=stage==Stage.Shape || saved.PartMode;
        pointMode=stage==Stage.Mesh && saved.PointMode;
        activeSlot=saved.Slot;
        view.Vertex=stage==Stage.Mesh?saved.Vertex:-1;
        view.Bone=saved.Bone;
        frame=saved.Frame;
        endFrame=Math.Max(saved.EndFrame,Math.Max(frame,model.Keys.Keys.LastOrDefault()));
        view.SelectFace(-1);
        Render();
        if(SelectsFaces) view.SelectFace(saved.Face);
        RefreshPanel();
    }
    void Commit(Snapshot previous)
    {
        model.Validate();
        undo.Add(previous);
        long budget=0;
        var maps=new HashSet<ModelTexture>();
        for (int i=undo.Count-1;i>=0;i--)
        {
            var m=undo[i].Model;
            budget+=m.Vertices.Count*40L+m.FaceCount*16L+m.Bones.Count*m.Keys.Count*16L;
            foreach (var map in m.Materials.SelectMany(material=>material.Textures()))
                if(maps.Add(map)) budget+=map.Data.LongLength;
            if(i<undo.Count-1 && (budget>96*1024*1024 || undo.Count-i>48))
            { undo.RemoveRange(0,i+1); break; }
        }
        redo.Clear();
        version=++serial;
    }
    void Edit(Action change,string label,bool materialOnly=false)
    {
        Stop();
        var saved=Capture();
        try { change(); Commit(saved); }
        catch { Restore(saved); throw; }
        Tell(label);
        if(materialOnly) { view.RefreshMaterials(); RefreshPanel(); }
        else Refresh();
    }
    void History(bool forward)
    {
        Stop();
        var list=forward?redo:undo;
        if(list.Count==0) return;
        (forward?undo:redo).Add(Capture());
        var last=list[^1];
        list.RemoveAt(list.Count-1);
        Restore(last);
        Tell(forward?"已重做":"已撤销");
    }
    void Replace(ModelDocument doc,string name)
    {
        Stop();
        model=doc;
        activeSlot=0;
        inputs.Clear();
        undo.Clear(); redo.Clear();
        version=savedVersion=++serial;
        path=originalFile=null;stem=name;
        frame=0;endFrame=Math.Max(48,model.Keys.Keys.LastOrDefault());
        clipboard=null;
        drawingBone=pointMode=view.PartMode=false;
        view.SelectFace(-1);view.Vertex=-1;view.Bone=doc.Bones.Count>0?0:-1;
        stage=doc.Keys.Count>0?Stage.Pose:Stage.Mesh;
        view.Yaw=.60f;view.Pitch=.32f;
        if(stage==Stage.Pose) {view.Yaw=.44f;view.Pitch=.24f;}
        Refresh();
        if(IsLoaded) UpdateLayout();
        view.Fit();
        Tell("左键选取并拖动  ·  右键环绕  ·  中键平移  ·  滚轮缩放  ·  F 聚焦");
    }

    void Render()
    {
        view.ShowGround=stage!=Stage.Material;
        view.ShowRig=stage is Stage.Rig or Stage.Weight or Stage.Pose;
        view.Radius=stage is Stage.Sculpt or Stage.Weight ? radius : 0;
        view.UpdateMesh(model,stage==Stage.Pose && model.Bones.Count>0 ? model.Sample(frame) : null,
            smooth || stage==Stage.Sculpt, stage==Stage.Weight);
        if(view.Wire && model.FaceCount>ModelView.MaxWireFaces)
            Tell($"超过 {ModelView.MaxWireFaces:N0} 面，已暂停线框叠加。",true);
        UpdateTimeline();
    }
    void Refresh()
    {
        if(model.Keys.Count!=0) endFrame=Math.Max(endFrame,model.Keys.Keys.Last());
        Render();
        RefreshPanel();
    }

    static ModelDocument Demo()
    {
        var doc=new ModelDocument();
        // Two rigid parts make rotation around the elbow easy to inspect.
        void Part(Vector3 center,Vector3 size,string shape="cube",bool axle=false)
        {
            int start=doc.Vertices.Count;
            doc.AddPrimitive(shape,default,1);
            for(int i=start;i<doc.Vertices.Count;i++)
            {
                var p=doc.Vertices[i];
                doc.Vertices[i]=center+(axle?new Vector3(p.X,-p.Z,p.Y):p)*size;
            }
        }
        Part(new(0,-.99f,0),new(1.32f,.16f,1.32f),"cylinder");
        Part(new(0,-.85f,0),new(1.04f,.14f,1.04f),"cylinder");
        Part(new(0,-.72f,0),new(.78f,.18f,.66f));
        foreach(float z in new[]{-.24f,.24f})
            Part(new(0,-.22f,z),new(.45f,.93f,.14f));
        Part(new(0,.22f,0),new(.56f,.56f,.68f),"cylinder",true);
        Part(new(0,.22f,0),new(.37f,.37f,.77f),"cylinder",true);
        Part(new(0,.22f,0),new(.15f,.15f,.81f),"cylinder",true);
        int joint=doc.Vertices.Count;
        Part(new(0,.63f,0),new(.37f,.83f,.3f));
        Part(new(0,1.01f,0),new(.44f,.15f,.38f));
        Part(new(0,1.23f,0),new(.25f,.36f,.25f),"cylinder");
        Part(new(0,1.46f,0),new(.76f,.17f,.43f));
        foreach(var x in new[]{-.31f,.31f})
        {
            Part(new(x,1.61f,0),new(.12f,.32f,.32f));
            Part(new(x*.85f,1.78f,0),new(.21f,.10f,.33f));
        }
        doc.AddBone(-1,new(0,-.96f,0),new(0,.22f,0));
        doc.AddBone(0,new(0,.22f,0),new(0,1.48f,0));
        doc.Bones[0]=doc.Bones[0] with {Name="底座"};
        doc.Bones[1]=doc.Bones[1] with {Name="前臂"};
        doc.BindRigid(0);
        for(int i=joint;i<doc.Vertices.Count;i++) doc.Weights[i]=new(1,0,1);
        foreach(var (key,degrees) in new[]{(0,-28),(24,-115),(48,-28)})
            doc.SetKey(key,[Quaternion.Identity,Quaternion.CreateFromAxisAngle(Vector3.UnitZ,degrees*MathF.PI/180)]);
        return doc;
    }

    async Task BlockUi(string message, Func<Task> task)
    {
        if(busy) return;
        Stop();
        try
        {
            Tell(message);
            busy=true;
            ((UIElement)Content).IsEnabled=false;
            Cursor=Cursors.Wait;
            await task();
        }
        catch(Exception e) when (!checking && !remoteOpening)
        {
            string error=e.GetBaseException().Message;
            Tell(error,true);
            MessageBox.Show(this,error,"模型工作台",MessageBoxButton.OK,MessageBoxImage.Warning);
        }
        finally { busy=false; ((UIElement)Content).IsEnabled=true; Cursor=null; }
    }

    async Task OpenPath(string file,bool staticOnly=false)
    {
        if(busy || !MayDiscard()) return;
        await BlockUi("正在读取模型…",async () =>
        {
            file=Path.GetFullPath(file);
            var previous=File.GetLastWriteTimeUtc(file);
            bool fbx=Path.GetExtension(file).Equals(".fbx",StringComparison.OrdinalIgnoreCase);
            var cache=fbx?ProjectFbx.CachePath(projectRoot,file):null;
            var incoming=fbx && !staticOnly?await Task.Run(()=>ProjectFbx.Original(file,cache)):null;
            bool direct=incoming!=null && cache!=null;
            if(incoming==null)
            {
                using var source = new ModelSource(file);
                try { incoming=await Task.Run(()=>source.Load(staticOnly)); }
                catch(ModelFeaturesException e) when (!checking && !remoteOpening)
                {
                    if(MessageBox.Show(this,e.Message+"\n\n仅打开静态网格副本？骨骼、动作和形态键将不导入，原文件不变。",
                        "模型工作台",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)
                    { Tell("已取消打开模型。");return; }
                    staticOnly=true;
                    incoming=await Task.Run(()=>source.Load(true));
                }
            }
            if(File.GetLastWriteTimeUtc(file)!=previous) throw new IOException("模型已被其他程序修改，请重新打开。");
            incoming.Validate();
            // A hard light ramp makes individual triangles conspicuous on
            // skinned characters. The preview's smooth switch stays editable.
            if (view.Pipeline.Preset == Core.RenderPipelinePreset.Toon)
                smooth = incoming.Bones.Count > 0;
            Replace(incoming,Path.GetFileNameWithoutExtension(file)+(direct?"":"-编辑"));
            if(direct)
            {
                path=file;
                savedTime=previous;
                RefreshPanel();
                Tell("正在编辑项目 FBX。Ctrl+S 保存到原文件，另存 GLB 后可拖入场景。");
            }
            else
            {
                originalFile=file;
                Tell(staticOnly?"已打开静态网格副本。未导入骨骼、动作和形态键。":
                    $"已打开副本 · {model.Materials.Count} 个材质槽。另存 GLB 保留材质、贴图和骨骼动作。");
            }
        });
    }
    // Keep the conversion alive if a complex rig requires a second, mesh-only read.
    sealed class ModelSource(string file) : IDisposable
    {
        DirectoryInfo? temp;
        string source=file;
        public ModelDocument Load(bool staticOnly=false)
        {
            if(Path.GetExtension(source).Equals(".fbx",StringComparison.OrdinalIgnoreCase))
            {
                temp=Directory.CreateTempSubdirectory("CuiGuang-Import-");
                var converted=Path.Combine(temp.FullName,"converted.glb");
                BlenderExchange.Convert(source,converted);
                source=converted;
            }
            return staticOnly?ModelFiles.LoadStatic(source):ModelFiles.Load(source);
        }
        public void Dispose()=>temp?.Delete(true);
    }

    void Open()
    {
        var dialog=new OpenFileDialog {InitialDirectory=assets,Filter="三维模型|*.glb;*.gltf;*.obj;*.fbx"};
        if(dialog.ShowDialog(this)==true) _=OpenPath(dialog.FileName);
    }
    async Task Save(string? extension=null,bool choose=false,bool continueInBlender=false)
    {
        if(busy) return;
        Stop();
        bool saveDocument=extension==null;
        if(EditingFbx && continueInBlender) choose=true;
        extension??=EditingFbx && !choose?"fbx":"glb";
        if(model.Vertices.Count==0 || model.Indices.Count==0) {Tell("请先创建网格。",true);return;}
        if(extension=="obj" && MessageBox.Show(this,
            "OBJ 仅导出静止网格和 UV。材质、贴图、骨骼与动画请保存为 GLB。继续导出？","导出 OBJ",
            MessageBoxButton.YesNo,MessageBoxImage.Information)!=MessageBoxResult.Yes) return;
        string target=path??"";
        if(target.Length==0 || choose || !saveDocument)
        {
            var dialog=new SaveFileDialog { InitialDirectory=Path.GetDirectoryName(path)??assets,FileName=stem+"."+extension,
                Filter=$"{extension.ToUpperInvariant()} 模型|*.{extension}",OverwritePrompt=true,AddExtension=true };
            if(dialog.ShowDialog(this)!=true) return;
            target=dialog.FileName;
        }
        if(!Path.GetExtension(target).Equals("."+extension,StringComparison.OrdinalIgnoreCase))
        { Tell("扩展名应为 ."+extension,true);return; }
        if(string.Equals(originalFile,target,StringComparison.OrdinalIgnoreCase))
        { Tell("当前正在编辑副本，请使用新文件名以保留原件。",true);return; }
        var previous=File.GetLastWriteTimeUtc(target);
        bool sameFile=string.Equals(target,path,StringComparison.OrdinalIgnoreCase);
        if(sameFile && previous!=savedTime)
        { Tell("文件已被外部修改，请另存为新的 GLB。",true); return; }
        await BlockUi(extension=="fbx"?"正在通过 Blender 写入 FBX…":"正在写入并校验模型…",async () =>
        {
            var cache=extension=="fbx" && sameFile?ProjectFbx.CachePath(projectRoot,target):null;
            var warning=await Task.Run(()=>WriteChecked(model,target,previous,cache));
            if(saveDocument || sameFile)
            {
                path=target;stem=Path.GetFileNameWithoutExtension(target);
                savedTime=File.GetLastWriteTimeUtc(target);
                savedVersion=version;
            }
            RefreshPanel();
            try { Console.WriteLine("saved"); Console.Out.Flush(); } catch(IOException) { }
            Tell(warning??("已写入 "+target+(extension=="fbx"?"  ·  另存 GLB 后可拖入场景。":"")),warning!=null);
            if(continueInBlender) BlenderExchange.Open(target);
        });
    }

    static string? WriteChecked(ModelDocument model,string target,DateTime previous,string? cache=null,bool createOnly=false)
    {
        var ext=Path.GetExtension(target).ToLowerInvariant();
        var directory=Path.GetDirectoryName(target)!;
        var name=".model-"+Guid.NewGuid().ToString("N");
        string temp=Path.Combine(directory,name+ext);
        string glb=Path.Combine(directory,name+".glb");
        try
        {
            model.Validate();
            ModelFiles.Save(model,ext==".fbx"?glb:temp);
            if(ext!=".obj")
            {
                var result=Core.ModelLoader.Load(glb,out var report);
                if(model.Keys.Count>0 && report.Animations==0) throw new InvalidDataException("模型回读时未找到动画。");
                if(ext==".fbx") BlenderExchange.Convert(glb,temp);
            }
            else _=Core.ModelLoader.Load(temp);
            string? hash=cache==null?null:ProjectFbx.Digest(temp);
            bool existed=File.Exists(target);
            if(previous!=File.GetLastWriteTimeUtc(target)) throw new IOException("保存期间目标文件发生变化，已保留原件。");
            if(createOnly && Path.Exists(target+".meta")) throw new IOException("同名元数据已存在。");
            File.Move(temp,target,overwrite:existed && !createOnly);
            if(cache!=null)
            {
                try { ModelFiles.CacheFbx(model,cache,hash!); }
                catch(Exception e) when (e is IOException or UnauthorizedAccessException)
                { return "已保存 FBX，本地编辑缓存写入失败。请另存 GLB 保留未烘焙的关键帧。"; }
            }
            return null;
        }
        finally { File.Delete(temp); if(glb!=temp) File.Delete(glb); }
    }
}
