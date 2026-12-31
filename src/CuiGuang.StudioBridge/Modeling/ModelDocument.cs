using System.Numerics;

namespace CuiGuang.StudioBridge.Modeling;

internal readonly record struct ModelWeight(int Joint0, int Joint1, float Weight0)
{
    public float Weight1 => 1 - Weight0;
    public static ModelWeight Rigid(int joint) => new(joint, joint, 1);

    // Each endpoint may contribute two different joints. Combine equal joints
    // before reducing to the two strongest influences at the new midpoint.
    public static ModelWeight Midpoint(ModelWeight a, ModelWeight b)
    {
        if (a == b) return a;
        Span<int> ids = [a.Joint0, a.Joint1, b.Joint0, b.Joint1];
        Span<float> weights = [a.Weight0, a.Weight1, b.Weight0, b.Weight1];
        for (int i = 0; i < 4; i++)
            for (int j = i + 1; j < 4; j++)
                if (ids[i] == ids[j]) { weights[i] += weights[j]; weights[j] = 0; }
        int first = 0, second = 1;
        if (weights[1] > weights[0]) (first, second) = (1, 0);
        for (int i = 2; i < 4; i++)
            if (weights[i] > weights[first]) (first, second) = (i, first);
            else if (weights[i] > weights[second]) second = i;
        return weights[second] == 0 ? Rigid(ids[first])
            : new(ids[first], ids[second], weights[first] / (weights[first] + weights[second]));
    }
}

// Rest positions are in model space. Keys are local rotations relative to rest.
internal sealed record ModelBone(string Name, int Parent, Vector3 Head, Vector3 Tail);

internal sealed partial class ModelDocument
{
    public const int MaxVertices = 250_000, MaxFaces = 500_000, MaxBones = 256,
        MaxFrame = 1_000_000, MaxKeys = 16_384;
    public List<Vector3> Vertices { get; set; } = [];
    public List<Vector2> UV { get; set; } = [];
    public List<int> Indices { get; set; } = [];
    public List<ModelWeight> Weights { get; set; } = [];
    public List<ModelBone> Bones { get; set; } = [];
    public SortedDictionary<int, Quaternion[]> Keys { get; set; } = [];
    public int Fps { get; set; } = 24;
    public int FaceCount => Indices.Count / 3;

    public ModelDocument Clone()
    {
        var copy = new ModelDocument
        {
            Vertices = [.. Vertices], UV = [.. UV], Indices = [.. Indices],
            Materials = [.. Materials], FaceMaterials = [.. FaceMaterials],
            Weights = [.. Weights], Bones = [.. Bones], Fps = Fps
        };
        foreach (var (frame, pose) in Keys) copy.Keys.Add(frame, [.. pose]);
        return copy;
    }

    static void CheckPosition(Vector3 v)
    {
        if (!float.IsFinite(v.LengthSquared())) throw new InvalidDataException("模型坐标超出有效范围。");
    }

    static void CheckBone(Vector3 head, Vector3 tail)
    {
        CheckPosition(head);
        CheckPosition(tail);
        if (Vector3.DistanceSquared(head, tail) < 1e-12f) throw new InvalidDataException("骨骼首尾不能重合。");
    }

    static Quaternion Rotation(Quaternion q)
    {
        float n = q.LengthSquared();
        if (!float.IsFinite(n) || n < 1e-12f) throw new InvalidDataException("骨骼旋转无效。");
        return Quaternion.Normalize(q);
    }

    void CheckJoint(int joint)
    {
        if ((uint)joint >= Bones.Count) throw new InvalidOperationException("请先选择骨骼。");
    }

    public void Validate()
    {
        if (Vertices == null || UV == null || Indices == null || Weights == null || Bones == null || Keys == null)
            throw new InvalidDataException("模型数据不完整。");
        CheckSize(Vertices.Count, FaceCount);
        CheckMaterials();
        if (UV.Count != Vertices.Count || Weights.Count != Vertices.Count || Indices.Count % 3 != 0 ||
            Indices.Any(i => (uint)i >= Vertices.Count))
            throw new InvalidDataException("模型顶点、纹理坐标、权重或面索引不匹配。");
        foreach (var v in Vertices) CheckPosition(v);
        if (UV.Any(v => !float.IsFinite(v.X) || !float.IsFinite(v.Y)))
            throw new InvalidDataException("纹理坐标无效。");
        if (Bones.Count > MaxBones) throw new InvalidDataException($"最多支持 {MaxBones} 根骨骼。");
        foreach (var b in Bones)
        {
            if (b == null || string.IsNullOrWhiteSpace(b.Name) || b.Parent < -1 || b.Parent >= Bones.Count)
                throw new InvalidDataException("骨骼名称或父级无效。");
            CheckBone(b.Head, b.Tail);
        }
        for (int i = 0; i < Bones.Count; ++i)
            for (int j = i, depth = 0; j != -1; j = Bones[j].Parent)
                if (++depth > Bones.Count) throw new InvalidDataException("骨骼层级存在循环。");
        foreach (var w in Weights)
            if (!float.IsFinite(w.Weight0) || w.Weight0 is < 0 or > 1 ||
                Bones.Count != 0 && ((uint)w.Joint0 >= Bones.Count || (uint)w.Joint1 >= Bones.Count))
                throw new InvalidDataException("顶点绑定的骨骼或权重无效。");
        if (Fps is < 1 or > 240 || Keys.Count > MaxKeys) throw new InvalidDataException("动画帧率或关键帧数量超出范围。");
        foreach (var (frame, pose) in Keys)
        {
            if (frame is < 0 or > MaxFrame || pose == null || pose.Length != Bones.Count)
                throw new InvalidDataException("动画关键帧与骨架不匹配。");
            foreach (var q in pose) Rotation(q);
        }
    }

    public int AddBone(int parent, Vector3 head, Vector3 tail)
    {
        if (parent != -1) CheckJoint(parent);
        if (Bones.Count >= MaxBones) throw new InvalidOperationException($"最多支持 {MaxBones} 根骨骼。");
        CheckBone(head, tail);
        int id = Bones.Count;
        Bones.Add(new($"Bone.{id + 1:000}", parent, head, tail));
        if (id == 0) BindRigid(0);
        foreach (int frame in Keys.Keys.ToArray()) Keys[frame] = [.. Keys[frame], Quaternion.Identity];
        return id;
    }

    public void BindRigid(int joint)
    {
        CheckJoint(joint);
        for (int i = 0; i < Weights.Count; ++i) Weights[i] = ModelWeight.Rigid(joint);
    }

    public void BindPart(int face, int bone)
    {
        CheckJoint(bone);
        foreach (int vertex in Corners(PartFaces(face))) Weights[vertex] = ModelWeight.Rigid(bone);
    }

    static float BoneDistanceSquared(Vector3 p, ModelBone b)
    {
        var axis = b.Tail - b.Head;
        float t = Math.Clamp(Vector3.Dot(p - b.Head, axis) / axis.LengthSquared(), 0, 1);
        return Vector3.DistanceSquared(p, b.Head + t * axis);
    }

    public void AutoWeights()
    {
        if (Bones.Count == 0) throw new InvalidOperationException("请先创建骨骼。");
        if (Bones.Count == 1) { BindRigid(0); return; }
        for (int i = 0; i < Vertices.Count; ++i)
        {
            float d0 = float.PositiveInfinity, d1 = float.PositiveInfinity;
            int j0 = 0, j1 = 0;
            for (int j = 0; j < Bones.Count; ++j)
            {
                float d = BoneDistanceSquared(Vertices[i], Bones[j]);
                if (d < d0) (d0, j0, d1, j1) = (d, j, d0, j0);
                else if (d < d1) (d1, j1) = (d, j);
            }
            // Inverse squared distances. A vertex at a shared joint splits evenly.
            Weights[i] = new(j0, j1, d1 < 1e-12f ? .5f : 1 / (1 + d0 / d1));
        }
    }

    public void SetKey(int frame, Quaternion[] rotations)
    {
        if (Bones.Count == 0 || rotations.Length != Bones.Count) throw new InvalidOperationException("姿势与当前骨架不匹配。");
        if (frame is < 0 or > MaxFrame || Keys.Count >= MaxKeys && !Keys.ContainsKey(frame))
            throw new InvalidOperationException("关键帧超出范围。");
        Keys[frame] = rotations.Select(Rotation).ToArray();
    }

    public Quaternion[] Sample(float frame)
    {
        if (!float.IsFinite(frame)) throw new InvalidDataException("动画帧无效。");
        if (Keys.Count == 0) return Enumerable.Repeat(Quaternion.Identity, Bones.Count).ToArray();
        var previous = Keys.First();
        foreach (var next in Keys)
        {
            if (frame <= next.Key)
            {
                if (previous.Key == next.Key || frame == next.Key) return next.Value.Select(Rotation).ToArray();
                float t = (frame - previous.Key) / (next.Key - previous.Key);
                var result = new Quaternion[Bones.Count];
                for (int j = 0; j < result.Length; ++j)
                    result[j] = Quaternion.Slerp(Rotation(previous.Value[j]), Rotation(next.Value[j]), t);
                return result;
            }
            previous = next;
        }
        return previous.Value.Select(Rotation).ToArray();
    }

    public Matrix4x4[] SkinMatrices(Quaternion[] pose)
    {
        if (pose.Length != Bones.Count) throw new InvalidOperationException("姿势与当前骨架不匹配。");
        var result = new Matrix4x4[Bones.Count];
        var state = new byte[Bones.Count];
        Matrix4x4 Evaluate(int index)
        {
            CheckJoint(index);
            if (state[index] == 2) return result[index];
            if (state[index] == 1) throw new InvalidDataException("骨骼层级存在循环。");
            state[index] = 1;
            var b = Bones[index];
            // Row vectors. Pivot around the bind head, then apply the parent's
            // skin transform. This is inverseBind * animatedWorld.
            var local = Matrix4x4.CreateTranslation(-b.Head) * Matrix4x4.CreateFromQuaternion(Rotation(pose[index]))
                * Matrix4x4.CreateTranslation(b.Head);
            result[index] = b.Parent == -1 ? local : local * Evaluate(b.Parent);
            state[index] = 2;
            return result[index];
        }
        for (int i = 0; i < Bones.Count; ++i) Evaluate(i);
        return result;
    }

    public Vector3[] Deform(Quaternion[] pose)
    {
        if (Bones.Count == 0) return [.. Vertices];
        var transforms = SkinMatrices(pose);
        var result = new Vector3[Vertices.Count];
        for (int i = 0; i < result.Length; ++i)
        {
            var v = Vertices[i];
            var w = Weights[i];
            result[i] = Vector3.Lerp(Vector3.Transform(v, transforms[w.Joint1]), Vector3.Transform(v, transforms[w.Joint0]), w.Weight0);
        }
        return result;
    }
}
