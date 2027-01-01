using System.Text.Json;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelStudio
{
    void CheckMcpMaterials()
    {
        static void Require(bool ok, string label)
        {
            if (!ok) throw new InvalidOperationException("工作台 MCP 材质与曲面检查失败 · " + label);
        }
        JsonElement Run(string name, object args) =>
            JsonSerializer.SerializeToElement(ExecuteModelMcp(name, JsonSerializer.SerializeToElement(args), 0));
        void Reject(string name, object args)
        {
            var previous = (version, undo.Count, redo.Count, activeSlot, model.FaceCount);
            try { Run(name, args); }
            catch (Exception e) when (e is InvalidDataException or InvalidOperationException)
            {
                Require(previous == (version, undo.Count, redo.Count, activeSlot, model.FaceCount), name + " changed history");
                return;
            }
            throw new InvalidOperationException(name + " 未拒绝错误参数。");
        }
        var original = model;
        string title = stem;
        var settings = (smooth, view.Sky.Visibility);
        try
        {
            var cube = new ModelDocument();
            cube.AddPrimitive("cube", default);
            Replace(cube, "MCP 材质与曲面");
            long first = version;
            var state = Run("model_view", new { mode = "material", sky = false, smooth = true });
            Require(stage == Stage.Material && smooth && !state.GetProperty("camera").GetProperty("sky").GetBoolean()
                && first == version, "preview settings");
            Reject("model_view", new { shading = "invalid" });
            Reject("model_view", new { exposure = 4 });
            var lighting = Run("model_view", new { shading = "normal", shadows = false, exposure = -.4, highQuality = false });
            Require(lighting.GetProperty("camera").GetProperty("shading").GetString() == "normal"
                && !view.Shadows && !view.HighQuality && view.Exposure == -.4f && first == version, "engine display controls");
            Run("model_view", new { shading = "lit", shadows = true, exposure = 0, highQuality = true });
            Reject("model_material", new { action = "remove", slot = 0 });
            Reject("model_material", new { action = "add", color = "#xyz" });
            Reject("model_material", new { action = "add", sourceSlot = 1 });
            Reject("model_material", new { action = "edit", slot = 0, assetPath = "Assets/../bad.cgmat" });
            Core.MaterialAsset.Create().Save(Path.Combine(assets, "表面.cgmat"));
            Reject("model_material", new { action = "edit", slot = 0, assetPath = "Assets/表面.cgmat", sourceSlot = 2 });
            Run("model_material", new { action = "edit", slot = 0, assetPath = "Assets/表面.cgmat", sourceSlot = 0, roughness = .4 });
            Require(CurrentMaterial.Engine?.Graphs[0].Roughness == .4f && CurrentMaterial.Source?.Slot == 0,
                "project material and local overrides");
            Run("model_undo", new { });
            Require(version == first && CurrentMaterial.Engine == null, "undo project material");
            Reject("model_material", new { action = "add", preset = "unknown" });
            Reject("model_material", new { action = "add", preset = "Gold", assetPath = "Assets/表面.cgmat" });
            Reject("model_material", new { action = "edit", slot = 0, keepColor = true });
            Run("model_material", new { action = "add", preset = "Gold", color = "#2088FF" });
            Require(CurrentMaterial.Metallic == 1 && activeSlot == 1, "preset by ID");
            Run("model_material", new { action = "edit", slot = 1, preset = "胡桃木", keepColor = true, roughness = .42 });
            Require(ModelMaterial.Hex(CurrentMaterial.BaseColor) == "#FF2088FF" && CurrentMaterial.Normal != null &&
                CurrentMaterial.Engine?.Slots[0].Roughness == .42f, "preset by name, tint and overrides");
            Run("model_undo", new { });
            Run("model_undo", new { });
            Require(version == first && model.Materials.Count == 1, "undo preset edits");
            Reject("model_material", new { action = "add", emission = 17 });
            Run("model_material", new { action = "add", name = "蓝光", color = "#2088FF", metallic = .75,
                roughness = .24, emission = 3, ifVersion = first });
            Require(activeSlot == 1 && model.Materials.Count == 2 && undo.Count == 1, "new material");
            Reject("model_material", new { action = "edit", slot = 1, opacity = .6, ifVersion = first });
            Run("model_material", new { action = "edit", slot = 1, opacity = .6, doubleSided = true });
            Run("model_material", new { action = "assign", mode = "face", face = 0, slot = 1 });
            var info = Run("model_geometry", new { kind = "materials", offset = 1 }).GetProperty("items")[0];
            Require(info.GetProperty("color").GetString() == "#992088FF" && info.GetProperty("faces").GetInt32() == 2 &&
                info.GetProperty("alphaMode").GetString() == "blend" && info.GetProperty("emission").GetSingle() == 3 &&
                Run("model_geometry", new { kind = "faces", limit = 1 }).GetProperty("items")[0].GetProperty("slot").GetInt32() == 1,
                "material assignment and query");
            Run("model_material", new { action = "remove", slot = 1 });
            Require(activeSlot == 0 && model.FaceMaterials.All(slot => slot == 0), "removed slot");
            Run("model_undo", new { });
            Require(activeSlot == 1 && model.FaceMaterials[0] == 1, "restore slot");
            Run("model_material", new { action = "assign", mode = "part", face = 1, slot = 1 });
            Require(model.FaceMaterials.All(slot => slot == 1), "assign part");
            Run("model_material", new { action = "assign", mode = "whole", slot = 0 });
            Run("model_material", new { action = "select", slot = 1 });
            Require(undo.Count == 5 && model.FaceMaterials.All(slot => slot == 0), "select without assignment");
            Run("model_material", new { action = "edit", slot = 0, weathered = true });
            Require(model.Materials[0].Albedo?.Data.Length > 0, "weathered paint");
            Run("model_undo", new { });
            Require(model.Materials[0].Albedo == null && activeSlot == 1, "undo weathering");
            Run("model_view", new { mode = "shape", sky = true });
            Run("model_round_box", new { face = 0, radius = .12, segments = 3 });
            Require(model.FaceCount > 12 && view.Face == 0 && view.PartMode, "round existing box");
            Run("model_undo", new { });
            Run("model_select", new { mode = "face", index = 0 });
            Reject("model_extrude", new { distance = -.1, inset = 1 });
            Run("model_extrude", new { distance = -.1, inset = .2 });
            Require(model.FaceCount == 20, "inset");
            Reject("model_primitive", new { shape = "roundedBox", dimensions = new[] { 1, 1, 1 }, radius = .6 });
            Reject("model_primitive", new { shape = "torus", radius = 1, tube = 1 });
            Reject("model_primitive", new { shape = "tube", curve = new[] { new[] { 1, 2, 3 } } });
            Reject("model_primitive", new { shape = "tube", points = new[] { new[] { 0, 0, 0 }, new[] { 0, 0, 0 } } });
            Run("model_primitive", new { shape = "roundedBox", dimensions = new[] { 1, 2, 1 }, radius = .15, segments = 2 });
            int part = view.Face, count = model.FaceCount - part;
            Require(part == 20 && model.FaceMaterials.Skip(part).All(slot => slot == 1), "active slot on added part");
            Run("model_subdivide", new { smooth = true, face = part });
            Require(model.FaceCount == part + count*4 && view.Face == part, "local smooth subdivision");
            Run("model_undo", new { });
            Reject("model_copy_part", new { face = part, count = 0, mirrorAxis = "x" });
            Run("model_copy_part", new { mirrorAxis = "x" });
            Run("model_copy_part", new { face = part, count = 2, offset = new[] { 0, 3, 0 } });
            Run("model_copy_part", new { face = part, count = 3, rotationAxis = "y" });
            Require(model.FaceCount == part + count*7 && view.Face == part + count*4, "mirror and arrays");
            Run("model_primitive", new { shape = "roundCylinder", sides = 12, bevel = .1, slot = 0 });
            Run("model_primitive", new { shape = "torus", radius = .6, tube = .1, sides = 16, segments = 8 });
            int[] p = [0, 0, 0], q = [1, 1, 0], r = [2, 0, 0];
            Run("model_primitive", new { shape = "tube", points = new[] { p, q }, radius = .15 });
            Run("model_primitive", new { shape = "tube", curve = new[] { p, q, r }, radius = .1, ribs = 5, segments = 12 });
            model.Validate();
            Console.WriteLine("PASS MCP materials, sky, rounded parts, inset, smooth subdivision, arrays and tubes");
        }
        finally
        {
            (smooth, view.Sky.Visibility) = settings;
            Replace(original, title);
        }
    }
}
