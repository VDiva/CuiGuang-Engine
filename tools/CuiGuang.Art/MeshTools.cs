using System.Numerics;
using CuiGuang.Core;

namespace CuiGuang.Art;

internal static class MeshTools
{
    public static Vector3 Normal(Vector3 v) => v.LengthSquared() < 1e-15f ? Vector3.UnitY : Vector3.Normalize(v);

    public static MaterialSlot Effective(GameObject obj, int i)
    {
        var m = obj.Meshes[i];
        var s = obj.MaterialSlots.GetValueOrDefault(i)?.Clone() ?? new MaterialSlot();
        s.Tint ??= obj.Tint;
        if (s.Roughness < 0) s.Roughness = obj.Roughness < 0 ? m.Material.Roughness : obj.Roughness;
        if (s.Metallic < 0) s.Metallic = obj.Metallic < 0 ? m.Material.Metallic : obj.Metallic;
        if (s.Emission < 0) s.Emission = m.Material.Emission;
        if (s.Albedo == null && m.BaseColorBgra != null)
            s.Albedo = new TextureMap("底色", m.TextureWidth, m.TextureHeight, m.BaseColorBgra);
        return s;
    }

    // A merged object retains distinct material slots. Meshes with identical slots share a single index buffer.
    readonly record struct Key(Material Material, Vector4? Tint, float Metallic, float Roughness, float Emission,
        Vector2 Tiling, Vector2 Offset, float Strength, TextureMap? Albedo, TextureMap? Normal, TextureMap? Orm);

    public static Scene Process(Scene scene, bool merge)
    {
        var result = new Scene();
        var merged = new GameObject("合并网格") { Source = "model" };
        var groups = new Dictionary<Key, (MaterialSlot slot, List<Vertex> vertices, List<int> indices)>();
        foreach (var obj in scene.Objects.Where(o => o.Meshes.Count > 0))
        {
            var matrix = obj.World;
            if (!Matrix4x4.Invert(matrix, out var inverse)) throw new InvalidDataException($"{obj.Name} 的缩放不能为零。");
            bool flip = matrix.GetDeterminant() < 0;
            var normals = Matrix4x4.Transpose(inverse);
            for (int m = 0; m < obj.Meshes.Count; m++)
            {
                var mesh = obj.Meshes[m];
                var slot = Effective(obj, m);
                var key = new Key(mesh.Material, slot.Tint, slot.Metallic, slot.Roughness, slot.Emission,
                    slot.Tiling, slot.Offset, slot.NormalStrength, slot.Albedo, slot.Normal, slot.Orm);
                var vertices = mesh.Vertices.Select(v => v with
                {
                    Position = Vector3.Transform(v.Position, matrix),
                    Normal = Normal(Vector3.TransformNormal(v.Normal, normals))
                }).ToArray();
                var indices = mesh.Indices.ToArray();
                if (flip)
                    for (int i = 0; i < indices.Length; i += 3) (indices[i + 1], indices[i + 2]) = (indices[i + 2], indices[i + 1]);
                if (merge)
                {
                    if (!groups.TryGetValue(key, out var group)) groups.Add(key, group = (slot, [], []));
                    int start = group.vertices.Count;
                    group.indices.AddRange(indices.Select(k => k + start));
                    group.vertices.AddRange(vertices);
                }
                else
                {
                    foreach (var piece in Islands(vertices, indices, mesh.Material))
                    {
                        if (result.Objects.Count >= 9997) throw new InvalidDataException("拆分后超过 9997 个对象。");
                        var center = (piece.Vertices.Select(v => v.Position).Aggregate(Vector3.Min)
                                    + piece.Vertices.Select(v => v.Position).Aggregate(Vector3.Max)) * .5f;
                        for (int i = 0; i < piece.Vertices.Length; i++)
                            piece.Vertices[i] = piece.Vertices[i] with { Position = piece.Vertices[i].Position - center };
                        var item = new GameObject($"{obj.Name} · {result.Objects.Count + 1}") { Position = center, Source = "model" };
                        item.Meshes.Add(piece);
                        item.MaterialSlots[0] = slot;
                        result.Objects.Add(item);
                    }
                }
            }
        }
        if (merge)
        {
            foreach (var (key, group) in groups)
            {
                merged.MaterialSlots[merged.Meshes.Count] = group.slot;
                merged.Meshes.Add(new(group.vertices.ToArray(), group.indices.ToArray(), key.Material));
            }
            result.Objects.Add(merged);
        }
        return result;
    }

    // Group by shared geometric positions. Coincident positions on UV seams stay connected.
    static IEnumerable<Mesh> Islands(Vertex[] vertices, int[] indices, Material material)
    {
        var links = Enumerable.Range(0, indices.Length / 3).ToArray();
        var owner = new Dictionary<Vector3, int>();
        int Root(int i)
        {
            while (i != links[i]) i = links[i] = links[links[i]];
            return i;
        }
        for (int i = 0; i < indices.Length; i++)
        {
            var p = vertices[indices[i]].Position;
            if (!owner.TryAdd(p, i / 3)) links[Root(i / 3)] = Root(owner[p]);
        }
        foreach (var group in Enumerable.Range(0, links.Length).GroupBy(Root))
        {
            var remap = new Dictionary<int, int>();
            var v = new List<Vertex>(); var t = new List<int>();
            foreach (int tri in group)
                for (int a = 0; a < 3; a++)
                {
                    int original = indices[tri * 3 + a];
                    if (remap.TryAdd(original, v.Count)) v.Add(vertices[original]);
                    t.Add(remap[original]);
                }
            yield return new(v.ToArray(), t.ToArray(), material);
        }
    }
}
