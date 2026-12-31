using System.Numerics;

namespace CuiGuang.PlayKit.Animation;

/// <summary>Point-based ragdoll with fixed 120 Hz Verlet integration, bone distances and optional torso braces.</summary>
public sealed class Ragdoll
{
    readonly List<(int A, int B, float Length, bool Minimum)> constraints = [];
    readonly Vector3[] points, previous;
    readonly Skeleton rig;
    readonly float[] inverseMass, radii;
    double remainder;
    public ReadOnlySpan<Vector3> Positions => points;
    public Ragdoll(Pose initial, IEnumerable<string>? torso = null)
    {
        rig = initial.Rig;
        points = initial.World.Select(x => x.Position).ToArray();
        previous = (Vector3[])points.Clone();
        radii = Enumerable.Repeat(.055f, points.Length).ToArray();
        inverseMass = Enumerable.Repeat(1f, points.Length).ToArray();
        for (int i = 1; i < rig.Count; i++) Brace(rig[i].Parent, i);
        if (torso == null) return;
        var rigid = torso.Select(n => rig[n]).Distinct().ToArray();
        for (int i = 0; i < rigid.Length; i++)
        {
            inverseMass[rigid[i]] = .5f;
            for (int j = i + 1; j < rigid.Length; j++)
                if (rig[rigid[i]].Parent != rigid[j] && rig[rigid[j]].Parent != rigid[i])
                    Brace(rigid[i], rigid[j]);
        }
    }
    void Brace(int a, int b) => constraints.Add((a, b, Vector3.Distance(points[a], points[b]), false));
    public void LimitFold(string a, string b, float minimum)
    {
        if (!(minimum >= 0 && float.IsFinite(minimum))) throw new ArgumentException("距离必须为非负有限值");
        constraints.Add((rig[a], rig[b], minimum, true));
    }
    public void SetRadius(string joint, float radius)
    {
        if (!float.IsFinite(radius) || radius < 0) throw new ArgumentOutOfRangeException(nameof(radius));
        radii[rig[joint]] = radius;
    }
    public void Kick(string joint, Vector3 velocity)
    {
        if (!float.IsFinite(velocity.LengthSquared())) throw new ArgumentException("速度无效");
        previous[rig[joint]] -= velocity * Step;
    }
    const float Step = 1f / 120;
    public void Advance(float seconds, Func<float,float,float>? floor = null)
    {
        if (!float.IsFinite(seconds) || seconds < 0) throw new ArgumentOutOfRangeException(nameof(seconds));
        remainder += Math.Min(seconds, .25f);
        while (remainder >= Step)
        {
            remainder -= Step;
            for (int i = 0; i < points.Length; i++)
            {
                var p = points[i];
                points[i] += (p - previous[i]) * .996f - Vector3.UnitY * (9.81f * Step * Step);
                previous[i] = p;
            }
            for (int pass = 0; pass < 12; pass++)
            {
                foreach (var (a, b, desired, minimum) in constraints)
                {
                    var delta = points[b] - points[a];
                    float d = delta.Length();
                    if (d < 1e-7f || (minimum && d >= desired)) continue;
                    delta *= (d - desired) / (d * (inverseMass[a] + inverseMass[b]));
                    points[a] += delta * inverseMass[a];
                    points[b] -= delta * inverseMass[b];
                }
                for (int i = 0; i < points.Length; i++)
                {
                    var p = points[i];
                    float ground = (floor?.Invoke(p.X, p.Z) ?? 0) + radii[i];
                    if (p.Y >= ground) continue;
                    points[i].Y = ground;
                    var speed = points[i] - previous[i];
                    previous[i] = points[i] - new Vector3(speed.X * .89f, Math.Max(0, speed.Y), speed.Z * .89f);
                }
            }
        }
    }
}
