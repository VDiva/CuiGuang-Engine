using System.Numerics;
using SharpGLTF.Animations;
using SharpGLTF.Schema2;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed record ModelActionEvent(int Frame, string Name, string? Asset = null);
internal sealed record ModelStoredPose(string Name, ModelPose Pose);

// Each channel is local to its parent, expressed relative to bind pose.
internal sealed record ModelPose(Quaternion[] Rotations, Vector3[] Translations, Vector3[] Scales)
{
    public static ModelPose Rest(int count) => new(Enumerable.Repeat(Quaternion.Identity, count).ToArray(),
        new Vector3[count], Enumerable.Repeat(Vector3.One, count).ToArray());
}

internal sealed class ModelTrack
{
    public AnimationInterpolationMode Mode = AnimationInterpolationMode.LINEAR;
    // A null frame list follows all editor keys. Keep imported tracks sparse:
    // inserting a rotation key must not resample a cubic scale curve.
    public int[]? Frames;
    public readonly Dictionary<int, (Vector4 In, Vector4 Out)> Tangents = [];

    public ModelTrack Clone()
    {
        var copy = new ModelTrack { Mode = Mode, Frames = Frames == null ? null : [.. Frames] };
        foreach (var (frame, pair) in Tangents) copy.Tangents.Add(frame, pair);
        return copy;
    }

    public void Insert(int frame)
    {
        if (Frames == null) return;
        int i = Array.BinarySearch(Frames, frame);
        if (i < 0) Frames = [.. Frames.AsSpan(0, ~i), frame, .. Frames.AsSpan(~i)];
    }

    public void Remove(int frame)
    {
        Tangents.Remove(frame);
        if (Frames == null) return;
        int i = Array.BinarySearch(Frames, frame);
        if (i >= 0) Frames = [.. Frames.AsSpan(0, i), .. Frames.AsSpan(i + 1)];
    }
}

internal sealed partial class ModelAction
{
    public List<ModelActionEvent> Events { get; set; } = [];
    public Dictionary<string, SortedDictionary<int, float>> Expressions { get; set; } = [];
    // Imported clips need not animate every bone. In particular, writing a
    // constant rotation for a translation-only layer changes animation blends.
    public bool Imported { get; set; }
    public readonly SortedDictionary<int, Vector3[]> Translations = [];
    public readonly SortedDictionary<int, Vector3[]> Scales = [];
    public readonly Dictionary<(int Bone, PropertyPath Path), ModelTrack> Tracks = [];
    int[]? frames;
    public int[] Frames => frames ??= Keys.Keys.ToArray();
    public ModelPose At(int frame) => new(Keys[frame], Translations[frame], Scales[frame]);

    public void Store(int frame, ModelPose pose)
    {
        frames = null;
        Keys[frame] = [.. pose.Rotations];
        Translations[frame] = [.. pose.Translations];
        Scales[frame] = [.. pose.Scales];
    }

    public void Remove(int frame)
    {
        if (!Keys.Remove(frame)) return;
        frames = null;
        Translations.Remove(frame);
        Scales.Remove(frame);
        foreach (var track in Tracks.Values) track.Remove(frame);
        if (Keys.Count == 0)
        {
            Imported = false;
            foreach (var track in Tracks.Values) track.Frames = null;
        }
    }

    public ModelTrack Track(int bone, PropertyPath path)
    {
        if (!Tracks.TryGetValue((bone, path), out var track)) Tracks[(bone, path)] = track = new();
        return track;
    }

    public ModelAction Extract(string name, int first, int last, int count)
    {
        var result = new ModelAction { Name = name, Fps = Fps, EndFrame = last - first, Imported = Imported };
        result.CopyAuxiliary(this, first, last);
        int[] Crop(int[] source) => [first, ..source.Where(f => f > first && f < last), last];
        foreach (var f in Crop(Frames)) result.Store(f - first, Sample(f, count));
        foreach (var ((i, path), track) in Tracks)
        {
            var target = result.Track(i, path);
            target.Mode = track.Mode;
            var source = track.Frames ?? Frames;
            if (source.Length == 0) { target.Frames = []; continue; }
            var keys = Crop(source);
            target.Frames = keys.Select(f => f - first).ToArray();
            if (track.Mode != AnimationInterpolationMode.CUBICSPLINE) continue;
            Vector4 Value(int f) => path switch
            {
                PropertyPath.rotation => Keys[f][i].AsVector4(),
                PropertyPath.scale => new Vector4(Scales[f][i], 0),
                _ => new Vector4(Translations[f][i], 0)
            };
            for (int j = 1; j < keys.Length; j++)
            {
                int a = keys[j-1], b = keys[j];
                if (a < source[0] || b > source[^1]) continue;
                int index = Array.BinarySearch(source, b);
                if (index < 0) index = ~index;
                int left = source[index-1], right = source[index];
                Vector4 outgoing = track.Tangents.GetValueOrDefault(left).Out;
                Vector4 incoming = track.Tangents.GetValueOrDefault(right).In;
                // A restricted Hermite segment uses the derivative at each
                // cut, measured in the shorter interval's parameter space.
                Vector4 Derivative(float frame)
                {
                    float t = (frame - left) / (right - left);
                    return ((6*t*t - 6*t) * (Value(left) - Value(right))
                        + (3*t*t - 4*t + 1) * outgoing + (3*t*t - 2*t) * incoming) * ((float)(b-a) / (right-left));
                }
                target.Tangents[a-first] = (target.Tangents.GetValueOrDefault(a-first).In, Derivative(a));
                target.Tangents[b-first] = (Derivative(b), default);
            }
        }
        return result;
    }

    public ModelPose Sample(float frame, int count, int? bone = null)
    {
        if (!float.IsFinite(frame)) throw new InvalidDataException("动画帧无效。");
        var result = ModelPose.Rest(count);
        if (Keys.Count == 0) return result;

        static (int A, int B, float T) Segment(int[] keys, float f)
        {
            int i = Array.BinarySearch(keys, (int)MathF.Ceiling(f));
            if (i < 0) i = ~i;
            if (i == keys.Length) return (keys[^1], keys[^1], 0);
            if (i == 0 || f == keys[i]) return (keys[i], keys[i], 0);
            return (keys[i-1], keys[i], (f - keys[i-1]) / (keys[i] - keys[i-1]));
        }
        var dense = Segment(Frames, frame);
        for (int i = bone ?? 0; i < (bone.HasValue ? bone.Value + 1 : count); ++i)
        {
            SampleTrack(i, PropertyPath.rotation);
            SampleTrack(i, PropertyPath.translation);
            SampleTrack(i, PropertyPath.scale);
        }
        return result;

        void SampleTrack(int i, PropertyPath path)
        {
            var track = Tracks.GetValueOrDefault((i, path));
            if (track?.Frames is { Length: 0 }) return;
            var (a, b, t) = track?.Frames == null ? dense : Segment(track.Frames, frame);
            bool hold = t == 0 || track?.Mode == AnimationInterpolationMode.STEP;
            bool cubic = track?.Mode == AnimationInterpolationMode.CUBICSPLINE;
            Vector4 outgoing = default, incoming = default;
            if (!hold && cubic)
            {
                outgoing = track!.Tangents.GetValueOrDefault(a).Out;
                incoming = track.Tangents.GetValueOrDefault(b).In;
            }
            if (path == PropertyPath.rotation)
            {
                var start = Keys[a][i];
                result.Rotations[i] = hold ? start : cubic
                    ? CurveSampler.InterpolateCubic(start, outgoing.AsQuaternion(), Keys[b][i], incoming.AsQuaternion(), t)
                    : Quaternion.Slerp(start, Keys[b][i], t);
            }
            else
            {
                bool scale = path == PropertyPath.scale;
                var values = scale ? Scales : Translations;
                var start = values[a][i];
                (scale ? result.Scales : result.Translations)[i] = hold ? start : cubic
                    ? CurveSampler.InterpolateCubic(start, outgoing.AsVector3(), values[b][i], incoming.AsVector3(), t)
                    : Vector3.Lerp(start, values[b][i], t);
            }
        }
    }
}

internal sealed partial class ModelDocument
{
    public List<ModelStoredPose> Poses { get; set; } = [];
    public ModelPose SamplePose(float frame) => Clips[ActiveClip].Sample(frame, Bones.Count);
    public Quaternion[] Sample(float frame) => SamplePose(frame).Rotations;
    public void RemoveKey(int frame) => Clips[ActiveClip].Remove(frame);
    public void SetKey(int frame, Quaternion[] rotations)
        => SetPose(frame, SamplePose(frame) with { Rotations = rotations });

    public void SetPose(int frame, ModelPose pose)
    {
        if (Bones.Count == 0 || pose.Rotations.Length != Bones.Count ||
            pose.Translations.Length != Bones.Count || pose.Scales.Length != Bones.Count)
            throw new InvalidOperationException("姿势与当前骨架不匹配。");
        if (frame is < 0 or > MaxFrame || Keys.Count >= MaxKeys && !Keys.ContainsKey(frame))
            throw new InvalidOperationException("关键帧超出范围。");
        foreach (var v in pose.Translations) CheckPosition(v);
        foreach (var v in pose.Scales) CheckPosition(v);
        var action = Clips[ActiveClip];
        if (action.Tracks.Count > 0)
        {
            var before = SamplePose(frame);
            bool recorded = action.Keys.ContainsKey(frame);
            foreach (var ((i, path), track) in action.Tracks)
            {
                bool changed = path switch
                {
                    PropertyPath.translation => before.Translations[i] != pose.Translations[i],
                    PropertyPath.scale => before.Scales[i] != pose.Scales[i],
                    _ => before.Rotations[i] != pose.Rotations[i]
                };
                if (!changed) continue;
                track.Insert(frame);
                recorded = true;
            }
            // Explicitly inserting an unchanged pose must survive saving. Prefer
            // a linear/step channel so this doesn't subdivide an unrelated spline.
            if (action.Imported && !recorded &&
                before.Translations.AsSpan().SequenceEqual(pose.Translations) &&
                before.Rotations.AsSpan().SequenceEqual(pose.Rotations) &&
                before.Scales.AsSpan().SequenceEqual(pose.Scales))
            {
                var track = action.Tracks.Values.FirstOrDefault(t => t.Mode != AnimationInterpolationMode.CUBICSPLINE
                    && t.Frames is not { Length: 0 }) ?? action.Tracks.Values.First();
                track.Insert(frame);
            }
        }
        action.Store(frame, pose with { Rotations = pose.Rotations.Select(Rotation).ToArray() });
        if (frame > action.EndFrame) action.EndFrame = frame;
    }
}
