using System.IO;
using System.Numerics;
using static CuiGuang.Modeling.TriangleEdges;

namespace CuiGuang.Modeling;

internal static class TriangleEdges
{
    internal static (int A, int B) Edge(int a, int b) => a < b ? (a, b) : (b, a);
    internal static int Next(int k) => k % 3 == 2 ? k - 2 : k + 1;
    internal static int Prev(int k) => k % 3 == 0 ? k + 2 : k - 1;

    // Opposite directed half-edge at each triangle corner. Leave boundaries
    // and non-manifold edges unpaired so tools cannot bridge unrelated fans.
    internal static int[] Opposites(IReadOnlyList<int> ids)
    {
        var opposite = new int[ids.Count];
        Array.Fill(opposite, -1);
        var first = new Dictionary<(int,int), int>();
        for (int k = 0; k < ids.Count; ++k)
        {
            int a = ids[k], b = ids[Next(k)];
            var edge = Edge(a, b);
            if (first.TryAdd(edge, k)) continue;
            int other = first[edge];
            if (other < 0) continue;
            if (opposite[other] >= 0 || ids[other] == a)
            {
                if (opposite[other] >= 0) opposite[opposite[other]] = -1;
                opposite[other] = first[edge] = -1;
                continue;
            }
            opposite[k] = other;
            opposite[other] = k;
        }
        return opposite;
    }
}

internal static class SmartUv
{
    public static (int[] SourceVertices, Vector2[] UV, int[] Indices) Project(
        IReadOnlyList<Vector3> vertices, IReadOnlyList<int> indices, float margin = .01f)
        => Layout(vertices, indices, null, [], "smart", margin, int.MaxValue);

    readonly record struct Island(int First, int End, Vector2 Min, Vector2 Size);

    // Each UV seam needs its own vertices because the document stores one UV
    // per vertex. Preserve face order, material slots and all skin influences.
    internal static (int[] SourceVertices, Vector2[] UV, int[] Indices) Layout(
        IReadOnlyList<Vector3> vertices, IReadOnlyList<int> ids, IReadOnlyList<Vector2>? existingUV,
        HashSet<(int,int)> seams, string op, float margin, int maxVertices)
    {
        if (!(margin is >= 0 and < .5f)) throw new InvalidOperationException("UV 边距应在 0 和 0.5 之间。");
        if (ids.Count == 0 || ids.Count % 3 != 0 || ids.Any(i => (uint)i >= vertices.Count))
            throw new InvalidDataException("UV 展开需要有效的三角形索引。");
        var opposite = Opposites(ids);
        var indices = new int[ids.Count];
        var chart = new int[ids.Count / 3];
        var source = new List<int>();
        var uv = new List<Vector2>();
        Vector3 Normal(int face)
        {
            var p = vertices[ids[3*face]];
            var n = Vector3.Cross(vertices[ids[3*face+1]] - p, vertices[ids[3*face+2]] - p);
            if (n.LengthSquared() == 0 || !float.IsFinite(n.LengthSquared()))
                throw new InvalidOperationException("请先清理退化三角面，再展开 UV。");
            return Vector3.Normalize(n);
        }
        var islands = new List<Island>();
        var mapped = new Dictionary<int,int>();
        var queue = new Queue<int>();
        bool Seam(int k) => seams.Contains(Edge(ids[k], ids[Next(k)]));
        for (int seed = 0; seed < chart.Length; ++seed)
        {
            if (chart[seed] != 0) continue;
            int first = source.Count;
            int region = islands.Count + 1;
            var normal = Normal(seed);
            var origin = vertices[ids[3*seed]];
            var u = Vector3.Normalize(vertices[ids[3*seed+1]] - origin);
            var v = Vector3.Cross(normal, u);
            Vector2 ProjectVertex(int id)
            {
                if (op == "pack") return existingUV![id];
                var direction = vertices[id] - origin;
                return new(Vector3.Dot(direction, u), Vector3.Dot(direction, v));
            }
            mapped.Clear();
            int Map(int id, Vector2 tex)
            {
                if (!mapped.TryGetValue(id, out int index))
                {
                    index = source.Count;
                    if (index >= maxVertices) throw new InvalidOperationException("UV 展开将超出工作台顶点上限。");
                    source.Add(id);
                    uv.Add(tex);
                    mapped.Add(id, index);
                }
                return index;
            }
            for (int k = 3*seed; k < 3*seed+3; ++k) indices[k] = Map(ids[k], ProjectVertex(ids[k]));
            queue.Enqueue(seed);
            chart[seed] = region;
            while (queue.TryDequeue(out int f))
            {
                for (int k = 3*f; k < 3*f+3; ++k)
                {
                    int j = opposite[k];
                    if (j < 0 || chart[j/3] != 0 || Seam(k)) continue;
                    int next = Next(j), last = Prev(j);
                    // A different path around a fan must not rejoin a seam.
                    bool Blocked(int e) => opposite[e] >= 0 && chart[opposite[e]/3] == region && Seam(e);
                    if (Blocked(next) || Blocked(last)) continue;
                    int a = indices[Next(k)], b = indices[k], c = ids[last];
                    Vector2 tex;
                    if (op == "unwrap")
                    {
                        // Unfold the next triangle around the common edge using
                        // its 3D edge lengths. Split the chart on incompatible
                        // closures instead of flattening a curved fan to a point.
                        var start = vertices[ids[j]];
                        var ab = Vector3.Normalize(vertices[ids[next]] - start);
                        var ac = vertices[c] - start;
                        var dir = Vector2.Normalize(uv[b] - uv[a]);
                        var perp = new Vector2(-dir.Y, dir.X);
                        tex = uv[a] + dir * Vector3.Dot(ab, ac) + perp * Vector3.Cross(ab, ac).Length();
                        if (mapped.TryGetValue(c, out int existing) &&
                            Vector2.DistanceSquared(tex, uv[existing]) > ac.LengthSquared() * 1e-6f) continue;
                    }
                    else
                    {
                        // Limit smart projection against the seed to prevent a
                        // slowly curving surface from folding over itself.
                        if (op == "smart" && Vector3.Dot(normal, Normal(j/3)) < .42261827f) continue;
                        tex = ProjectVertex(c);
                    }
                    indices[j] = a;
                    indices[next] = b;
                    indices[last] = Map(c, tex);
                    chart[j/3] = region;
                    queue.Enqueue(j/3);
                }
            }

            var min = new Vector2(float.PositiveInfinity);
            var max = new Vector2(float.NegativeInfinity);
            for (int i = first; i < uv.Count; ++i)
            {
                min = Vector2.Min(min, uv[i]);
                max = Vector2.Max(max, uv[i]);
            }
            islands.Add(new(first, uv.Count, min, max-min));
        }
        Pack(uv, islands, margin);
        return ([.. source], [.. uv], indices);
    }

    static void Pack(List<Vector2> uv, List<Island> islands, float margin)
    {
        // A common scale keeps relative texel density. Shelves are filled by
        // decreasing height. Rotate tall charts 90 degrees without reflection.
        static float Height(Island x) => Math.Min(x.Size.X, x.Size.Y);
        islands.Sort((a,b) => Height(b).CompareTo(Height(a)));
        float largest = islands.Max(x => Math.Max(x.Size.X, x.Size.Y));
        if (!(largest > 0) || !float.IsFinite(largest))
            throw new InvalidOperationException("没有有效的 UV 坐标，请先展开模型。");
        float gap = Math.Min(margin, .25f / MathF.Ceiling(MathF.Sqrt(islands.Count)));
        bool Fit(float scale, bool apply)
        {
            float x = gap, y = gap, height = 0;
            foreach (var island in islands)
            {
                var size = island.Size;
                float w = Math.Max(size.X, size.Y) * scale;
                float h = Height(island) * scale;
                if (x + w > 1 - gap)
                {
                    x = gap;
                    y += height + gap;
                    height = 0;
                }
                if (x + w > 1 - gap || y + h > 1 - gap) return false;
                if (apply)
                {
                    for (int i = island.First; i < island.End; ++i)
                    {
                        var tex = uv[i] - island.Min;
                        if (size.Y > size.X) tex = new(tex.Y, size.X - tex.X);
                        uv[i] = new Vector2(x,y) + tex * scale;
                    }
                }
                height = Math.Max(height, h);
                x += w + gap;
            }
            return true;
        }
        float lo = 0, hi = 1 / largest;
        for (int i = 0; i < 25; ++i)
        {
            float mid = (lo+hi) * .5f;
            if (Fit(mid, false)) lo = mid;
            else hi = mid;
        }
        if (lo <= 0 || !Fit(lo, true)) throw new InvalidOperationException("UV 排布失败，请减小间距。");
    }
}
