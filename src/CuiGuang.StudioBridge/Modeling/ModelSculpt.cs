using System.Numerics;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelDocument
{
    public Vector3[] Normals(IReadOnlyList<Vector3>? positions = null)
    {
        positions ??= Vertices;
        // Weight by the corner angle. Splitting a planar quad on either diagonal
        // must give the same normal at the original corners.
        var result = new Vector3[positions.Count];
        for (int k = 0; k < Indices.Count; k += 3)
        {
            int a = Indices[k], b = Indices[k + 1], c = Indices[k + 2];
            var ab = positions[b] - positions[a];
            var bc = positions[c] - positions[b];
            var ca = positions[a] - positions[c];
            var n = Vector3.Cross(ab, -ca);
            float area = n.Length();
            if (area <= 0 || !float.IsFinite(area)) continue;
            n /= area;
            result[a] += n * MathF.Atan2(area, Vector3.Dot(ab, -ca));
            result[b] += n * MathF.Atan2(area, Vector3.Dot(bc, -ab));
            result[c] += n * MathF.Atan2(area, Vector3.Dot(ca, -bc));
        }
        for (int i = 0; i < result.Length; ++i)
            result[i] = result[i].LengthSquared() > 1e-16f ? Vector3.Normalize(result[i]) : Vector3.UnitY;
        return result;
    }

    List<(int Id, float Falloff)> Brush(Vector3 center, float radius, float strength, bool mirrorX=false)
    {
        CheckPosition(center);
        if (!float.IsFinite(radius) || radius <= 0 || !float.IsFinite(strength))
            throw new InvalidDataException("请设置有效的笔刷半径和强度。");
        var result = new List<(int, float)>();
        if (strength == 0) return result;
        for (int i = 0; i < Vertices.Count; ++i)
        {
            var point=Vertices[i];
            // Reflect the test point so overlapping brush volumes affect a vertex only once.
            if (mirrorX) point.X=MathF.CopySign(point.X,center.X);
            float distance = Vector3.DistanceSquared(point, center);
            if (distance >= radius * radius) continue;
            float t = 1 - MathF.Sqrt(distance) / radius;
            result.Add((i, t * t * (3 - 2 * t)));
        }
        return result;
    }

    public void Sculpt(Vector3 center, float radius, float strength, string mode, bool mirrorX=false)
    {
        if (mode is not ("draw" or "inflate" or "smooth")) throw new InvalidDataException("未知雕刻笔刷。");
        var hits = Brush(center, radius, strength, mirrorX);
        if(Mask.Count>0)hits.RemoveAll(h=>Mask.Contains(h.Id));
        if (hits.Count == 0) return;
        var next = new Vector3[hits.Count];
        if (mode == "smooth")
        {
            // Average the original one-ring, including neighbours outside the brush.
            var sums = new Vector3[Vertices.Count];
            var count = new int[Vertices.Count];
            var affected = new bool[Vertices.Count];
            foreach (var hit in hits) affected[hit.Id] = true;
            var seen = new HashSet<(int, int)>();
            void Visit(int a, int b)
            {
                if ((!affected[a] && !affected[b]) || !seen.Add(Edge(a, b))) return;
                sums[a] += Vertices[b]; count[a]++;
                sums[b] += Vertices[a]; count[b]++;
            }
            for (int k = 0; k < Indices.Count; k += 3)
            {
                int a = Indices[k], b = Indices[k + 1], c = Indices[k + 2];
                Visit(a, b); Visit(b, c); Visit(c, a);
            }
            for (int i = 0; i < hits.Count; ++i)
            {
                var (id, w) = hits[i];
                next[i] = count[id] == 0 ? Vertices[id] : Vector3.Lerp(Vertices[id], sums[id] / count[id],
                    Math.Clamp(Math.Abs(strength) * w, 0, 1));
            }
        }
        else
        {
            var normals = Normals();
            var direction = Vector3.Zero;
            Vector3 Reflect(int id,Vector3 normal) => mirrorX && Vertices[id].X<0 ?
                new(-normal.X,normal.Y,normal.Z) : normal;
            if (mode == "draw")
            {
                foreach (var (id, w) in hits) direction += w * Reflect(id,normals[id]);
                direction = direction.LengthSquared() > 1e-12f ? Vector3.Normalize(direction)
                    : normals[hits.MaxBy(hit => hit.Falloff).Id];
            }
            for (int i = 0; i < hits.Count; ++i)
            {
                var (id, w) = hits[i];
                next[i] = Vertices[id] + (mode == "draw" ? Reflect(id,direction) : normals[id]) * (strength * w);
            }
        }
        if (mirrorX)
            for(int i=0;i<hits.Count;i++)
                if (MathF.Abs(Vertices[hits[i].Id].X)<1e-6f) next[i].X=0;
        foreach (var value in next) CheckPosition(value);
        for (int i = 0; i < hits.Count; ++i) Vertices[hits[i].Id] = next[i];
    }

    public void PaintWeight(int joint, Vector3 center, float radius, float strength, IReadOnlySet<int>? locked = null)
    {
        CheckJoint(joint);
        if (Bones.Count < 2 || locked?.Contains(joint) == true) return;
        Span<int> ids = stackalloc int[ModelWeight.Limit];
        Span<float> amounts = stackalloc float[ModelWeight.Limit];
        foreach (var (id, falloff) in Brush(center, radius, strength))
        {
            var old = Weights[id];
            float current = old.Influence(joint);
            float fixedWeight = 0, free = 0;
            int omit = -1;
            for (int i = 0; i < old.Count; i++)
            {
                if (locked?.Contains(old.Joint(i)) == true) fixedWeight += old.Weight(i);
                else if (old.Joint(i) != joint && (omit < 0 || old.Weight(i) < old.Weight(omit))) omit = i;
            }
            float weight = Math.Clamp(current + strength * falloff, 0, Math.Max(0, 1 - fixedWeight));
            if (weight == current) continue;
            if (current == 0 && old.Count == ModelWeight.Limit && omit < 0) continue;
            if (current != 0 || old.Count < ModelWeight.Limit) omit = -1;
            int count = 1;
            ids[0] = joint;
            amounts[0] = weight;
            for (int i = 0; i < old.Count; ++i)
            {
                if (i == omit || old.Joint(i) == joint) continue;
                ids[count] = old.Joint(i);
                amounts[count++] = old.Weight(i);
                if (locked?.Contains(old.Joint(i)) != true) free += old.Weight(i);
            }
            float remainder = Math.Max(0, 1 - fixedWeight - weight);
            if (free > 0)
            {
                for (int i = 1; i < count; ++i)
                    if (locked?.Contains(ids[i]) != true) amounts[i] *= remainder / free;
            }
            else if (remainder > 1e-6f)
            {
                // A rigid binding needs another, unlocked bone to receive the remainder.
                int other = Bones[joint].Parent;
                if (other < 0 || locked?.Contains(other) == true)
                {
                    float best = float.PositiveInfinity;
                    other = -1;
                    for (int i = 0; i < Bones.Count; ++i)
                    {
                        if (i == joint || locked?.Contains(i) == true) continue;
                        float d = BoneDistanceSquared(Vertices[id], Bones[i]);
                        if (d < best) (best, other) = (d, i);
                    }
                }
                if (other < 0 || count == ModelWeight.Limit) continue;
                ids[count] = other;
                amounts[count++] = remainder;
            }
            Weights[id] = ModelWeight.From(ids[..count], amounts[..count]);
        }
    }
}
