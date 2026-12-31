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
        Save(model,glb);
        var copy = Load(glb);
        Require(copy.UV.SequenceEqual(model.UV) && copy.Indices.SequenceEqual(model.Indices), "UV 和索引");
        Require(copy.Bones.SequenceEqual(model.Bones) && copy.Weights.SequenceEqual(model.Weights), "骨架和权重");
        Require(copy.Fps == 30 && copy.Keys.Keys.SequenceEqual(model.Keys.Keys), "帧率和关键帧");
        var actor = ModelLoader.Load(glb, out var report);
        Require(report.Animations == 1, "引擎识别动画");
        var animator = actor.Get<AnimatorComponent>() ?? throw new InvalidDataException("模型缺少动画组件。");
        animator.Loop = false;
        animator.Start(actor);
        animator.Update(actor,.5f);
        var expected = model.Deform(model.Sample(15));
        var reopened = copy.Deform(copy.Sample(15));
        for (int i = 0; i < expected.Length; i++)
            Require(Vector3.Distance(expected[i], reopened[i]) < 1e-5f &&
                Vector3.Distance(expected[i], actor.Meshes[0].Vertices[i].Position) < 1e-5f, "关键帧之间的蒙皮采样");

        var painted = model.Clone();
        int face = painted.AddPrimitive("cube", new Vector3(3, 0, 0));
        var pixel = new ModelTexture("浅蓝", Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAADsMAAA7DAcdvqGQAAAANSURBVBhXY2ho+P8fAAaCAv+ce/dzAAAAAElFTkSuQmCC"));
        var finish = new ModelMaterial("蓝釉", new(.3f, .5f, .8f, .9f), .7f, .25f, pixel, pixel, pixel, pixel,
            true, SharpGLTF.Schema2.AlphaMode.MASK, .4f, .8f, .6f, 2.5f);
        painted.Materials.Add(finish);
        painted.Materials.Add(new("备用", Vector4.One));
        painted.FaceMaterials[face] = painted.FaceMaterials[face+1] = 1;
        var paintedPath = Path.Combine(root, "分面材质.glb");
        Save(painted, paintedPath);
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
        multi.CreateAnimation("Other").CreateRotationChannel(multi.LogicalSkins[0].Joints[0],
            new Dictionary<float,Quaternion> { [0] = Quaternion.Identity, [1] = Quaternion.Identity },true);
        var animated = Path.Combine(root,"多动作.glb");
        multi.SaveGLB(animated);
        try { Load(animated); throw new InvalidOperationException("多动作模型被静默简化。"); }
        catch (ModelFeaturesException) { }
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
        var positioned = BuildGlb(mesh);
        var transform = Matrix4x4.CreateScale(-1,1,1) * Matrix4x4.CreateTranslation(2,3,4);
        positioned.LogicalNodes[0].LocalMatrix = transform;
        positioned.SaveGLTF(gltf);
        var expectedPositions = mesh.Vertices.Select(v => Vector3.Transform(v,transform));
        Require(Load(gltf).Vertices.SequenceEqual(expectedPositions), "glTF 外部缓冲区");
        var transformed = LoadStatic(gltf);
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
