using System.Numerics;
using CuiGuang.Core;

internal static class ClusterTreeTests
{
    static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    // Two charts share a geometric border but have separate vertex IDs and
    // opposite UV winding. Shuffle the triangles to exercise spatial partitioning.
    static Mesh Terrain()
    {
        const int size = 128, stride = size + 1;
        var vertices = new Vertex[2 * stride * stride];
        var faces = new (int A, int B, int C)[4 * size * size];
        int count = 0;
        for (int chart = 0; chart < 2; chart++)
        for (int y = 0; y <= size; y++)
        for (int x = 0; x <= size; x++)
        {
            int i = (chart * stride + y) * stride + x;
            float u = x / (float)size, v = y / (float)size;
            float z = .025f * MathF.Cos(18 * (chart + u)) * MathF.Sin(8 * v);
            vertices[i] = new(new(chart + u, v, z), Vector3.UnitZ, Vector4.One, new(chart == 0 ? u : 1 - u, v));
            if (x == size || y == size) continue;
            faces[count++] = (i, i + 1, i + stride);
            faces[count++] = (i + 1, i + 1 + stride, i + stride);
        }
        new Random(721).Shuffle(faces);
        return new(vertices, faces.SelectMany(f => new[] { f.A, f.B, f.C }).ToArray(), new("charts"));
    }

    // Cancel oriented pairs. A crack, a missing triangle or a changed seam
    // leaves at least one extra edge compared to the original mesh.
    static HashSet<(int, int)> Boundary(int[] indices)
    {
        var edges = new HashSet<(int, int)>();
        void Add(int a, int b)
        {
            Check(edges.Remove((b, a)) || edges.Add((a, b)), "Overlapping faces");
        }
        for (int i = 0; i < indices.Length; i += 3)
        {
            int a = indices[i], b = indices[i + 1], c = indices[i + 2];
            Add(a, b);
            Add(b, c);
            Add(c, a);
        }
        return edges;
    }

    internal static void Run()
    {
        var mesh = Terrain();
        var tree = ClusterTree.Build(mesh);
        var nodes = tree.Nodes;
        var indices = tree.Indices;
        var faces = new HashSet<(int, int, int)>();
        for (int i = 0; i < mesh.Indices.Length; i += 3)
            faces.Add((mesh.Indices[i], mesh.Indices[i + 1], mesh.Indices[i + 2]));
        foreach (var n in nodes)
        {
            for (int j = 0; j < n.ChildCount; j++)
                Check(nodes[n.FirstChild + j].Error <= n.Error, "Monotone cluster error");
            if (n.ChildCount == 0) Check(n.IndexCount is > 0 and <= 384 && n.Error == 0, "Leaf budget");
            for (int i = n.FirstIndex; i < n.FirstIndex + n.IndexCount; i += 3)
            {
                int a = indices[i], b = indices[i + 1], c = indices[i + 2];
                if (n.ChildCount == 0) Check(faces.Remove((a, b, c)), "Unique source face");
                var p = mesh.Vertices[a];
                var q = mesh.Vertices[b];
                var r = mesh.Vertices[c];
                Check(Vector3.Cross(q.Position - p.Position, r.Position - p.Position).Z > 0, "Surface winding");
                var ab = q.UV - p.UV;
                var ac = r.UV - p.UV;
                float uvArea = ab.X * ac.Y - ab.Y * ac.X;
                Check(a < mesh.VertexCount / 2 ? uvArea > 0 : uvArea < 0, "Mirrored UV winding");
            }
        }
        Check(faces.Count == 0, "Every source face reached");
        var boundary = Boundary(mesh.Indices);
        var cut = new List<int>();
        void Select(int i, bool mixed)
        {
            var n = nodes[i];
            if (n.ChildCount == 0 || n.IndexCount > 0 && (!mixed || i > 0 && i % 2 == 0))
                cut.AddRange(indices.AsSpan(n.FirstIndex, n.IndexCount));
            else
                for (int j = 0; j < n.ChildCount; j++) Select(n.FirstChild + j, mixed);
        }
        Select(0, false);
        var coarse = cut.ToArray();
        cut.Clear();
        Select(0, true);
        Check(coarse.Length > 0 && coarse.Length < cut.Count && cut.Count < mesh.Indices.Length,
            "Coarse, mixed and full cuts differ");
        Check(Boundary(cut.ToArray()).SetEquals(boundary) && Boundary(coarse).SetEquals(boundary),
            "Mixed detail keeps all exterior and seam edges");

        var original = nodes.ToArray();
        var data = new ClusterData(tree);
        Check(data.Pages.Length > 1, "Multiple geometry pages");
        for (int i = 0; i < original.Length; i++)
        {
            var n = data.Nodes[i];
            if (n.IndexCount == 0) continue;
            var page = data.Pages[data.PageOf[i]];
            for (int j = 0; j < n.IndexCount; j++)
                Check(page.VertexIds[page.Indices[n.FirstIndex + j]] == indices[original[i].FirstIndex + j],
                    "Page indices resolve to source vertices");
        }
        foreach (int[] invalid in new int[][] { [0, 1], [-1, 1, 2], [0, 1, mesh.VertexCount] })
        {
            try { ClusterTree.Build(new(mesh.Vertices, invalid, mesh.Material)); }
            catch (InvalidDataException) { continue; }
            throw new InvalidOperationException("Invalid triangle indices accepted");
        }
        Console.WriteLine("PASS  Cluster coverage / mixed LOD seams / winding / page remapping");
    }
}
