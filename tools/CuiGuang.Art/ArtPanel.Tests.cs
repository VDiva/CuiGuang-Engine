using System.Numerics;
using System.Text.Json;
using System.Windows.Controls;
using CuiGuang.Core;

namespace CuiGuang.Art;

public partial class ArtPanel : UserControl
{
    public static void SelfTest(string tempDir)
    {
        static void Require(bool ok, string message)
        {
            if (!ok) throw new InvalidDataException("美术工具自检失败 · " + message);
        }
        Directory.CreateDirectory(tempDir);
        var scene = World.Create(false);
        scene.Objects.RemoveAll(o => o.Source == "平面");
        var car = new GameObject("车身") { Position = new(4, 2, 1), Rotation = new(10, 35, 40), Scale = new(1, 1.3f, .95f) };
        var left = World.Primitive("立方体");
        var right = World.Primitive("立方体");
        left.Name = "左车轮"; right.Name = "右车轮";
        left.Position = new(-1, 0, 0); right.Position = new(1, 0, 0);
        left.Rotation = new(90, 40, 30); right.Rotation = new(-5, 150, 23);
        scene.Objects.AddRange([car, left, right]);
        Require(scene.Reparent(left, car, false) && scene.Reparent(right, car, false), "生成对象层级");
        left.MaterialSlots[0] = new()
        {
            Albedo = new("颜色", 1, 1, [29, 114, 197, 255]),
            Normal = new("法线", 1, 1, [255, 128, 128, 255]),
            Orm = new("通道", 1, 1, [10, 55, 180, 255])
        };
        string source = ArtPipeline.Publish(tempDir, "层级.cgs", path => SceneFile.Save(scene, path));
        string Run(string input, ArtTask task) => ArtPipeline.Run(input, tempDir, task).Paths.First();
        Scene Load(string path) => PrefabAsset.Load(new ProjectAsset("test", path, false, 0, 0)).Tree;
        string glb = Run(source, ArtTask.Glb);
        var prefab = Run(glb, ArtTask.Prefab);
        var saved = Load(prefab);
        var wheel = saved.Objects.Single(o => o.Name == "左车轮");
        Require(wheel.Parent?.Name == "车身" && wheel.Meshes.Count == 1, "还原节点");
        Require(Vector3.Distance(Vector3.Transform(Vector3.One, wheel.World), Vector3.Transform(Vector3.One, left.World)) < .0001f, "保持世界坐标");
        Require(wheel.MaterialSlots[0].Orm!.Bgra.SequenceEqual(left.MaterialSlots[0].Orm!.Bgra)
             && wheel.Meshes[0].BaseColorBgra!.SequenceEqual(left.MaterialSlots[0].Albedo!.Bgra), "贴图往返");
        Require(Run(source, ArtTask.Glb) != glb, "不覆盖已有文件");
        Require(ModelLoader.Load(Run(prefab, ArtTask.Glb)).Meshes.Count == 2, "预制体转 GLB");
        var merged = Run(source, ArtTask.Merge);
        Require(Load(merged).Objects.Count(o => o.Meshes.Count > 0) == 1, "合并节点");
        Require(Load(Run(merged, ArtTask.Split)).Objects.Count(o => o.Meshes.Count > 0) == 2, "拆分节点");
        var uv = ArtPipeline.Run(glb, tempDir, ArtTask.InspectUv);
        using var doc = JsonDocument.Parse(File.ReadAllText(uv.Paths[1]));
        Require(doc.RootElement.GetProperty("meshes")[0].GetProperty("overlapPixels").GetInt32() > 0, "UV 重叠检测");
        // A deliberately invalid .blend adapter must not affect normal operations.
        string BuiltIn(string input, ArtTask task) =>
            ArtPipeline.Run(input, tempDir, task, Path.Combine(tempDir, "missing.exe")).Paths[0];
        string fbx = BuiltIn(glb, ArtTask.Fbx);
        var roundTrip = ModelLoader.Load(BuiltIn(fbx, ArtTask.Glb));
        int indices = ModelLoader.Load(glb).Meshes.Sum(m => m.Indices.Length);
        Require(roundTrip.Meshes.Sum(m => m.Indices.Length) == indices, "内置 FBX 导出与导入");
        var unfolded = BuiltIn(glb, ArtTask.Unwrap);
        var unfoldedScene = Load(BuiltIn(unfolded, ArtTask.Prefab));
        var unfoldedWheel = unfoldedScene.Objects.Single(o => o.Name == "左车轮");
        Require(unfoldedWheel.Parent?.Name == "车身" &&
            unfoldedScene.Objects.SelectMany(o => o.Meshes).Sum(m => m.Indices.Length) == indices &&
            unfoldedWheel.MaterialSlots[0].Orm!.Bgra.SequenceEqual(left.MaterialSlots[0].Orm!.Bgra),
            "内置展开保持网格、层级与贴图");
        var report = ArtPipeline.Run(unfolded, tempDir, ArtTask.InspectUv);
        using var atlas = JsonDocument.Parse(File.ReadAllText(report.Paths[1]));
        Require(atlas.RootElement.GetProperty("meshes").EnumerateArray().All(row =>
            row.GetProperty("occupiedPixels").GetInt32() > 0 && row.GetProperty("outside").GetInt32() == 0 &&
            row.GetProperty("degenerate").GetInt32() == 0 && row.GetProperty("overlapPixels").GetInt32() == 0),
            "内置 UV 展开消除立方体重叠");
        foreach (var channel in new[] { "木头_BaseColor", "木头_AO", "木头_Roughness", "木头_Metallic", "石头_Normal" })
            ArtPipeline.Publish(tempDir, channel + ".png", p => File.WriteAllBytes(p, Images.Png(new TextureMap(channel, 1, 1, [3, 55, 192, 255]))));
        var mats = ArtPipeline.Run(tempDir, tempDir, ArtTask.Materials, flipNormalY: true);
        Require(mats.Paths.Count == 2 && MaterialAsset.Load(mats.Paths.Single(p => Path.GetFileName(p).StartsWith("木头"))).Slots[0].Orm!.Bgra
            .SequenceEqual(new byte[] { 192, 192, 192, 255 }), "散图打包");
        Require(MaterialAsset.Load(mats.Paths.Single(p => Path.GetFileName(p).StartsWith("石头"))).Slots[0].Normal!.Bgra[1] == 200, "法线绿通道");
    }
}
