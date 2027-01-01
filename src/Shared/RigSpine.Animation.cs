using System.Text.Json;
using CuiGuang.Core;

namespace CuiGuang.Editor;

internal static partial class RigSpine
{
    // Bone property timelines are independent in Spine. A key in .cgrig2d
    // carries the entire local pose, with one interpolation for all channels.
    readonly record struct Frame(float Time, float Value, bool Step, float[]? Bezier);
    sealed class Channel(float setup)
    {
        public readonly List<Frame> Keys = [];

        public float At(float time)
        {
            int lo = 0, hi = Keys.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (Keys[mid].Time <= time) lo = mid + 1;
                else hi = mid;
            }
            if (lo == 0) return setup;
            var a = Keys[lo - 1];
            if (lo == Keys.Count || a.Time == time || a.Step) return a.Value;
            var b = Keys[lo];
            if (a.Bezier is not { } c) return float.Lerp(a.Value, b.Value, (time - a.Time) / (b.Time - a.Time));

            static float Cubic(float a, float b, float c, float d, float t)
            {
                float s = 1 - t;
                return s * s * s * a + 3 * s * t * (s * b + t * c) + t * t * t * d;
            }
            // Control points use seconds and property units, not normalized fractions.
            float left = 0, right = 1;
            for (int i = 0; i < 20; i++)
            {
                float mid = (left + right) / 2;
                if (Cubic(a.Time, c[0], c[2], b.Time, mid) < time) left = mid;
                else right = mid;
            }
            return Cubic(a.Value, c[1], c[3], b.Value, (left + right) / 2);
        }

        public string? Curve(float start, float end)
        {
            int i = Keys.FindLastIndex(f => f.Time <= start);
            if (i < 0) return Keys.Count != 0 && Keys[0].Time == end && Keys[0].Value != setup ? "step" : null;
            if (i + 1 == Keys.Count) return null;
            var a = Keys[i];
            var b = Keys[i + 1];
            if (a.Step) return b.Time == end && a.Value != b.Value ? "step" : null;
            if (a.Bezier is not { } c) return a.Value == b.Value ? null : "linear";
            if (c[1] == a.Value && c[3] == b.Value)
            {
                if (a.Value == b.Value) return null;
                if (start == a.Time && end == b.Time &&
                    Math.Abs(c[0] - float.Lerp(start, end, 1f / 3)) < .00001f &&
                    Math.Abs(c[2] - float.Lerp(start, end, 2f / 3)) < .00001f)
                    return "smooth";
            }
            return "bezier";
        }
    }

    static void ReadAnimations(Rig2D rig, JsonElement data, HashSet<string> notes)
    {
        foreach (var action in Fields(Get(data, "animations")))
        {
            if (rig.Clips.Count >= 64) throw Bad("最多支持 64 个动作。");
            var clip = new RigClip2D { Name = action.Name, Duration = .05f };
            var tracks = new Dictionary<string, Channel[]>();
            foreach (var group in Fields(action.Value))
            {
                if (group.Name != "bones") { notes.Add($"未导入 {group.Name} 动画轨道。"); continue; }
                foreach (var bone in Fields(group.Value))
                {
                    if (rig.BoneIndex(bone.Name) < 0) throw Bad($"动作 {clip.Name} 引用了未知骨骼 {bone.Name}。");
                    Channel[] channels = [new(0), new(0), new(0), new(1), new(1)];
                    foreach (var property in Fields(bone.Value))
                    {
                        (int start, int count) = property.Name.ToLowerInvariant() switch
                        {
                            "translate" => (0, 2), "translatex" => (0, 1), "translatey" => (1, 1),
                            "rotate" => (2, 1), "scale" => (3, 2), "scalex" => (3, 1), "scaley" => (4, 1),
                            _ => (-1, 0)
                        };
                        if (start < 0) { notes.Add($"未导入骨骼的 {property.Name} 动画轨道。"); continue; }
                        if (channels.Skip(start).Take(count).Any(c => c.Keys.Count != 0))
                            throw Bad($"{bone.Name} 的动画轨道重复。");
                        foreach (var frame in Items(bone.Value, property.Name, 4096))
                        {
                            float time = Number(frame, "time");
                            if (time is < 0 or > 300 || frame.ValueKind != JsonValueKind.Object)
                                throw Bad("关键帧须为对象，时间应在 0 到 300 秒之间。");
                            clip.Duration = Math.Max(time, clip.Duration);
                            var curve = Get(frame, "curve");
                            bool step = curve.ValueKind == JsonValueKind.String && curve.GetString() == "stepped";
                            float[]? bezier = curve.ValueKind == JsonValueKind.Array ?
                                Items(frame, "curve", 8).Select(Value).ToArray() : null;
                            if (bezier != null && bezier.Length != count * 4) throw Bad("贝塞尔控制点数量无效。");
                            if (bezier == null && !step && curve.ValueKind != JsonValueKind.Undefined &&
                                (curve.ValueKind != JsonValueKind.String || curve.GetString() != "linear"))
                                throw Bad("无法识别的关键帧曲线。");
                            for (int i = 0; i < count; i++)
                            {
                                string field = count > 1 ? (i == 0 ? "x" : "y") : start == 2 && Has(frame, "angle") ? "angle" : "value";
                                float value = Number(frame, field, start >= 3 ? 1 : 0);
                                var keys = channels[start + i].Keys;
                                if (keys.Count != 0 && time <= keys[^1].Time) throw Bad("同一动画轨道的时间应严格递增。");
                                keys.Add(new(time, value, step, bezier?[(i * 4)..(i * 4 + 4)]));
                            }
                        }
                    }
                    if (channels.Any(c => c.Keys.Count > 0)) tracks.Add(bone.Name, channels);
                }
            }
            foreach (var (bone, channels) in tracks)
                MergeTracks(clip, bone, channels, notes);
            rig.Clips.Add(clip);
        }
    }

    static void MergeTracks(RigClip2D clip, string bone, Channel[] channels, HashSet<string> notes)
    {
        var times = channels.SelectMany(c => c.Keys.Select(k => k.Time))
            .Append(0).Append(clip.Duration).Distinct().Order().ToArray();
        void Add(float time, string curve)
        {
            if (clip.Keys.Count >= 4096) throw Bad($"动作 {clip.Name} 合并轨道后超出 4096 帧。");
            clip.Keys.Add(new()
            {
                Bone = bone, Time = time, Curve = curve, X = channels[0].At(time), Y = channels[1].At(time),
                Rotation = channels[2].At(time), ScaleX = channels[3].At(time), ScaleY = channels[4].At(time)
            });
        }
        void Bake(float a, float b, int remaining)
        {
            if (remaining > 0)
            {
                for (int i = 0; i < channels.Length; i++)
                {
                    var c = channels[i];
                    float x = c.At(a), y = c.At(b);
                    float tolerance = i < 3 ? .1f : .002f;
                    if (Close(.25f) && Close(.5f) && Close(.75f)) continue;
                    bool Close(float t) => Math.Abs(c.At(float.Lerp(a, b, t)) - float.Lerp(x, y, t)) <= tolerance;
                    float mid = (a + b) * .5f;
                    if (mid == a || mid == b) break;
                    Bake(a, mid, remaining - 1);
                    Bake(mid, b, remaining - 1);
                    return;
                }
            }
            Add(a, "linear");
        }
        for (int i = 1; i < times.Length; i++)
        {
            float a = times[i - 1], b = times[i];
            var curves = channels.Select(c => c.Curve(a, b)).Where(c => c != null).Distinct().ToArray();
            if (curves.Length == 0) Add(a, "linear");
            else if (curves.Length == 1 && curves[0] != "bezier") Add(a, curves[0]!);
            else
            {
                notes.Add("贝塞尔或各轴插值不一致的区间已采样为线性关键帧。");
                if (curves.Contains("step"))
                {
                    float before = Math.Max(a, b - .0001f);
                    if (before > a) Bake(a, before, 10);
                    Add(before, "step");
                }
                else Bake(a, b, 10);
            }
        }
        Add(clip.Duration, "linear");
    }

    static object AnimationData(RigClip2D clip, string root)
    {
        var bones = new Dictionary<string, object>();
        foreach (var track in clip.Keys.GroupBy(k => k.Bone))
        {
            var keys = track.OrderBy(k => k.Time).ToList();
            var first = keys[0];
            var last = keys[^1];
            if (first.Time > 0) keys.Insert(0, clip.Sample(track.Key, 0));
            if (last.Time < clip.Duration) keys.Add(clip.Sample(track.Key, clip.Duration));
            bones[track.Key] = new
            {
                rotate = Frames(k => k.Rotation), translate = Frames(k => k.X, k => k.Y),
                scale = Frames(k => k.ScaleX, k => k.ScaleY)
            };

            IEnumerable<object> Frames(Func<RigKey2D, float> x, Func<RigKey2D, float>? y = null)
            {
                for (int i = 0; i < keys.Count; i++)
                {
                    var a = keys[i];
                    object? curve = null;
                    if (i + 1 < keys.Count && a.Curve == "step") curve = "stepped";
                    if (i + 1 < keys.Count && a.Curve == "smooth")
                    {
                        var b = keys[i + 1];
                        var controls = new List<float>();
                        Append(x);
                        if (y != null) Append(y);
                        curve = controls;

                        void Append(Func<RigKey2D, float> axis)
                        {
                            float left = axis(a), right = axis(b);
                            // Split a smooth segment crossing the loop boundary at its actual tangent.
                            if (clip.Loop && a.Time < first.Time || clip.Loop && b.Time > last.Time)
                            {
                                float gap = first.Time + clip.Duration - last.Time;
                                float t = (clip.Duration - last.Time) / gap;
                                float offset = (axis(first) - axis(last)) * 2 * t * (1 - t) * (b.Time - a.Time) / gap;
                                if (a.Time < first.Time) left += offset;
                                if (b.Time > last.Time) right -= offset;
                            }
                            controls.AddRange([float.Lerp(a.Time, b.Time, 1f / 3), left, float.Lerp(a.Time, b.Time, 2f / 3), right]);
                        }
                    }
                    if (y == null) yield return new { time = a.Time, value = x(a), curve };
                    else yield return new { time = a.Time, x = x(a), y = y(a), curve };
                }
            }
        }
        if (bones.Count == 0) bones[root] = new { rotate = new[] { new { time = clip.Duration, value = 0 } } };
        return new { bones };
    }
}
