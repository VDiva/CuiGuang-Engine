using System.Numerics;
using System.Text.Json.Nodes;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge.Modeling;

internal static partial class ModelFiles
{
    public static void Check(string folder)
    {
        static void Require(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException("模型文件自检失败 · " + message);
        }
        var root = Directory.CreateDirectory(Path.Combine(folder, "model-io-" + Guid.NewGuid().ToString("N"))).FullName;
        var model = new ModelDocument
        {
            Vertices = [Vector3.Zero, Vector3.UnitX, new(0,2,0)], Indices = [0,1,2], FaceMaterials = [0],
            UV = [new(.125f,.75f), Vector2.UnitX, Vector2.UnitY],
            Weights = [ModelWeight.Rigid(0), new(0,1,.25f), new(1,0,1)],
            Bones = [new("根",-1,Vector3.Zero,Vector3.UnitY), new("前臂",0,Vector3.UnitY,new(0,2,0))],
            Fps = 30
        };
        model.SetKey(0, [Quaternion.Identity,Quaternion.Identity]);
        model.SetKey(30, [Quaternion.CreateFromAxisAngle(Vector3.UnitY,.5f),
            Quaternion.CreateFromAxisAngle(Vector3.UnitZ,MathF.PI/2)]);
        string glb = Path.Combine(root,"抬臂.glb");
        CheckTracks(model.Clone(), root);
        CheckTimelineData(model.Clone(), root);
        Save(model,glb);
        var copy = Load(glb);
        Require(copy.UV.SequenceEqual(model.UV) && copy.Indices.SequenceEqual(model.Indices), "UV 和索引");
        Require(copy.Bones.SequenceEqual(model.Bones) && copy.Weights.SequenceEqual(model.Weights), "骨架和权重");
        Require(copy.Fps == 30 && copy.Keys.Keys.SequenceEqual(model.Keys.Keys), "帧率和关键帧");
        var actor = ModelLoader.Load(glb, out var report);
        Require(report.Animations == 1, "引擎识别动画");
        Require(copy.Materials[0].Toon == null && actor.MaterialSlots[0].Toon == null,
            "未指定二次元参数的旧材质保持自动模式");
        var animator = actor.Get<AnimatorComponent>() ?? throw new InvalidDataException("模型缺少动画组件。");
        animator.Loop = false;
        animator.Start(actor);
        animator.Update(actor,.5f);
        var expected = model.Deform(model.Sample(15));
        var reopened = copy.Deform(copy.Sample(15));
        for (int i = 0; i < expected.Length; i++)
            Require(Vector3.Distance(expected[i], reopened[i]) < 1e-5f &&
                Vector3.Distance(expected[i], actor.Meshes[0].Vertices[i].Position) < 1e-5f, "关键帧之间的蒙皮采样");

        var head = model.Clone();
        head.Bones[1] = head.Bones[1] with { Name = "Head" };
        var preview = new ModelEngineMesh();
        preview.Update(head, head.Vertices.ToArray(), true);
        var previewMesh = preview.Actor.Meshes[0];
        Require(preview.Actor.MaterialSlots[0].Toon == null && previewMesh.ToonHeadWeights is [0, 191, 255],
            "默认通用材质预存头部权重");
        head.Materials[0] = head.Materials[0] with { Name = "肤色与面容" };
        preview.RefreshMaterials(head.Materials);
        Require(preview.Actor.MaterialSlots[0].Toon?.Kind == ToonMaterialKind.Skin &&
            ReferenceEquals(previewMesh, preview.Actor.Meshes[0]), "材质改名即时识别皮肤，无需重建网格");
        string skinPath = Path.Combine(root, "头部.glb");
        Save(head, skinPath);
        var skinActor = ModelLoader.Load(skinPath);
        var mask = skinActor.Meshes[0].ToonHeadWeights;
        Require(mask is [0, 191, 255], "glTF 蒙皮材质还原混合头部权重");
        var stage = World.Create(true);
        stage.Objects.Add(skinActor);
        var palette = new ToonSettings(ToonMaterialKind.Skin, Step: .65f, ShadeColor: "#FFC7BA");
        skinActor.MaterialSlots[0].Toon = palette;
        var scenePath = Path.Combine(root, "头部材质.cgs");
        SceneFile.SaveText(stage,scenePath);
        var saved = SceneFile.Load(scenePath).Objects[^1];
        Require(saved.Meshes[0].ToonHeadWeights is [0,191,255] && saved.MaterialSlots[0].Toon == palette,
            "文本场景保留面部蒙皮遮罩与配色");
        using var binary = new MemoryStream();
        SceneFile.Write(stage,binary);
        binary.Position = 0;
        saved = SceneFile.Read(binary).Objects[^1];
        Require(saved.Meshes[0].ToonHeadWeights is [0,191,255] && saved.MaterialSlots[0].Toon == palette,
            "二进制场景保留面部蒙皮遮罩与配色");
        var skinAnimator = skinActor.Get<AnimatorComponent>()!;
        skinAnimator.Start(skinActor);
        skinAnimator.Update(skinActor, .5f);
        preview.Update(head, expected, true);
        Require(ReferenceEquals(mask, skinActor.Meshes[0].ToonHeadWeights) &&
            ReferenceEquals(previewMesh.ToonHeadWeights, preview.Actor.Meshes[0].ToonHeadWeights),
            "运行时与工作台动画复用头部权重");
        head.Materials[0] = head.Materials[0] with { Toon = new(ToonMaterialKind.Generic) };
        preview.RefreshMaterials(head.Materials);
        string genericPath = Path.Combine(root, "通用.glb");
        Save(head, genericPath);
        Require(preview.Actor.MaterialSlots[0].Toon?.Kind == ToonMaterialKind.Generic &&
            ModelLoader.Load(genericPath).Meshes[0].ToonHeadWeights == null, "手动指定通用材质覆盖皮肤名称");
        head.Weights[1] = ModelWeight.Rigid(0);
        preview.Update(head, expected, true);
        Require(preview.Actor.Meshes[0].ToonHeadWeights is [0, 0, 255], "同姿态编辑顶点权重刷新遮罩");
        head.Bones[1] = model.Bones[1];
        preview.Update(head, expected, true);
        Require(preview.Actor.Meshes[0].ToonHeadWeights == null, "骨骼重命名后清除失效遮罩");

        var painted = model.Clone();
        int face = painted.AddPrimitive("cube", new Vector3(3, 0, 0));
        var pixel = new ModelTexture("浅蓝", Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAADsMAAA7DAcdvqGQAAAANSURBVBhXY2ho+P8fAAaCAv+ce/dzAAAAAElFTkSuQmCC"));
        var toon = new ToonSettings(ToonMaterialKind.Metal, .32f, .65f, .82f, "#AABBDD", "#334466");
        var finish = new ModelMaterial("蓝釉", new(.3f, .5f, .8f, .9f), .7f, .25f, pixel, pixel, pixel, pixel,
            true, SharpGLTF.Schema2.AlphaMode.MASK, .4f, .8f, .6f, 2.5f, toon);
        painted.Materials.Add(finish);
        painted.Materials.Add(new("备用", Vector4.One));
        painted.FaceMaterials[face] = painted.FaceMaterials[face+1] = 1;
        var paintedPath = Path.Combine(root, "分面材质.glb");
        Save(painted, paintedPath);
        // Read the exported file directly, without the workbench's editable GLB cache.
        var exchange = Path.Combine(root, "分面材质.fbx");
        CuiGuang.Modeling.FbxWriter.Write(paintedPath, exchange);
        var importedPath = Path.Combine(root, "分面材质回读.glb");
        File.WriteAllBytes(importedPath, CuiGuang.Modeling.FbxReader.Read(exchange));
        var fromFbx = Load(importedPath);
        Require(fromFbx.Materials.Select(m => m.Name).SequenceEqual(painted.Materials.Select(m => m.Name)) &&
            fromFbx.FaceMaterials.Count(i => i == 1) == 2 && fromFbx.FaceCount == painted.FaceCount,
            "FBX 分面材质和未分配的材质槽");
        var glaze = fromFbx.Materials[1];
        Require(glaze.Alpha == finish.Alpha && glaze.DoubleSided && glaze.AlphaCutoff == finish.AlphaCutoff &&
            glaze.Metallic == finish.Metallic && glaze.Roughness == finish.Roughness &&
            glaze.Textures().Count() == 4 && glaze.Textures().All(t => t.Data.SequenceEqual(pixel.Data)),
            "FBX 材质参数和内嵌共享贴图");
        try { CuiGuang.Modeling.FbxWriter.Write(paintedPath, exchange); throw new Exception("FBX 覆盖了同名文件。"); }
        catch (IOException) { }
        var roundTrip = Load(paintedPath);
        Require(roundTrip.Materials.Count == 3 && roundTrip.Materials[2].Name == "备用" &&
            roundTrip.FaceMaterials.SequenceEqual(painted.FaceMaterials), "槽顺序和三角面分配");
        var surface = roundTrip.Materials[1];
        Require(surface.Albedo is { } map && map.Data.SequenceEqual(pixel.Data) && map.Name == pixel.Name &&
            surface == (finish with { Albedo = map, Normal = map, MetallicRoughness = map, Occlusion = map }),
            "GLB 材质参数和共享贴图");
        Require(roundTrip.Indices.SequenceEqual(painted.Indices) && roundTrip.Vertices.SequenceEqual(painted.Vertices) &&
            roundTrip.UV.SequenceEqual(painted.UV) && roundTrip.Weights.SequenceEqual(painted.Weights) &&
            roundTrip.PartFaces(face).Length == 12 && roundTrip.FaceGroup(face).Length == 2, "跨材质共享顶点和面序");
        var rendered = ModelLoader.Load(paintedPath, out var paintedReport);
        Require(paintedReport.Meshes == 2 && paintedReport.Animations == 1 && paintedReport.MissingImages == 0 &&
            rendered.Meshes[1].VertexCount == 4 && rendered.Meshes[1].TextureWidth == 1 &&
            rendered.Meshes[1].Material == new Material("蓝釉", .25f, .7f, 2.5f) &&
            rendered.MaterialSlots[1] is { DoubleSided: true, AlphaMode: MaterialAlphaMode.Mask, Normal: not null, Orm: not null },
            "引擎读取按材质分组的紧凑网格、贴图和动画");
        var staticCopy = LoadStatic(paintedPath);
        Require(surface.Toon == toon && rendered.MaterialSlots[1].Toon == toon && staticCopy.Materials[1].Toon == toon,
            "二次元参数与自发光共存，工作台、引擎与静态副本一致");
        string assetPath = Path.Combine(root, "蓝釉.cgmat");
        var asset = MaterialAsset.Create();
        asset.Slots[0].Toon = toon;
        asset.Save(assetPath);
        Require(ModelMaterial.FromAsset(assetPath, null).Toon == toon, "项目材质导入保留二次元参数");
        Require(staticCopy.FaceMaterials.SequenceEqual(painted.FaceMaterials) && staticCopy.Vertices.SequenceEqual(painted.Vertices),
            "提取静态网格保留分面材质");

        // External glTFs can share one set of vertex buffers across primitives,
        // including a mix of explicitly assigned and unassigned materials.
        var shared = BuildGlb(model);
        var input = shared.LogicalMeshes[0].Primitives[0];
        var extra = shared.LogicalMeshes[0].CreatePrimitive();
        foreach (var pair in input.VertexAccessors) extra.SetVertexAccessor(pair.Key, pair.Value);
        extra.IndexAccessor = input.IndexAccessor;
        string sharedPath = Path.Combine(root, "共享顶点.gltf");
        shared.SaveGLTF(sharedPath);
        var external = Load(sharedPath);
        Require(external.Vertices.Count == 3 && external.Indices.SequenceEqual([0,1,2,0,1,2]) &&
            external.FaceMaterials.SequenceEqual([0,1]), "glTF 多个材质共享顶点缓冲区");

        string obj = Path.Combine(root,"网格.obj");
        Save(model,obj);
        var mesh = Load(obj);
        Require(mesh.Bones.Count == 0 && mesh.FaceMaterials.SequenceEqual([0]) && mesh.Vertices.SequenceEqual(model.Vertices) &&
            mesh.UV.SequenceEqual(model.UV), "OBJ 静态网格和 UV");
        try { Save(mesh,glb); throw new InvalidOperationException("覆盖了已有模型。"); }
        catch (IOException) { Require(Load(glb).Keys.Count == 2, "保护已有文件"); }

        var multi = BuildGlb(model);
        var other = multi.CreateAnimation("Other");
        other.Extras = new JsonObject { ["cuiguangFps"] = 60 };
        other.CreateRotationChannel(multi.LogicalSkins[0].Joints[0],
            new Dictionary<float,Quaternion> { [0] = Quaternion.Identity, [1] = Quaternion.Identity },true);
        var animated = Path.Combine(root,"多动作.glb");
        multi.SaveGLB(animated);
        var actions = Load(animated);
        Require(actions.ActiveClip == 0 && actions.Clips is [{ Name: "Action", Fps: 30 },
            { Name: "Other", Fps: 60, EndFrame: 60 }] && actions.Keys.ContainsKey(30), "导入所有动作及独立帧率");
        actions.ActiveClip = 1;
        Require(actions.Fps == 60 && actions.Keys[60].All(q => q == Quaternion.Identity), "切换动作的独立关键帧");
        actions.Clips[1].EndFrame = 75;
        actions.SetKey(45, [Quaternion.Identity, Quaternion.CreateFromAxisAngle(Vector3.UnitX, .7f)]);
        var snapshot = actions.Clone();
        snapshot.Clips[0].Keys[30][0] = Quaternion.Identity;
        snapshot.Keys[45][1] = Quaternion.Identity;
        Require(snapshot.ActiveClip == 1 && actions.Clips[0].Keys[30][0] != Quaternion.Identity &&
            actions.Keys[45][1] != Quaternion.Identity, "撤销副本不共享其他动作或当前动作的姿势");
        snapshot.AddBone(1, Vector3.UnitY*2, Vector3.UnitY*3);
        snapshot.Validate();
        Require(snapshot.Clips.SelectMany(a => a.Keys.Values).All(p => p.Length == 3 && p[2] == Quaternion.Identity),
            "增加骨骼时扩展所有动作");
        snapshot.Clips[0].Fps = 0;
        try { snapshot.Validate(); throw new InvalidOperationException("跳过了未选中动作的校验。"); }
        catch (InvalidDataException) { }

        var edited = Path.Combine(root, "多动作编辑.glb");
        Save(actions, edited);
        var exported = ReadSource(edited);
        Require(exported.LogicalAnimations is [{ Duration: 1f }, { Duration: 1.25f }],
            "保持末尾姿势至时间轴结束，不延长未设置范围的短动作");
        var reloaded = Load(edited);
        Require(reloaded.Clips is [{ Name: "Action", Fps: 30 }, { Name: "Other", Fps: 60, EndFrame: 75 }] &&
            reloaded.Keys.Keys.SequenceEqual([0,30]) && reloaded.Clips[1].Keys.Keys.SequenceEqual([0,45,60]),
            "保存时保留所有动作、原始顺序、独立帧率和时间轴范围");
        var cropped = Path.Combine(root, "第二段裁剪.glb");
        File.WriteAllBytes(cropped, ModelClipExporter.Trim(exported, 1, .25f, .75f, "裁剪"));
        Require(Load(cropped).Clips is [{ Name: "裁剪", Fps: 60, EndFrame: 30 }], "裁剪沿用所选动作帧率并重置结束帧");
        var multiCache = Path.Combine(root, "多动作缓存.glb");
        CacheFbx(actions, multiCache, "multi");
        Require(FromFbxCache(multiCache, "multi").Clips is [{ Name: "Action" }, { Name: "Other", Keys.Count: 3 }],
            "FBX 编辑缓存保留所有动作");

        other.CreateTranslationChannel(multi.LogicalSkins[0].Joints[0],
            new Dictionary<float,Vector3> { [0] = default, [1] = Vector3.UnitX }, true);
        multi.SaveGLB(animated);
        var translated = Load(animated);
        translated.ActiveClip = 1;
        Require(translated.SamplePose(30).Translations[0] == Vector3.UnitX * .5f, "第二个动作的根位移");
        other.CreateScaleChannel(multi.UseScene(0).CreateNode("外部节点"),
            new Dictionary<float,Vector3> { [0] = Vector3.One, [1] = Vector3.One * 2 }, true);
        multi.SaveGLB(animated);
        try { Load(animated); throw new InvalidOperationException("未支持的第二个动作被静默简化。"); }
        catch (ModelFeaturesException e) { Require(e.Message.Contains("Other"), "提示具体不支持的动作"); }
        var flattened = LoadStatic(animated);
        Require(flattened.Bones.Count == 0 && flattened.Keys.Count == 0 &&
            flattened.Vertices.SequenceEqual(model.Vertices) && flattened.UV.SequenceEqual(model.UV), "提取静态网格");

        var cached = BuildGlb(model);
        cached.Extras!["cuiguangFbxHash"] = "fixture";
        var cache = Path.Combine(root,"cache.glb");
        cached.SaveGLB(cache);
        Require(ReadGltf(cache,false,"fixture").Keys.Count == 2, "FBX 缓存匹配");
        foreach (string candidate in new[] { glb,cache })
        {
            try { ReadGltf(candidate,false,"other"); throw new InvalidOperationException("错误匹配了 FBX 缓存。"); }
            catch (InvalidDataException) { }
        }

        string gltf = Path.Combine(root,"网格.gltf");
        var hair = new ToonSettings(ToonMaterialKind.Hair, Highlight: .74f);
        mesh.Materials[0] = mesh.Materials[0] with { Toon = hair };
        var positioned = BuildGlb(mesh);
        var transform = Matrix4x4.CreateScale(-1,1,1) * Matrix4x4.CreateTranslation(2,3,4);
        positioned.LogicalNodes[0].LocalMatrix = transform;
        positioned.SaveGLTF(gltf);
        var expectedPositions = mesh.Vertices.Select(v => Vector3.Transform(v,transform));
        Require(Load(gltf).Vertices.SequenceEqual(expectedPositions), "glTF 外部缓冲区");
        var transformed = LoadStatic(gltf);
        Require(transformed.Materials[0].Toon == hair, "glTF 无自发光材质保留高光参数及自动阴影色");
        Require(transformed.Vertices.SequenceEqual(expectedPositions) && transformed.Indices.SequenceEqual([0,2,1]),
            "静态副本保留节点变换和绕序");
        string nested = Directory.CreateDirectory(Path.Combine(root,"child")).FullName;
        var source = JsonNode.Parse(File.ReadAllText(gltf))!;
        var buffer = source["buffers"]![0]!;
        buffer["uri"] = "../" + buffer["uri"]!.GetValue<string>();
        string escaped = Path.Combine(nested,"outside.gltf");
        File.WriteAllText(escaped,source.ToJsonString());
        try { Load(escaped); throw new InvalidOperationException("读取了模型目录外的缓冲区。"); }
        catch (InvalidDataException) { }
        try { LoadStatic(escaped); throw new InvalidOperationException("静态导入读取了模型目录外的缓冲区。"); }
        catch (InvalidDataException) { }
    }
}
