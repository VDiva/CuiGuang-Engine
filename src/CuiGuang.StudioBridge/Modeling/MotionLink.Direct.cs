using System.Numerics;
using CuiGuang.Core;
using SharpGLTF.Schema2;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial record MotionLink
{
    public static MotionLink Reference(RigAsset target,RigAsset source,int selected,bool all,string label,
        bool rootMotion,float scale,string? controller,bool alignArms,MotionLink? replacing=null,bool plantFeet=false)
    {
        var available=Catalog(source);
        if (!all && (uint)selected>=available.Length) throw new InvalidDataException("请选择来源动作。");
        Take[] takes=all?available:[available[selected]];
        var link=PrepareReference(target,source,takes,all,all?null:label,rootMotion,scale,controller,alignArms,plantFeet);
        var root=target.Project!;
        Directory.CreateDirectory(Folder(root));
        var file=Location(root,link.Output.Id);
        if (replacing!=null && (replacing.Direct==null || replacing.Output.Id!=link.Output.Id ||
            Read(root,file).Generated!=replacing.Generated))
            throw new IOException("目标的动作设置已更改，请重新打开。");
        ProjectDatabase.Write(file,link,replacing!=null);
        return link;
    }

    static MotionLink PrepareReference(RigAsset target,RigAsset source,Take[] takes,bool all,string? label,
        bool rootMotion,float scale,string? controller,bool alignArms,bool plantFeet)
    {
        var root=target.Project;
        if(root==null || source.Project!=root) throw new InvalidDataException("请把来源和目标放入同一项目的 Assets。");
        if(!target.HasMesh || source.Clips.Length==0 || source.FileName==target.FileName)
            throw new InvalidDataException("直接引用需要不同的目标模型和动作来源。");
        if(!source.Rig.IsCurrent() || !target.Rig.IsCurrent()) throw new IOException("模型或骨架配置已更改，请重新打开。");
        target.Rig.Validate();
        if(target.Rig.Humanoid && !source.Rig.Humanoid)
            throw new InvalidDataException("请先将来源骨架设置为人形。");
        if(target.Rig.Humanoid) source.Rig.Validate();
        var map=target.Rig.Match(source.Rig,rootMotion);
        var db=ProjectDatabase.Open(root);
        var to=Asset.From(db,target.FileName);
        var from=Asset.From(db,source.FileName);
        var state=controller==null?null:Asset.From(db,controller);
        var available=Catalog(source);
        if(state!=null)
        {
            if(!all) throw new InvalidDataException("共用控制器需要「引用全部」。");
            takes=SharedOrder(db,from,state,available);
        }
        if(!all && string.IsNullOrWhiteSpace(label)) throw new InvalidDataException("请填写新动作名。");
        // FBX conversion is performed once per source, shared by all characters.
        // GLB and extracted .cganim sources are used without producing a copy.
        Asset Runtime(Asset input)
        {
            var asset=db.Find(input.Id)!;
            if(asset.Extension==".cganim") return input;
            var file=ModelImports.Publish(db,asset);
            return file.Id==asset.Id?input:Asset.From(db,file.Path);
        }
        var sourceFile=Runtime(from);
        var targetFile=Runtime(to);
        static Dictionary<int,string> Keys(ModelRoot model)
        {
            var nodes=(model.DefaultScene??model.LogicalScenes.FirstOrDefault()) is { } scene
                ?Node.Flatten(scene).ToArray()
                :model.LogicalNodes.Where(n=>n.VisualParent==null).SelectMany(n=>Node.Flatten(n)).ToArray();
            var ids=MotionLibrary.NodeIds(nodes);
            return nodes.Select((n,i)=>(n.LogicalIndex,ids[i])).ToDictionary(p=>p.LogicalIndex,p=>p.Item2);
        }
        var input=Keys(source.Model);
        var output=Keys(target.Model);
        var offsets=alignArms && target.Rig.Humanoid?target.ArmOffsets(source,map):[];
        var joints=map.Where(p=>input.ContainsKey(p.Value) && output.ContainsKey(p.Key)).Select(p=>
        {
            var q=offsets.GetValueOrDefault(p.Key,Quaternion.Identity);
            return new MotionLibrary.Joint(output[p.Key],input[p.Value],q.X,q.Y,q.Z,q.W);
        }).ToArray();
        var names=MotionLibrary.Catalog(source.Model.LogicalAnimations.Select(c=>c.Name??"Clip"));
        var clips=Select(takes,available).Select(i=>new MotionLibrary.Take(names[i].Name,names[i].Occurrence,
            label??source.Clips[i].name)).ToArray();
        FootPlant Foot(string side)
        {
            var rig=target.Rig;
            if (!rig.Humanoid || rig.LegLength<=0) throw new InvalidDataException("贴地需要完整的人形双腿映射。");
            var ankle=target.Model.LogicalNodes[rig.Slots[side+"Foot"]];
            float length=rig.LegLength;
            var depth=rig.Slots.TryGetValue(side+"Toes",out int toe)
                ?ankle.WorldMatrix.Translation.Y-target.Model.LogicalNodes[toe].WorldMatrix.Translation.Y
                :length*.065f;
            return new(ankle.Name,Math.Clamp(depth,length*.025f,length*.16f),length*.16f);
        }
        var library=new MotionLibrary(sourceFile.Id,clips,joints,output.GetValueOrDefault(target.Rig.Root,""),
            rootMotion,scale,target.Model.LogicalSkins.Count==0,all,plantFeet?[Foot("Left"),Foot("Right")]:null);
        var inputs=Digest(Dependencies(root,target.FileName).Concat(Dependencies(root,source.FileName)));
        var link=new MotionLink(1,to,from,to,state,takes,all,label,rootMotion,scale,inputs,
            Guid.NewGuid().ToString("N"),BoneNames(target,source,map),alignArms,library,sourceFile,targetFile);
        var animator=link.ResolveReference(root);
        link.Bind(root,animator);
        target.CheckUnchanged();
        source.CheckUnchanged();
        return link;
    }

    AnimatorComponent ResolveReference(string root)
    {
        var anim=new AnimatorComponent {Data=MotionLibrary.Read(TargetFile!.Resolve(root))};
        anim.UseMotionLibrary(Direct!,MotionLibrary.Read(SourceFile!.Resolve(root)));
        return anim;
    }

    public void AttachReference(string root,GameObject owner)
    {
        var animator=owner.GetComponent<AnimatorComponent>();
        if(animator==null) owner.Add(ResolveReference(root));
        else animator.UseMotionLibrary(Direct!,MotionLibrary.Read(SourceFile!.Resolve(root)));
    }
}
