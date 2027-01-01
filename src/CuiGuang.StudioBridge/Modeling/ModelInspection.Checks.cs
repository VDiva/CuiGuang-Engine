using System.Numerics;
using System.Text.Json.Nodes;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge.Modeling;

internal static partial class ModelInspection
{
    public static void Check()
    {
        static void Require(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException("模型详情自检失败 · " + message);
        }

        var temp = Directory.CreateTempSubdirectory("CuiGuang-InspectCheck-");
        try
        {
            var project = ProjectDatabase.Create(Path.Combine(temp.FullName, "Project"));
            string root = project.Root, assets = project.AssetRoot;
            var doc = new ModelDocument { Fps = 48 };
            doc.AddPrimitive("cube", default);
            doc.AddBone(-1, Vector3.Zero, Vector3.UnitY);
            doc.SetKey(0, [Quaternion.Identity]);
            doc.SetKey(24, [Quaternion.CreateFromAxisAngle(Vector3.UnitY, .4f)]);
            var model = ModelFiles.BuildGlb(doc);
            model.LogicalMeshes[0].Name = "方块";
            model.CreateAnimation("Action").CreateRotationChannel(model.LogicalSkins[0].Joints[0],
                new Dictionary<float, Quaternion> { [0] = Quaternion.Identity, [2] = Quaternion.Identity }, true);
            model.LogicalAnimations[0].Extras = null;
            model.LogicalAnimations[1].Extras = new JsonObject { ["cuiguangFps"] = 60 };
            string glb = Path.Combine(assets, "重名动作.glb");
            model.SaveGLB(glb);
            var details = Read(root, glb);
            Require(details.meshes is ["方块"] && details.vertices == doc.Vertices.Count &&
                details.triangles == doc.FaceCount && details.materials is ["默认材质"], "网格与材质");
            Require(details.skins == 1 && details.bones is ["Bone.001"] && details.fps == 48, "骨架和帧率");
            Require(details.clips is [{ name: "Action", duration: .5f, channels: 1, fps: 48 },
                { name: "Action", duration: 2, channels: 1, fps: 60 }], "保留重名动作的原始索引和独立帧率");
            Require(LoadAnimationSource(root, glb).LogicalAnimations.Count == 2, "裁剪源包含所有动作");

            model.Extras = null;
            model.LogicalAnimations[1].Name = null;
            model.LogicalAnimations[1].Extras = new JsonObject { ["cuiguangFps"] = 0 };
            string gltf = Path.Combine(assets, "外部缓冲.gltf");
            model.SaveGLTF(gltf);
            var dependencies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Require(Read(root, gltf, dependencies) is { fps: 30, clips: [{ fps: 30 }, { name: "Clip 2", fps: 30 }] },
                "外部缓冲、无名动作与帧率回退");
            Require(dependencies.Any(p => Path.GetExtension(p) == ".bin" && File.Exists(p)), "记录外部缓冲路径");

            string obj = Path.Combine(assets, "静态.obj");
            ModelFiles.Save(doc, obj);
            Require(Read(root, obj) is { clips.Length: 0, bones.Length: 0, triangles: 12 }, "静态模型");
            try { Read(root, Path.Combine(temp.FullName, "outside.glb")); throw new InvalidOperationException("越界读取"); }
            catch (IOException e) when (e is not FileNotFoundException) { }

            string fbx = ProjectFbx.Create(project, assets, "立方体");
            Require(Read(root, fbx) is { clips.Length: 0, triangles: 12 }, "内置 FBX 模板");
            File.WriteAllText(fbx, "workbench fixture");
            string cache = ProjectFbx.CachePath(root, fbx) ?? throw new InvalidOperationException("缺少缓存路径");
            ModelFiles.CacheFbx(doc, cache, ProjectFbx.Digest(fbx));
            Require(Read(root, fbx) is { clips: [{ duration: .5f }], fps: 48 }, "工作台 FBX 动作");
        }
        finally { temp.Delete(true); }
    }
}
