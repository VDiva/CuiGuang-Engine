using System.Numerics;
using CuiGuang.Core;
using CuiGuang.PlayKit.Animation;
using SharpGLTF.Schema2;

namespace CuiGuang.StudioBridge.Modeling;

// The input models stay immutable. Both preview and export use the same transfer,
// including for a mesh with a skin but no animations of its own.
internal sealed class RigAsset
{
    public string FileName { get; }
    public ModelRoot Model { get; }
    public ModelRig Rig { get; }
    public ModelInspection.Clip[] Clips { get; }
    public string? Project { get; }
    public int InitialClip { get; }
    public string Name => Path.GetFileNameWithoutExtension(FileName);
    public bool HasMesh => Model.LogicalMeshes.Count!=0;
    readonly DateTime timestamp;

    public RigAsset(string? project,string file)
    {
        FileName=Path.GetFullPath(file);
        if(!string.IsNullOrEmpty(project) && FileName.StartsWith(Path.Combine(Path.GetFullPath(project),"Assets")
            +Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
        {
            Project=Path.GetFullPath(project);
            ProjectDatabase.Inside(Project,FileName);
        }
        timestamp=File.GetLastWriteTimeUtc(FileName);
        if(Path.GetExtension(FileName).Equals(".cganim",StringComparison.OrdinalIgnoreCase))
        {
            var (data,clip)=AnimationPanel.ReadPlayback(FileName);
            Model=ModelRoot.ParseGLB(data);
            InitialClip=clip;
        }
        else Model=ModelInspection.LoadAnimationSource(Project,FileName);
        Clips=ModelInspection.Describe(Model).clips;
        if(Clips.Length>0 && ((uint)InitialClip>=Clips.Length || Clips[InitialClip].duration<=0))
            InitialClip=Math.Max(0,Array.FindIndex(Clips,c=>c.duration>0));
        Rig=ModelRig.Load(Project,FileName,Model);
        CheckUnchanged();
    }

    public void CheckUnchanged()
    {
        if(!File.Exists(FileName) || File.GetLastWriteTimeUtc(FileName)!=timestamp)
            throw new IOException($"「{Path.GetFileName(FileName)}」已更改，请重新打开。");
    }

    public ModelActionPreview.Source? InspectionPose()
    {
        if(!HasMesh || Rig.Bones.Count==0) return null;
        if(Clips.Length>0 && Clips[InitialClip].duration>0)
            return ModelActionPreview.FromModel(Model.DeepClone(),InitialClip);
        // A disposable reference track allows a stationary, unanimated skin
        // to use the exact same renderer as the final transferred clip.
        var copy=Model.DeepClone();
        var node=copy.LogicalNodes[Rig.Bones[0].Id];
        var rotation=node.LocalTransform.GetDecomposed().Rotation;
        copy.CreateAnimation("参考姿势").CreateRotationChannel(node,
            new Dictionary<float,Quaternion> { [0]=rotation,[1]=rotation },true);
        return ModelActionPreview.FromModel(copy,copy.LogicalAnimations.Count-1);
    }

    public byte[] Transfer(RigAsset source,IEnumerable<int> clips,Dictionary<int,int> map,
        bool rootMotion,float scale,string? requestedName=null,bool replaceClips=false,bool alignArms=false)
    {
        CheckUnchanged();
        source.CheckUnchanged();
        Rig.Validate();
        if(Rig.Humanoid)
        {
            if(!source.Rig.Humanoid) throw new InvalidDataException("请在「来源骨架」选择人形并检查骨骼对应关系。");
            source.Rig.Validate();
        }
        if(!HasMesh) throw new InvalidDataException("当前文件仅含动作。请打开要接收动作的模型，再选择本文件作为来源。");
        if(map.Count==0) throw new InvalidDataException("没有匹配的骨骼，请检查骨架类型或手动指定对应骨骼。");
        if(rootMotion && !map.ContainsKey(Rig.Root))
            throw new InvalidDataException("运动根骨骼尚未匹配，请先指定对应的来源骨骼。");
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if(!replaceClips) names.UnionWith(Clips.Select(c=>c.name));
        var selected=new List<(int,string)>();
        foreach(int clip in clips)
        {
            if((uint)clip>=source.Clips.Length) throw new InvalidDataException("请选择来源动作。");
            var stem=string.IsNullOrWhiteSpace(requestedName)?source.Clips[clip].name:requestedName.Trim();
            string name=stem;
            for(int i=2;!names.Add(name);i++) name=stem+"_"+i;
            selected.Add((clip,name));
        }
        var offsets=alignArms && Rig.Humanoid ? ArmOffsets(source,map) : null;
        return ModelRetargeter.TransferMany(Model,source.Model,selected,map,Rig.Root,rootMotion,scale,replaceClips,offsets);
    }

    internal Dictionary<int,Quaternion> ArmOffsets(RigAsset source,Dictionary<int,int> map)
    {
        // Use the actual bind directions, not bone-local X axes. Exporters may
        // roll each bone differently or apply a rotation to the armature root.
        static Vector3 Unit(Vector3 v) => v.LengthSquared()>1e-12f && float.IsFinite(v.LengthSquared())
            ? Vector3.Normalize(v) : throw new InvalidDataException("静止姿势的关节重合，无法校正 T / A 姿势。");
        static Vector3 Joint(RigAsset asset,string role)=>
            asset.Model.LogicalNodes[asset.Rig.Slots[role]].WorldMatrix.Translation;
        static (Vector3 left,Vector3 up,Vector3 front) Basis(RigAsset asset)
        {
            var left=Unit(Joint(asset,"LeftUpperArm")-Joint(asset,"RightUpperArm"));
            var front=Unit(Vector3.Cross(left, Joint(asset,"Head")-Joint(asset,"Hips")));
            return (left,Vector3.Cross(front,left),front);
        }
        var from=Basis(source);
        var to=Basis(this);
        Dictionary<int,Quaternion> result=[];
        foreach(var side in new[]{"Left","Right"})
        {
            string arm=side+"UpperArm",forearm=side+"LowerArm",hand=side+"Hand";
            int Target(string role)
            {
                var id=Rig.Slots[role];
                if(!map.TryGetValue(id,out int src) || src!=source.Rig.Slots[role])
                    throw new InvalidDataException("校正 T / A 姿势需要两侧的上臂、前臂和手一一对应。");
                return id;
            }
            Quaternion Align(string start,string end)
            {
                var a=Unit(Joint(this,end)-Joint(this,start));
                var b=Unit(Joint(source,end)-Joint(source,start));
                var desired=Vector3.Dot(b,from.left)*to.left+Vector3.Dot(b,from.up)*to.up+
                    Vector3.Dot(b,from.front)*to.front;
                // Shortest arc corrects the arm's direction without adding twist.
                var turn=new Quaternion(Vector3.Cross(a,desired),1+Vector3.Dot(a,desired));
                if(turn.LengthSquared()<1e-6f)
                    throw new InvalidDataException("两侧手臂的静止方向相反，请检查左右和父子映射。");
                return Quaternion.Normalize(turn);
            }
            result[Target(arm)]=Align(arm,forearm);
            result[Target(hand)]=result[Target(forearm)]=Align(forearm,hand);
        }
        return result;
    }

    public string SaveModel(string output,byte[] data,int added,out string? warning,bool replaceClips=false)
    {
        warning=null;
        var file=Path.GetFullPath(output);
        if(!Path.GetExtension(file).Equals(".glb",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请使用 GLB 文件名。");
        if(Project!=null) ProjectDatabase.Inside(Path.Combine(Project,"Assets"),file);
        if(File.Exists(file) || Path.Exists(file+".meta"))
            throw new IOException("同名文件或资源标识已存在，请使用新名称。");
        CheckUnchanged();
        var temp=Path.Combine(Path.GetDirectoryName(file)!,".rig-"+Guid.NewGuid().ToString("N")+".glb");
        ModelRoot written;
        try
        {
            using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write)) stream.Write(data);
            written=ModelFiles.ReadSource(temp);
            var actor=ModelLoader.Load(temp,out var report);
            if(report.Animations!=(replaceClips?0:Clips.Length)+added || actor.Meshes.Count==0)
                throw new InvalidDataException("模型回读时网格或动作不完整。");
            CheckUnchanged();
            if(Path.Exists(file+".meta")) throw new IOException("同名资源的元数据已存在。");
            File.Move(temp,file,false);
        }
        finally { File.Delete(temp); }
        try
        {
            var settings=ModelRig.Load(Project,file,written);
            settings.CopyFrom(Rig);
            settings.Save();
        }
        catch(Exception e) when(e is not OutOfMemoryException)
        {
            warning="GLB 已保存，未复制骨架配置。"+e.Message;
        }
        return file;
    }
}
