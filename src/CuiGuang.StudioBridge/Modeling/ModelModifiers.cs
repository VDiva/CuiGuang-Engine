using System.Numerics;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelDocument
{
    // In a consistently wound triangle (a,b,c), going around a takes b to c.
    // One walk must cover the entire fan, including at an open boundary. This
    // rejects two shells welded at just one corner as well as non-manifold edges.
    Dictionary<(int A, int B), int> Neighbors(int[] faces, List<Vector3>? relaxed = null)
    {
        static InvalidOperationException InvalidMesh() =>
            new("选区含退化面、重复面、非流形边或不连续的顶点，请先修复网格。");
        var next = new Dictionary<(int A, int B), int>(faces.Length * 3);
        var degree = new int[Vertices.Count];
        var first = new int[Vertices.Count];
        var boundary = new bool[Vertices.Count];
        void Visit(int a, int b, int c)
        {
            if (!next.TryAdd((a,b), c) || next.TryGetValue((b,a), out int other) && other == c)
                throw InvalidMesh();
            first[a] = b;
            degree[a]++;
        }
        foreach (int f in faces)
        {
            if (FaceNormal(f) == Vector3.Zero) throw InvalidMesh();
            int a = Indices[3*f], b = Indices[3*f+1], c = Indices[3*f+2];
            Visit(a,b,c); Visit(b,c,a); Visit(c,a,b);
        }
        foreach (var (a,b) in next.Keys)
        {
            if (next.ContainsKey((b,a))) continue;
            if (boundary[a]) throw InvalidMesh();
            boundary[a] = true;
            first[a] = b;
        }
        for (int i = 0; i < degree.Length; i++)
        {
            int n = degree[i], v = first[i];
            if (n == 0) continue;
            Vector3 sum = default;
            for (int j = 0; j < n; j++)
            {
                if (j > 0 && v == first[i]) throw InvalidMesh();
                sum += Vertices[v];
                if (!next.TryGetValue((i,v), out v)) throw InvalidMesh();
            }
            if (boundary[i] ? next.ContainsKey((i,v)) : v != first[i]) throw InvalidMesh();
            if (relaxed == null) continue;
            if (boundary[i])
                relaxed[i] = Vertices[i] * .75f + (Vertices[first[i]] + Vertices[v]) * .125f;
            else
            {
                float t = .375f + .25f * MathF.Cos(MathF.Tau / n);
                float beta = (.625f - t*t) / n;
                relaxed[i] = Vertices[i] * (1 - n*beta) + sum * beta;
            }
            CheckPosition(relaxed[i]);
        }
        return next;
    }

    // One Loop subdivision step. Read all stencils from the unmodified mesh.
    // Preserve existing vertex and face numbers, appending the other three
    // children of each triangle so an explicitly selected part stays selected.
    public void SmoothSubdivide(int face = -1)
    {
        if (FaceCount == 0) throw new InvalidOperationException("请先创建网格。");
        var faces = face == -1 ? Enumerable.Range(0, FaceCount).ToArray() : PartFaces(face);
        int finalCount = FaceCount + 3 * faces.Length;
        CheckSize(Vertices.Count, finalCount);
        var points = new List<Vector3>(Vertices);
        var opposite = Neighbors(faces, points);
        var coords = new List<Vector2>(UV);
        var weights = new List<ModelWeight>(Weights);
        var result = new List<int>(finalCount * 3);
        result.AddRange(Indices);
        var materials = new List<int>(finalCount);
        materials.AddRange(FaceMaterials);
        var edges = new Dictionary<(int, int), int>();
        int Split(int a, int b, int c)
        {
            var edge = Edge(a,b);
            if (edges.TryGetValue(edge, out int id)) return id;
            id = points.Count;
            CheckSize(id + 1, finalCount);
            edges.Add(edge, id);
            var p = (Vertices[a] + Vertices[b]) * .5f;
            if (opposite.TryGetValue((b,a), out int d))
                p = p * .75f + (Vertices[c] + Vertices[d]) * .125f;
            CheckPosition(p);
            points.Add(p);
            coords.Add(Vector2.Lerp(UV[a], UV[b], .5f));
            weights.Add(ModelWeight.Midpoint(Weights[a], Weights[b]));
            return id;
        }
        foreach (int f in faces)
        {
            int a = Indices[3*f], b = Indices[3*f+1], c = Indices[3*f+2];
            int ab = Split(a,b,c), bc = Split(b,c,a), ca = Split(c,a,b);
            result[3*f+1] = ab;
            result[3*f+2] = ca;
            result.AddRange([ab,b,bc, ca,bc,c, ab,bc,ca]);
            int slot = FaceMaterials[f];
            materials.AddRange([slot, slot, slot]);
        }
        (Vertices, UV, Weights, Indices, FaceMaterials) = (points, coords, weights, result, materials);
    }

    public int CopyPart(int face, Vector3 offset, int count = 1, int mirrorAxis = -1,
        int rotationAxis = -1, float stepDegrees = 0, Vector3 pivot = default)
    {
        CheckPosition(offset);
        CheckPosition(pivot);
        if (count < 1 || mirrorAxis is < -1 or > 2 || rotationAxis is < -1 or > 2 ||
            !float.IsFinite(stepDegrees) || rotationAxis < 0 && stepDegrees != 0)
            throw new InvalidOperationException("请检查副本数量、镜像轴和旋转参数。");
        int first = FaceCount;
        var faces = PartFaces(face);
        var ids = Corners(faces).Order().ToArray();
        if (count > (MaxVertices - Vertices.Count) / ids.Length || count > (MaxFaces - first) / faces.Length)
            throw new InvalidOperationException("复制后会超过工作台的顶点或三角面数量上限。");
        var local = new int[Vertices.Count];
        for (int i = 0; i < ids.Length; i++) local[ids[i]] = i;
        var points = new Vector3[ids.Length * count];
        Vector3 axis = default;
        if (rotationAxis >= 0) axis[rotationAxis] = 1;
        // Compute from the source for every repetition, avoiding accumulated
        // rotation error. Validate all results before touching the document.
        for (int copy = 1; copy <= count; copy++)
        {
            float angle = (float)((double)stepDegrees * copy % 360) * (MathF.PI / 180);
            var rotation = rotationAxis < 0 ? Quaternion.Identity : Quaternion.CreateFromAxisAngle(axis, angle);
            for (int i = 0; i < ids.Length; i++)
            {
                var p = Vertices[ids[i]];
                if (mirrorAxis >= 0) p[mirrorAxis] = 2 * pivot[mirrorAxis] - p[mirrorAxis];
                if (rotationAxis >= 0) p = pivot + Vector3.Transform(p - pivot, rotation);
                p += offset * copy;
                CheckPosition(p);
                points[(copy-1)*ids.Length+i] = p;
            }
        }
        for (int copy = 0; copy < count; copy++)
        {
            int start = Vertices.Count + copy * ids.Length;
            foreach (int id in ids)
            {
                UV.Add(UV[id]);
                Weights.Add(Weights[id]);
            }
            foreach (int f in faces)
            {
                int a = local[Indices[3*f]], b = local[Indices[3*f+1]], c = local[Indices[3*f+2]];
                if (mirrorAxis >= 0) (b,c) = (c,b);
                Indices.AddRange([start+a, start+b, start+c]);
                FaceMaterials.Add(FaceMaterials[f]);
            }
        }
        Vertices.AddRange(points);
        return first;
    }

    public void Inset(int face, float amount, float depth)
    {
        if (!(amount is > 0 and < 1) || !float.IsFinite(depth))
            throw new InvalidOperationException("内插比例须大于 0 且小于 1，请输入有效的凹凸深度。");
        var normal = FaceNormal(face);
        int[] group = FaceGroup(face);
        var edges = Neighbors(group);
        var rim = edges.Keys.Where(e => !edges.ContainsKey((e.B,e.A))).ToArray();
        if (rim.Length == 0) throw new InvalidOperationException("选区没有可内插的边界。");
        Vector3 center = default;
        Vector2 uvCenter = default;
        foreach (var (a,_) in rim)
        {
            center += Vertices[a] / rim.Length;
            uvCenter += UV[a] / rim.Length;
        }
        // Shrinking around a common center only works when the center is on
        // the inside of every boundary edge. Reject holes and folded rims.
        foreach (var (a,b) in rim)
        {
            var cross = Vector3.Cross(Vertices[b] - Vertices[a], center - Vertices[a]);
            if (Vector3.Dot(normal, cross) <= 0)
                throw new InvalidOperationException("选区含孔洞或凹角，请选择可向中心收缩的面。");
        }
        float span = rim.Max(e => Vector3.Distance(Vertices[e.A], center));
        if (MathF.Abs(depth) <= Math.Max(1, 2*span) * 1e-5f)
            throw new InvalidOperationException("凹凸深度太小，内面会与外圈重合。");
        var target = center + normal * depth;
        CheckPosition(target);
        // Extrusion already handles interior vertices, skin weights, winding
        // and the per-edge material for the ring. Contract just the new cap.
        Extrude(face, depth);
        foreach (int id in Corners(group))
        {
            Vertices[id] = Vector3.Lerp(Vertices[id], target, amount);
            UV[id] = Vector2.Lerp(UV[id], uvCenter, amount);
        }
    }
}
