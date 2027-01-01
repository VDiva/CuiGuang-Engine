using System.Numerics;
using System.Text.Json.Nodes;
using SharpGLTF.Animations;
using SharpGLTF.Schema2;

namespace CuiGuang.Core;

/// <summary>Bake one animation onto a copy of a target model. Mapping keys are target node indices.</summary>
public static class ModelRetargeter
{
    const int MaxBytes = 128 << 20, MaxFrames = 16_384;

    sealed class Joint
    {
        public readonly Node Node;
        public readonly Joint? Parent;
        public readonly Quaternion Local, Rest;
        public readonly Vector3 Scale, Position;
        public ICurveSampler<Quaternion>? Rotation;
        public ICurveSampler<Vector3>? Translation;
        public bool LinearRotation, LinearPosition;
        public Quaternion World;
        public Matrix4x4 Basis;
        public Vector3 Offset, Displacement;

        public Joint(Node node, Joint? parent)
        {
            Node = node;
            Parent = parent;
            var transform = node.LocalTransform;
            if (transform.IsMatrix && !Matrix4x4.Decompose(transform.Matrix, out _, out _, out _))
                throw new InvalidDataException($"节点「{node.Name}」含剪切，无法还原局部骨骼坐标。");
            var bind = transform.GetDecomposed();
            Local = Unit(bind.Rotation);
            Scale = bind.Scale;
            Position = bind.Translation;
            Rest = Unit((parent?.Rest ?? Quaternion.Identity) * Local);
        }

        public void Update(Quaternion local)
        {
            World = Unit((Parent?.World ?? Quaternion.Identity) * local);
            Basis = Matrix4x4.CreateScale(Scale) * Matrix4x4.CreateFromQuaternion(local);
            if (Parent != null) Basis *= Parent.Basis;
        }

        public void Sample(float t)
        {
            Update(Rotation == null ? Local : Unit(Rotation.GetPoint(t)));
            // Accumulate translation channels, not the arc travelled by a joint
            // around its parent. That arc already follows the target limb length.
            Offset = Translation == null ? default : Vector3.TransformNormal(
                Translation.GetPoint(t) - Position, Parent?.Basis ?? Matrix4x4.Identity);
            Displacement = (Parent?.Displacement ?? default) + Offset;
        }
    }

    sealed class Output(Joint source, Joint target, int count, bool root, bool translate, Quaternion? restOffset)
    {
        // First align the target's arm at rest, then apply the source's
        // animated delta. The corrected parent is used to solve local rotation.
        readonly Quaternion correction = Quaternion.Inverse(source.Rest) *
            (restOffset is { } offset ? Unit(offset * target.Rest) : target.Rest);
        readonly Quaternion[] rotations = new Quaternion[count];
        readonly Vector3[]? positions = translate ? new Vector3[count] : null;
        bool rotated, moved, changed;
        public bool Animated => changed && (rotated || moved);

        public void Bake(int frame, float scale)
        {
            // Quaternions compose parent * local. Match the source's change
            // in model space, then solve against the *posed* target parent.
            var parent = target.Parent;
            var world = source.World * correction;
            var local = Unit(parent == null ? world : Quaternion.Inverse(parent.World) * world);
            if (frame != 0 && Quaternion.Dot(rotations[frame - 1], local) < 0) local = -local;
            target.Update(local);
            rotations[frame] = local;
            rotated |= Different(local, target.Local);
            changed |= Different(local, rotations[0]);
            if (positions == null) return;
            var offset = (root ? source.Displacement : source.Offset) * scale;
            if (parent != null)
            {
                if (!Matrix4x4.Invert(parent.Basis, out var inverse))
                    throw new InvalidDataException("目标骨骼父级缩放不可逆。");
                offset = Vector3.TransformNormal(offset, inverse);
            }
            var position = positions[frame] = target.Position + offset;
            if (!float.IsFinite(position.LengthSquared())) throw new InvalidDataException("动作位移超出有效范围。");
            moved |= Vector3.DistanceSquared(position, target.Position) > 1e-12f;
            changed |= Vector3.DistanceSquared(position, positions[0]) > 1e-12f;
        }

        public void Write(SharpGLTF.Schema2.Animation clip, float[] times)
        {
            if (!rotated && !moved) return;
            var node = clip.LogicalParent.LogicalNodes[target.Node.LogicalIndex];
            if (node.LocalTransform.IsMatrix) node.LocalTransform = node.LocalTransform.GetDecomposed();
            var indices = Enumerable.Range(0, times.Length);
            if (rotated) clip.CreateRotationChannel(node, indices.ToDictionary(i => times[i], i => rotations[i]), source.LinearRotation);
            if (moved) clip.CreateTranslationChannel(node, indices.ToDictionary(i => times[i], i => positions![i]), source.LinearPosition);
        }
    }

    public static byte[] Transfer(ModelRoot target, ModelRoot source, int clip, IReadOnlyDictionary<int, int> mapping,
        int targetRoot, bool transferRoot, float translationScale, string name) =>
        TransferMany(target, source, [(clip, name)], mapping, targetRoot, transferRoot, translationScale, false);

    // Duplicate the mesh and embedded textures only once, even for a whole motion bank.
    internal static byte[] TransferMany(ModelRoot target, ModelRoot source, IEnumerable<(int Clip, string Name)> clips,
        IReadOnlyDictionary<int, int> mapping, int targetRoot, bool transferRoot, float translationScale, bool replaceClips,
        IReadOnlyDictionary<int,Quaternion>? restOffsets = null)
    {
        var copy = target.DeepClone();
        if (copy.Extras is JsonObject extras) extras.Remove("cuiguangFbxHash");
        if (replaceClips) ((ICollection<SharpGLTF.Schema2.Animation>)copy.LogicalAnimations).Clear();
        int before = copy.LogicalAnimations.Count;
        foreach (var (clip, name) in clips)
            Append(copy, source, clip, mapping, targetRoot, transferRoot, translationScale, name, restOffsets);
        if (before == copy.LogicalAnimations.Count) throw new InvalidDataException("请选择来源动作。");
        var bytes = copy.WriteGLB();
        if (bytes.Count > MaxBytes) throw new InvalidDataException("加入动作后的模型超过 128 MiB。");
        return bytes.ToArray();
    }

    static void Append(ModelRoot target, ModelRoot source, int clip, IReadOnlyDictionary<int, int> mapping,
        int targetRoot, bool transferRoot, float translationScale, string name, IReadOnlyDictionary<int,Quaternion>? restOffsets)
    {
        if ((uint)clip >= source.LogicalAnimations.Count) throw new InvalidDataException("找不到所选源动作。");
        if (string.IsNullOrWhiteSpace(name)) throw new InvalidDataException("请填写新动作名称。");
        if (translationScale is not (>= 0 and <= 100)) throw new InvalidDataException("位移倍率须为 0 至 100。");
        if (mapping == null || mapping.Count == 0 || mapping.Values.Distinct().Count() != mapping.Count)
            throw new InvalidDataException("请至少映射一对骨骼，每根源骨骼只能匹配一次。");
        if (targetRoot < -1 || targetRoot >= target.LogicalNodes.Count ||
            targetRoot >= 0 && transferRoot && !mapping.ContainsKey(targetRoot))
            throw new InvalidDataException("位移根节点必须包含在骨骼映射中。");
        var motion = source.LogicalAnimations[clip];
        float duration = motion.Duration;
        if (!(duration > 0 && float.IsFinite(duration))) throw new InvalidDataException("源动作没有有效的播放时长。");
        if (target.LogicalBuffers.Sum(b => b.Content.LongLength) > MaxBytes)
            throw new InvalidDataException("目标模型超过 128 MiB。");

        var nodes = SceneNodes(target);
        var meshes = nodes.Where(n => n.Mesh != null).ToArray();
        var affected = Ancestors(meshes.SelectMany(n => n.Skin?.Joints ?? [n]));
        if (mapping.Any(p => (uint)p.Key >= target.LogicalNodes.Count || (uint)p.Value >= source.LogicalNodes.Count))
            throw new InvalidDataException("映射引用了模型中不存在的骨骼。");
        var selected = mapping.Where(pair => affected.Contains(pair.Key)).ToArray();
        if (selected.Length == 0 || transferRoot && targetRoot >= 0 && !affected.Contains(targetRoot))
            throw new InvalidDataException("所选映射无法驱动目标模型。");
        var targets = Hierarchy(target, selected.Select(p => p.Key), out var to);
        var sources = Hierarchy(source, selected.Select(p => p.Value), out var from);
        foreach (var (id, sourceId) in selected)
        {
            var parent = to[id].Parent;
            while (parent != null && !mapping.ContainsKey(parent.Node.LogicalIndex)) parent = parent.Parent;
            if (parent == null) continue;
            for (var p = from[mapping[parent.Node.LogicalIndex]].Parent; p != null; p = p.Parent)
                if (p == from[sourceId]) throw new InvalidDataException("来源与目标骨骼的父子顺序相反，请检查映射。");
        }
        bool rigid = meshes.All(node => node.Skin == null);
        bool Translate(int id) => translationScale > 0 && (id == targetRoot ? transferRoot : rigid && to[id].Parent != null);
        var translated = Ancestors(selected.Where(p => Translate(p.Key)).Select(p => from[p.Value].Node));
        // Bound both the output key arrays and temporary pose evaluation work
        // before isolating curves that may share large glTF input buffers.
        int capacity = Math.Min(MaxFrames, Math.Min(2_000_000 / selected.Length, 16_000_000 / (to.Count + from.Count)));
        var samples = new SortedSet<float> { 0, duration };
        foreach (var joint in sources)
        {
            var curves = joint.Node.GetCurveSamplers(motion);
            joint.LinearRotation = joint.Parent?.LinearRotation ?? false;
            joint.Rotation = Track(curves.Rotation, ref joint.LinearRotation);
            if (translated.Contains(joint.Node.LogicalIndex))
            {
                joint.LinearPosition = joint.Parent?.LinearPosition ?? false;
                joint.Translation = Track(curves.Translation, ref joint.LinearPosition);
            }
        }

        int fps = Rate(motion.Extras) ?? Rate(source.Extras) ?? InferRate(samples);
        if (duration * fps >= capacity) throw TooLarge();
        // Include authored sub-frame events and both boundaries, without doubling
        // a key rounded just below its nominal frame by a glTF exporter.
        var occupied = samples.Select(t => (int)MathF.Round(t * fps)).ToHashSet();
        for (int frame = 1; frame < duration * fps; frame++)
            if (!occupied.Contains(frame)) samples.Add((float)frame / fps);
        if (samples.Count > capacity) throw TooLarge();
        var times = samples.ToArray();
        var outputs = selected.ToDictionary(p => p.Key, p =>
            new Output(from[p.Value], to[p.Key], times.Length, p.Key == targetRoot, Translate(p.Key),
                restOffsets != null && restOffsets.TryGetValue(p.Key, out var turn) ? turn : null));
        for (int i = 0; i < times.Length; i++)
        {
            foreach (var joint in sources) joint.Sample(times[i]);
            foreach (var joint in targets)
                if (outputs.TryGetValue(joint.Node.LogicalIndex, out var output)) output.Bake(i, translationScale);
                else joint.Update(joint.Local);
        }
        if (!outputs.Values.Any(track => track.Animated))
            throw new InvalidDataException("所选映射未产生动作，请检查源片段、骨骼对应关系和根位移设置。");

        var result = target.CreateAnimation(name.Trim());
        result.Extras = new JsonObject { ["cuiguangFps"] = fps };
        foreach (var output in outputs.Values) output.Write(result, times);

        ICurveSampler<T>? Track<T>(IAnimationSampler<T>? track, ref bool linear)
        {
            if (track == null) return null;
            linear |= track.InterpolationMode != AnimationInterpolationMode.STEP;
            var keys = track.InterpolationMode == AnimationInterpolationMode.CUBICSPLINE
                ? track.GetCubicKeys().Select(k => k.Item1) : track.GetLinearKeys().Select(k => k.Item1);
            foreach (float t in keys) if (samples.Add(t) && samples.Count > capacity) throw TooLarge();
            return track.CreateCurveSampler(true);
        }
    }

    static Node[] SceneNodes(ModelRoot model) => Node.Flatten(model.DefaultScene ?? model.LogicalScenes.FirstOrDefault()
        ?? throw new InvalidDataException("模型缺少场景。")).ToArray();

    static HashSet<int> Ancestors(IEnumerable<Node> nodes)
    {
        var indices = new HashSet<int>();
        foreach (var node in nodes)
            for (var p = node; p != null && indices.Add(p.LogicalIndex); p = p.VisualParent) { }
        return indices;
    }

    static List<Joint> Hierarchy(ModelRoot model, IEnumerable<int> ids, out Dictionary<int, Joint> joints)
    {
        // Animation-only sources need not have a scene. Walk just the mapped
        // chains and explicitly order parents before children for frame sampling.
        var parents = new Node?[model.LogicalNodes.Count];
        foreach (var node in model.LogicalNodes)
            foreach (var child in node.VisualChildren) parents[child.LogicalIndex] = node;
        var pending = new Stack<Node>();
        var ordered = new List<Joint>();
        joints = [];
        foreach (int id in ids)
        {
            var p = model.LogicalNodes[id];
            while (p != null && !joints.ContainsKey(p.LogicalIndex))
            {
                pending.Push(p);
                if (pending.Count > parents.Length) throw new InvalidDataException("模型骨骼层级存在循环。");
                p = parents[p.LogicalIndex];
            }
            Joint? parent = p == null ? null : joints[p.LogicalIndex];
            while (pending.TryPop(out var node))
            {
                var joint = new Joint(node, parent);
                ordered.Add(joint);
                joints.Add(node.LogicalIndex, joint);
                parent = joint;
            }
        }
        return ordered;
    }

    static Quaternion Unit(Quaternion q) => float.IsFinite(q.LengthSquared()) && q.LengthSquared() > 1e-12f
        ? Quaternion.Normalize(q) : throw new InvalidDataException("动作中包含无效的骨骼旋转。");
    static bool Different(Quaternion a, Quaternion b) => Math.Min((a - b).LengthSquared(), (a + b).LengthSquared()) > 1e-10f;
    static int? Rate(JsonNode? data) => data is JsonObject obj && obj["cuiguangFps"] is JsonValue value &&
        value.TryGetValue<int>(out int rate) && rate is >= 1 and <= 240 ? rate : null;
    static int InferRate(SortedSet<float> times)
    {
        foreach (int rate in new[] {30, 24, 25, 48, 50, 60, 120, 240})
            if (times.All(t => Math.Abs(t * rate - MathF.Round(t * rate)) < .01f)) return rate;
        return 60;
    }
    static InvalidDataException TooLarge() => new("动作采样量超出限制，请缩短片段或减少映射骨骼。");
}
