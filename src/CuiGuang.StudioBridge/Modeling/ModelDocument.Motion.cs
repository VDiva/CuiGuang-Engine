using System.Numerics;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelDocument
{
    public void ValidatePoses()
    {
        if (Poses.Count > 256 || Poses.Any(p => p == null || string.IsNullOrWhiteSpace(p.Name) || p.Name.Length > 96) ||
            Poses.Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != Poses.Count)
            throw new InvalidDataException("姿势名称重复、无效或超过 256 套。");
        foreach (var item in Poses)
        {
            var pose = item.Pose;
            if (pose.Rotations.Length != Bones.Count || pose.Translations.Length != Bones.Count || pose.Scales.Length != Bones.Count)
                throw new InvalidDataException("姿势库与当前骨架不匹配。");
            foreach (var q in pose.Rotations) Rotation(q);
            foreach (var v in pose.Translations) CheckPosition(v);
            foreach (var v in pose.Scales) CheckPosition(v);
        }
    }

    public ModelPose MirrorPose(ModelPose source)
    {
        var result = ModelPose.Rest(Bones.Count);
        var ids = Bones.Select((b, i) => (b.Name, i)).GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.First().i, StringComparer.OrdinalIgnoreCase);
        int Opposite(int i)
        {
            var name = Bones[i].Name;
            foreach (var (a, b) in new[] { ("Left","Right"), ("左","右"), (".L",".R"), ("_L","_R"), ("-L","-R") })
            {
                var opposite = name.Contains(a, StringComparison.OrdinalIgnoreCase)
                    ? name.Replace(a, b, StringComparison.OrdinalIgnoreCase) : name.Replace(b, a, StringComparison.OrdinalIgnoreCase);
                if (opposite != name && ids.TryGetValue(opposite, out int j)) return j;
            }
            return i;
        }
        for (int i = 0; i < Bones.Count; ++i)
        {
            int j = Opposite(i);
            var q = source.Rotations[j];
            result.Rotations[i] = new(q.X, -q.Y, -q.Z, q.W);
            result.Translations[i] = source.Translations[j] * new Vector3(-1, 1, 1);
            result.Scales[i] = source.Scales[j];
        }
        return result;
    }

    public void BlendPose(ModelPose output, ModelPose layer, float weight, int branch = -1, ModelPose? reference = null)
    {
        if (!float.IsFinite(weight) || weight < 0 || weight > 1) throw new InvalidOperationException("混合权重须为 0 到 1。");
        if (branch != -1) CheckJoint(branch);
        for (int i = 0; i < Bones.Count; i++)
        {
            if (branch >= 0)
            {
                int root = i;
                while (root != -1 && root != branch) root = Bones[root].Parent;
                if (root < 0) continue;
            }
            if (reference == null)
            {
                output.Rotations[i] = Quaternion.Slerp(output.Rotations[i], layer.Rotations[i], weight);
                output.Translations[i] = Vector3.Lerp(output.Translations[i], layer.Translations[i], weight);
                output.Scales[i] = Vector3.Lerp(output.Scales[i], layer.Scales[i], weight);
            }
            else
            {
                var delta = Quaternion.Inverse(reference.Rotations[i]) * layer.Rotations[i];
                output.Rotations[i] = Rotation(output.Rotations[i] * Quaternion.Slerp(Quaternion.Identity, delta, weight));
                output.Translations[i] += weight * (layer.Translations[i] - reference.Translations[i]);
                output.Scales[i] += weight * (layer.Scales[i] - reference.Scales[i]);
            }
        }
    }

    public Vector3 Tip(ModelPose pose, int tip) => Vector3.Transform(Bones[tip].Tail, SkinMatrices(pose)[tip]);

    // Cyclic coordinate descent in each joint parent's *animated* coordinates.
    // Transform both vectors through its inverse so arbitrary bind axes and
    // non-uniform ancestor scales don't leak into the local rotation.
    public void SolveIk(ModelPose pose, int tip, Vector3 target, int depth, int iterations = 16)
    {
        CheckJoint(tip);
        CheckPosition(target);
        int[] chain = Ancestors().Reverse().ToArray();
        IEnumerable<int> Ancestors()
        {
            for (int i = tip; i >= 0; i = Bones[i].Parent) yield return i;
        }
        var offsets = BindOffsets();
        var worlds = new Matrix4x4[chain.Length];
        int first = Math.Max(0, chain.Length - Math.Clamp(depth, 1, 32));
        void Update(int start)
        {
            for (int k = start; k < chain.Length; k++)
            {
                int i = chain[k];
                var b = Bones[i];
                var local = Matrix4x4.CreateScale(b.RestScale * pose.Scales[i])
                    * Matrix4x4.CreateFromQuaternion(Rotation(b.RestRotation * pose.Rotations[i]))
                    * Matrix4x4.CreateTranslation(offsets[i] + pose.Translations[i]);
                worlds[k] = k == 0 ? local : local * worlds[k - 1];
            }
        }
        // The tail lives in model space. Compute its exact local position even
        // when grandparent joints have their own orientations and scales.
        var rest = Matrix4x4.Identity;
        foreach (int i in chain)
            rest = Matrix4x4.CreateScale(Bones[i].RestScale) * Matrix4x4.CreateFromQuaternion(Bones[i].RestRotation)
                * Matrix4x4.CreateTranslation(offsets[i]) * rest;
        if (!Matrix4x4.Invert(rest, out var inverseRest)) throw new InvalidOperationException("骨链绑定变换不可逆。");
        var localTail = Vector3.Transform(Bones[tip].Tail, inverseRest);
        Update(0);
        for (int iter = 0; iter < Math.Clamp(iterations, 1, 16); iter++)
        {
            for (int k = chain.Length - 1; k >= first; k--)
            {
                var end = Vector3.Transform(localTail, worlds[^1]);
                if (Vector3.DistanceSquared(end, target) < 1e-9f) return;
                var inverse = Matrix4x4.Identity;
                if (k > 0 && !Matrix4x4.Invert(worlds[k-1], out inverse))
                    throw new InvalidOperationException("父骨骼缩放为零，无法使用 IK。");
                int i = chain[k];
                var pivot = offsets[i] + pose.Translations[i];
                var a = Vector3.Transform(end, inverse) - pivot;
                var b = Vector3.Transform(target, inverse) - pivot;
                if (a.LengthSquared() < 1e-12f || b.LengthSquared() < 1e-12f) continue;
                a = Vector3.Normalize(a);
                b = Vector3.Normalize(b);
                float dot = Math.Clamp(Vector3.Dot(a, b), -1, 1);
                if (dot > .9999999f) continue;
                var axis = Vector3.Cross(a, b);
                if (axis.LengthSquared() < 1e-12f)
                    axis = Vector3.Cross(a, MathF.Abs(a.X) < .8f ? Vector3.UnitX : Vector3.UnitY);
                var swing = Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.Acos(dot));
                var bind = Bones[i].RestRotation;
                pose.Rotations[i] = Rotation(Quaternion.Inverse(bind) * swing * bind * pose.Rotations[i]);
                Update(k);
            }
        }
    }

    public ModelAction BakeMotion(string name, int end, Func<int, ModelPose> sample)
    {
        if (end < 1 || end >= MaxKeys || (Clips.Sum(c => (long)c.Keys.Count) + end + 1) * Bones.Count > MaxRotations)
            throw new InvalidOperationException("逐帧生成的动作过长，请先裁剪片段。");
        var result = new ModelAction { Name = name, Fps = Fps, EndFrame = end };
        for (int f = 0; f <= end; f++) result.Store(f, sample(f));
        result.CopyAuxiliary(Clips[ActiveClip], 0, Math.Min(end, Clips[ActiveClip].EndFrame));
        return result;
    }

    public ModelAction CloseLoop(string name)
    {
        int last = Clips[ActiveClip].EndFrame;
        var firstPose = SamplePose(0);
        var lastPose = SamplePose(last);
        return BakeMotion(name, last, f =>
        {
            var pose = SamplePose(f);
            float t = (float)f / last;
            BlendPose(pose, firstPose, t*t*(3-2*t), reference:lastPose);
            return pose;
        });
    }

    public ModelAction PlantFoot(string name, int tip, int first, int last)
    {
        CheckJoint(tip);
        int root = tip;
        while (Bones[root].Parent >= 0) root = Bones[root].Parent;
        var anchor = Tip(SamplePose(first), tip);
        var carry = anchor - Tip(SamplePose(last), tip);
        return BakeMotion(name, Clips[ActiveClip].EndFrame, f =>
        {
            var pose = SamplePose(f);
            if (f < first) return pose;
            var delta = f >= last ? carry : anchor - Tip(pose, tip);
            pose.Translations[root] += new Vector3(delta.X, 0, delta.Z);
            return pose;
        });
    }

    public ModelAction Combine(string name, ModelAction layer, float weight, int branch, bool additive, int start, int fade)
    {
        bool transition = start >= 0;
        int end = transition ? start + (int)MathF.Ceiling(layer.EndFrame * (float)Fps / layer.Fps) : Clips[ActiveClip].EndFrame;
        if (transition && (fade < 1 || fade > end - start)) throw new InvalidOperationException("过渡帧数须在目标动作范围内。");
        var reference = additive ? layer.Sample(0, Bones.Count) : null;
        var result = BakeMotion(name, end, f =>
        {
            var pose = SamplePose(f);
            if (transition && f < start) return pose;
            float u = (transition ? f - start : f) * (float)layer.Fps / Fps;
            var other = layer.Sample(Math.Min(u, layer.EndFrame), Bones.Count);
            float t = transition ? Math.Clamp((float)(f - start) / fade, 0, 1) : weight;
            BlendPose(pose, other, t, branch, reference);
            return pose;
        });
        if (transition) result.Events.RemoveAll(e => e.Frame > start);
        var source = Clips[ActiveClip];
        foreach (var shape in layer.Expressions.Keys.Union(transition ? source.Expressions.Keys : Enumerable.Empty<string>()))
        {
            result.Expressions[shape] = [];
            for (int f = 0; f <= end; f++)
            {
                float t = transition ? Math.Clamp((float)(f - start) / fade, 0, 1) : weight;
                float a = source.Expression(shape, f);
                float b = layer.Expression(shape, (f - Math.Max(start, 0)) * (float)layer.Fps / Fps);
                result.SetExpression(shape, f, additive ? Math.Clamp(a + t * (b - layer.Expression(shape, 0)), 0, 1) : float.Lerp(a, b, t));
            }
        }
        foreach (var e in layer.Events)
        {
            int f = Math.Max(0, start) + (int)MathF.Round(e.Frame * (float)Fps / layer.Fps);
            var item = e with { Frame = f };
            if (f <= end && !result.Events.Contains(item)) result.Events.Add(item);
        }
        return result;
    }
}
