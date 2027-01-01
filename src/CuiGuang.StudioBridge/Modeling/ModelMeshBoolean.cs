using System.Numerics;

namespace CuiGuang.StudioBridge.Modeling;

// Clip each surface against the other's solid. A triangle may split into
// several convex polygons, each of which keeps its own material and UVs.
internal static class ModelMeshBoolean
{
    readonly record struct Corner(Vector3 P, Vector2 UV, ModelWeight Skin)
    {
        public Corner To(Corner other, float t)
        {
            var p = Vector3.Lerp(P, other.P, t);
            var uv = Vector2.Lerp(UV, other.UV, t);
            if (Skin == other.Skin) return new(p, uv, Skin);
            Span<int> joints = stackalloc int[Skin.Count + other.Skin.Count];
            Span<float> weights = stackalloc float[joints.Length];
            for (int i = 0; i < joints.Length; i++)
            {
                bool left = i < Skin.Count;
                var skin = left ? Skin : other.Skin;
                int k = left ? i : i - Skin.Count;
                joints[i] = skin.Joint(k);
                weights[i] = skin.Weight(k) * (left ? 1 - t : t);
            }
            return new(p, uv, ModelWeight.From(joints, weights));
        }
    }

    sealed record Polygon(Corner[] Points, Vector3 Normal, int Material);

    static InvalidOperationException TooComplex() =>
        new("布尔运算超出网格计算上限。请先减面或缩小参与运算的范围。");

    internal static ModelDocument Apply(ModelDocument source, string op, int[] operand, int[]? target)
    {
        if (op is not ("union" or "intersect" or "difference"))
            throw new ArgumentException("未知的布尔运算。", nameof(op));
        var tool = operand.ToHashSet();
        var active = target is { Length: > 0 } ? target.ToHashSet() :
            Enumerable.Range(0, source.FaceCount).Where(f => !tool.Contains(f)).ToHashSet();
        if (tool.Count == 0 || active.Count == 0 || active.Overlaps(tool) ||
            tool.Concat(active).Any(f => (uint)f >= source.FaceCount))
            throw new InvalidOperationException("布尔运算需要两个不同的封闭部件。");

        var min = new Vector3(float.PositiveInfinity);
        var max = new Vector3(float.NegativeInfinity);
        foreach (int f in active.Concat(tool))
            for (int i = 0; i < 3; i++)
            {
                var p = source.Vertices[source.Indices[f * 3 + i]];
                min = Vector3.Min(min, p);
                max = Vector3.Max(max, p);
            }
        float tolerance = (max - min).Length() * 1e-6f;
        if (!float.IsFinite(tolerance) || tolerance <= 0)
            throw new InvalidOperationException("布尔部件的尺寸无效。");
        var cut = new Operation(tolerance);
        var a = Solid(source, active);
        var b = Solid(source, tool);
        // Keep coincident faces only once, taking the target's material.
        var surface = cut.Clip(a, b, outside: op != "intersect", aligned: op != "difference");
        var other = cut.Clip(b, a, outside: op == "union", aligned: null);
        if (op == "difference")
            foreach (var face in other) Array.Reverse(face.Points);
        surface.AddRange(other);
        if (surface.Count == 0)
            throw new InvalidOperationException("布尔运算结果为空，请调整部件位置或大小。");

        var result = source.Clone();
        // Retain the unrelated parts with their original UV seams and weights.
        result.DeleteFaces([..active, ..tool]);
        cut.Append(result, surface, min);
        result.Validate();
        return result;
    }

    // Check edges by position, not index: texture seams can split vertices.
    static List<Polygon> Solid(ModelDocument model, HashSet<int> faces)
    {
        var edges = new HashSet<(Vector3,Vector3)>();
        var result = new List<Polygon>(faces.Count);
        double volume = 0;
        var origin = model.Vertices[model.Indices[faces.First() * 3]];
        foreach (int f in faces)
        {
            var v = new Corner[3];
            for (int j = 0; j < 3; j++)
            {
                int i = model.Indices[f * 3 + j];
                v[j] = new(model.Vertices[i], model.UV[i], model.Weights[i]);
            }
            var n = Vector3.Cross(v[1].P - v[0].P, v[2].P - v[0].P);
            if (n.LengthSquared() == 0 || !float.IsFinite(n.LengthSquared()))
                throw new InvalidOperationException("布尔部件含有退化面，请先清理网格。");
            for (int j = 0; j < 3; j++)
                if (!edges.Add((v[j].P, v[(j+1)%3].P)))
                    throw new InvalidOperationException("布尔部件含有重叠边或方向不一致的面。");
            volume += Vector3.Dot(v[0].P - origin, n);
            result.Add(new(v, Vector3.Normalize(n), model.FaceMaterials[f]));
        }
        if (volume == 0 || edges.Any(e => !edges.Contains((e.Item2, e.Item1))))
            throw new InvalidOperationException("布尔运算需要封闭的立体部件，请先封闭开边。");
        if (volume < 0)
            for (int i = 0; i < result.Count; i++)
            {
                Array.Reverse(result[i].Points);
                result[i] = result[i] with { Normal = -result[i].Normal };
            }
        return result;
    }

    sealed class Operation(float epsilon)
    {
        int visits = 32_000_000, splits = 120_000;

        // Build only the BSP branches reached by the surface being clipped.
        // Explicit work stack bounds call depth even for convex triangulations.
        public List<Polygon> Clip(List<Polygon> surface, List<Polygon> solid, bool outside, bool? aligned)
        {
            var result = new List<Polygon>();
            var work = new Stack<(List<Polygon> Faces, List<Polygon> Planes)>();
            work.Push((surface, solid));
            while (work.TryPop(out var batch))
            {
                var plane = batch.Planes[0];
                List<Polygon> front = [], back = [], positive = [], negative = [];
                foreach (var poly in batch.Faces)
                {
                    // A coplanar fragment still has to pass the other planes:
                    // two surfaces on the same plane may only partly overlap.
                    bool keep = aligned.HasValue && (Vector3.Dot(poly.Normal, plane.Normal) > 0) == aligned;
                    Partition(poly, plane, front, back, keep == outside);
                }
                for (int i = 1; i < batch.Planes.Count; i++)
                    Partition(batch.Planes[i], plane, positive, negative, null);
                if (front.Count > 0)
                {
                    if (positive.Count != 0) work.Push((front, positive));
                    else if (outside) result.AddRange(front);
                }
                if (back.Count > 0)
                {
                    if (negative.Count != 0) work.Push((back, negative));
                    else if (!outside) result.AddRange(back);
                }
            }
            return result;
        }

        void Partition(Polygon poly, Polygon plane, List<Polygon> front, List<Polygon> back, bool? onPlane)
        {
            var v = poly.Points;
            if ((visits -= v.Length) < 0 || v.Length > 512) throw TooComplex();
            Span<float> d = stackalloc float[v.Length];
            bool plus = false, minus = false;
            for (int k = 0; k < v.Length; k++)
            {
                float h = Vector3.Dot(v[k].P - plane.Points[0].P, plane.Normal);
                if (MathF.Abs(h) <= epsilon) h = 0;
                d[k] = h;
                plus |= h > 0;
                minus |= h < 0;
            }
            if (!plus || !minus)
            {
                if (plus || (!minus && onPlane == true)) front.Add(poly);
                if (minus || (!plus && onPlane == false)) back.Add(poly);
                return;
            }
            if (--splits < 0) throw TooComplex();
            List<Corner> a = [], b = [];
            for (int k = 0; k < v.Length; k++)
            {
                int j = (k+1)%v.Length;
                if (d[k] >= 0) a.Add(v[k]);
                if (d[k] <= 0) b.Add(v[k]);
                if (d[k] * d[j] < 0)
                {
                    var seam = v[k].To(v[j], d[k] / (d[k] - d[j]));
                    a.Add(seam);
                    b.Add(seam);
                }
            }
            front.Add(poly with { Points = [..a] });
            back.Add(poly with { Points = [..b] });
        }

        public void Append(ModelDocument result, List<Polygon> faces, Vector3 origin)
        {
            // Snap intersections computed from opposite directions before
            // joining T-junctions. Material UVs and weights remain per corner.
            var grid = new Dictionary<(int,int,int), Vector3>();
            Vector3 Snap(Vector3 p)
            {
                var key = (p - origin) / (epsilon * 2);
                int x = (int)MathF.Floor(key.X), y = (int)MathF.Floor(key.Y), z = (int)MathF.Floor(key.Z);
                for (int i = x-1; i <= x+1; i++)
                for (int j = y-1; j <= y+1; j++)
                for (int k = z-1; k <= z+1; k++)
                    if (grid.TryGetValue((i,j,k), out var q) && Vector3.DistanceSquared(p,q) <= 4 * epsilon * epsilon)
                        return q;
                grid[(x,y,z)] = p;
                return p;
            }
            foreach (var face in faces)
                for (int i = 0; i < face.Points.Length; i++)
                    face.Points[i] = face.Points[i] with { P = Snap(face.Points[i].P) };
            var positions = faces.SelectMany(f => f.Points).Select(c => c.P).Distinct().ToArray();
            if (positions.Length > ModelDocument.MaxVertices) throw TooComplex();
            var sorted = new Vector3[3][];
            for (int i = 0; i < 3; i++) sorted[i] = positions.OrderBy(p => p[i]).ToArray();
            var indices = new Dictionary<Vector3,List<int>>();
            int Vertex(Corner c)
            {
                if (!indices.TryGetValue(c.P, out var ids)) indices.Add(c.P, ids = []);
                foreach (int id in ids)
                {
                    if (--visits < 0) throw TooComplex();
                    if (Vector2.DistanceSquared(result.UV[id], c.UV) > 1e-12f) continue;
                    var skin = result.Weights[id];
                    if (skin.Count != c.Skin.Count) continue;
                    int k = 0;
                    while (k < skin.Count && MathF.Abs(skin.Weight(k)-c.Skin.Influence(skin.Joint(k))) < 1e-6f) k++;
                    if (k == skin.Count) return id;
                }
                int index = result.Vertices.Count;
                if (index >= ModelDocument.MaxVertices) throw TooComplex();
                result.Vertices.Add(c.P);
                result.UV.Add(c.UV);
                result.Weights.Add(c.Skin);
                ids.Add(index);
                return index;
            }
            int first = result.FaceCount;
            foreach (var face in faces)
            {
                var loop = new List<Corner>();
                var pts = face.Points;
                for (int i = 0; i < pts.Length; i++)
                {
                    var a = pts[i];
                    var b = pts[(i+1)%pts.Length];
                    if (a.P == b.P) continue;
                    loop.Add(a);
                    AddInterior(loop, sorted, a, b);
                }
                if (loop.Count < 3) continue;
                // A centre fan keeps all edge splits, including collinear ones.
                var center = loop[0];
                if (loop.Count > 3)
                    for (int k = 1; k < loop.Count; k++) center = center.To(loop[k], 1f / (k + 1));
                int start = loop.Count == 3 ? 1 : 0, end = loop.Count == 3 ? 2 : loop.Count;
                for (int k = start; k < end; k++)
                {
                    var a = loop[k];
                    var b = loop[(k+1)%loop.Count];
                    if (Vector3.Cross(a.P - center.P, b.P - center.P).LengthSquared() == 0) continue;
                    if (result.FaceCount >= ModelDocument.MaxFaces) throw TooComplex();
                    result.Indices.Add(Vertex(center));
                    result.Indices.Add(Vertex(a));
                    result.Indices.Add(Vertex(b));
                    result.FaceMaterials.Add(face.Material);
                }
            }
            if (result.FaceCount == first)
                throw new InvalidOperationException("布尔运算没有生成有效的面。");
            // Never commit a cracked solid if two nearly coincident cuts
            // could not be matched with the model's floating-point precision.
            var unmatched = new Dictionary<(int,int), int>();
            for (int i = first * 3; i < result.Indices.Count; i++)
            {
                int next = i % 3 == 2 ? i - 2 : i + 1;
                int a = indices[result.Vertices[result.Indices[i]]][0];
                int b = indices[result.Vertices[result.Indices[next]]][0];
                var edge = a < b ? (a,b) : (b,a);
                int sum = unmatched.GetValueOrDefault(edge) + (a < b ? 1 : -1);
                if (sum == 0) unmatched.Remove(edge);
                else unmatched[edge] = sum;
            }
            if (unmatched.Count != 0)
                throw new InvalidOperationException("布尔结果存在开边，请微调部件位置后重试。");
        }

        // Find the other side's split points in the narrowest coordinate range.
        void AddInterior(List<Corner> loop, Vector3[][] sorted, Corner a, Corner b)
        {
            int start = 0, count = int.MaxValue, axis = 0;
            for (int i = 0; i < 3; i++)
            {
                int lo = LowerBound(sorted[i], i, MathF.Min(a.P[i], b.P[i]) - epsilon);
                int hi = LowerBound(sorted[i], i, MathF.Max(a.P[i], b.P[i]) + epsilon);
                if (hi - lo < count) (start, count, axis) = (lo, hi - lo, i);
            }
            if ((visits -= count) < 0) throw TooComplex();
            var edge = b.P - a.P;
            List<(float T, Vector3 P)>? cuts = null;
            for (int i = start; i < start + count; i++)
            {
                var p = sorted[axis][i];
                if (p == a.P || p == b.P) continue;
                float t = Vector3.Dot(p - a.P, edge) / edge.LengthSquared();
                if (t > 0 && t < 1 && Vector3.DistanceSquared(p, a.P + edge * t) <= epsilon * epsilon)
                    (cuts ??= []).Add((t,p));
            }
            if (cuts == null) return;
            foreach (var (t,p) in cuts.OrderBy(c => c.T)) loop.Add(a.To(b,t) with { P = p });
        }

        static int LowerBound(Vector3[] points, int axis, float limit)
        {
            int lo = 0, hi = points.Length;
            while (hi > lo)
            {
                int mid = (lo + hi) / 2;
                if (points[mid][axis] < limit) lo = mid + 1;
                else hi = mid;
            }
            return lo;
        }
    }

    internal static void CheckBuiltIn()
    {
        var source = new ModelDocument();
        source.AddPrimitive("cube", Vector3.Zero);
        int cutter = source.AddPrimitive("cube", Vector3.UnitX);
        source.Materials.Add(source.Materials[0] with { Name = "切面" });
        for (int i = cutter; i < source.FaceCount; i++) source.FaceMaterials[i] = 1;
        var tool = source.PartFaces(cutter);
        foreach (var (op, expected) in new[] { ("union",12), ("difference",4), ("intersect",4) })
        {
            var result = Apply(source, op, tool, null);
            double volume = 0;
            _ = Solid(result, Enumerable.Range(0,result.FaceCount).ToHashSet());
            for (int i = 0; i < result.Indices.Count; i += 3)
            {
                Vector3 P(int k) => result.Vertices[result.Indices[i+k]];
                volume += Vector3.Dot(P(0), Vector3.Cross(P(1),P(2))) / 6d;
            }
            if (Math.Abs(volume - expected) > .0001 || result.FaceMaterials.Distinct().Count() != 2 ||
                source.FaceCount != 24 || source.Vertices.Count != 16)
                throw new InvalidDataException("内置布尔运算自检失败：" + op);
        }
        var target = source.PartFaces(0);
        source.AddPrimitive("plane", new(0,3,0));
        source.AddBone(-1, Vector3.Zero, Vector3.UnitY);
        source.AddBone(0, Vector3.UnitY, Vector3.UnitY * 2);
        for (int i = 0; i < source.Vertices.Count; i++)
            if (source.Vertices[i].X > 0) source.Weights[i] = ModelWeight.Rigid(1);
        var edited = Apply(source, "difference", tool, target);
        if (edited.FaceCount < 14 || edited.Vertices.Count(p => p.Y == 3) != 4 ||
            !edited.Weights.Any(w => MathF.Abs(w.Influence(1) - .5f) < 1e-6f))
            throw new InvalidDataException("布尔运算未保留其他部件或切点权重。");
    }
}
