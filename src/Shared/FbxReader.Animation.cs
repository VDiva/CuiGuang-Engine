using System.Numerics;
using System.Text.Json.Nodes;
using SharpGLTF.Schema2;
using Ufbx.NET;

namespace CuiGuang.Modeling;

internal sealed partial class FbxReader
{
    void Animations(UfbxScene source)
    {
        int rate = source.Settings.FramesPerSecond is >= 1 and <= 240
            ? (int)Math.Round(source.Settings.FramesPerSecond) : 30;
        long budget = 4_000_000;
        if (source.AnimCurves.Sum(c => (long)c.Keyframes.Length) > budget)
            throw new InvalidDataException("FBX 动画包含过多关键帧。");
        // Some exporters store a rigid take as one stack per animated object.
        // Only combine disjoint tracks with a matching Object|Take prefix.
        string Take(UfbxAnimStack stack)
        {
            var name = Name(stack.Name);
            int split = name.IndexOf('|');
            if (split > 0 && split + 1 < name.Length && stack.Layers.SelectMany(l => l.AnimProps)
                .Any(p => p.Element is UfbxNode n && Name(n.Name) == name[..split])) return name[(split + 1)..];
            return name;
        }
        var takes = new Dictionary<string, Animation>();
        foreach (var stack in source.AnimStacks)
        {
            var name = Take(stack);
            if (name.Length == 0) name = $"Clip {model.LogicalAnimations.Count + 1}";
            int fps = UfbxEvaluate.FindProp(stack.Props, "cuiguangFps", out var prop) &&
                prop.ValueInt is >= 1 and <= 240 ? (int)prop.ValueInt : rate;
            double duration = stack.TimeEnd - stack.TimeBegin;
            if (!double.IsFinite(duration) || duration * fps > 1_000_000)
                throw new InvalidDataException("FBX 动画时长超出上限。");
            var options = new UfbxBakeOpts
            {
                TrimStartTime = true, ResampleRate = fps, MaxKeyframeSegments = 16384,
                TempAllocator = new() { MemoryLimit = 256 << 20 },
                ResultAllocator = new() { MemoryLimit = 256 << 20 }
            };
            var error = new UfbxError();
            var baked = UfbxBakeApi.BakeAnim(source, stack.Anim, options, error)
                ?? throw new InvalidDataException($"无法读取 FBX 动画「{name}」。" + error.Description);
            try
            {
                var animated = stack.Layers.SelectMany(l => l.AnimProps).Select(p => p.Element).ToHashSet();
                var channels = morphs.Where(m => m.Value.Any(c => animated.Contains(c))).ToArray();
                if (baked.Nodes.Length == 0 && channels.Length == 0) continue;
                if (!takes.TryGetValue(name, out var clip) || Name(stack.Name) == name ||
                    baked.Nodes.Any(b => clip.FindChannels(nodes[source.Nodes[b.TypedId]]).Any()))
                {
                    takes[name] = clip = model.CreateAnimation(name);
                    clip.Extras = new JsonObject { ["cuiguangFps"] = fps };
                }
                foreach (var track in baked.Nodes)
                {
                    var node = nodes[source.Nodes[track.TypedId]];
                    if ((budget -= track.TranslationKeys.Length + track.RotationKeys.Length + track.ScaleKeys.Length) < 0)
                        throw new InvalidDataException("FBX 展开后的关键帧过多。");
                    if (track.TranslationKeys.Length > 0) clip.CreateTranslationChannel(node, Keys(track.TranslationKeys), true);
                    if (track.ScaleKeys.Length > 0) clip.CreateScaleChannel(node, Keys(track.ScaleKeys), true);
                    if (track.RotationKeys.Length == 0) continue;
                    var rotations = new SortedDictionary<float, Quaternion>();
                    Quaternion previous = Quaternion.Identity;
                    foreach (var key in track.RotationKeys)
                    {
                        var q = Q(key.Value);
                        if (Quaternion.Dot(previous, q) < 0) q = -q;
                        rotations[Time(key.Time)] = previous = q;
                    }
                    clip.CreateRotationChannel(node, rotations, true);
                }
                foreach (var (node, targets) in channels)
                {
                    int frames = checked((int)Math.Ceiling(Math.Max(duration, baked.KeyTimeMax) * fps));
                    if ((budget -= ((long)frames + 1) * targets.Length) < 0)
                        throw new InvalidDataException("FBX 形态键动画过大。");
                    var weights = new Dictionary<float, float[]>();
                    for (int i = 0; i <= frames; i++)
                        weights[(float)i / fps] = targets.Select(c =>
                            (float)UfbxEvaluate.BlendWeight(stack.Anim, c, stack.TimeBegin + (double)i / fps)).ToArray();
                    clip.CreateMorphChannel(node, weights, targets.Length, true);
                }
            }
            finally { UfbxBakeApi.FreeBakedAnim(baked); }
        }
    }

    static float Time(double time) => (float)Math.Max(0, time);

    static SortedDictionary<float, Vector3> Keys(UfbxBakedVec3[] keys)
    {
        var result = new SortedDictionary<float, Vector3>();
        foreach (var key in keys) result[Time(key.Time)] = V(key.Value);
        return result;
    }
}
