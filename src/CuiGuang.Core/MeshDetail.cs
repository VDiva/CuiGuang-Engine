using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace CuiGuang.Core;

// Keep index sets with the immutable source mesh, never with an animated frame.
// Imported meshes pay for clustering once, before the first camera transition.
internal static class MeshDetail
{
    sealed record Levels(int[] Medium, int[] Far);
    static readonly ConditionalWeakTable<Mesh, Levels> Cache = new();

    public static void Prepare(Mesh mesh)
    {
        if (mesh.Indices.Length >= 300) _ = Indices(mesh, 1);
    }

    public static int[] Indices(Mesh mesh, int level)
    {
        var source = mesh.Pose?.Source ?? mesh;
        if (level == 0 || source.Indices.Length < 300) return source.Indices;
        var levels = Cache.GetValue(source, static m =>
        {
            var min = new Vector3(float.MaxValue);
            var max = new Vector3(float.MinValue);
            foreach (var v in m.FrameVertices)
            {
                min = Vector3.Min(min, v.Position);
                max = Vector3.Max(max, v.Position);
            }
            var size = max - min;
            float longest = MathF.Max(size.X, MathF.Max(size.Y, size.Z));
            return new Levels(Reduce(m, min, longest, 21), Reduce(m, min, longest, 9));
        });
        return level == 1 ? levels.Medium : levels.Far;
    }

    static int[] Reduce(Mesh source, Vector3 min, float longest, int cells)
    {
        var vertices = source.FrameVertices;
        var indices = source.Indices;
        int side = cells + 1, volume = side * side * side;
        float step = MathF.Max(.00001f, longest / cells);
        var pool = ArrayPool<int>.Shared;
        var table = pool.Rent(volume);
        var remap = pool.Rent(vertices.Length);
        var reduced = pool.Rent(indices.Length);
        try
        {
            Array.Clear(table, 0, volume);
            for (int i = 0; i < vertices.Length; i++)
            {
                var p = (vertices[i].Position - min) / step;
                int key = (Math.Clamp((int)p.Z, 0, cells) * side + Math.Clamp((int)p.Y, 0, cells)) * side
                    + Math.Clamp((int)p.X, 0, cells);
                if (table[key] == 0) table[key] = i + 1;
                remap[i] = table[key] - 1;
            }
            int count = 0;
            for (int i = 0; i + 2 < indices.Length; i += 3)
            {
                int a = remap[indices[i]], b = remap[indices[i+1]], c = remap[indices[i+2]];
                if (a == b || b == c || c == a) continue;
                reduced[count++] = a; reduced[count++] = b; reduced[count++] = c;
            }
            return count == 0 || count == indices.Length ? indices : reduced.AsSpan(0, count).ToArray();
        }
        finally
        {
            pool.Return(table);
            pool.Return(remap);
            pool.Return(reduced);
        }
    }
}
