using System.Numerics;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelDocument
{
    static void CheckSize(int vertices, int faces)
    {
        if (vertices > MaxVertices || faces > MaxFaces)
            throw new InvalidOperationException($"模型最多支持 {MaxVertices} 个顶点和 {MaxFaces} 个三角面。");
    }

    public int AddPrimitive(string shape, Vector3 center, float size = 2)
    {
        CheckPosition(center);
        if (!float.IsFinite(size) || size < 1e-5f) throw new InvalidDataException("模型尺寸必须为正数。");
        int start = Vertices.Count, first = FaceCount;
        var points = new List<Vector3>();
        var uv = new List<Vector2>();
        var triangles = new List<int>();
        int Add(Vector3 p, float u, float v)
        {
            var position = center + p * (size * .5f);
            CheckPosition(position);
            points.Add(position);
            uv.Add(new(u, v));
            return points.Count - 1;
        }
        void Tri(int a, int b, int c)
        {
            triangles.Add(start + a);
            triangles.Add(start + b);
            triangles.Add(start + c);
        }
        void Quad(int a, int b, int c, int d) { Tri(a, b, c); Tri(a, c, d); }
        const int sides = 24, bands = 12;
        switch (shape)
        {
            case "cube":
                foreach (float z in new[] { -1f, 1f })
                {
                    float u = z > 0 ? .25f : 0, v = z > 0 ? .25f : 0;
                    Add(new(-1, -1, z), u, v + .75f);
                    Add(new( 1, -1, z), u + .75f, v + .75f);
                    Add(new( 1,  1, z), u + .75f, v);
                    Add(new(-1,  1, z), u, v);
                }
                Quad(4, 5, 6, 7); Quad(1, 0, 3, 2);
                Quad(7, 6, 2, 3); Quad(0, 1, 5, 4);
                Quad(5, 1, 2, 6); Quad(0, 4, 7, 3);
                break;
            case "plane":
                Add(new(-1, 0, -1), 0, 0); Add(new(-1, 0, 1), 0, 1);
                Add(new(1, 0, 1), 1, 1); Add(new(1, 0, -1), 1, 0);
                Quad(0, 1, 2, 3);
                break;
            case "sphere":
            case "cylinder":
                bool ball = shape == "sphere";
                int rings = ball ? bands - 1 : 2;
                int top = Add(Vector3.UnitY, .5f, 0), bottom = Add(-Vector3.UnitY, .5f, 1);
                int Ring(int row, int column) => 2 + row * sides + column % sides;
                for (int i = 0; i < rings; ++i)
                {
                    float v = ball ? (i + 1f) / bands : i;
                    float radius = ball ? MathF.Sin(v * MathF.PI) : 1;
                    float y = ball ? MathF.Cos(v * MathF.PI) : 1 - i * 2;
                    for (int j = 0; j < sides; ++j)
                    {
                        float u = (float)j / sides;
                        float angle = u * MathF.Tau;
                        Add(new(radius * MathF.Cos(angle), y, radius * MathF.Sin(angle)), u, ball ? v : .2f + .6f * v);
                    }
                }
                for (int j = 0; j < sides; ++j)
                {
                    Tri(top, Ring(0, j + 1), Ring(0, j));
                    Tri(bottom, Ring(rings - 1, j), Ring(rings - 1, j + 1));
                    for (int i = 0; i < rings - 1; ++i)
                        Quad(Ring(i, j), Ring(i, j + 1), Ring(i + 1, j + 1), Ring(i + 1, j));
                }
                break;
            default: throw new InvalidDataException("未知的基础形状。");
        }
        CheckSize(start + points.Count, first + triangles.Count / 3);
        Vertices.AddRange(points);
        UV.AddRange(uv);
        Weights.AddRange(Enumerable.Repeat(ModelWeight.Rigid(0), points.Count));
        Indices.AddRange(triangles);
        FaceMaterials.AddRange(Enumerable.Repeat(0, triangles.Count / 3));
        return first;
    }

    public void MoveVertex(int id, Vector3 delta)
    {
        if ((uint)id >= Vertices.Count) throw new InvalidOperationException("请先选择顶点。");
        var next = Vertices[id] + delta;
        CheckPosition(next);
        Vertices[id] = next;
    }

    static (int, int) Edge(int a, int b) => a < b ? (a, b) : (b, a);

    Vector3 Cross(int face)
    {
        int k = 3 * face;
        var a = Vertices[Indices[k]];
        return Vector3.Cross(Vertices[Indices[k + 1]] - a, Vertices[Indices[k + 2]] - a);
    }

    public Vector3 FaceNormal(int face)
    {
        if ((uint)face >= FaceCount) throw new InvalidOperationException("请先选择面。");
        var n = Cross(face);
        if (n.LengthSquared() == 0) return Vector3.Zero;
        CheckPosition(n);
        return Vector3.Normalize(n);
    }

    sealed class FaceSets(int count)
    {
        readonly int[] parents = Enumerable.Range(0, count).ToArray();

        public int Root(int i)
        {
            while (i != parents[i]) i = parents[i] = parents[parents[i]];
            return i;
        }

        public void Join(int a, int b) => parents[Root(a)] = Root(b);

        public int[] Members(int face)
        {
            int root = Root(face);
            return Enumerable.Range(0, parents.Length).Where(i => Root(i) == root).ToArray();
        }
    }

    public int[] PartFaces(int face)
    {
        if ((uint)face >= FaceCount) throw new InvalidOperationException("请先选择部件上的一个面。");
        return ConnectedFaces().Members(face);
    }

    public IGrouping<int,int>[] Parts() => Enumerable.Range(0, FaceCount).GroupBy(ConnectedFaces().Root).ToArray();

    FaceSets ConnectedFaces()
    {
        // Vertex identity defines a part. Two solids can touch or overlap
        // without being welded, while a single welded corner connects a part.
        var sets = new FaceSets(FaceCount);
        var first = new int[Vertices.Count];
        Array.Fill(first, -1);
        for (int k = 0; k < Indices.Count; ++k)
        {
            int vertex = Indices[k], triangle = k / 3;
            if (first[vertex] < 0) first[vertex] = triangle;
            else sets.Join(triangle, first[vertex]);
        }
        return sets;
    }

    public int[] FaceGroup(int face)
    {
        if(Polygons.FirstOrDefault(p=>p.Contains(face)) is {} polygon)return Enumerable.Range(polygon.First,polygon.Loop.Length-2).ToArray();
        var quad=Quads.FirstOrDefault(q=>q.F==face||q.G==face);
        if(quad!=null && quad.Valid(this))return [quad.F,quad.G];
        // Only join triangles sharing a full edge, not coincident shells or
        // disconnected polygons on the same plane. Compare to the seed normal.
        var normal = FaceNormal(face);
        if (normal == Vector3.Zero) return [face];
        int k = 3 * face;
        var origin = Vertices[Indices[k]];
        float tolerance = 1e-5f * Math.Max(1, Math.Max(Vector3.Distance(origin, Vertices[Indices[k + 1]]),
            Vector3.Distance(origin, Vertices[Indices[k + 2]])));
        bool OnPlane(int index) => MathF.Abs(Vector3.Dot(Vertices[index] - origin, normal)) <= tolerance;
        var sets = new FaceSets(FaceCount);
        var edges = new Dictionary<(int, int), int>();
        void Connect(int a, int b, int f)
        {
            var edge = Edge(a, b);
            if (edges.TryGetValue(edge, out int other)) sets.Join(f, other);
            else edges.Add(edge, f);
        }
        for (int i = 0; i < FaceCount; ++i)
        {
            int a = Indices[3 * i], b = Indices[3 * i + 1], c = Indices[3 * i + 2];
            if (i != face && (!OnPlane(a) || !OnPlane(b) || !OnPlane(c) || Vector3.Dot(normal, FaceNormal(i)) < .99999f))
                continue;
            Connect(a, b, i); Connect(b, c, i); Connect(c, a, i);
        }
        return sets.Members(face);
    }

    HashSet<int> Corners(int[] faces)
    {
        var result = new HashSet<int>();
        foreach (int face in faces)
            for (int k = 3 * face; k < 3 * face + 3; ++k) result.Add(Indices[k]);
        return result;
    }

    public void MoveFace(int face, Vector3 delta)
    {
        var ids = Corners(FaceGroup(face));
        foreach (int id in ids) CheckPosition(Vertices[id] + delta);
        foreach (int id in ids) Vertices[id] += delta;
    }

    public int Extrude(int face, float distance)
    {
        var normal = FaceNormal(face);
        if (normal == Vector3.Zero || !float.IsFinite(distance) || MathF.Abs(distance) < 1e-7f)
            throw new InvalidOperationException("请选择有效的面并输入非零挤出距离。");
        var group = FaceGroup(face);
        var edges = new Dictionary<(int, int), (int A, int B, int Material, bool Interior)>();
        void Visit(int a, int b, int material)
        {
            var edge = Edge(a, b);
            if (edges.TryAdd(edge, (a, b, material, false))) return;
            var other = edges[edge];
            if (other.Interior || other.A == a) throw new InvalidOperationException("选区含重叠或非流形边，无法挤出。");
            edges[edge] = (a, b, material, true);
        }
        foreach (int f in group)
        {
            int a = Indices[3 * f], b = Indices[3 * f + 1], c = Indices[3 * f + 2];
            int material = FaceMaterials[f];
            Visit(a, b, material); Visit(b, c, material); Visit(c, a, material);
        }
        var rim = edges.Values.Where(e => !e.Interior).ToArray();
        if (rim.Length == 0) throw new InvalidOperationException("选区没有可挤出的边界。");
        var boundary = new HashSet<int>();
        foreach (var (a, b, _, _) in rim)
        {
            boundary.Add(a);
            boundary.Add(b);
        }
        CheckSize(Vertices.Count + boundary.Count, FaceCount + rim.Length * 2);
        var offset = normal * distance;
        var ids = Corners(group);
        foreach (int id in ids) CheckPosition(Vertices[id] + offset);
        // Reuse internal vertices. Duplicate only the boundary and never build
        // walls along a tessellation edge within the selected polygon.
        var copies = new Dictionary<int, int>(boundary.Count);
        foreach (int id in boundary)
        {
            copies.Add(id, Vertices.Count);
            Vertices.Add(Vertices[id] + offset);
            UV.Add(UV[id]);
            Weights.Add(Weights[id]);
        }
        foreach (int id in ids)
            if (!copies.ContainsKey(id)) Vertices[id] += offset;
        foreach (int f in group)
            for (int k = 3 * f; k < 3 * f + 3; ++k)
                if (copies.TryGetValue(Indices[k], out int copy)) Indices[k] = copy;
        foreach (var (a, b, material, _) in rim)
        {
            Indices.AddRange([a, b, copies[b], a, copies[b], copies[a]]);
            FaceMaterials.Add(material);
            FaceMaterials.Add(material);
        }
        return face;
    }

    public void DeleteFace(int face) => DeleteFaces(FaceGroup(face));

    public void DeletePart(int face)
    {
        var faces = PartFaces(face);
        if (faces.Length == FaceCount) throw new InvalidOperationException("请至少保留一个网格部件。");
        DeleteFaces(faces);
    }

    internal void DeleteFaces(int[] faces)
    {
        var removed = faces.ToHashSet();
        var remaining = new List<int>(Indices.Count - removed.Count * 3);
        var materials = new List<int>(FaceCount - removed.Count);
        var used = new bool[Vertices.Count];
        for (int k = 0; k < Indices.Count; ++k)
            if (!removed.Contains(k / 3))
            {
                if (k % 3 == 0) materials.Add(FaceMaterials[k / 3]);
                used[Indices[k]] = true;
                remaining.Add(Indices[k]);
            }
        var map = new int[Vertices.Count];
        int count = 0;
        for (int i = 0; i < used.Length; ++i)
        {
            if (!used[i]) continue;
            map[i] = count;
            Vertices[count] = Vertices[i];
            UV[count] = UV[i];
            Weights[count++] = Weights[i];
        }
        Vertices.RemoveRange(count, Vertices.Count - count);
        UV.RemoveRange(count, UV.Count - count);
        Weights.RemoveRange(count, Weights.Count - count);
        for (int i = 0; i < remaining.Count; ++i) remaining[i] = map[remaining[i]];
        Indices = remaining;
        FaceMaterials = materials;
    }

    public void Subdivide()
    {
        if (FaceCount == 0) throw new InvalidOperationException("请先创建网格。");
        CheckSize(Vertices.Count, FaceCount * 4);
        var points = new List<Vector3>(Vertices);
        var coords = new List<Vector2>(UV);
        var weights = new List<ModelWeight>(Weights);
        var result = new List<int>(Indices.Count * 4);
        var materials = new List<int>(FaceCount * 4);
        var edges = new Dictionary<(int, int), int>();
        int Mid(int a, int b)
        {
            var edge = Edge(a, b);
            if (edges.TryGetValue(edge, out int existing)) return existing;
            CheckSize(points.Count + 1, FaceCount * 4);
            int i = points.Count;
            edges.Add(edge, i);
            points.Add(Vector3.Lerp(Vertices[a], Vertices[b], .5f));
            coords.Add(Vector2.Lerp(UV[a], UV[b], .5f));
            weights.Add(ModelWeight.Midpoint(Weights[a], Weights[b]));
            return i;
        }
        for (int k = 0; k < Indices.Count; k += 3)
        {
            int a = Indices[k], b = Indices[k + 1], c = Indices[k + 2];
            int ab = Mid(a, b), bc = Mid(b, c), ca = Mid(c, a);
            result.AddRange([a, ab, ca, ab, b, bc, ca, bc, c, ab, bc, ca]);
            for (int child = 0; child < 4; child++) materials.Add(FaceMaterials[k / 3]);
        }
        FaceMaterials = materials;
        (Vertices, UV, Weights, Indices) = (points, coords, weights, result);
    }
}
