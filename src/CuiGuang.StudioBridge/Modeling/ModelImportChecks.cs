using System.Numerics;
using System.Text.Json;
using CuiGuang.Core;
using SharpGLTF.Schema2;

namespace CuiGuang.StudioBridge.Modeling;

internal static partial class ModelInspectorWorker
{
    static void CheckImports(ProjectDatabase project, string source, ModelPosePreview preview)
    {
        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
        string root = project.Root;
        var options = new ModelImports.Settings(.1f, 1, 2, true, true, true, 2);
        ModelImports.Save(root,source,options);
        Require(ModelImports.Read(root,source) == options, "模型导入设置未保存。");
        ModelImports.SavePreset(root,source,options);
        Require(ModelImports.Preset(root) == options, "项目模型预设未保存。");
        try { ModelImports.Save(root,source,new(),new()); throw new InvalidOperationException("不应覆盖其他窗口的新导入设置。"); }
        catch (IOException) { }
        var issues = new List<string>();
        var invalid = Path.Combine(project.AssetRoot,"零面积.obj");
        File.WriteAllText(invalid,"v 0 0 0\nv 1 0 0\nv 2 0 0\nf 1 2 3\n");
        ModelInspection.Read(root,invalid,issues:issues);
        Require(issues.Any(msg => msg.Contains("退化面")), "没有报告退化三角面。");
        var large = World.Primitive("立方体");
        var template = large.Meshes[0];
        large.Meshes[0] = new CuiGuang.Core.Mesh(template.Vertices,
            Enumerable.Repeat(template.Indices,1000).SelectMany(t=>t).ToArray(),template.Material);
        ModelImports.Configure(large,new());
        Require(large.Get<LodGroupComponent>() is { VirtualGeometry:true, CullDistance:0 }, "大型静态网格未自动启用 LOD。");
        var path = ModelImports.Runtime(root,source,options);
        var processed = ModelRoot.Load(path);
        var part = processed.LogicalMeshes[0].Primitives[0];
        Require(part.IndexAccessor.Encoding == EncodingType.UNSIGNED_SHORT &&
            part.GetVertexAccessor("TANGENT") != null && processed.LogicalAnimations.Count == 1 &&
            processed.LogicalSkins.Count == 1, "生成切线、压缩索引或保留动画失败。");
        var scene = new StudioDocument();
        scene.Open(project.ProjectFile);
        var camera = new FlyCamera();
        void Change(string op, object args) => scene.Change(op, JsonSerializer.SerializeToElement(args), camera);
        Change("import", new { path = source });
        var target = scene.Object;
        Require(target.Get<LodGroupComponent>() is { VirtualGeometry:false, MediumDistance:>0 } lod &&
            lod.FarDistance > lod.MediumDistance, "角色距离 LOD 未绑定。");
        Require(target.Scale == new Vector3(.1f) && target.Rotation == new Vector3(-90,0,0) &&
            target.GetComponent<ColliderComponent>() is { Shape:CollisionShape.Sphere, Size.X: > 0 },
            "导入比例、坐标轴或碰撞体错误。");
        var owner = scene.Selected;
        void Drop(string kind) => Change("modelPart", new { path = source, id = owner, part = new ModelPart(kind,0,Stamp(source)) });
        Drop("clip");
        Require(scene.Object.GetComponent<AnimatorComponent>() is { Clip:0 }, "无法选择嵌入动作。");
        Drop("material");
        Require(scene.Object.MaterialSlots.Count == scene.Object.Meshes.Count, "未应用模型材质。");
        Drop("bone");
        Require(scene.Object.Parent == target && scene.Object.Get<BoneAttachmentComponent>() != null, "未创建骨骼挂点。");
        int markerId = scene.Selected;
        var sceneFile = Path.Combine(project.AssetRoot,"挂点测试.cgs");
        SceneFile.Save(scene.Scene,sceneFile);
        var restored = SceneFile.Load(sceneFile,root);
        var socket = restored.Objects[markerId];
        Require(socket.Get<BoneAttachmentComponent>() != null && socket.Parent == restored.Objects[owner],
            "场景重载丢失挂点。");
        var tool = new GameObject("道具") { Position = Vector3.UnitX };
        restored.AddObject(tool);
        Require(restored.Reparent(tool,socket,false),"道具挂接失败。");
        var animator = restored.Objects[owner].Get<AnimatorComponent>()!;
        animator.Start(restored.Objects[owner]);
        animator.Update(restored.Objects[owner],0);
        var firstPose = tool.WorldPosition;
        animator.Update(restored.Objects[owner],.5f);
        Require(Vector3.Distance(firstPose,tool.WorldPosition) > .001f, "道具未跟随挂点动画。");
        // A broken reimport must not replace the working GLB on disk before
        // the scene has had a chance to validate its child attachment.
        var other = Path.Combine(project.AssetRoot,"挂点保护.glb");
        File.Copy(source,other);
        ModelImports.Save(root,other,options);
        var guarded = new StudioDocument();
        guarded.Open(project.ProjectFile);
        guarded.Change("import",JsonSerializer.SerializeToElement(new { path = other }),camera);
        guarded.Change("modelPart",JsonSerializer.SerializeToElement(new {
            path = other, id = guarded.Selected, part = new ModelPart("bone",0,Stamp(other))
        }),camera);
        project.Refresh();
        var protectedPath = ModelImports.Published(project,project.At(other)!)!.Path;
        string protectedHash = ProjectFbx.Digest(protectedPath);
        var renamed = ModelRoot.Load(other);
        renamed.LogicalSkins[0].Joints.First().Name = "不匹配的骨骼";
        renamed.SaveGLB(other);
        try
        {
            guarded.RefreshLinkedAssets([other],true);
            throw new InvalidOperationException("不应删除已被挂点使用的骨骼。");
        }
        catch (InvalidDataException ex) when (ex.Message.Contains("挂点")) { }
        Require(ProjectFbx.Digest(protectedPath) == protectedHash && guarded.Object.Get<BoneAttachmentComponent>() != null,
            "挂点检查未保护之前的场景或运行时副本。");
        var slab = World.Primitive("立方体");
        var originalSlot = slab.MaterialSlots[0] = new() { Roughness = .21f };
        slab.Meshes.Add(new CuiGuang.Core.Mesh(template.Vertices.Select(v=>v with { Position=v.Position+3*Vector3.UnitX }).ToArray(),
            template.Indices,template.Material));
        var pick = new CuiGuang.Core.Scene();
        pick.AddObject(slab);
        var brush = new AssetPlacement(pick,project.At(source),part:new ModelPart("material",0,Stamp(source)));
        brush.Move(new FlyCamera { Position = new Vector3(3,0,4) },.5f,.5f,1,0,false);
        Require(brush.MaterialTarget == slab && brush.MaterialMesh == 1, "射线未命中第二个部位。");
        brush.Part!.Apply(root,project.At(source)!,pick,slab,brush.MaterialMesh);
        Require(slab.MaterialSlots[0] == originalSlot && slab.MaterialSlots.ContainsKey(1), "拖放材质覆盖了其他部位。");
        Drop("mesh");
        Require(scene.Object.Parent == target && scene.Object.Meshes.Count != 0 && scene.Object.AssetId == "" &&
            scene.Object.GetComponent<AnimatorComponent>() == null, "独立网格仍链接动画。");
        var clipPlacement = scene.PreviewPlacement(source, part:new ModelPart("clip",0,Stamp(source)));
        Require(clipPlacement.Root?.GetComponent<AnimatorComponent>() is { Clip:0 }, "拖入片段时没有预览模型。");
        string materials = ModelPart.Extract(root,source,false);
        Require(MaterialAsset.Load(Directory.GetFiles(materials,"*.cgmat").First()).Slots.ContainsKey(0),
            "提取的材质无法重读。");
        var image = processed.CreateImage("测试");
        image.Content = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAADsMAAA7DAcdvqGQAAAANSURBVBhXY2ho+P8fAAaCAv+ce/dzAAAAAElFTkSuQmCC");
        var textured = Path.Combine(project.AssetRoot, "纹理测试.glb");
        processed.SaveGLB(textured);
        Require(ModelInspection.Read(root,textured).cost is { textureBytes:4, largest:1, unknownImages:0 },
            "没有从 PNG 图像头读取纹理预算。");
        string textures = ModelPart.Extract(root,textured,true);
        Require(File.ReadAllBytes(Directory.GetFiles(textures,"*.png").Single()).AsSpan().SequenceEqual(
            image.Content.Content.Span), "贴图提取改变了原始像素数据。");
        string fbx = ProjectFbx.Create(project, project.AssetRoot, "FBX 导入");
        var cached = ModelImports.Fbx(root,fbx);
        var stamp = Stamp(cached);
        Require(cached == ModelImports.Fbx(root,fbx) && Stamp(cached) == stamp, "重复读取未使用转换缓存。");
        File.WriteAllText(cached, "invalid");
        Require(ModelRoot.Load(ModelImports.Fbx(root,fbx)).LogicalMeshes.Count > 0, "无法重建损坏的缓存。");
        var first = preview.Render(root,fbx,100,-1,0).ToArray();
        var next = preview.Render(root,fbx,100,-1,0,new(75,20,2,1));
        Require(!first.SequenceEqual(next), "模型旋转、缩放和灯光未生效。");
        var placement = scene.PreviewPlacement(fbx);
        Require(placement.Root?.Meshes.Count > 0 && ModelImports.Published(project,project.At(fbx)!) == null,
            "拖放悬停不应创建运行时资源。");
        scene.Place(placement,camera);
        project.Refresh();
        var runtime = ModelImports.Published(project,project.At(fbx)!);
        Require(runtime is { IsModel:true } && runtime.Id == scene.Object.AssetId && runtime.Path != fbx,
            "FBX 未链接运行时模型。");
        var prepared = PreparedModel.Read(root,project.At(fbx)!,null,CancellationToken.None).GetAwaiter().GetResult();
        scene.PlacePrepared("import",JsonSerializer.SerializeToElement(new { path = fbx }),camera,prepared);
        Require(scene.Object.AssetId == runtime!.Id, "重复导入产生了多份副本。");
        Require(scene.RefreshLinkedAssets([fbx],true).Length == 2, "FBX 重导没有刷新所有实例。");
        File.WriteAllText(runtime.Path,"用户编辑");
        try { ModelImports.Save(root,fbx,new(scale:2)); throw new InvalidOperationException("不应接受已被修改的导入副本。"); }
        catch (IOException) { }
        Require(ModelImports.Read(root,fbx).scale == 1, "导入设置保护失败。");
        try { ModelImports.Publish(project,project.At(fbx)!); throw new InvalidOperationException("未拒绝覆盖用户修改。"); }
        catch (IOException) { }
        Require(File.ReadAllText(runtime.Path) == "用户编辑", "重导覆盖了修改。");
    }
}
