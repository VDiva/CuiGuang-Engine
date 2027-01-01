using System.Numerics;

namespace CuiGuang.Core;

public sealed class RigIk2D
{
    public string Name { get; set; } = "";
    public string[] Bones { get; set; } = [];
    public string Target { get; set; } = "";
    public float Mix { get; set; } = 1;
    public bool BendPositive { get; set; } = true;
}

public sealed partial class Rig2D
{
    void ValidateIk(HashSet<string> names)
    {
        if (Ik is not { Count: <= 64 }) throw new InvalidDataException("每个角色最多 64 个 IK 约束。");
        var used = new HashSet<string>();
        foreach (var ik in Ik)
        {
            if (ik == null || ik.Name is not { Length: > 0 and <= 64 } || ik.Name.Trim() != ik.Name ||
                ik.Name.Any(char.IsControl) || !used.Add(ik.Name) || ik.Mix is not (>= 0 and <= 1) ||
                ik.Bones is not { Length: 1 or 2 } || ik.Bones.Any(b => !names.Contains(b)) ||
                !names.Contains(ik.Target) || ik.Bones.Length == 2 && Bones[BoneIndex(ik.Bones[1])].Parent != ik.Bones[0])
                throw new InvalidDataException("请检查 IK 名称、目标、混合权重和骨骼顺序。双骨 IK 需要连续的父骨与子骨。");
            for (string p = ik.Target; p != ""; p = Bones[BoneIndex(p)].Parent)
                if (p == ik.Bones[0]) throw new InvalidDataException("IK 目标不能位于受约束的骨骼分支内。");
        }
    }

    public RigIk2D AddIk(string tip, int length = 2, bool bendPositive = true)
    {
        int index = BoneIndex(tip);
        if (index < 0 || length is not (1 or 2) || length == 2 && Bones[index].Parent.Length == 0)
            throw new InvalidDataException("请选择一根骨骼，双骨 IK 需要有父骨的末端骨骼。");
        int first = length == 1 ? index : BoneIndex(Bones[index].Parent);
        int parent = BoneIndex(Bones[first].Parent);
        var pose = Pose(null, 0);
        var offset = Vector2.Transform(new Vector2(Bones[index].Length, 0), pose[index]);
        if (parent >= 0 && Matrix3x2.Invert(pose[parent], out var inverse)) offset = Vector2.Transform(offset, inverse);
        string stem = tip[..Math.Min(tip.Length, 48)].TrimEnd();
        string name = stem + ".ik";
        for (int i = 2; BoneIndex(name + ".target") >= 0 || Ik.Any(k => k.Name == name); i++) name = stem + ".ik" + i;
        var ik = new RigIk2D { Name = name, Target = name + ".target", BendPositive = bendPositive,
            Bones = length == 1 ? [tip] : [Bones[first].Name, tip] };
        Bones.Add(new() { Name = ik.Target, Parent = Bones[first].Parent, X = offset.X, Y = offset.Y, Length = 12 });
        Ik.Add(ik);
        try { Validate(); }
        catch { Ik.RemoveAt(Ik.Count - 1); Bones.RemoveAt(Bones.Count - 1); throw; }
        return ik;
    }

    // Work in the parent frame of the chain, before any ancestor scaling or reflection.
    void SolveIk(Matrix3x2[] local, Matrix3x2[] pose, IReadOnlyDictionary<string, Vector2>? targets)
    {
        static float Angle(Vector2 v) => MathF.Atan2(v.Y, v.X);
        static float Wrap(float a) => MathF.IEEERemainder(a, MathF.Tau);
        foreach (var ik in Ik)
        {
            if (ik.Mix == 0) continue;
            int first = BoneIndex(ik.Bones[0]), parent = BoneIndex(Bones[first].Parent);
            Vector2 target = pose[BoneIndex(ik.Target)].Translation;
            if (parent >= 0)
            {
                if (!Matrix3x2.Invert(pose[parent], out var inverse)) continue;
                target = Vector2.Transform(target, inverse);
            }
            var a = local[first];
            target -= a.Translation;
            if (!float.IsFinite(target.LengthSquared())) continue;
            var direction = Vector2.TransformNormal(Vector2.UnitX, a);
            if (ik.Bones.Length == 2)
            {
                int last = BoneIndex(ik.Bones[1]);
                var b = local[last];
                var q = b.Translation;
                var w = Vector2.TransformNormal(new(Bones[last].Length, 0), b);
                float delta = 0;
                if (q.LengthSquared() > 1e-12f && w.LengthSquared() > 1e-12f)
                {
                    float elbow = Elbow(a, q, w.Length(), target.Length(), ik.BendPositive);
                    delta = Wrap(Angle(q) + elbow - Angle(w));
                }
                direction = Vector2.TransformNormal(q + Vector2.TransformNormal(w, Matrix3x2.CreateRotation(delta)), a);
                local[last] = b * Matrix3x2.CreateRotation(delta * ik.Mix, b.Translation);
            }
            if (direction.LengthSquared() > 1e-12f && target.LengthSquared() > 1e-12f)
                local[first] = a * Matrix3x2.CreateRotation(Wrap(Angle(target) - Angle(direction)) * ik.Mix, a.Translation);
            for (int j = first; j < Bones.Count; j++)
            {
                int p = BoneIndex(Bones[j].Parent);
                pose[j] = p < 0 ? local[j] : local[j] * pose[p];
                if (targets != null && targets.TryGetValue(Bones[j].Name, out var goal)) pose[j].Translation = goal;
            }
        }
    }

    static float Elbow(Matrix3x2 a, Vector2 q, float length, float radius, bool positive)
    {
        float sx = new Vector2(a.M11, a.M12).Length(), sy = new Vector2(a.M21, a.M22).Length();
        float sign = positive ? 1 : -1;
        if (Math.Abs(sx - sy) < 1e-6f && sx > 1e-6f)
        {
            float r = radius / sx;
            return sign * MathF.Acos(Math.Clamp((r*r - q.LengthSquared() - length*length) / (2*q.Length()*length), -1, 1));
        }
        // With nonuniform scale the tip moves on an ellipse. Bracket an intersection
        // on the requested side, or keep the nearest reachable point for a distant goal.
        var axis = Vector2.Normalize(q) * length;
        float Error(float angle) =>
            Vector2.TransformNormal(q + Vector2.TransformNormal(axis, Matrix3x2.CreateRotation(angle)), a).Length() - radius;
        float prev = Error(0), best = 0, distance = Math.Abs(prev);
        for (int i = 1; i <= 64; i++)
        {
            float hi = sign * MathF.PI * i / 64;
            float error = Error(hi);
            if (Math.Abs(error) < distance) { best = hi; distance = Math.Abs(error); }
            if ((prev < 0) != (error < 0))
            {
                float lo = sign * MathF.PI * (i - 1) / 64;
                for (int n = 0; n < 20; n++)
                {
                    float mid = (hi + lo) / 2;
                    if ((Error(mid) < 0) == (prev < 0)) lo = mid;
                    else hi = mid;
                }
                return (hi + lo) / 2;
            }
            prev = error;
        }
        return best;
    }
}
