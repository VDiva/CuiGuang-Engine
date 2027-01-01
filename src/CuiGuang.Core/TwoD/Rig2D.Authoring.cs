using System.Numerics;

namespace CuiGuang.Core;

public sealed partial class Rig2D
{
    public Dictionary<string, Matrix3x2> BindMatrices()
    {
        var pose = Pose(null, 0);
        return Bones.Select((b, i) => (b.Name, Matrix: pose[i])).ToDictionary(p => p.Name, p => p.Matrix);
    }

    // Correct joint placement without moving the artwork. Retain each anchor
    // separately so imported weights with divergent bind points stay editable.
    public void PreserveMeshPose(IReadOnlyDictionary<string, Matrix3x2> previous)
    {
        var now = BindMatrices();
        var corrections = new Dictionary<string, Matrix3x2>();
        foreach (var (name, m) in now)
        {
            if (!previous.TryGetValue(name, out var old) || old == m) continue;
            if (!Matrix3x2.Invert(m, out var inv)) throw new InvalidDataException("请检查绑定姿势的缩放。");
            corrections.Add(name, old * inv);
        }
        foreach (var slot in Slots)
        {
            if (slot.Mesh == null) continue;
            foreach (var v in slot.Mesh.Vertices)
                foreach (var w in v.Weights)
                {
                    if (!corrections.TryGetValue(w.Bone, out var change)) continue;
                    var anchor = Vector2.Transform(new Vector2(w.X, w.Y), change);
                    (w.X, w.Y) = (anchor.X, anchor.Y);
                }
        }
    }

    // Build in the attachment's local frame. No image recognition is assumed.
    public string[] AutoRig(RigSlot2D slot, string prefix, int count = 3, string axis = "auto")
    {
        if (!Slots.Contains(slot) || string.IsNullOrWhiteSpace(prefix) || prefix.Length > 40 || prefix.Trim() != prefix ||
            count is < 1 or > 32 || axis is not ("auto" or "x" or "y" or "humanoid"))
            throw new InvalidDataException("请指定角色附件、1 至 40 字的前缀、1 至 32 根骨骼及有效轴向。");
        if (axis == "auto") axis = slot.Width >= slot.Height ? "x" : "y";
        int start = Bones.Count;
        var frame = slot.World(this, Pose(null, 0));
        void Link(string tail, string parent, Vector2 a, Vector2 b)
        {
            var name = prefix + tail;
            var source = parent == "" ? slot.Bone : prefix + parent;
            if (BoneIndex(name) >= 0) throw new InvalidDataException($"骨骼「{name}」已存在，请更换前缀。");
            if (!Matrix3x2.Invert(Pose(null, 0)[BoneIndex(source)], out var inv))
                throw new InvalidDataException("父骨缩放不可逆。");
            var local = frame * inv;
            var p = Vector2.Transform(a, local);
            var v = Vector2.TransformNormal(b - a, local);
            Bones.Add(new() { Name = name, Parent = source, X = p.X, Y = p.Y,
                Length = Math.Max(1, v.Length()), Rotation = float.RadiansToDegrees(MathF.Atan2(v.Y, v.X)) });
        }
        try
        {
            if (axis == "humanoid")
            {
                Link("hips", "", new(0, -.09f), new(0, .02f));
                Link("body", "hips", new(0, .02f), new(0, .295f));
                Link("head", "body", new(0, .295f), new(0, .49f));
                foreach (var (suffix, sign) in new[] { (".L", 1), (".R", -1) })
                {
                    Vector2 P(float x, float y) => new(sign * x, y);
                    Link("arm" + suffix, "body", P(.16f, .25f), P(.31f, .105f));
                    Link("forearm" + suffix, "arm" + suffix, P(.31f, .105f), P(.415f, -.025f));
                    Link("hand" + suffix, "forearm" + suffix, P(.415f, -.025f), P(.48f, -.09f));
                    Link("thigh" + suffix, "hips", P(.095f, -.07f), P(.13f, -.26f));
                    Link("shin" + suffix, "thigh" + suffix, P(.13f, -.26f), P(.16f, -.455f));
                    Link("foot" + suffix, "shin" + suffix, P(.16f, -.455f), P(.25f, -.485f));
                }
            }
            else
            {
                Vector2 Point(int i) => (axis == "x" ? Vector2.UnitX : Vector2.UnitY) * ((float)i / count - .5f);
                for (int i = 0; i < count; i++) Link($"{i+1}", i == 0 ? "" : $"{i}", Point(i), Point(i+1));
            }
            Validate();
            return Bones.Skip(start).Select(b => b.Name).ToArray();
        }
        catch { Bones.RemoveRange(start, Bones.Count - start); throw; }
    }

    public RigClip2D GenerateMotion(string[] bones, string name, string preset, float duration, float amplitude)
    {
        if (bones.Length == 0 || bones.Distinct().Count() != bones.Length || bones.Any(b => BoneIndex(b) < 0) ||
            preset is not ("wave" or "sway" or "bounce") || amplitude is not (>= -3600 and <= 3600))
            throw new InvalidDataException("请指定已有且不重复的骨骼、动作类型和幅度。");
        var clip = new RigClip2D { Name = name, Duration = duration };
        for (int i = 0; i < bones.Length; i++)
        {
            const int steps = 16;
            for (int j = 0; j <= steps; j++)
            {
                float phase = MathF.Tau * (j % steps) / steps;
                var key = new RigKey2D { Bone = bones[i], Time = duration * ((float)j / steps) };
                if (preset == "bounce") key.Y = amplitude * (1 - MathF.Cos(phase)) * .5f;
                else key.Rotation = amplitude * MathF.Sin(phase - (preset == "wave" ? .8f * i : 0));
                clip.Keys.Add(key);
            }
        }
        int at = Clips.FindIndex(c => c.Name == name);
        var old = at < 0 ? null : Clips[at];
        if (at == -1) Clips.Add(clip); else Clips[at] = clip;
        try { Validate(); }
        catch { if (old == null) Clips.Remove(clip); else Clips[at] = old; throw; }
        return clip;
    }
}
