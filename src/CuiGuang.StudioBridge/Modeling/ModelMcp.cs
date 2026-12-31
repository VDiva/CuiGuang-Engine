using System.Numerics;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelStudio
{
    static void ModelReady(object result)
    {
        Console.WriteLine("modelReady:"+JsonSerializer.Serialize(result));
        Console.Out.Flush();
    }

    bool EnqueueMcp(McpSession.Request request)
    {
        if(Dispatcher.HasShutdownStarted) return false;
        var work=Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(() =>
            request.Execute(ExecuteModelMcp,0)));
        return work.Status!=DispatcherOperationStatus.Aborted;
    }

    string? ProjectPath(string? file)
    {
        if(file==null || projectRoot==null) return null;
        string relative=Path.GetRelativePath(projectRoot,file).Replace('\\','/');
        return relative.StartsWith("Assets/",StringComparison.OrdinalIgnoreCase)?relative:null;
    }

    static float[] V(Vector3 v)=>[v.X,v.Y,v.Z];
    static float[] Q(Quaternion q)=>[q.X,q.Y,q.Z,q.W];

    object McpModelStatus(string? output=null,string? warning=null)
    {
        var points=model.Vertices;
        return new
        {
            modelId=Environment.ProcessId, projectRoot, name=stem, path=ProjectPath(path??originalFile),
            source=ProjectPath(originalFile), canSave=ProjectPath(path)!=null, output, warning,
            dirty=Modified, version, canUndo=undo.Count>0,canRedo=redo.Count>0,
            vertices=points.Count, faces=model.FaceCount, bones=model.Bones.Count, keys=model.Keys.Count,
            bounds=points.Count==0?null:new {min=V(points.Aggregate(Vector3.Min)),max=V(points.Aggregate(Vector3.Max))},
            mode=stage.ToString().ToLowerInvariant(),frame,endFrame,fps=model.Fps,playing=Playing,
            selection=new {mode=view.Vertex>=0?"vertex":view.Face<0?"all":view.PartMode?"part":"face",
                vertex=view.Vertex,face=view.Face,bone=view.Bone},
            camera=new {yaw=view.Yaw/Rad,pitch=view.Pitch/Rad,span=view.Span,center=V(view.Center),wire=view.Wire}
        };
    }

    object ExecuteModelMcp(string tool,JsonElement args,double _)
    {
        Dispatcher.VerifyAccess();
        if(!IsLoaded || remoteOpening || busy || drag!=Gesture.None || timeline.IsMouseCaptured)
            throw new InvalidOperationException("工作台正在处理另一个操作，请稍后重试。");
        if(args.ValueKind!=JsonValueKind.Object) throw new InvalidDataException("arguments 必须为对象。");
        if(args.TryGetProperty("ifVersion",out var expected))
        {
            if(expected.ValueKind!=JsonValueKind.Number || !expected.TryGetInt64(out var n) || n!=version)
                throw new InvalidOperationException("模型版本已改变，请先调用 model_get。");
            args=JsonSerializer.SerializeToElement(args.EnumerateObject().Where(p=>p.Name!="ifVersion")
                .ToDictionary(p=>p.Name,p=>p.Value));
        }
        var a=new Program.McpInput(args);
        switch(tool)
        {
            case "model_get": a.Only(); return McpModelStatus();
            case "model_geometry": return McpGeometry(a);
            case "model_capture": a.Only(); return CaptureModel();
            case "model_view": McpView(a); break;
            case "model_undo":
            case "model_redo":
                a.Only();
                bool forward=tool=="model_redo";
                if((forward?redo:undo).Count==0) throw new InvalidOperationException("模型没有可用的历史记录。");
                History(forward);
                break;
            case "model_save":
            case "model_export": return McpWrite(tool=="model_export",a);
            case "model_select" or "model_primitive" or "model_transform" or "model_extrude"
                or "model_delete" or "model_subdivide" or "model_sculpt":
                McpMesh(tool,a); break;
            case "model_bone_add" or "model_bone_edit" or "model_bind" or "model_weight"
                or "model_keyframe" or "model_animation":
                McpRig(tool,a); break;
            default: throw new InvalidDataException("请使用模型工作台工具。");
        }
        return McpModelStatus();
    }

    object McpGeometry(Program.McpInput a)
    {
        var kind=a.Text("kind");
        if(kind=="keys") a.Only("kind","offset","limit","bone");
        else a.Only("kind","offset","limit");
        int offset=a.Has("offset")?a.Number("offset"):0;
        int limit=a.Has("limit")?a.Number("limit"):100;
        if(offset<0 || limit is <1 or >200) throw new InvalidDataException("offset 应非负，limit 应为 1 到 200。");
        object Page(int total,Func<int,object> item)=>new
        {
            modelId=Environment.ProcessId,version,kind,offset,total,
            items=Enumerable.Range(Math.Min(offset,total),Math.Clamp(total-offset,0,limit)).Select(item).ToArray()
        };
        switch(kind)
        {
            case "vertices":
                return Page(model.Vertices.Count,i=>
                {
                    var w=model.Weights[i];
                    var uv=model.UV[i];
                    return new {index=i,position=V(model.Vertices[i]),uv=new[]{uv.X,uv.Y},
                        joints=model.Bones.Count==0?null:new[]{w.Joint0,w.Joint1},
                        weights=model.Bones.Count==0?null:new[]{w.Weight0,w.Weight1}};
                });
            case "faces": return Page(model.FaceCount,i=>new {index=i,vertices=model.Indices.GetRange(3*i,3),normal=V(model.FaceNormal(i))});
            case "bones":
                var pose=model.Sample(frame);
                return Page(model.Bones.Count,i=>
                {
                    var b=model.Bones[i];
                    return new {index=i,name=b.Name,parent=b.Parent,head=V(b.Head),tail=V(b.Tail),rotationXYZW=Q(pose[i])};
                });
            case "keys":
                int bone=a.Has("bone")?a.Number("bone"):0;
                if((a.Has("bone") || model.Keys.Count!=0) && (uint)bone>=model.Bones.Count)
                    throw new InvalidDataException("骨骼编号超出范围。");
                var keys=model.Keys.ToArray();
                return Page(keys.Length,i=>new {frame=keys[i].Key,bone,rotationXYZW=Q(keys[i].Value[bone])});
            default: throw new InvalidDataException("kind 须为 vertices、faces、bones 或 keys。");
        }
    }

    void McpView(Program.McpInput a)
    {
        a.Only("mode","bone","fit","yaw","pitch","wire");
        Stage next=a.Has("mode")?a.Text("mode") switch
        {
            "mesh"=>Stage.Mesh,"sculpt"=>Stage.Sculpt,"rig"=>Stage.Rig,"weight"=>Stage.Weight,"pose"=>Stage.Pose,
            _=>throw new InvalidDataException("未知工作台模式。")
        }:stage;
        int bone=a.Has("bone")?a.Number("bone"):view.Bone;
        if(a.Has("bone") && (uint)bone>=model.Bones.Count) throw new InvalidDataException("骨骼编号超出范围。");
        bool wire=a.Flag("wire",view.Wire),fit=a.Flag("fit",false);
        float yaw=a.Float("yaw",view.Yaw/Rad,-360,360),pitch=a.Float("pitch",view.Pitch/Rad,-90,90);
        view.Wire=wire; view.Bone=bone;
        if(next!=stage) SetStage(next); else Refresh();
        Look(yaw*Rad,pitch*Rad);
        if(fit) view.Fit();
    }

    object CaptureModel()
    {
        view.UpdateLayout();
        double width=view.ActualWidth,height=view.ActualHeight;
        if(width<1 || height<1) throw new InvalidOperationException("模型视口尚未就绪。");
        double scale=Math.Min(1,1280/Math.Max(width,height));
        var bitmap=new RenderTargetBitmap((int)Math.Ceiling(width*scale),(int)Math.Ceiling(height*scale),
            96*scale,96*scale,PixelFormats.Pbgra32);
        bitmap.Render(view);
        var encoder=new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream=new MemoryStream();
        encoder.Save(stream);
        return new { png=stream.ToArray() };
    }

    async Task<object> McpWrite(bool export,Program.McpInput a)
    {
        a.Only("path");
        bool create=a.Has("path");
        if(!create && (export || ProjectPath(path)==null))
            throw new InvalidOperationException("请提供项目内新的 Assets/... 文件名。导入的原件不可直接写回。");
        string relative=create?a.Text("path",1024):ProjectPath(path)!;
        string target=Program.ModelAssetPath(projectRoot,relative,!create);
        string ext=Path.GetExtension(target).ToLowerInvariant();
        if(ext is not (".glb" or ".fbx") && !(export && ext==".obj"))
            throw new InvalidDataException("保存支持 .glb 和 .fbx，导出还支持静态 .obj。");
        var previous=File.GetLastWriteTimeUtc(target);
        if(!create && previous!=savedTime)
            throw new IOException("模型已被其他程序修改，请另存为新文件。");
        if(string.Equals(target,originalFile,StringComparison.OrdinalIgnoreCase))
            throw new IOException("不能覆盖导入原件。");
        Stop();
        busy=true;
        try
        {
            ((System.Windows.UIElement)Content).IsEnabled=false;
            Tell("MCP 正在写入模型…");
            var warning=await Task.Run(()=>
            {
                if(!Editor.EditorPreferences.McpAllowed) throw new InvalidOperationException("MCP 已关闭。");
                Program.ModelAssetPath(projectRoot,relative,!create);
                var cache=!create && ext==".fbx"?ProjectFbx.CachePath(projectRoot,target):null;
                var message=WriteChecked(model,target,previous,cache,createOnly:create);
                if(create)
                {
                    try
                    {
                        ProjectDatabase.Open(projectRoot!);
                        if(!export && ext==".fbx" && ProjectFbx.CachePath(projectRoot,target) is { } local)
                            ModelFiles.CacheFbx(model,local,ProjectFbx.Digest(target));
                    }
                    catch(Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
                    { message="文件已写入，项目索引或本地缓存更新失败。"+e.Message; }
                }
                return message;
            });
            if(!export)
            {
                path=target;
                stem=Path.GetFileNameWithoutExtension(target);
                savedTime=File.GetLastWriteTimeUtc(target);
                savedVersion=version;
            }
            RefreshPanel();
            try {Console.WriteLine("saved");Console.Out.Flush();} catch(IOException) {}
            Tell(warning??("MCP 已写入 "+target),warning!=null);
            return McpModelStatus(ProjectPath(target),warning);
        }
        catch(Exception e) { Tell(e.Message,true);throw; }
        finally { busy=false; ((System.Windows.UIElement)Content).IsEnabled=true; }
    }
}
