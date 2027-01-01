using System.Text.Json.Nodes;
using SharpGLTF.Schema2;

namespace CuiGuang.Core;

/// <summary>Export one time range (in seconds) as a self-contained, single-animation model.</summary>
public static class ModelClipExporter
{
    public static byte[] Trim(ModelRoot model, int clip, float start, float end, string name)
    {
        if ((uint)clip >= model.LogicalAnimations.Count)
            throw new InvalidDataException("找不到所选的源动画。");
        var source = model.LogicalAnimations[clip];
        if (!float.IsFinite(end) || !(start >= 0 && start < end && end <= source.Duration))
            throw new InvalidDataException("裁剪范围必须在源动画内，且结束时间要大于开始时间。");
        if (string.IsNullOrWhiteSpace(name)) throw new InvalidDataException("请填写新动画的名称。");

        // Keep node indices, skin bindings, textures and Studio's topology metadata
        // intact. The FBX cache fingerprint belongs only to the original model.
        var copy = model.DeepClone();
        if (copy.Extras is JsonObject extras) extras.Remove("cuiguangFbxHash");
        ((ICollection<SharpGLTF.Schema2.Animation>)copy.LogicalAnimations).Clear();
        var result = copy.CreateAnimation(name.Trim());
        int bakeRate = 120;
        // Multi-action models may use a different frame rate for each animation.
        // Let the workbench infer the new end frame from the cropped keys.
        if (source.Extras is JsonObject settings && settings["cuiguangFps"] is JsonValue rate &&
            rate.TryGetValue<int>(out int fps) && fps is >= 1 and <= 240)
        {
            bool baking = source.Channels.Any(c => c.TargetNodePath switch
            {
                PropertyPath.translation => c.GetTranslationSampler().InterpolationMode == AnimationInterpolationMode.CUBICSPLINE,
                PropertyPath.rotation => c.GetRotationSampler().InterpolationMode == AnimationInterpolationMode.CUBICSPLINE,
                PropertyPath.scale => c.GetScaleSampler().InterpolationMode == AnimationInterpolationMode.CUBICSPLINE,
                PropertyPath.weights => c.GetMorphSampler().InterpolationMode == AnimationInterpolationMode.CUBICSPLINE,
                _ => false
            });
            if (baking) bakeRate = ((120 + fps - 1) / fps) * fps;
            int outputRate = baking ? bakeRate : fps;
            result.Extras = new JsonObject { ["cuiguangFps"] = outputRate };
            if (settings["cuiguangEvents"] is JsonArray { Count: <= 4096 } events)
            {
                var trimmed = new JsonArray();
                foreach (var item in events)
                {
                    if (item is not JsonObject e || e["frame"] is not JsonValue at || !at.TryGetValue<int>(out int f)) continue;
                    float seconds = (float)f / fps;
                    if (seconds < start || seconds > end) continue;
                    var shifted = e.DeepClone();
                    shifted["frame"] = (int)MathF.Round((seconds - start) * outputRate);
                    trimmed.Add(shifted);
                }
                if (trimmed.Count != 0) result.Extras["cuiguangEvents"] = trimmed;
            }
            if (copy.Extras == null) copy.Extras = new JsonObject();
            if (copy.Extras is JsonObject root) root["cuiguangFps"] = outputRate;
        }
        int bakeBudget = 2_000_000;
        foreach (var channel in source.Channels)
        {
            if (channel.TargetNode is not { } original)
                throw new InvalidDataException("暂不支持裁剪含非节点轨道的动画。");
            var node = copy.LogicalNodes[original.LogicalIndex];
            switch (channel.TargetNodePath)
            {
                case PropertyPath.translation:
                    var position = channel.GetTranslationSampler();
                    result.CreateTranslationChannel(node, Keys(position), position.InterpolationMode != AnimationInterpolationMode.STEP);
                    break;
                case PropertyPath.scale:
                    var scale = channel.GetScaleSampler();
                    result.CreateScaleChannel(node, Keys(scale), scale.InterpolationMode != AnimationInterpolationMode.STEP);
                    break;
                case PropertyPath.rotation:
                    var rotation = channel.GetRotationSampler();
                    result.CreateRotationChannel(node, Keys(rotation), rotation.InterpolationMode != AnimationInterpolationMode.STEP);
                    break;
                case PropertyPath.weights:
                    var weights = channel.GetMorphSampler();
                    var keys = Keys(weights);
                    result.CreateMorphChannel(node, keys, keys[0].Length, weights.InterpolationMode != AnimationInterpolationMode.STEP);
                    break;
                default:
                    throw new InvalidDataException($"暂不支持裁剪 {channel.TargetNodePath} 轨道。");
            }
        }
        return copy.WriteGLB().ToArray();

        Dictionary<float, T> Keys<T>(IAnimationSampler<T> track)
        {
            // A channel can start later or end earlier than the clip. Use the same
            // sampling/clamping as the animator at both newly introduced keys.
            var sampler = track.CreateCurveSampler(true);
            var keys = new Dictionary<float, T> { [0] = sampler.GetPoint(start) };
            if (track.InterpolationMode == AnimationInterpolationMode.CUBICSPLINE)
            {
                // Cropping a normalized quaternion spline changes its tangents.
                // Bake at 120 Hz or the next exact multiple of the take FPS.
                double frames = Math.Ceiling((double)(end - start) * bakeRate);
                if (frames > bakeBudget) throw new InvalidDataException("样条动画过长，请缩短裁剪范围。");
                bakeBudget -= (int)frames;
                for (int frame = 1; frame < frames; frame++)
                {
                    float t = (float)frame / bakeRate;
                    keys[t] = sampler.GetPoint(start + t);
                }
                foreach (var (time, key) in track.GetCubicKeys())
                    if (time > start && time < end) keys[time - start] = key.Item2;
            }
            else
            {
                foreach (var (time, value) in track.GetLinearKeys())
                    if (time > start && time < end) keys[time - start] = value;
            }
            keys[end - start] = sampler.GetPoint(end);
            return keys;
        }
    }
}
