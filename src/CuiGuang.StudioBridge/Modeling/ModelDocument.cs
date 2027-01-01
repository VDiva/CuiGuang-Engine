using System.Numerics;

namespace CuiGuang.StudioBridge.Modeling;

// Head/tail positions are in model space. Bind orientation and scale are local.
internal sealed record ModelBone(string Name, int Parent, Vector3 Head, Vector3 Tail)
{
    public Quaternion RestRotation { get; init; } = Quaternion.Identity;
    public Vector3 RestScale { get; init; } = Vector3.One;
}

internal sealed partial class ModelAction
{
    public string Name { get; set; } = "Action";
    public SortedDictionary<int, Quaternion[]> Keys { get; } = [];
    public int Fps { get; set; } = 24;
    // A new, empty timeline offers 48 frames. Programmatically authored short
    // clips end on their last key unless a playback range was explicitly set.
    internal int? TimelineEnd { get; private set; }
    public int EndFrame { get => TimelineEnd ?? 48; set => TimelineEnd = value; }

    public ModelAction Clone()
    {
        var copy = new ModelAction { Name = Name, Fps = Fps, TimelineEnd = TimelineEnd, Imported = Imported };
        foreach (var frame in Keys.Keys) copy.Store(frame, At(frame));
        foreach (var (key, track) in Tracks) copy.Tracks.Add(key, track.Clone());
        copy.Events = [.. Events];
        foreach (var (name, keys) in Expressions) copy.Expressions[name] = new(keys);
        return copy;
    }
}

internal sealed partial class ModelDocument
{
    public const int MaxVertices = 250_000, MaxFaces = 500_000, MaxBones = 256,
        MaxFrame = 1_000_000, MaxKeys = 16_384;
    // Sampling sparse glTF channels expands every key to a pose of the full rig.
    internal const int MaxRotations = (128 << 20) / 40;
    public List<Vector3> Vertices { get; set; } = [];
    public List<Vector2> UV { get; set; } = [];
    public List<int> Indices { get; set; } = [];
    public List<ModelWeight> Weights { get; set; } = [];
    public List<ModelBone> Bones { get; set; } = [];
    public List<ModelAction> Clips { get; set; } = [new()];
    public int ActiveClip { get; set; }
    public SortedDictionary<int, Quaternion[]> Keys => Clips[ActiveClip].Keys;
    [System.Text.Json.Serialization.JsonIgnore]
    public int Fps { get => Clips[ActiveClip].Fps; set => Clips[ActiveClip].Fps = value; }
    public int FaceCount => Indices.Count / 3;

    public ModelDocument Clone()
    {
        return new ModelDocument
        {
            Mask=[..Mask], Objects=[..Objects], Quads=[..Quads], Polygons=[..Polygons], Graph=[..Graph], UvSets=[..UvSets], Brushes=[..Brushes], Vertices = [.. Vertices], UV = [.. UV], Indices = [.. Indices],
            Materials = [.. Materials], FaceMaterials = [.. FaceMaterials],
            Wardrobe = Wardrobe,
            Weights = [.. Weights], Bones = [.. Bones],
            Physics = Physics.Copy(),
            Poses = Poses.Select(p => new ModelStoredPose(p.Name, new([..p.Pose.Rotations],
                [..p.Pose.Translations], [..p.Pose.Scales]))).ToList(),
            Clips = Clips.Select(action => action.Clone()).ToList(), ActiveClip = ActiveClip
        };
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
        if (Vertices == null || UV == null || Indices == null || Weights == null || Bones == null ||
            Clips == null || (uint)ActiveClip >= Clips.Count)
            throw new InvalidDataException("模型数据不完整。");
        CheckSize(Vertices.Count, FaceCount);
        CheckMaterials();
        GeoNode.Check(Graph);
        Wardrobe?.Validate();
        Quads.RemoveAll(q=>!q.Valid(this));
        Polygons.RemoveAll(p=>!p.Valid(this));
        Mask.RemoveWhere(i=>(uint)i>=Vertices.Count);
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
            Rotation(b.RestRotation);
            CheckPosition(b.RestScale);
            if (b.RestScale.X == 0 || b.RestScale.Y == 0 || b.RestScale.Z == 0)
                throw new InvalidDataException("绑定缩放不可为零。");
        }
        for (int i = 0; i < Bones.Count; ++i)
            for (int j = i, depth = 0; j != -1; j = Bones[j].Parent)
                if (++depth > Bones.Count) throw new InvalidDataException("骨骼层级存在循环。");
        foreach (var w in Weights)
        {
            if (w.Count == 0) throw new InvalidDataException("顶点权重不能为空。");
            for (int j = 0; j < w.Count; j++)
                if (Bones.Count > 0 && w.Joint(j) >= Bones.Count)
                    throw new InvalidDataException("顶点绑定的骨骼无效。");
        }
        long rotations = 0;
        ValidatePoses();
        ValidatePhysics();
        foreach (var action in Clips)
        {
            if (action?.Keys == null || string.IsNullOrWhiteSpace(action.Name))
                throw new InvalidDataException("动画片段缺少名称或关键帧数据。");
            if (action.Fps is < 1 or > 240 || action.EndFrame is < 1 or > MaxFrame || action.Keys.Count > MaxKeys)
                throw new InvalidDataException("动画帧率、结束帧或关键帧数量超出范围。");
            action.ValidateTimeline();
            rotations += (long)action.Keys.Count * Bones.Count;
            if (rotations > MaxRotations) throw new InvalidDataException("所有动作的骨骼关键帧数据超过 128 MiB。");
            foreach (var (frame, pose) in action.Keys)
            {
                if (frame < 0 || frame > action.EndFrame || pose == null || pose.Length != Bones.Count || Bones.Count == 0)
                    throw new InvalidDataException("动画关键帧与时间范围或骨架不匹配。");
                foreach (var q in pose) Rotation(q);
                if (action.Translations[frame].Length != Bones.Count || action.Scales[frame].Length != Bones.Count)
                    throw new InvalidDataException("位移或缩放轨道与骨架不匹配。");
                foreach (var v in action.Translations[frame]) CheckPosition(v);
                foreach (var v in action.Scales[frame]) CheckPosition(v);
            }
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
        for (int i = 0; i < Poses.Count; i++)
        {
            var p = Poses[i].Pose;
            Poses[i] = Poses[i] with { Pose = new([..p.Rotations, Quaternion.Identity],
                [..p.Translations, Vector3.Zero], [..p.Scales, Vector3.One]) };
        }
        foreach (var action in Clips)
            foreach (int frame in action.Keys.Keys.ToArray())
            {
                action.Keys[frame] = [.. action.Keys[frame], Quaternion.Identity];
                action.Translations[frame] = [.. action.Translations[frame], Vector3.Zero];
                action.Scales[frame] = [.. action.Scales[frame], Vector3.One];
            }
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

    public void AutoWeights() => AutoWeights(4);

    public void AutoWeights(int limit)
    {
        if (limit is not (4 or 8)) throw new InvalidOperationException("自动权重请选择每顶点 4 或 8 根骨骼。");
        if (Bones.Count == 0) throw new InvalidOperationException("请先创建骨骼。");
        if (Bones.Count == 1) { BindRigid(0); return; }
        int count = Math.Min(limit, Bones.Count);
        Span<int> ids = stackalloc int[count];
        Span<float> distances = stackalloc float[count];
        for (int i = 0; i < Vertices.Count; ++i)
        {
            distances.Fill(float.PositiveInfinity);
            for (int j = 0; j < Bones.Count; ++j)
            {
                float d = BoneDistanceSquared(Vertices[i], Bones[j]);
                if (d >= distances[^1]) continue;
                int index = count - 1;
                while (index > 0 && d < distances[index - 1])
                {
                    distances[index] = distances[index - 1];
                    ids[index] = ids[index - 1];
                    index--;
                }
                distances[index] = d;
                ids[index] = j;
            }
            bool onBone = distances[0] < 1e-12f;
            for (int j = 0; j < count; j++)
                distances[j] = onBone ? (distances[j] < 1e-12f ? 1 : 0) : 1 / distances[j];
            Weights[i] = ModelWeight.From(ids, distances);
        }
    }

    // Resolve bind and animated world transforms in parent order, even if
    // the source skin lists its children first. glTF uses local * parent.
    Matrix4x4[] ComputeRig(ModelPose? pose, Vector3[]? offsets)
    {
        if (pose != null && pose.Rotations.Length != Bones.Count)
            throw new InvalidOperationException("姿势与当前骨架不匹配。");
        var inverse = new Matrix4x4[Bones.Count];
        var animated = new Matrix4x4[Bones.Count];
        var state = new byte[Bones.Count];
        void Evaluate(int index)
        {
            CheckJoint(index);
            if (state[index] == 2) return;
            if (state[index] == 1) throw new InvalidDataException("骨骼层级存在循环。");
            state[index] = 1;
            var b = Bones[index];
            int parent = b.Parent;
            if (parent >= 0) Evaluate(parent);
            var parentInverse = parent < 0 ? Matrix4x4.Identity : inverse[parent];
            var offset = Vector3.Transform(b.Head, parentInverse);
            if (offsets != null) offsets[index] = offset;
            var rest = Matrix4x4.CreateScale(b.RestScale) * Matrix4x4.CreateFromQuaternion(b.RestRotation)
                * Matrix4x4.CreateTranslation(offset);
            if (!Matrix4x4.Invert(rest, out var inv)) throw new InvalidDataException("骨骼绑定变换不可逆。");
            inverse[index] = parentInverse * inv;
            if (pose != null)
            {
                var local = Matrix4x4.CreateScale(b.RestScale * pose.Scales[index])
                    * Matrix4x4.CreateFromQuaternion(Rotation(b.RestRotation * pose.Rotations[index]))
                    * Matrix4x4.CreateTranslation(offset + pose.Translations[index]);
                animated[index] = parent < 0 ? local : local * animated[parent];
            }
            state[index] = 2;
        }
        for (int i = 0; i < Bones.Count; ++i) Evaluate(i);
        for (int i = 0; i < Bones.Count; ++i) animated[i] = inverse[i] * animated[i];
        return animated;
    }

    public Vector3[] BindOffsets()
    {
        var offsets = new Vector3[Bones.Count];
        ComputeRig(null, offsets);
        return offsets;
    }

    public Matrix4x4[] SkinMatrices(ModelPose pose) => ComputeRig(pose, null);
    public Matrix4x4[] SkinMatrices(Quaternion[] rotations) => SkinMatrices(ModelPose.Rest(rotations.Length) with { Rotations = rotations });
    public Vector3[] Deform(Quaternion[] rotations) => DeformWithMatrices(SkinMatrices(rotations));
    public Vector3[] Deform(ModelPose pose) => DeformWithMatrices(SkinMatrices(pose));

    public Vector3[] DeformWithMatrices(Matrix4x4[] transforms, Vector3[]? source = null)
    {
        if (Bones.Count == 0) return [.. Vertices];
        var result = new Vector3[Vertices.Count];
        for (int i = 0; i < result.Length; ++i)
        {
            var v = source?[i] ?? Vertices[i];
            var w = Weights[i];
            for (int j = 0; j < w.Count; j++)
                result[i] += Vector3.Transform(v, transforms[w.Joint(j)]) * w.Weight(j);
        }
        return result;
    }
}
