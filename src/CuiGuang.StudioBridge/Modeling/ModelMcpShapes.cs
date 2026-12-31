using System.Numerics;
using System.Text.Json;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelStudio
{
    void McpPartEdit(Func<int> change, string message, int? slot = null)
    {
        Edit(() =>
        {
            int face = change();
            pointMode = false;
            view.PartMode = true;
            view.Vertex = -1;
            if (slot.HasValue) activeSlot = slot.Value;
            view.SelectFace(face);
        }, message);
        if (stage != Stage.Mesh) SetStage(Stage.Mesh);
        view.Fit();
    }

    void McpPrimitive(Program.McpInput a)
    {
        int slot = McpInteger(a, "slot", 0, model.Materials.Count - 1, activeSlot);
        Vector3 Center(float halfWidth) => a.Has("center") ? a.Vec("center") : model.Vertices.Count == 0 ?
            Vector3.Zero : new Vector3(model.Vertices.Max(v => v.X) + halfWidth + .2f, 0, 0);
        int Sides(int fallback) => McpInteger(a, "sides", 3, 256, fallback);
        string shape = a.Text("shape");
        Func<int> build;
        switch (shape)
        {
            case "cube" or "sphere" or "cylinder" or "plane":
            {
                a.Only("shape", "center", "size", "slot");
                float size = a.Float("size", 2, 1e-5f, 1e6f);
                var center = Center(size / 2);
                build = () =>
                {
                    int first = model.AddPrimitive(shape, center, size);
                    for (int i = first; i < model.FaceCount; i++) model.FaceMaterials[i] = slot;
                    return first;
                };
                break;
            }
            case "roundedBox":
            {
                a.Only("shape", "center", "dimensions", "radius", "segments", "slot");
                var size = a.Has("dimensions") ? a.Vec("dimensions") : new Vector3(2);
                float shortest = Math.Min(size.X, Math.Min(size.Y, size.Z));
                if (shortest < 1e-5f) throw new InvalidDataException("长方体三个边长须至少为 0.00001。");
                var center = Center(size.X / 2);
                float r = a.Float("radius", shortest * .1f, 0, shortest / 2);
                int segments = McpInteger(a, "segments", 1, 64, 4);
                build = () => model.AddRoundedBox(center, size, r, segments, slot);
                break;
            }
            case "roundCylinder":
            {
                a.Only("shape", "center", "radius", "height", "bevel", "sides", "segments", "slot");
                float r = a.Float("radius", 1, 1e-5f, 1e6f);
                float height = a.Float("height", 2, 1e-5f, 1e6f);
                float max = Math.Min(r, height / 2);
                float bevel = a.Float("bevel", max * .1f, 0, max);
                var center = Center(r);
                int sides = Sides(32), segments = McpInteger(a, "segments", 1, 64, 3);
                build = () => model.AddRoundCylinder(center, r, height, bevel, sides, segments, slot);
                break;
            }
            case "torus":
            {
                a.Only("shape", "center", "radius", "tube", "sides", "segments", "slot");
                float r = a.Float("radius", 1, 1e-5f, 1e6f);
                float tube = a.Float("tube", .2f * r, 1e-5f, r);
                var center = Center(r + tube);
                int sides = Sides(32), segments = McpInteger(a, "segments", 3, 256, 12);
                build = () => model.AddTorus(center, r, tube, sides, segments, slot);
                break;
            }
            case "tube":
            {
                bool curve = a.Has("curve");
                if (curve) a.Only("shape", "curve", "segments", "radius", "sides", "ribs", "slot");
                else a.Only("shape", "points", "radius", "sides", "ribs", "slot");
                string key = curve ? "curve" : "points";
                if (!a.Data.TryGetProperty(key, out var data) || data.ValueKind != JsonValueKind.Array ||
                    (curve ? data.GetArrayLength() != 3 : data.GetArrayLength() is < 2 or > 1024))
                    throw new InvalidDataException("请传入 2 至 1024 个 points 或 3 个 curve 控制点，坐标格式为 [x,y,z]。");
                var path = data.EnumerateArray().Select((p, i) => Program.McpInput.Vec(p, $"{key}[{i}]")).ToArray();
                if (curve) path = ModelDocument.QuadraticPath(path[0], path[1], path[2], McpInteger(a, "segments", 2, 256, 24));
                float r = a.Float("radius", .1f, 1e-5f, 1e6f);
                int sides = Sides(12), ribs = McpInteger(a, "ribs", 0, 128, 0);
                build = () => model.AddTube(path, r, sides, ribs, slot);
                break;
            }
            default: throw new InvalidDataException("未知的基础形状。");
        }
        McpPartEdit(build, "已添加并选中网格部件。", slot);
    }

    void McpCopyPart(Program.McpInput a)
    {
        a.Only("face", "offset", "count", "mirrorAxis", "rotationAxis", "stepDegrees", "pivot");
        int Axis(string key) => !a.Has(key) ? -1 : a.Text(key) switch
        {
            "x" => 0, "y" => 1, "z" => 2, _ => throw new InvalidDataException($"{key} 应为 x、y 或 z。")
        };
        int face = McpFace(a), count = McpInteger(a, "count", 1, 256, 1);
        int mirror = Axis("mirrorAxis"), rotation = Axis("rotationAxis");
        if (a.Has("stepDegrees") && rotation < 0) throw new InvalidDataException("使用 stepDegrees 时请指定 rotationAxis。");
        if (a.Has("pivot") && rotation < 0 && mirror < 0) throw new InvalidDataException("pivot 仅适用于镜像或旋转。");
        float angle = rotation < 0 ? 0 : a.Float("stepDegrees", 360f / (count + 1), -360, 360);
        var pivot = a.Has("pivot") ? a.Vec("pivot") : Vector3.Zero;
        var offset = a.Has("offset") ? a.Vec("offset") : Vector3.Zero;
        if (offset == Vector3.Zero && angle % 360 == 0 && (mirror < 0 || count != 1))
            throw new InvalidDataException("请设置非零 offset、旋转阵列或单次镜像，避免副本全部重合。");
        McpPartEdit(() => model.CopyPart(face, offset, count, mirror, rotation, angle, pivot), "已复制并选中首个新部件。");
    }
}
