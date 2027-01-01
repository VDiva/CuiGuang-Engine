using System.Numerics;
using System.Text.Json.Nodes;
using CuiGuang.Core;
using CuiGuang.PlayKit.Animation;
using CuiGuang.Rendering;
using SharpGLTF.Schema2;

namespace CuiGuang.StudioBridge.Modeling;

internal static partial class ModelInspectorWorker
{
    static void CheckPreviewRecovery(string root, string source)
    {
        // Simulate a DXGI failure during graph compilation without resetting a real device.
        SharpGen.Runtime.Result failure = Vortice.DXGI.ResultCode.InvalidCall;
        var device = new Renderer(forceSoftware: true) { Pipeline = new(new(), _ => failure.CheckError()) };
        using var preview = new ModelPosePreview(device);
        try
        {
            preview.Render(root, source, 1, 0, 0);
            throw new InvalidOperationException("预览不应吞掉普通渲染错误。");
        }
        catch (SharpGen.Runtime.SharpGenException ex) when (ex.ResultCode == failure && !device.DeviceLost) { }

        failure = Vortice.DXGI.ResultCode.DeviceReset;
        var first = preview.Render(root, source, 1, 0, 0).ToArray();
        if (!device.DeviceLost || preview.Stats?.software != true || preview.Stats.recoveredFrom != failure.Code ||
            first.Length != 320 * 180 * 4 || first.SequenceEqual(preview.Render(root, source, 1, 0, 1)) ||
            preview.Stats is not { software: true, recoveredFrom: null })
            throw new InvalidOperationException("设备重置后没有恢复当前帧和后续动作预览。");
    }

    public static void Check()
    {
        var temp = Directory.CreateTempSubdirectory("CuiGuang-TrimCheck-");
        try
        {
            var project = ProjectDatabase.Create(Path.Combine(temp.FullName, "动作测试"));
            string root = project.Root, source = Path.Combine(project.AssetRoot, "测试.glb");
            var doc = new ModelDocument { Fps = 30 };
            doc.AddPrimitive("cube", default);
            doc.AddBone(-1, Vector3.Zero, Vector3.UnitY);
            doc.SetKey(0, [Quaternion.Identity]);
            doc.SetKey(30, [Quaternion.CreateFromAxisAngle(Vector3.UnitY, .9f)]);
            var model = ModelFiles.BuildGlb(doc);
            model.LogicalAnimations[0].Extras = new JsonObject { ["cuiguangFps"] = 60 };
            model.SaveGLB(source);
            var before = File.ReadAllBytes(source);
            string stamp = Stamp(source);
            using var preview = new ModelPosePreview();
            var first = preview.Render(root, source, 1, 0, 0).ToArray();
            if (first.Length != 320 * 180 * 4 || first.SequenceEqual(preview.Render(root, source, 1, 0, 1)))
                throw new InvalidOperationException("动作预览没有更新。");
            CheckPreviewRecovery(root, source);

            string motion = Save(root, source, stamp, 0, .2f, .7f, "测试片段", false);
            var (data, index) = AnimationPanel.ReadPlayback(motion);
            if (index != 0 || ModelRoot.ParseGLB(data).LogicalAnimations is not [{ Name: "测试片段", Duration: .5f }])
                throw new InvalidOperationException("角色动画无法重读。");
            var glb = Save(root, source, stamp, 0, .2f, .7f, "测试片段", true);
            if (ModelInspection.Read(root, glb).clips is not [{ name: "测试片段", duration: .5f, fps: 60 }])
                throw new InvalidOperationException("单动作模型无法按原动作帧率重读。");
            var document = new StudioDocument();
            document.Open(project.ProjectFile);
            var indexed = Save(root, source, stamp, 0, .2f, .7f, "新片段", false);
            document.IndexModelClip(root, indexed);
            if (ResourceFiles.ReadId(indexed) == null || document.Dirty) throw new InvalidOperationException("新片段没有独立索引。");
            project.Refresh();
            if (project.At(motion) == null || project.At(glb) == null) throw new InvalidOperationException("片段未编入项目。");
            CheckImports(project, source, preview);
            CheckNativeImports(project, preview);

            var face = new ModelDocument();
            face.AddPrimitive("cube", default);
            var expressions = new ModelExpressions(face);
            face.Vertices[0] += Vector3.UnitY * .2f;
            expressions.Store(face, "眨眼", .5f);
            string shapeFile = Path.Combine(project.AssetRoot, "表情.glb");
            File.WriteAllBytes(shapeFile, expressions.Export(face));
            if (ModelInspection.Read(root, shapeFile).shapes is not [{ name: "眨眼", meshes: [0] }])
                throw new InvalidOperationException("模型子资源缺少表情名称或关联网格。");
            var unnamed = ModelRoot.Load(shapeFile);
            unnamed.LogicalMeshes[0].Extras = null;
            if (ModelInspection.Describe(unnamed).shapes is not [{ name: "Shape 1" }])
                throw new InvalidOperationException("无名称表情应使用与运行时相同的编号。");

            void Reject(string name, string version)
            {
                try { Save(root, source, version, 0, 0, 1, name, true); }
                catch (Exception e) when (e is IOException or ArgumentException or InvalidDataException) { return; }
                throw new InvalidOperationException("应拒绝写入 " + name);
            }
            File.WriteAllText(Path.Combine(project.AssetRoot, "保留.glb.meta"), "reserved");
            Reject("测试", stamp);
            Reject("保留", stamp);
            Reject("NUL", stamp);
            Reject("../目录外", stamp);
            Reject("旧版本", "outdated");
            if (!File.ReadAllBytes(source).SequenceEqual(before)) throw new InvalidOperationException("源模型被改动。");
            Console.WriteLine("Model inspector, preview, FBX/GLB/cgmodel import, variants, budgets, animation assets, sockets, part materials, LOD and reimport checks passed.");
        }
        finally { temp.Delete(true); }
    }
}
