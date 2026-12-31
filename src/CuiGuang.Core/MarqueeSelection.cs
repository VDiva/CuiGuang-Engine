using System.Buffers;
using System.Numerics;

namespace CuiGuang.Core;

public static class MarqueeSelection
{
    public static (Vector3 Center, float Radius) Bounds(Scene scene, IEnumerable<GameObject> roots)
    {
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (var root in roots)
        {
            Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
            root.IncludeGeometry(ref lo, ref hi);
            foreach (var child in scene.DescendantsOf(root)) child.IncludeGeometry(ref lo, ref hi);
            if (lo.X > hi.X) lo = hi = root.WorldPosition;
            min = Vector3.Min(min, lo);
            max = Vector3.Max(max, hi);
        }
        return min.X > max.X ? (Vector3.Zero, 1) :
            ((min + max) * .5f, MathF.Max(.1f, Vector3.Distance(min,max) * .5f));
    }

    public static bool Intersects(Mesh mesh, Matrix4x4 transform, Vector4 bounds)
    {
        int Outside(Vector4 p) =>
            (p.X < bounds.X * p.W ? 1 : 0) | (p.X > bounds.Y * p.W ? 2 : 0) |
            (p.Y < bounds.Z * p.W ? 4 : 0) | (p.Y > bounds.W * p.W ? 8 : 0) |
            (p.Z < 0 ? 16 : 0) | (p.Z > p.W ? 32 : 0);

        var vertices = ArrayPool<Vector4>.Shared.Rent(mesh.Vertices.Length);
        try
        {
            int mask = 63;
            for (int i = 0; i < mesh.Vertices.Length; ++i)
            {
                var p = vertices[i] = Vector4.Transform(new Vector4(mesh.Vertices[i].Position, 1), transform);
                mask &= Outside(p);
            }
            if (mask != 0) return false;
            var indices = mesh.Indices;
            for (int i = 0; i + 2 < indices.Length; i += 3)
            {
                var a = vertices[indices[i]];
                var b = vertices[indices[i + 1]];
                var c = vertices[indices[i + 2]];
                int x = Outside(a), y = Outside(b), z = Outside(c);
                if ((x & y & z) != 0) continue;
                if (x == 0 || y == 0 || z == 0 || ClipTriangle(a, b, c, bounds)) return true;
            }
            return false;
        }
        finally { ArrayPool<Vector4>.Shared.Return(vertices); }
    }

    static bool ClipTriangle(Vector4 a, Vector4 b, Vector4 c, Vector4 bounds)
    {
        // Homogeneous clipping against the six planes of the marquee frustum.
        Span<Vector4> input = stackalloc Vector4[10], output = stackalloc Vector4[10];
        input[0] = a; input[1] = b; input[2] = c;
        int count = 3;
        ReadOnlySpan<Vector4> planes = [new(1, 0, 0, -bounds.X), new(-1, 0, 0, bounds.Y),
            new(0, 1, 0, -bounds.Z), new(0, -1, 0, bounds.W), new(0, 0, 1, 0), new(0, 0, -1, 1)];
        foreach (var plane in planes)
        {
            int n = 0;
            var prev = input[count - 1];
            float from = Vector4.Dot(prev, plane);
            foreach (var next in input[..count])
            {
                float to = Vector4.Dot(next, plane);
                if ((from >= 0) != (to >= 0)) output[n++] = Vector4.Lerp(prev, next, from / (from - to));
                if (to >= 0) output[n++] = next;
                from = to; prev = next;
            }
            if (n == 0) return false;
            var temp = input; input = output; output = temp; count = n;
        }
        return true;
    }
}
