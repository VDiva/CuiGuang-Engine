using System.Numerics;
using CuiGuang.Core;
using SharpGLTF.Schema2;

namespace CuiGuang.StudioBridge.Modeling;

// This check runs as part of the background metadata read. Bound the geometric
// scan so inspecting a high-poly source never schedules another full import.
internal static partial class ModelInspection
{
    const int AuditLimit = 65_536;

    static void Audit(ModelRoot model, ICollection<string> issues)
    {
        int uv = 0, normal = 0, checkedFaces = 0, degenerate = 0;
        bool partial = false;
        foreach (var part in model.LogicalMeshes.SelectMany(m => m.Primitives))
        {
            if (part.GetVertexAccessor("POSITION") is not { } positions) continue;
            if (part.GetVertexAccessor("TEXCOORD_0") == null) uv++;
            if (part.GetVertexAccessor("NORMAL") == null) normal++;
            if (checkedFaces >= AuditLimit) { partial = true; continue; }
            var values = positions.AsVector3Array();
            foreach (var (a,b,c) in part.GetTriangleIndices())
            {
                if (checkedFaces >= AuditLimit) { partial = true; break; }
                checkedFaces++;
                if (InvalidFace(values[a],values[b],values[c])) degenerate++;
            }
        }
        if (checkedFaces == 0) issues.Add("无可放置的三角面。纯动作模型可配置 Rig。");
        if (uv > 0) issues.Add($"{uv} 个网格部位缺少 UV0，无法为这些部位生成切线。");
        if (normal > 0) issues.Add($"{normal} 个网格部位缺少法线，导入时会按面生成。");
        if (degenerate > 0) issues.Add(InvalidMessage(checkedFaces,degenerate,partial));
        if (model.LogicalAnimations.Any(a => a.Duration <= 0)) issues.Add("有零时长动作，无法按帧裁剪。");
        if (model.LogicalAnimations.GroupBy(a => a.Name,StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1))
            issues.Add("存在同名动作。拖放按原始序号识别，重导前请核对顺序。");
        var bones = model.LogicalSkins.SelectMany(s => s.Joints).Distinct();
        if (bones.GroupBy(n => n.Name,StringComparer.OrdinalIgnoreCase).Any(g => string.IsNullOrEmpty(g.Key) || g.Count() > 1))
            issues.Add("骨骼名称为空或重复，建议为需要复用动作的骨骼设置唯一名称。");
    }

    static void Audit(GameObject obj, ICollection<string> issues)
    {
        int total = 0, degenerate = 0;
        foreach (var mesh in obj.Meshes)
        {
            var indices = mesh.Indices;
            var v = mesh.Vertices;
            for (int j = 0; j + 2 < indices.Length && total < AuditLimit; j += 3)
            {
                total++;
                if (InvalidFace(v[indices[j]].Position, v[indices[j+1]].Position, v[indices[j+2]].Position)) degenerate++;
            }
        }
        if (degenerate != 0) issues.Add(InvalidMessage(total,degenerate,obj.Meshes.Sum(m => m.Indices.Length / 3) > total));
    }

    static bool InvalidFace(Vector3 a, Vector3 b, Vector3 c) =>
        Vector3.Cross(b-a,c-a).LengthSquared() is not (> 0 and < float.PositiveInfinity);

    static string InvalidMessage(int total, int count, bool partial) =>
        $"{(partial ? "抽查前 " : "检查 ")}{total} 个三角面，发现 {count} 个退化面。";
}
