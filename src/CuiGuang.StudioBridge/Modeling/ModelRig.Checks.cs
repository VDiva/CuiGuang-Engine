using System.Numerics;
using CuiGuang.Core;
using SharpGLTF.Schema2;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelRig
{
    public static void Check()
    {
        static void Require(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException("骨骼映射自检失败 · " + message);
        }
        static void Reject(Action action)
        {
            try { action(); }
            catch (Exception e) when (e is InvalidDataException or IOException) { return; }
            throw new InvalidOperationException("接受了无效的骨骼配置。");
        }
        // Deliberately use an animation-only source and a rigid hierarchy. The
        // armature names, prefixes and node ordering differ between exporters.
        static ModelRoot Human(int style)
        {
            var model = ModelRoot.CreateModel();
            var parent = model.UseScene(0).CreateNode(style == 2 ? "Bip001" : "root");
            Node Add(Node node, float y, params string[] names)
            {
                var child = node.CreateNode(names[style]);
                child.LocalMatrix = Matrix4x4.CreateTranslation(0, y, 0);
                return child;
            }
            var hips = Add(parent, 1, "mixamorig:Hips", "pelvis", "Bip001 Pelvis", "骨盆");
            var spine = Add(hips, .5f, "mixamorig:Spine", "spine_01", "Bip001 Spine", "脊柱");
            Add(spine, .5f, "mixamorig:Head", "head", "Bip001 Head", "头部");
            foreach (bool left in new[] { style != 1, style == 1 })
            {
                var mix = "mixamorig:" + (left ? "Left" : "Right");
                var ue = left ? "_l" : "_r";
                var bip = left ? "Bip001 L " : "Bip001 R ";
                var cn = left ? "左" : "右";
                var arm = Add(spine, 0, mix + "Arm", "upperarm" + ue, bip + "UpperArm", cn + "肩");
                var forearm = Add(arm, 0, mix + "ForeArm", "lowerarm" + ue, bip + "Forearm", cn + "肘");
                Add(forearm, 0, mix + "Hand", "hand" + ue, bip + "Hand", cn + "手");
                var leg = Add(hips, 0, mix + "UpLeg", "thigh" + ue, bip + "Thigh", cn + "髋");
                var knee = Add(leg, -.5f, mix + "Leg", "calf" + ue, bip + "Calf", cn + "膝");
                Add(knee, -.5f, mix + "Foot", "foot" + ue, bip + "Foot", cn + "足");
            }
            if (style == 0) model.CreateAnimation("走").CreateTranslationChannel(hips,
                new Dictionary<float, Vector3> { [0] = Vector3.UnitY, [1] = Vector3.One }, true);
            return model;
        }
        static ModelRoot Rigid(params string[] names)
        {
            var model = ModelRoot.CreateModel();
            foreach (string name in names) model.UseScene(0).CreateNode(name);
            return model;
        }
        var temp = Directory.CreateTempSubdirectory("CuiGuang-RigCheck-");
        try
        {
            var project = ProjectDatabase.Create(Path.Combine(temp.FullName, "项目"));
            string root = project.Root, file = Path.Combine(project.AssetRoot, "人形.glb");
            var human = Human(0);
            human.SaveGLB(file);
            var original = File.ReadAllBytes(file);
            var source = Load(root, file, human);
            Require(source.Humanoid && source.Height == 2 && source.Root == source.Slots["Hips"], "纯动作的根位移与身高");
            var vrm=Human(0);
            foreach(var bone in vrm.LogicalNodes)
                if (bone.Name is { } name && name.StartsWith("mixamorig:",StringComparison.Ordinal))
                    bone.Name=name.StartsWith("mixamorig:Left",StringComparison.Ordinal) ?
                        name.Replace("mixamorig:Left","J_Bip_L_") :
                        name.StartsWith("mixamorig:Right",StringComparison.Ordinal) ?
                        name.Replace("mixamorig:Right","J_Bip_R_") : name.Replace("mixamorig:","J_Bip_C_");
            var vrmRig=Load(root,file,vrm);
            Require(vrmRig.Humanoid && vrmRig.Match(source).Count==15,"VRM 中心与左右肢体识别");
            for (int i = 1; i <= 3; i++)
            {
                var target = Load(root, file, Human(i));
                target.Validate();
                var map = target.Match(source);
                Require(target.Humanoid && Roles.Where(Required).All(role => map[target.Slots[role]] == source.Slots[role]),
                    "跨骨架左右肢体对应关系");
                Require(!map.ContainsKey(target.Root), "独立运动根不覆盖骨盆");
            }
            var skin = Human(1);
            skin.CreateSkin().BindJoints(Matrix4x4.Identity, skin.LogicalNodes.Skip(1).ToArray());
            skin.UseScene(0).CreateNode("Mesh");
            var bound = Load(root, file, skin);
            Require(bound.Humanoid && bound.Bones.Count == 16, "蒙皮关节及祖先");
            var rigid = Human(3);
            var neck = rigid.LogicalNodes.Single(n => n.Name == "头部");
            neck.Name = "颈部";
            Require(!Load(root, file, rigid).Humanoid, "缺少头部不可假定人形");
            neck.CreateNode().Mesh = rigid.CreateMesh();
            var combined = Load(root, file, rigid);
            Require(combined.Humanoid && combined.Slots["Head"] == neck.LogicalIndex, "共用头颈控制节点的刚体角色");
            Require(Load(root, file, Rigid("Mesh")).Bones.Count == 0, "单网格无骨架");
            source.Slots["Head"] = source.Slots["Spine"];
            Reject(source.Validate);
            source.Slots.Remove("Head");
            Reject(source.Validate);
            source.Detect();
            (source.Slots["LeftFoot"], source.Slots["RightFoot"]) = (source.Slots["RightFoot"], source.Slots["LeftFoot"]);
            Reject(source.Validate);
            source.Detect();
            source.Root = 0;
            source.Save();
            Require(!File.Exists(file + ".meta"), "不创建模型元数据");
            project.Refresh();
            var meta = File.ReadAllBytes(file + ".meta");
            var copy = Load(root, file, ModelRoot.Load(file));
            Require(copy.Configured && copy.Root == 0, "首次索引后读取相对路径配置");
            copy.Humanoid = false;
            copy.Aliases[copy.Slots["Head"]] = "R:Eye";
            copy.Save();
            copy.Detect();
            copy.CopyFrom(Load(root, file, human));
            Require(copy.Configured && copy.Aliases.Count == 1, "还原已保存的设置");
            Require(original.SequenceEqual(File.ReadAllBytes(file)) && meta.SequenceEqual(File.ReadAllBytes(file + ".meta")),
                "设置不改动模型和元数据");
            var moved = project.Move(project.At(file)!, project.AssetRoot, "改名.glb").Path;
            copy = Load(root, moved, human);
            Require(copy.Configured && !copy.Humanoid && copy.Aliases[copy.Slots["Head"]] == "R:Eye", "按标识重载通用覆盖");
            var output = Path.Combine(project.AssetRoot, "另存.glb");
            File.Copy(moved, output);
            var saved = Load(root, output, human);
            saved.CopyFrom(copy);
            saved.Save();
            Require(Load(root, output, human).Aliases.Count == 1, "复制配置到新模型");
            Require(!Load(root, moved, Human(1)).Configured, "拒绝过期骨架映射");
            File.AppendAllText(moved, "changed");
            Reject(copy.Save);

            var a = Load(root, file, Rigid("A:Door", "A:Handle", "A:Wheel", "Rotor", "Aux"));
            var b = Load(root, file, Rigid("B:handle", "B:door", "B:Wheel", "Rotor", "Rotor"));
            Require(a.Match(b).Count == 3 && a.Match(b)[0] == 1, "命名空间与重名过滤");
            a.Aliases[0] = "";
            a.Aliases[1] = "missing";
            a.Aliases[4] = "B:Wheel";
            Require(a.Match(b).Count == 1 && a.Match(b)[4] == 2, "手动指定、禁用和失效来源不自动回退");
            a.Aliases[1] = "B:wheel";
            Require(a.Match(b).Count == 0, "重复覆盖不自动转用");
            Reject(a.Validate);
            a.Detect();
            Require(a.Aliases.Count == 0 && a.Match(b).Count == 3, "重新识别重置手动覆盖");
        }
        finally { temp.Delete(true); }
    }
}
