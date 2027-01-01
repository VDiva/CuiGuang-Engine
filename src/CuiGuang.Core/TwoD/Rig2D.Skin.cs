using System.Numerics;

namespace CuiGuang.Core;

/// <summary>Position in the influencing bone's bind space. Distinct local positions
/// are retained when importing meshes whose weighted anchors do not coincide.</summary>
public sealed class RigWeight2D
{
    public string Bone { get; set; } = "";
    public float X { get; set; }
    public float Y { get; set; }
    public float Weight { get; set; }
}

public sealed class RigVertex2D
{
    public float U { get; set; }
    public float V { get; set; }
    public List<RigWeight2D> Weights { get; set; } = [];
}

public sealed class RigMesh2D
{
    public List<RigVertex2D> Vertices { get; set; } = [];
    public int[] Triangles { get; set; } = [];

    public void Validate(Rig2D rig)
    {
        if (Vertices is not { Count: >= 3 and <= 4096 } ||
            Triangles is not { Length: >= 3 and <= 24576 } || Triangles.Length % 3 != 0)
            throw new InvalidDataException("蒙皮网格须包含 3 至 4096 个顶点和 1 至 8192 个三角形。");
        var names = rig.Bones.Select(b => b.Name).ToHashSet();
        var used = new HashSet<string>();
        foreach (var v in Vertices)
        {
            if (v == null || v.U is not (>= 0 and <= 1) || v.V is not (>= 0 and <= 1) ||
                v.Weights is not { Count: >= 1 and <= 8 })
                throw new InvalidDataException("顶点 UV 应在 0 至 1 之间，且每个顶点应绑定 1 至 8 根骨骼。");
            used.Clear();
            float sum = 0;
            foreach (var w in v.Weights)
            {
                if (w == null || !names.Contains(w.Bone) || !used.Add(w.Bone) ||
                    w.Weight is not (> 0 and <= 1) || !(Math.Abs(w.X) <= 1e7f && Math.Abs(w.Y) <= 1e7f))
                    throw new InvalidDataException("网格权重无效，请检查引用的骨骼、局部坐标、重复项和权重值。");
                sum += w.Weight;
            }
            if (Math.Abs(sum - 1) > .0001f) throw new InvalidDataException("同一顶点的权重和应为 1。");
        }
        for (int i = 0; i < Triangles.Length; i += 3)
        {
            int a = Triangles[i], b = Triangles[i + 1], c = Triangles[i + 2];
            if ((uint)a >= Vertices.Count || (uint)b >= Vertices.Count || (uint)c >= Vertices.Count ||
                a == b || b == c || c == a)
                throw new InvalidDataException("三角形需要三个不同且有效的顶点索引。");
        }
    }

    internal static Dictionary<string, Matrix3x2> Transforms(Rig2D rig, Matrix3x2[] pose)
    {
        var transforms = new Dictionary<string, Matrix3x2>(rig.Bones.Count, StringComparer.Ordinal);
        for (int i = 0; i < rig.Bones.Count; i++) transforms.Add(rig.Bones[i].Name, pose[i]);
        return transforms;
    }

    internal Vector2 DeformVertex(int index, Dictionary<string, Matrix3x2> transforms)
    {
        Vector2 point = default;
        foreach (var w in Vertices[index].Weights)
            point += Vector2.Transform(new(w.X, w.Y), transforms[w.Bone]) * w.Weight;
        return point;
    }

    public Vector2[] Deform(Rig2D rig, Matrix3x2[] pose)
    {
        var transforms = Transforms(rig, pose);
        var points = new Vector2[Vertices.Count];
        for (int i = 0; i < points.Length; i++) points[i] = DeformVertex(i, transforms);
        return points;
    }

    // Boundary first, clockwise in texture coordinates. The triangle has one apex
    // rather than a row of coincident vertices, and ellipses use a square-to-disk map.
    internal static RigMesh2D Grid(string shape, int columns, int rows)
    {
        var mesh = new RigMesh2D();
        int[,] ids = new int[columns + 1, rows + 1];
        void Add(int x, int y)
        {
            float u = (float)x / columns, v = (float)y / rows;
            if (shape == "ellipse")
            {
                float a = 2 * u - 1, b = 2 * v - 1;
                u = .5f + .5f * a * MathF.Sqrt(1 - b * b * .5f);
                v = .5f + .5f * b * MathF.Sqrt(1 - a * a * .5f);
            }
            else if (shape == "triangle") u = .5f + (u - .5f) * v;
            ids[x, y] = mesh.Vertices.Count;
            mesh.Vertices.Add(new() { U = u, V = v });
        }
        Add(0, 0);
        if (shape != "triangle") for (int x = 1; x <= columns; x++) Add(x, 0);
        for (int y = 1; y <= rows; y++) Add(columns, y);
        for (int x = columns - 1; x >= 0; x--) Add(x, rows);
        for (int y = rows - 1; y > 0; y--) Add(0, y);
        for (int y = 1; y < rows; y++)
            for (int x = 1; x < columns; x++) Add(x, y);

        var triangles = new List<int>(columns * rows * 6);
        for (int y = 0; y < rows; y++)
            for (int x = 0; x < columns; x++)
            {
                int a = ids[x, y], b = ids[x + 1, y], c = ids[x + 1, y + 1], d = ids[x, y + 1];
                if (a != b) triangles.AddRange([a, b, c]);
                triangles.AddRange([a, c, d]);
            }
        mesh.Triangles = triangles.ToArray();
        return mesh;
    }
}

public sealed partial class Rig2D
{
    int[] SkinBones(string[] bones)
    {
        if (bones.Length == 0)
            return Enumerable.Range(0, Bones.Count).Where(i => !Ik.Any(ik => ik.Target == Bones[i].Name)).ToArray();
        int[] indices = Array.ConvertAll(bones, BoneIndex);
        if (indices.Contains(-1) || indices.Distinct().Count() != indices.Length)
            throw new InvalidDataException("请指定角色中已有且不重复的蒙皮骨骼。");
        return indices;
    }

    static Matrix3x2[] InverseBind(Matrix3x2[] pose) => Array.ConvertAll(pose, matrix =>
        Matrix3x2.Invert(matrix, out var inverse) ? inverse : throw new InvalidDataException("骨骼绑定矩阵不可逆。"));

    float DistanceSquared(Vector2 point, Matrix3x2[] pose, int i)
    {
        var start = pose[i].Translation;
        var segment = Vector2.TransformNormal(new(Bones[i].Length, 0), pose[i]);
        float along = Math.Clamp(Vector2.Dot(point - start, segment) / Math.Max(1e-12f, segment.LengthSquared()), 0, 1);
        return Vector2.DistanceSquared(point, start + segment * along);
    }

    RigWeight2D Anchor(int index, Matrix3x2[] inverse, Vector2 point, float weight)
    {
        var anchor = Vector2.Transform(point, inverse[index]);
        return new() { Bone = Bones[index].Name, X = anchor.X, Y = anchor.Y, Weight = weight };
    }

    /// <summary>Bind a generated grid or redistribute weights on an existing mesh.
    /// Existing triangle topology, UVs and the visible rest position are preserved.</summary>
    public void AutoBind(RigSlot2D slot, string[] bones, int columns = 8, int rows = 6, int influences = 4, float falloff = 2)
    {
        if (columns is < 1 or > 63 || rows is < 1 or > 63 || influences is < 1 or > 8 || falloff is not (>= .1f and <= 8))
            throw new InvalidDataException("网格分段应在 1 至 63 之间，每点 1 至 8 根骨骼，距离衰减为 0.1 至 8。");
        int[] candidates = SkinBones(bones);
        if (candidates.Length == 0) throw new InvalidDataException("没有可参与蒙皮的骨骼。");
        var bind = Pose(null, 0);
        var inverse = InverseBind(bind);
        var mesh = slot.Mesh ?? RigMesh2D.Grid(slot.Shape, columns, rows);
        Vector2[]? positions = slot.Mesh?.Deform(this, bind);
        var world = slot.World(this, bind);
        // A length-relative softening radius lets both segments influence the elbow.
        float soft = Math.Max(.5f, candidates.Average(i => Bones[i].Length) * .12f);
        int count = Math.Min(candidates.Length, influences);
        var ranked = new (float Distance, int Index)[candidates.Length];
        var next = new RigMesh2D { Triangles = mesh.Triangles };
        for (int i = 0; i < mesh.Vertices.Count; i++)
        {
            var v = mesh.Vertices[i];
            var point = positions?[i] ?? Vector2.Transform(new(v.U - .5f, .5f - v.V), world);
            for (int j = 0; j < candidates.Length; j++)
                ranked[j] = (DistanceSquared(point, bind, candidates[j]) + soft * soft, candidates[j]);
            Array.Sort(ranked);
            float sum = 0;
            var weighted = new RigVertex2D { U = v.U, V = v.V };
            for (int j = 0; j < count; j++)
            {
                float factor = MathF.Pow(ranked[0].Distance / ranked[j].Distance, falloff * .5f);
                if (factor < 1e-6f) break;
                weighted.Weights.Add(Anchor(ranked[j].Index, inverse, point, factor));
                sum += factor;
            }
            foreach (var item in weighted.Weights) item.Weight /= sum;
            next.Vertices.Add(weighted);
        }
        next.Validate(this);
        slot.Mesh = next;
    }

    /// <summary>Add or remove weight under a smooth radial brush in character bind pixels.
    /// Any remaining influence is shared proportionally among the other bones.</summary>
    public int PaintWeights(RigSlot2D slot, string bone, float x, float y, float radius, float strength)
    {
        int index = BoneIndex(bone);
        if (index < 0 || !float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(radius) ||
            radius <= 0 || strength is not (>= -1 and <= 1))
            throw new InvalidDataException("请指定有效骨骼和笔心，半径须为正数，强度为 -1 至 1。");
        var mesh = slot.Mesh ?? throw new InvalidDataException("请先给附件绑定网格。");
        var bind = Pose(null, 0);
        var inverse = InverseBind(bind);
        var positions = mesh.Deform(this, bind);
        int[]? otherBones = null;
        var edits = new List<(RigVertex2D Vertex, List<RigWeight2D> Weights)>();
        for (int i = 0; i < positions.Length; i++)
        {
            var point = positions[i];
            float t = 1 - Vector2.Distance(point, new(x, y)) / radius;
            if (t <= 0) continue;
            var vertex = mesh.Vertices[i];
            var current = vertex.Weights.Find(w => w.Bone == bone);
            float old = current?.Weight ?? 0;
            float amount = Math.Clamp(old + strength * t * t * (3 - 2 * t), 0, 1);
            if (amount == old) continue;
            // Imported weights may have distinct bind positions. Keep their relative
            // offsets and recenter the new weighted average on the visible rest point.
            Vector2 shift = default;
            var blend = new List<(int Index, float Weight, Vector2 Offset)>(8);
            void Add(int n, float weight, RigWeight2D? previous = null)
            {
                var offset = previous == null ? Vector2.Zero :
                    Vector2.Transform(new(previous.X, previous.Y), bind[n]) - point;
                shift += offset * weight;
                blend.Add((n, weight, offset));
            }
            if (amount > 0) Add(index, amount, current);
            if (amount < 1)
            {
                var rest = vertex.Weights.Where(w => w.Bone != bone).OrderByDescending(w => w.Weight)
                    .Take(8 - blend.Count).ToArray();
                if (rest.Length == 0)
                {
                    otherBones ??= SkinBones([]).Where(n => n != index).ToArray();
                    if (otherBones.Length == 0) continue;
                    int neighbor = otherBones.MinBy(n => DistanceSquared(point, bind, n));
                    Add(neighbor, 1 - amount);
                }
                else
                {
                    float sum = rest.Sum(w => w.Weight);
                    foreach (var w in rest)
                    {
                        float fraction = w.Weight / sum * (1 - amount);
                        if (fraction > 0) Add(BoneIndex(w.Bone), fraction, w);
                    }
                }
            }
            var weights = new List<RigWeight2D>(blend.Count);
            foreach (var entry in blend)
                weights.Add(Anchor(entry.Index, inverse, point + (entry.Offset - shift), entry.Weight));
            if (weights.Any(w => !(Math.Abs(w.X) <= 1e7f && Math.Abs(w.Y) <= 1e7f)))
                throw new InvalidDataException("蒙皮局部坐标越界。");
            edits.Add((vertex, weights));
        }
        foreach (var edit in edits) edit.Vertex.Weights = edit.Weights;
        return edits.Count;
    }
}
