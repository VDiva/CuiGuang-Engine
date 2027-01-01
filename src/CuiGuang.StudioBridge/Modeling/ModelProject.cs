using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using PropertyPath=SharpGLTF.Schema2.PropertyPath;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using SharpGLTF.Schema2;
using Step=CuiGuang.StudioBridge.Modeling.ModelMeshExchange.Step;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelExpressions
{
    internal sealed record Shape(string Name,Vector3[] Offsets,float Duration);
    internal sealed record Draft(Vector3[] Neutral,int[] Triangles,Shape[] Shapes);
    internal Draft Capture()=>new(neutral,indices,shapes.Select(x=>new Shape(x.Name,x.Offsets,x.Duration)).ToArray());
    internal static ModelExpressions From(Draft d)
    {
        if(d.Neutral.Length>ModelDocument.MaxVertices || d.Triangles.Length>3*ModelDocument.MaxFaces ||
           d.Triangles.Any(x=>(uint)x>=d.Neutral.Length) || d.Shapes.Length>64 ||
           d.Neutral.Any(x=>!float.IsFinite(x.LengthSquared()))) throw new InvalidDataException("表情基准无效。");
        var result=new ModelExpressions(new(){Vertices=[..d.Neutral],Indices=[..d.Triangles]});
        foreach(var s in d.Shapes)
        {
            if(s.Offsets.Length!=d.Neutral.Length || s.Offsets.Any(x=>!float.IsFinite(x.LengthSquared())) ||
               string.IsNullOrWhiteSpace(s.Name) || s.Duration is <.05f or >30)
                throw new InvalidDataException("表情数据无效。");
            result.shapes.Add((s.Name,s.Offsets,s.Duration));
        }
        return result;
    }
}

// Keep authored indices, sparse tracks and the un-applied stack separate from
// the triangle interchange formats. Reading never resolves external paths.
internal sealed record ModelProject(int Format,ModelDocument Mesh,Step[] Modifiers,
    ModelExpressions.Draft? Shapes,ModelReference.Guide? Guide,int Stage,int Page,int Frame,
    Vector3 Center,float Span,float Yaw,float Pitch,bool Smooth,bool Wire,bool Bones,int[] Locked)
{
    sealed class WeightCodec:JsonConverter<ModelWeight>
    {
        public override ModelWeight Read(ref Utf8JsonReader r,Type type,JsonSerializerOptions options)
        {
            if(r.TokenType!=JsonTokenType.StartArray)throw new JsonException();
            Span<int> joints=stackalloc int[8];Span<float> weights=stackalloc float[8];int count=0;
            while(r.Read() && r.TokenType!=JsonTokenType.EndArray)
            {
                if(count==8)throw new JsonException();
                joints[count]=r.GetInt32();
                if(!r.Read())throw new JsonException();
                weights[count++]=r.GetSingle();
            }
            return ModelWeight.From(joints[..count],weights[..count]);
        }
        public override void Write(Utf8JsonWriter w,ModelWeight v,JsonSerializerOptions options)
        {
            w.WriteStartArray();
            for(int i=0;i<v.Count;i++){w.WriteNumberValue(v.Joint(i));w.WriteNumberValue(v.Weight(i));}
            w.WriteEndArray();
        }
    }
    record Channel(int Bone,PropertyPath Path,AnimationInterpolationMode Mode,int[]? Frames,
        Dictionary<int,(Vector4 In,Vector4 Out)> Tangents);
    record Clip(string Name,int Fps,int End,bool Imported,Dictionary<int,ModelPose> Keys,Channel[] Channels,
        List<ModelActionEvent> Events,Dictionary<string,SortedDictionary<int,float>> Expressions);
    sealed class ClipCodec:JsonConverter<ModelAction>
    {
        public override ModelAction Read(ref Utf8JsonReader r,Type type,JsonSerializerOptions options)
        {
            var c=JsonSerializer.Deserialize<Clip>(ref r,options)??throw new JsonException();
            var result=new ModelAction{Name=c.Name,Fps=c.Fps,EndFrame=c.End,Imported=c.Imported,
                Events=c.Events??[],Expressions=c.Expressions??[]};
            foreach(var (key,pose) in c.Keys)result.Store(key,pose);
            foreach(var t in c.Channels)
            {
                if(t.Path is not (PropertyPath.rotation or PropertyPath.scale or PropertyPath.translation) ||
                    !Enum.IsDefined(t.Mode) || t.Frames!=null && (!t.Frames.SequenceEqual(t.Frames.Order().Distinct()) ||
                    t.Frames.Any(k=>!c.Keys.ContainsKey(k))))throw new JsonException("无效轨道。");
                var track=new ModelTrack{Frames=t.Frames,Mode=t.Mode};
                foreach(var (k,v) in t.Tangents)track.Tangents.Add(k,v);
                result.Tracks.Add((t.Bone,t.Path),track);
            }
            return result;
        }
        public override void Write(Utf8JsonWriter w,ModelAction v,JsonSerializerOptions options)
        {
            var clip=new Clip(v.Name,v.Fps,v.EndFrame,v.Imported,v.Keys.Keys.ToDictionary(f=>f,v.At),
                v.Tracks.Select(p=>new Channel(p.Key.Bone,p.Key.Path,p.Value.Mode,p.Value.Frames,p.Value.Tangents)).ToArray(),
                v.Events,v.Expressions);
            JsonSerializer.Serialize(w,clip,options);
        }
    }
    // Use the engine's validated .cgmat codec, including graph source maps and
    // shader restoration. The expansion budget is local to one project read.
    sealed class MaterialCodec : JsonConverter<Core.MaterialAsset>
    {
        readonly Core.EmbeddedMaterial.Reader reader = new();
        public override Core.MaterialAsset Read(ref Utf8JsonReader r, Type type, JsonSerializerOptions options) =>
            reader.Decode(r.GetBytesFromBase64());
        public override void Write(Utf8JsonWriter w, Core.MaterialAsset asset, JsonSerializerOptions options) =>
            w.WriteBase64StringValue(Core.EmbeddedMaterial.Encode(asset));
    }
    static JsonSerializerOptions Options() => new()
    {
        IncludeFields = true, IgnoreReadOnlyProperties = true,
        Converters = { new WeightCodec(), new ClipCodec(), new MaterialCodec() }
    };
    public static ModelProject Read(string file)
    {
        using var input=File.OpenRead(file);
        using var archive=new ZipArchive(input,ZipArchiveMode.Read);
        if(archive.Entries.Count!=1 || archive.GetEntry("model.json") is not {} entry ||
           entry.Length>512L<<20)throw new InvalidDataException("无效工程或解压后超过 512 MiB。");
        using var stream=entry.Open();
        var p=JsonSerializer.Deserialize<ModelProject>(stream,Options())??throw new InvalidDataException("空工程。");
        if(p.Format!=1 || p.Modifiers.Length>12 || p.Modifiers.Any(s=>s.Op is not ("mirror" or "subdivision" or "decimate" or "bevel" or "catmull" or "bend" or "twist" or "taper" or "lattice")
           || !float.IsFinite(s.Value) || (s.Op=="lattice" && (uint)s.Segments>=81)) || !float.IsFinite(p.Center.LengthSquared()+p.Yaw+p.Pitch+p.Span) ||
           p.Span<=0 || p.Stage is <0 or >8 || p.Page is <0 or >7 ||
           p.Mesh.Clips.Any(a=>a.Tracks.Keys.Any(k=>(uint)k.Bone>=p.Mesh.Bones.Count)) ||
           p.Mesh.Poses.Any(x=>x.Pose.Rotations.Length!=p.Mesh.Bones.Count || x.Pose.Scales.Length!=p.Mesh.Bones.Count ||
           x.Pose.Translations.Length!=p.Mesh.Bones.Count))
            throw new InvalidDataException("模型工程版本或工作区数据无效。");
        p.Mesh.Validate();
        var parents=p.Mesh.Objects.ToDictionary(n=>n.Id,n=>n.Parent);
        foreach(var n in p.Mesh.Objects)
        {
            int depth=0;
            if(n.Id<1 || string.IsNullOrWhiteSpace(n.Name) || n.Pivot is {} pivot && !float.IsFinite(pivot.LengthSquared()))
                throw new InvalidDataException("对象属性无效。");
            for(int id=n.Id;id!=0;id=parents.GetValueOrDefault(id))
                if(++depth>64)throw new InvalidDataException("对象关系无效。");
        }
        if(p.Shapes!=null)_=ModelExpressions.From(p.Shapes);
        if(p.Guide is {} g && (g.Opacity is <0 or >1 || g.Scale is <.01 or >10 || g.Spacing is <.1 or >2 ||
            !float.IsFinite(g.Center.LengthSquared()) || g.Width<0 || g.Height<0 ||
            Core.ImageDecoder.Decode(g.File.Data,out _,out _,128,true)==null))throw new InvalidDataException("工程参考图无效。");
        return p;
    }
    public void Write(string path,DateTime previous,string? archive=null,bool createOnly=false)
    {
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            Mesh.Validate();
            using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write))
            using(var zip=new ZipArchive(stream,ZipArchiveMode.Create))
            using(var output=zip.CreateEntry("model.json",CompressionLevel.Fastest).Open())
                JsonSerializer.Serialize(output,this,Options());
            var check=Read(temp);
            if(check.Mesh.FaceCount!=Mesh.FaceCount || check.Mesh.Clips.Count!=Mesh.Clips.Count)
                throw new InvalidDataException("工程回读不匹配，未替换文件。");
            if(File.GetLastWriteTimeUtc(path)!=previous)throw new IOException("目标文件已被修改，请另存。");
            if(createOnly)
            {
                if(Path.Exists(path+".meta"))throw new IOException("同名元数据已存在。");
                File.Move(temp,path,false);return;
            }
            if(File.Exists(path) && archive!=null)
            {
                Directory.CreateDirectory(archive);
                var backup=Path.Combine(archive,Path.GetFileNameWithoutExtension(path)+"-"+DateTime.Now.ToString("yyyyMMdd-HHmmss-fffffff")+".cgmodel");
                if(string.Equals(Path.GetPathRoot(path),Path.GetPathRoot(archive),StringComparison.OrdinalIgnoreCase))
                    File.Replace(temp,path,backup);
                else
                {
                    File.Copy(path,backup);
                    if(File.GetLastWriteTimeUtc(path)!=previous)throw new IOException("目标已被修改。");
                    File.Move(temp,path,true);
                }
            }
            else File.Move(temp,path,overwrite:File.Exists(path));
        }
        finally{File.Delete(temp);}
    }
}

internal sealed partial class ModelStudio
{
    bool HasProjectLayers=>model.UvSets.Count>0 || model.Brushes.Count>0 || model.Graph.Length!=0 || model.Wardrobe!=null || model.Polygons.Count>0 || stackSteps.Count>0 || expressions!=null || model.Materials.Any(m=>m.Paint!=null) ||
        model.Quads.Count>0 || model.Mask.Count>0 || model.Objects.Any(n=>n.Pivot!=null || n.Parent!=0 || n.Name!="部件 "+n.Id.ToString("00"));
    bool NativeProject=>string.Equals(Path.GetExtension(path),".cgmodel",StringComparison.OrdinalIgnoreCase);
    readonly DispatcherTimer recoveryTimer=new(){Interval=TimeSpan.FromSeconds(60)};
    long recoveredVersion=-1;
    bool writingRecovery;
    string recoveryId=Guid.NewGuid().ToString("N");
    string HistoryFolder=>Path.Combine(projectRoot==null?Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CuiGuang"):
        Path.Combine(projectRoot,"Library"),"ModelHistory");
    void TouchProject(){version=++serial;redo.Clear();}
    ModelProject ProjectSnapshot()=>new(1,model.Clone(),[..stackSteps],expressions?.Capture(),view.Reference.Capture(),
        (int)stage,meshPage,frame,view.Center,view.Span,view.Yaw,view.Pitch,smooth,view.Wire,view.RigVisible,[..lockedBones]);
    async Task RecoverPoint(bool explicitCheck=false)
    {
        if((checking && !explicitCheck) || writingRecovery || busy || !IsVisible || drag!=Gesture.None || adjustingMaterial ||
            actionPreview!=null || !Modified || recoveredVersion==version)return;
        writingRecovery=true;
        try
        {
            long id=version;
            var p=ProjectSnapshot();
            string name=string.Concat(stem.Split(Path.GetInvalidFileNameChars(),StringSplitOptions.RemoveEmptyEntries));
            string file=Path.Combine(HistoryFolder,"自动恢复-"+name[..Math.Min(48,name.Length)]+"-"+recoveryId+".cgmodel");
            await Task.Run(()=>{Directory.CreateDirectory(Path.GetDirectoryName(file)!);p.Write(file,File.GetLastWriteTimeUtc(file));});
            recoveredVersion=id;
        }
        catch(Exception e){Tell("自动恢复副本写入失败 · "+e.GetBaseException().Message,true);}
        finally{writingRecovery=false;}
    }
    void LoadProject(ModelProject p,string file,DateTime time,bool copy)
    {
        Replace(p.Mesh,Path.GetFileNameWithoutExtension(file));
        if(!copy)path=file;else originalFile=file;
        savedTime=time;
        stackSteps.AddRange(p.Modifiers);
        lockedBones.UnionWith(p.Locked.Where(i=>(uint)i<model.Bones.Count));
        expressions=p.Shapes==null?null:ModelExpressions.From(p.Shapes);
        view.Reference.Restore(p.Guide);
        SetStage((Stage)p.Stage);meshPage=p.Page;frame=Math.Clamp(p.Frame,0,endFrame);
        view.RigVisible=p.Bones;view.Wire=p.Wire;smooth=p.Smooth;
        view.Center=p.Center;view.Span=p.Span;Look(p.Yaw,p.Pitch);
        if(copy)TouchProject();
        Refresh();
        Tell(copy?"已恢复为独立副本。请保存工程。":"已载入可编辑模型工程。");
    }
    async Task SaveProject(bool choose=false,string? target=null)
    {
        if(busy)return;
        if(target==null && NativeProject && !choose)target=path;
        if(target==null)
        {
            var dialog=new SaveFileDialog{InitialDirectory=Path.GetDirectoryName(path)??assets,FileName=stem+".cgmodel",
                Filter="淬光模型工程|*.cgmodel",AddExtension=true,OverwritePrompt=true};
            if(dialog.ShowDialog(this)!=true)return;
            target=dialog.FileName;
        }
        if(!Path.GetExtension(target).Equals(".cgmodel",StringComparison.OrdinalIgnoreCase))
        {Tell("请选择 .cgmodel 工程。",true);return;}
        var time=string.Equals(path,target,StringComparison.OrdinalIgnoreCase)?savedTime:File.GetLastWriteTimeUtc(target);
        await BlockUi("正在保存工程并回读校验…",async ()=>
        {
            var p=ProjectSnapshot();var history=HistoryFolder;
            await Task.Run(()=>p.Write(target,time,history));
            path=target;stem=Path.GetFileNameWithoutExtension(target);savedTime=File.GetLastWriteTimeUtc(target);
            savedVersion=version;expressionDraft=false;
            RefreshPanel();Tell("工程已保存 · "+target);
            try{Console.WriteLine("saved");Console.Out.Flush();}catch(IOException){}
        });
    }
    void RecoverProject()
    {
        Directory.CreateDirectory(HistoryFolder);
        var dialog=new OpenFileDialog{InitialDirectory=HistoryFolder,Title="恢复历史版本 · 将打开独立副本",Filter="模型工程|*.cgmodel"};
        if(dialog.ShowDialog(this)==true)_=OpenPath(dialog.FileName,recover:true);
    }
}
