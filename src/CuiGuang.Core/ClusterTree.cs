using System.Numerics;
using System.Runtime.InteropServices;

namespace CuiGuang.Core;

/// <summary>
/// Object-space hierarchy for an immutable triangle mesh. Each cut uses the original
/// vertex stream. A branch with no representative indices must be visited recursively.
/// </summary>
internal sealed class ClusterTree
{
    public readonly record struct Node(Vector3 Center, Vector3 Extents, float Error,
        int FirstIndex, int IndexCount, int FirstChild, int ChildCount);

    public Node[] Nodes { get; }
    public int[] Indices { get; }

    internal ClusterTree(Node[] nodes, int[] indices) => (Nodes, Indices) = (nodes, indices);

    const int LeafTriangles = 128, Branching = 4;

    // Interleave the centroid coordinates to keep nearby triangles in the same
    // subtree, independent of triangle order in the asset. The low bits break ties.
    static uint Spread(float coordinate)
    {
        uint x = (uint)Math.Clamp(coordinate, 0, 1023);
        x = (x | x << 16) & 0x030000ff;
        x = (x | x << 8) & 0x0300f00f;
        x = (x | x << 4) & 0x030c30c3;
        return (x | x << 2) & 0x09249249;
    }

    static ulong[] SpatialOrder(Vertex[] vertices, int[] indices)
    {
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        foreach (int i in indices)
        {
            if ((uint)i >= vertices.Length) throw new InvalidDataException("无效的三角形索引。");
            var p = vertices[i].Position;
            min = Vector3.Min(min, p);
            max = Vector3.Max(max, p);
        }
        var extent = max - min;
        float scale = 1023 / MathF.Max(1e-20f, MathF.Max(extent.X, MathF.Max(extent.Y, extent.Z)));
        var order = new ulong[indices.Length / 3];
        for (int i = 0; i < indices.Length; i += 3)
        {
            Vector3 centroid = (vertices[indices[i]].Position + vertices[indices[i+1]].Position
                + vertices[indices[i+2]].Position) / 3;
            Vector3 p = (centroid - min) * scale;
            uint key = Spread(p.X) | Spread(p.Y) << 1 | Spread(p.Z) << 2;
            order[i / 3] = ((ulong)key << 32) | (uint)i;
        }
        Array.Sort(order);
        return order;
    }

    public static ClusterTree Build(Mesh mesh)
    {
        var source = mesh.Indices;
        if (source.Length == 0) return new([default], []);
        if (source.Length % 3 != 0) throw new InvalidDataException("三角形索引数必须是 3 的倍数。");
        var vertices = mesh.FrameVertices;
        var order = SpatialOrder(vertices, source);
        int leaves = (order.Length + LeafTriangles - 1) / LeafTriangles;
        int count = leaves;
        for (int n = leaves; n > 1; )
        {
            n = (n + Branching - 1) / Branching;
            count += n;
        }

        var nodes = new Node[count];
        var indices = new List<int>(source.Length);
        int start = count - leaves;
        for (int leaf = 0; leaf < leaves; leaf++)
        {
            int first = indices.Count;
            Vector3 min = new(float.MaxValue), max = new(float.MinValue);
            int end = Math.Min((leaf + 1) * LeafTriangles, order.Length);
            for (int t = leaf * LeafTriangles; t < end; t++)
            {
                int offset = (int)order[t];
                for (int k = 0; k < 3; k++)
                {
                    int index = source[offset + k];
                    var p = vertices[index].Position;
                    min = Vector3.Min(min, p);
                    max = Vector3.Max(max, p);
                    indices.Add(index);
                }
            }
            var center = (min + max) * .5f;
            nodes[start + leaf] = new(center, Vector3.Max(max - center, center - min),
                0, first, indices.Count - first, 0, 0);
        }

        var reducer = new Reducer(vertices, source.Length);
        for (int width = leaves; width > 1; )
        {
            int parents = (width + Branching - 1) / Branching;
            for (int p = 0; p < parents; p++)
            {
                int child = start + p * Branching;
                int children = Math.Min(Branching, width - p * Branching);
                Vector3 min = new(float.MaxValue), max = new(float.MinValue);
                float error = 0;
                reducer.Clear();
                for (int i = child; i < child + children; i++)
                {
                    var part = nodes[i];
                    min = Vector3.Min(min, part.Center - part.Extents);
                    max = Vector3.Max(max, part.Center + part.Extents);
                    error = MathF.Max(error, part.Error);
                    reducer.Gather(nodes, indices, i);
                }
                int first = indices.Count;
                if (children > 1) error += reducer.Reduce(indices);
                var center = (min + max) * .5f;
                nodes[start - parents + p] = new(center, Vector3.Max(max - center, center - min),
                    error, first, indices.Count - first, child, children);
            }
            start -= parents;
            width = parents;
        }
        return new(nodes, indices.ToArray());
    }

    // Edge collapses use only the group's own triangles. A vertex can disappear
    // only if it has a closed, consistently oriented fan in that group. This keeps
    // every boundary edge (including split UVs/normals) identical across LODs.
    sealed class Reducer(Vertex[] vertices, int indexCount)
    {
        // Bound scratch space and avoid retrying a whole mesh of disconnected
        // or unsimplifiable faces at every coarser level.
        const int Limit = VirtualGeometry.PageIndices, MaxFan = 32;
        readonly int[] head = new int[vertices.Length], visited = new int[vertices.Length];
        readonly int[] corners = new int[Math.Min(Limit, indexCount)], next = new int[Math.Min(Limit, indexCount)];
        int count, pass;

        public void Clear() => count = 0;

        public void Gather(Node[] nodes, List<int> indices, int n)
        {
            if (count > Limit) return;
            var node = nodes[n];
            if (node.IndexCount == 0)
            {
                for (int i = 0; i < node.ChildCount; i++) Gather(nodes, indices, node.FirstChild + i);
                return;
            }
            if (count + node.IndexCount <= Limit)
                CollectionsMarshal.AsSpan(indices).Slice(node.FirstIndex, node.IndexCount).CopyTo(corners.AsSpan(count));
            count += node.IndexCount;
        }

        public float Reduce(List<int> output)
        {
            if (count > Limit) return 0;
            for (int i = 0; i < count; i++) head[corners[i]] = -1;
            for (int i = 0; i < count; i++)
            {
                int v = corners[i];
                next[i] = head[v];
                head[v] = i;
            }
            int original = count, remaining = count;
            float error = 0;
            Span<int> ring = stackalloc int[MaxFan];
            for (int round = 0; round < 5 && remaining > original / 3; round++)
            {
                int before = remaining;
                float maxError = 0;
                pass++;
                for (int i = 0; i < count; i++)
                {
                    int v = corners[i];
                    if (v < 0 || visited[v] == pass) continue;
                    visited[v] = pass;
                    int size = ClosedFan(v, ring);
                    if (size == 0) continue;
                    var fan = ring[..size];
                    if (!TryCollapse(v, fan, out float cost)) continue;
                    // No two collapsed vertices share a triangle within this pass.
                    foreach (int u in fan) visited[u] = pass;
                    remaining -= 6;
                    maxError = MathF.Max(maxError, cost);
                }
                if (remaining == before) break;
                error += maxError;
            }
            // A near-duplicate level costs memory without helping much. Its parent
            // can still merge the children, removing more interior edges.
            if (remaining > original * 3 / 4) return 0;
            for (int i = 0; i < count; i++)
                if (corners[i] >= 0) output.Add(corners[i]);
            return error;
        }

        static int Next(int i) => i % 3 == 2 ? i - 2 : i + 1;
        static int Prev(int i) => i % 3 == 0 ? i + 2 : i - 1;

        // Each live incident face contributes a directed link a -> b. Require
        // exactly one cycle. Open chains, bow ties and high valence stay locked.
        int ClosedFan(int v, Span<int> ring)
        {
            Span<int> ends = stackalloc int[MaxFan];
            int size = 0;
            for (int i = head[v]; i >= 0; i = next[i])
            {
                if (corners[i] < 0) continue;
                int a = corners[Next(i)], b = corners[Prev(i)];
                if (size == MaxFan || a == v || b == v || a == b || ring[..size].Contains(a)) return 0;
                ring[size] = a;
                ends[size++] = b;
            }
            if (size < 3) return 0;
            int current = ring[0];
            for (int i = 0; i < size; i++)
            {
                int j = ring[..size].IndexOf(current);
                if (j < 0) return 0;
                current = ends[j];
                if (current == ring[0]) return i + 1 == size ? size : 0;
            }
            return 0;
        }

        bool TryCollapse(int v, Span<int> fan, out float cost)
        {
            var p = vertices[v].Position;
            int target = -1;
            float distance = float.MaxValue;
            foreach (int u in fan)
            {
                float d = Vector3.DistanceSquared(p, vertices[u].Position);
                if (d < distance && d > 0) (target, distance) = (u, d);
            }
            cost = 0;
            if (target < 0) return false;
            // Normal displacement estimates visible shape error. A small tangential
            // term retains fine tessellation near the eye even on a planar patch.
            float squared = distance / 256;
            var move = vertices[target].Position - p;
            int left = -1, right = -1;
            for (int i = head[v]; i >= 0; i = next[i])
            {
                if (corners[i] < 0) continue;
                int a = corners[Next(i)], b = corners[Prev(i)];
                var pa = vertices[a].Position - p;
                var pb = vertices[b].Position - p;
                var normal = Vector3.Cross(pa, pb);
                float length = normal.LengthSquared();
                if (length <= 0) return false;
                if (a == target) { left = b; continue; }
                if (b == target) { right = a; continue; }
                var after = Vector3.Cross(pa - move, pb - move);
                float alignment = Vector3.Dot(normal, after);
                if (alignment <= .01f * length || alignment * alignment < .25f * length * after.LengthSquared())
                    return false;
                // A sequence of individually valid 3D moves must not invert a
                // texture chart or fold a smooth surface against its vertex normals.
                var normals = vertices[a].Normal + vertices[b].Normal;
                if (Vector3.Dot(normal, normals) * Vector3.Dot(after, normals) < 0) return false;
                var uv = vertices[a].UV;
                var edge = vertices[b].UV - uv;
                var beforeUv = vertices[v].UV - uv;
                var afterUv = vertices[target].UV - uv;
                float area = edge.X * beforeUv.Y - edge.Y * beforeUv.X;
                float newArea = edge.X * afterUv.Y - edge.Y * afterUv.X;
                if (area != 0 && area * newArea <= 0) return false;
                float height = Vector3.Dot(move, normal);
                squared = MathF.Max(squared, height * height / length);
            }
            // The two endpoints may share only the two opposite vertices.
            // Reject a tetrahedron as well, since it would fold into a double face.
            for (int i = head[target]; i >= 0; i = next[i])
            {
                if (corners[i] < 0) continue;
                int a = corners[Next(i)], b = corners[Prev(i)];
                if (a == v || b == v) continue;
                if (a != left && a != right && fan.Contains(a) ||
                    b != left && b != right && fan.Contains(b) ||
                    fan.Length == 3 && (a == left && b == right || a == right && b == left)) return false;
            }
            for (int i = head[v], following; i >= 0; i = following)
            {
                following = next[i];
                if (corners[i] < 0) continue;
                int a = Next(i), b = Prev(i);
                if (corners[a] == target || corners[b] == target)
                    corners[i] = corners[a] = corners[b] = -1;
                else
                {
                    corners[i] = target;
                    next[i] = head[target];
                    head[target] = i;
                }
            }
            cost = MathF.Sqrt(squared);
            return true;
        }
    }
}
