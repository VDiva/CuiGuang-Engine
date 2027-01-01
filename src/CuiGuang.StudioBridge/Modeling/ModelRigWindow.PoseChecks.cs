using System.Numerics;
using CuiGuang.Core;
using SharpGLTF.Schema2;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelRigWindow
{
    static void CheckArmAlignment(ProjectDatabase db)
    {
        static void LowerArms(ModelDocument doc)
        {
            // Rotate the actual rest geometry and joints. The local bind
            // quaternions stay identical on purpose: a rotation-only heuristic
            // would incorrectly consider these two skeletons equivalent.
            foreach (var (arm, sign) in new[] { (3,-1), (9,1) })
            {
                var pivot = doc.Bones[arm].Head;
                var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, sign * .68f);
                Vector3 Lower(Vector3 p) => pivot + Vector3.Transform(p-pivot, turn);
                for (int id=arm; id<=arm+2; id++)
                {
                    var bone=doc.Bones[id];
                    doc.Bones[id]=bone with {Head=Lower(bone.Head),Tail=Lower(bone.Tail)};
                }
                for (int i=0; i<doc.Vertices.Count; i++)
                    if (doc.Weights[i].Joint0 >= arm && doc.Weights[i].Joint0 <= arm+2)
                        doc.Vertices[i]=Lower(doc.Vertices[i]);
            }
        }

        string Asset(string name)=>Path.Combine(db.AssetRoot,name+".glb");
        foreach (bool sourceA in new[]{false,true})
        {
            var source=Character(true);
            var target=Character(false);
            LowerArms(sourceA?source:target);
            source.ActiveClip=0;
            var pose=source.SamplePose(24);
            pose.Translations[0]=new Vector3(.3f,0,.4f);
            source.SetPose(24,pose);
            var sourcePath=Asset(sourceA?"来源A":"来源T");
            var targetPath=Asset(sourceA?"目标T":"目标A");
            ModelFiles.Save(source,sourcePath);
            ModelFiles.Save(target,targetPath);
            db.Refresh();
            var from=new RigAsset(db.Root,sourcePath);
            var to=new RigAsset(db.Root,targetPath);
            var map=to.Rig.Match(from.Rig,true);
            ModelRoot Bake(bool correct)=>ModelRoot.ParseGLB(to.Transfer(from,[0],map,true,1,"挥手",alignArms:correct));
            var normal=Bake(false);
            var aligned=Bake(true);
            static Vector3 Position(ModelRoot model,int index,float time)=>
                model.LogicalNodes[index].GetWorldMatrix(model.LogicalAnimations[0],time).Translation;
            static Vector3 Direction(ModelRoot model,int start,int end,float time)=>
                Vector3.Normalize(Position(model,end,time)-Position(model,start,time));
            foreach(string side in new[]{"Left","Right"})
            {
                int upper=to.Rig.Slots[side+"UpperArm"],lower=to.Rig.Slots[side+"LowerArm"],hand=to.Rig.Slots[side+"Hand"];
                if(Vector3.Distance(Direction(normal,upper,lower,0), Direction(from.Model,map[upper],map[lower],0))<.45f)
                    throw new InvalidDataException("未启用校正时，应保留目标模型原有的手臂角度。");
                foreach(var (start,end) in new[]{(upper,lower),(lower,hand)})
                    foreach(float t in new[]{0f,.25f,.5f,1f})
                    {
                        var expected=Direction(from.Model,map[start],map[end],t);
                        if(Vector3.Distance(expected,Direction(aligned,start,end,t))>1e-4f)
                            throw new InvalidDataException($"手臂校正失败 · {side} {start} {end} {t}");
                    }
            }
            if(Vector3.Distance(Position(normal,to.Rig.Root,1),Position(aligned,to.Rig.Root,1))>1e-4f ||
                Vector3.Distance(Position(aligned,to.Rig.Root,0),Position(aligned,to.Rig.Root,1))<.45f)
                throw new InvalidDataException("手臂校正改变了根位移。");
            string output=Asset(sourceA?"A转T":"T转A");
            MotionLink.Create(to,from,0,false,"挥手",true,1,null,output,true);
            var link=MotionLink.ForModel(db.Root,output)!;
            source.Clips[0].Fps=12;
            File.WriteAllBytes(sourcePath,ModelFiles.BuildGlb(source).WriteGLB().ToArray());
            int elbow=to.Rig.Slots["LeftLowerArm"],wrist=to.Rig.Slots["LeftHand"];
            if(!link.AlignArms || !link.Refresh(db.Root) ||
                Vector3.Distance(Direction(aligned,elbow,wrist,.5f),Direction(ModelFiles.ReadSource(output),elbow,wrist,1))>1e-4f)
                throw new InvalidDataException("共享动作更新丢失了校正姿势。");
            MotionLink.ForModel(db.Root,output)!.Disconnect(db.Root);
            Console.WriteLine("PASS "+(sourceA?"A → T":"T → A")+" 双臂静止方向、动态旋转、根位移与链接同步");
        }
    }
}
