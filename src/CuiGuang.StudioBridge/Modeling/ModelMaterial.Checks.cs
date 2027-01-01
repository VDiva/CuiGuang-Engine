using System.Numerics;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelStudio
{
    void CheckMaterialAssets(string folder)
    {
        static void Require(bool ok, string message)
        {
            if (!ok) throw new InvalidDataException("引擎材质检查失败 · " + message);
        }

        var db = ProjectDatabase.Open(projectRoot!);
        var parent = Path.Combine(db.AssetRoot, "多槽材质.cgmat");
        var file = Path.Combine(db.AssetRoot, "动态实例.cgmi");
        var asset = MaterialAsset.Create();
        var graph = SurfaceGraph.Create();
        graph.LiveShader = true;
        graph.BakeSize = 64;
        graph.Tiling = new(2, 3);
        graph.Offset = new(.125f, .75f);
        graph.Animation = new(new(.1f, -.2f), PulseHz: .25f);
        graph.Finish = new(ClearCoat: .7f, Wetness: .3f);
        graph.Surface = new() { Model = SurfaceModel.Wood, GrainStrength = .48f };
        graph.Nodes[0].Parameter = "原色";
        graph.NormalInput = 3;
        var pixel = new TextureMap("底图", 1, 1, [10, 64, 225, 255]);
        var native = graph.BuildSlot(new MaterialSlot { Normal = pixel, EmissionMap = pixel });
        native.Toon = new(ToonMaterialKind.Cloth);
        asset.Slots[4] = native;
        asset.OriginalAlbedo[4] = pixel;
        asset.Graphs[4] = graph;
        asset.Save(parent);
        var instance = new MaterialInstanceAsset { ParentId = db.RefreshFile(parent)!.Id }
            .WithSlot(4, new() { Roughness = .29f, Tint = new(.33f, .63f, .17f, 1),
                Colors = new() { ["原色"] = 0x10AABC } });
        instance.Save(file);
        var id = Guid.Parse(db.RefreshFile(file)!.Id);
        var selection = ModelMaterial.FromAsset(file, projectRoot, 4);
        var source = new MaterialSource(id, 4);
        void CheckSlot(MaterialSlot s)
        {
            Require(s.Shader != null && s.Tiling == graph.Tiling && s.Offset == graph.Offset &&
                s.Toon == native.Toon && s.Animation == graph.Animation && s.Finish == graph.Finish &&
                s.Surface == graph.Surface && s.EmissionMap?.Name == pixel.Name && s.Roughness == .29f &&
                s.Tint == instance.SlotOverrides[4].Tint && s.GraphNormalSource?.Original?.Name == pixel.Name,
                "着色器、纹理变换、原始法线、发光贴图、涂层、动画或实例覆盖丢失");
        }
        void CheckSurface(ModelMaterial material)
        {
            Require(material.Source == source && material.Engine?.Graphs[0].Nodes[0].Rgb == 0x10AABC &&
                material.Engine.OriginalAlbedo[0].Name == pixel.Name, "实例源槽、节点和原始底图");
            CheckSlot(material.ToAsset().Slots[0]);
        }
        CheckSurface(selection);
        var old = CurrentMaterial;
        ChangeMaterial(selection);
        view.FlushFrame();
        Require(view.RenderError == null && view.EngineBitmap != null, "动态材质绘制");
        CheckSlot(view.MaterialPreview(activeSlot).Target.MaterialSlots[0]);
        var paint = selection.ApplyEdits(selection with { Albedo = ModelTexture.Encode(pixel) });
        Require(paint.Engine?.Graphs[0].TintSource != null && paint.Engine.Slots[0].Albedo?.Name == pixel.Name &&
            selection.Engine!.Graphs[0].TintSource == null && paint.Engine.Slots[0].Animation == graph.Animation,
            "覆盖底色不应修改原图或其他通道");
        instance.WithSlot(4, instance.SlotOverrides[4] with { Roughness = .52f }).Save(file);
        RefreshSource(false);
        Require(CurrentMaterial.Roughness == .52f && selection.Roughness == .29f, "按资源 GUID 重读实例");
        History(false);
        Require(CurrentMaterial == selection, "重读可撤销");

        var projectPath = Path.Combine(folder, "内嵌材质.cgmodel");
        ProjectSnapshot().Write(projectPath, File.GetLastWriteTimeUtc(projectPath));
        var reopened = ModelProject.Read(projectPath);
        CheckSurface(reopened.Mesh.Materials[activeSlot]);
        var glb = Path.Combine(db.AssetRoot, "内嵌材质.glb");
        File.WriteAllBytes(glb, ModelImports.NativeBytes(reopened));
        var fbx = Path.Combine(folder, "内嵌材质.fbx");
        CuiGuang.Modeling.FbxWriter.Write(glb, fbx);
        var converted = Path.Combine(folder, "内嵌材质回读.glb");
        File.WriteAllBytes(converted, CuiGuang.Modeling.FbxReader.Read(fbx));
        foreach (var path in new[] { glb, converted })
        {
            CheckSurface(ModelFiles.Load(path).Materials[activeSlot]);
            var runtime = ModelLoader.Load(path);
            var graphs = runtime.Get<MaterialGraphComponent>()!;
            int batch = graphs.Graphs.Keys.Single();
            CheckSlot(runtime.MaterialSlots[batch]);
            Require(runtime.Meshes[batch].Vertices.All(v => v.Color == Vector4.One) &&
                runtime.Meshes[batch].BaseColorBgra == null && graphs.OriginalAlbedo[batch].Name == pixel.Name,
                "材质槽颜色和贴图不应重复烘入网格");
        }
        var extracted = ModelPart.Extract(projectRoot!, glb, false);
        var restored = Directory.GetFiles(extracted, "*.cgmat").Select(MaterialAsset.Load).Single(a => a.Graphs.Count != 0);
        CheckSlot(restored.Slots[0]);
        Require(restored.Graphs[0].Nodes[0].Rgb == 0x10AABC, "提取子材质保留图");
        History(false);
        Require(CurrentMaterial == old, "撤销材质替换");
        Console.WriteLine("PASS 引擎多槽材质、实例、绘制、动态预览、工程、GLB、FBX、资源提取及撤销");
    }
}
