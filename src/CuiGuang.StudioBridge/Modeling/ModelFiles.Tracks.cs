using System.Numerics;
using System.Text.Json.Nodes;
using SharpGLTF.Schema2;

namespace CuiGuang.StudioBridge.Modeling;

internal static partial class ModelFiles
{
    static void ReadKeys(Animation clip, IReadOnlyList<Node> joints, ModelDocument doc, bool hasFps, int remaining)
    {
        var action = doc.Clips[doc.ActiveClip];
        action.Imported = true;
        int? holdFrom = (clip.Extras as JsonObject)?["cuiguangHoldFrom"]?.GetValue<int>();
        int limit = Math.Min(ModelDocument.MaxKeys, remaining / joints.Count);
        int maxSamples = limit + (holdFrom.HasValue ? 1 : 0);
        var times = new SortedSet<float>();
        var lookup = joints.Select((node, i) => (node, i)).ToDictionary(p => p.node, p => p.i);
        var read = new List<Action>();
        foreach (var channel in clip.Channels)
        {
            var node = channel.TargetNode;
            if (node == null || !lookup.TryGetValue(node, out int i))
                throw new ModelFeaturesException("动作包含骨架层级外的轨道。");
            var rest = node.LocalTransform.GetDecomposed();
            switch (channel.TargetNodePath)
            {
                case PropertyPath.translation:
                    Add(channel.GetTranslationSampler(), (f, v) => action.Translations[f][i] = v - rest.Translation,
                        v => new Vector4(v, 0));
                    break;
                case PropertyPath.rotation:
                    var inverse = Quaternion.Inverse(rest.Rotation);
                    Add(channel.GetRotationSampler(), (f, q) => action.Keys[f][i] = Quaternion.Normalize(inverse * q),
                        q => (inverse * q).AsVector4());
                    break;
                case PropertyPath.scale:
                    Add(channel.GetScaleSampler(), (f, v) => action.Scales[f][i] = v / rest.Scale,
                        v => new Vector4(v / rest.Scale, 0));
                    break;
                default: throw new ModelFeaturesException("工作台仅支持骨骼位移、旋转及缩放轨道。");
            }

            void Add<T>(IAnimationSampler<T> sampler, Action<int,T> set, Func<T,Vector4> tangent)
            {
                var track = action.Track(i, channel.TargetNodePath);
                track.Mode = sampler.InterpolationMode;
                var keys = new List<float>();
                bool cubic = track.Mode == AnimationInterpolationMode.CUBICSPLINE;
                foreach (var time in cubic ? sampler.GetCubicKeys().Select(k => k.Item1)
                    : sampler.GetLinearKeys().Select(k => k.Item1))
                {
                    if (!float.IsFinite(time) || time < 0 || keys.Count >= maxSamples || times.Add(time) && times.Count > maxSamples)
                        throw new ModelFeaturesException("关键帧时间无效或数量超过工作台限制。");
                    keys.Add(time);
                }
                if (keys.Count == 0) throw new ModelFeaturesException("动画轨道为空。");
                read.Add(() =>
                {
                    track.Frames = keys.Select(Frame).ToArray();
                    var curve = sampler.CreateCurveSampler(true);
                    foreach (float seconds in times) set(Frame(seconds), curve.GetPoint(seconds));
                    if (!cubic) return;
                    foreach (var (time, (a, _, b)) in sampler.GetCubicKeys())
                    {
                        var pair = (tangent(a), tangent(b));
                        if (pair != default) track.Tangents[Frame(time)] = pair;
                    }
                });
            }
        }

        if (times.Count == 0) throw new ModelFeaturesException("动作没有可编辑的轨道。");
        if (!hasFps)
        {
            int[] rates = [24, 25, 30, 48, 50, 60, 120, 240];
            action.Fps = rates.FirstOrDefault(rate => times.All(t => MathF.Abs(t * rate - MathF.Round(t * rate)) < .01f));
            if (action.Fps == 0) throw new ModelFeaturesException("无法将动作时间对齐到整数帧，请先按固定帧率烘焙。");
        }
        else if (action.Fps is >= 1 and <= 240 && times.Select(t => MathF.Round(t * action.Fps)).Distinct().Count() < times.Count)
        {
            // Cubic export may bake samples at a higher rate than the take's
            // display FPS. Promote only if every original key fits exactly.
            int original = action.Fps;
            for (int rate = original * 2; rate <= 240; rate += original)
            {
                if (times.Any(t => MathF.Abs(t * rate - MathF.Round(t * rate)) > .01f) ||
                    times.Select(t => MathF.Round(t * rate)).Distinct().Count() != times.Count) continue;
                int multiple = rate / original;
                int Scale(int f) => f >= 0 && f <= ModelDocument.MaxFrame / multiple ? f * multiple :
                    throw new ModelFeaturesException("调整采样帧率后时间范围超出上限。");
                action.Fps = rate;
                if (action.EndFrame > 1 || holdFrom.HasValue) action.EndFrame = Scale(action.EndFrame);
                if (holdFrom.HasValue) holdFrom = Scale(holdFrom.Value);
                action.Events = action.Events.Select(e => e with { Frame = Scale(e.Frame) }).ToList();
                foreach (var name in action.Expressions.Keys.ToArray())
                    action.Expressions[name] = new(action.Expressions[name].ToDictionary(k => Scale(k.Key), k => k.Value));
                break;
            }
        }
        if (action.Fps is < 1 or > 240 || MathF.Round(times.Max * action.Fps) > ModelDocument.MaxFrame)
            throw new ModelFeaturesException("动画长度或帧率超出工作台限制。");
        int Frame(float seconds) => checked((int)MathF.Round(seconds * action.Fps));
        var identity = ModelPose.Rest(joints.Count);
        foreach (float time in times)
        {
            int frame = Frame(time);
            if (action.Keys.ContainsKey(frame)) throw new ModelFeaturesException("多个关键帧重合，请检查导入帧率。");
            action.Store(frame, identity);
        }
        foreach (var apply in read) apply();
        int end = Frame(times.Max);
        if (holdFrom is int last && end == action.EndFrame && action.Frames.Length >= 2 && action.Frames[^2] == last &&
            action.Keys[last].SequenceEqual(action.Keys[end]) && action.Translations[last].SequenceEqual(action.Translations[end])
            && action.Scales[last].SequenceEqual(action.Scales[end]))
            action.Remove(end);
        if (action.Keys.Count > limit) throw new ModelFeaturesException("动作关键帧过多。");
        action.EndFrame = Math.Max(action.EndFrame, end);
    }

    static void WriteKeys(Animation clip, ModelAction action, Node[] joints, int last, int end)
    {
        for (int i = 0; i < joints.Length; i++)
        {
            var node = joints[i];
            var rest = node.LocalTransform.GetDecomposed();
            if (!action.Imported || action.Tracks.ContainsKey((i, PropertyPath.rotation)) ||
                action.Keys.Values.Any(v => v[i] != Quaternion.Identity))
                Write<Quaternion>(PropertyPath.rotation,
                    f => Quaternion.Normalize(rest.Rotation * action.Keys[f][i]), v => rest.Rotation * v.AsQuaternion(),
                    (keys, linear) => clip.CreateRotationChannel(node, keys, linear), keys => clip.CreateRotationChannel(node, keys));
            if (action.Tracks.ContainsKey((i, PropertyPath.translation)) || action.Translations.Values.Any(v => v[i] != Vector3.Zero))
                Write<Vector3>(PropertyPath.translation,
                    f => rest.Translation + action.Translations[f][i], v => v.AsVector3(),
                    (keys, linear) => clip.CreateTranslationChannel(node, keys, linear), keys => clip.CreateTranslationChannel(node, keys));
            if (action.Tracks.ContainsKey((i, PropertyPath.scale)) || action.Scales.Values.Any(v => v[i] != Vector3.One))
                Write<Vector3>(PropertyPath.scale,
                    f => rest.Scale * action.Scales[f][i], v => rest.Scale * v.AsVector3(),
                    (keys, linear) => clip.CreateScaleChannel(node, keys, linear), keys => clip.CreateScaleChannel(node, keys));

            void Write<T>(PropertyPath path, Func<int,T> value, Func<Vector4,T> tangent,
                Action<Dictionary<float,T>,bool> linear, Action<Dictionary<float,(T,T,T)>> cubic)
            {
                var track = action.Tracks.GetValueOrDefault((i, path));
                var frames = track?.Frames ?? action.Frames;
                if (frames.Length == 0) return;
                float Time(int f) => (float)f / action.Fps;
                bool extend = end > last && frames[^1] == last;
                if (track?.Mode == AnimationInterpolationMode.CUBICSPLINE)
                {
                    var data = new Dictionary<float,(T,T,T)>();
                    foreach (int f in frames)
                    {
                        var (a, b) = track.Tangents.GetValueOrDefault(f);
                        data.Add(Time(f), (tangent(a), value(f), tangent(extend && f == last ? default : b)));
                    }
                    if (extend) data[Time(end)] = (tangent(default), value(last), tangent(default));
                    cubic(data);
                }
                else
                {
                    var data = frames.ToDictionary(Time, value);
                    if (extend) data[Time(end)] = value(last);
                    linear(data, track?.Mode != AnimationInterpolationMode.STEP);
                }
            }
        }
    }
}
