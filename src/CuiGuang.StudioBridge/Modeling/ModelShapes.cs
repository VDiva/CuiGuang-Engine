using System.Numerics;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelDocument
{
    // Stage the new part locally. Invalid dimensions, precision loss and size
    // limits must never leave partially appended triangles in the document.
    sealed class Shape(ModelDocument model, int slot)
    {
        readonly List<Vector3> points = [];
        readonly List<Vector2> uv = [];
        readonly List<int> indices = [];

        public int Point(Vector3 p, Vector2 tex)
        {
            CheckPosition(p);
            CheckSize(model.Vertices.Count + points.Count + 1, model.FaceCount);
            points.Add(p);
            uv.Add(tex);
            return points.Count - 1;
        }

        public void Tri(int a, int b, int c, Vector3? inside = null)
        {
            var cross = Vector3.Cross(points[b] - points[a], points[c] - points[a]);
            float area = cross.LengthSquared();
            if (!(area > 0 && float.IsFinite(area)))
                throw new InvalidDataException("形状退化，请检查尺寸、坐标和分段数。");
            CheckSize(model.Vertices.Count, model.FaceCount + indices.Count / 3 + 1);
            if (inside is {} p && Vector3.Dot(cross, points[a] - p) < 0) (b, c) = (c, b);
            indices.Add(a);
            indices.Add(b);
            indices.Add(c);
        }

        // Follow a right-handed frame (u, v, tangent). A zero-radius ring is
        // a single shared pole, with a fan in place of the final strip of quads.
        public int[] Ring(int sides, Vector3 center, Vector3 u, Vector3 v, float radius, float t)
        {
            if (radius == 0) return [Point(center, new(.5f, t))];
            var ring = new int[sides];
            for (int i = 0; i < sides; i++)
            {
                float f = (float)i / sides;
                var (sin, cos) = MathF.SinCos(f * MathF.Tau);
                ring[i] = Point(center + radius * (u * cos + v * sin), new(f, t));
            }
            return ring;
        }

        public void Join(int[] a, int[] b)
        {
            int count = Math.Max(a.Length, b.Length);
            for (int i = 0; i < count; i++)
            {
                int j = (i + 1) % count;
                if (a.Length > 1) Tri(a[i], a[j], b[j % b.Length]);
                if (b.Length > 1) Tri(a[i % a.Length], b[j], b[i]);
            }
        }

        public int Append()
        {
            if ((uint)slot >= model.Materials.Count) throw new InvalidOperationException("请选择有效的材质槽。");
            int first = model.FaceCount, offset = model.Vertices.Count;
            model.Vertices.AddRange(points);
            model.UV.AddRange(uv);
            model.Weights.AddRange(Enumerable.Repeat(ModelWeight.Rigid(0), points.Count));
            foreach (int i in indices) model.Indices.Add(offset + i);
            model.FaceMaterials.AddRange(Enumerable.Repeat(slot, indices.Count / 3));
            return first;
        }
    }

    static void CheckLength(float value)
    {
        if (!float.IsFinite(value) || value < 1e-5f) throw new InvalidDataException("形状尺寸过小或无效。");
    }

    static void CheckSides(int count)
    {
        if (count is < 3 or > 256) throw new InvalidDataException("圆周分段数应在 3 到 256 之间。");
    }

    static void CheckBevel(float value, float maximum, int segments)
    {
        if (!float.IsFinite(value) || value < 0 || value > maximum)
            throw new InvalidDataException($"圆角半径应在 0 到 {maximum} 之间。");
        if (segments is < 1 or > 64) throw new InvalidDataException("圆角分段数应在 1 到 64 之间。");
    }

    public int AddRoundedBox(Vector3 center, Vector3 size, float radius, int segments = 4, int slot = 0)
    {
        CheckPosition(center);
        CheckLength(size.X); CheckLength(size.Y); CheckLength(size.Z);
        CheckBevel(radius, MathF.Min(size.X, MathF.Min(size.Y, size.Z)) / 2, segments);
        var shape = new Shape(this, slot);
        var core = size * .5f - new Vector3(radius);
        var ids = new Dictionary<Vector3, int>();
        // Offset the inner box by a sphere. The six planes, twelve quarter
        // cylinders and eight spherical octants share vertices along their rims.
        int Vertex(int corner, Vector3 direction)
        {
            var signs = new Vector3((corner & 1) == 0 ? -1 : 1, (corner & 2) == 0 ? -1 : 1, (corner & 4) == 0 ? -1 : 1);
            var p = signs * (core + radius * Vector3.Normalize(direction));
            if (ids.TryGetValue(p, out int id)) return id;
            var q = p / size;
            return ids[p] = shape.Point(center + p, new(.5f + .75f*q.X + .25f*q.Z, .5f - .75f*q.Y + .25f*q.Z));
        }
        void Quad(int a, int b, int c, int d)
        {
            shape.Tri(a, b, c, center);
            shape.Tri(a, c, d, center);
        }
        Vector3[] axes = [Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ];
        for (int axis = 0; axis < 3; axis++)
        {
            int i = (axis + 1) % 3, j = (axis + 2) % 3;
            if (core[i] > 0 && core[j] > 0)
                foreach (int side in new[] { 0, 1 << axis })
                {
                    int At(int mask) => Vertex(side | mask, axes[axis]);
                    Quad(At(0), At(1 << i), At((1 << i) | (1 << j)), At(1 << j));
                }
            if (radius == 0 || core[axis] == 0) continue;
            for (int corner = 0; corner < 8; corner++)
            {
                if ((corner & (1 << axis)) != 0) continue;
                int At(int side, int k) => Vertex(corner | (side << axis), (segments-k)*axes[i] + k*axes[j]);
                for (int k = 0; k < segments; k++)
                    Quad(At(0,k), At(0,k+1), At(1,k+1), At(1,k));
            }
        }
        if (radius > 0)
            for (int corner = 0; corner < 8; corner++)
            {
                int At(int i, int j) => Vertex(corner, new(i, j, segments-i-j));
                for (int i = 0; i < segments; i++)
                    for (int j = 0; i+j < segments; j++)
                    {
                        int b = At(i+1,j), c = At(i,j+1);
                        shape.Tri(At(i,j), b, c, center);
                        if (i+j+1 < segments) shape.Tri(b, At(i+1,j+1), c, center);
                    }
            }
        return shape.Append();
    }

    public int AddRoundCylinder(Vector3 center, float radius, float height, float bevel = 0,
        int sides = 32, int segments = 3, int slot = 0)
    {
        CheckPosition(center);
        CheckLength(radius); CheckLength(height); CheckSides(sides);
        float half = height / 2;
        CheckBevel(bevel, MathF.Min(radius, half), segments);
        var shape = new Shape(this, slot);
        int[]? previous = null;
        void Ring(float r, float y, float v)
        {
            var ring = shape.Ring(sides, center + Vector3.UnitY*y, Vector3.UnitX, -Vector3.UnitZ, r, v);
            if (previous != null) shape.Join(previous, ring);
            previous = ring;
        }
        Ring(0, -half, 1);
        // Revolve a rounded profile. Omit collapsed end disks and avoid a
        // duplicate equator when the two quarter circles meet.
        int start = bevel == 0 ? segments : bevel == radius ? 1 : 0;
        foreach (int sign in new[] { -1, 1 })
            for (int k = start; k <= segments; k++)
            {
                int step = sign < 0 ? k : segments + start - k;
                if (sign > 0 && step == segments && bevel == half) continue;
                var (sin, cos) = step == segments ? (1f, 0f) : MathF.SinCos(step * MathF.PI / (2*segments));
                float y = sign * (half - bevel + bevel*cos);
                Ring(radius - bevel + bevel*sin, y, .5f - y / (height + 2*radius));
            }
        Ring(0, half, 0);
        return shape.Append();
    }

    public int AddTorus(Vector3 center, float radius, float tube, int sides = 32, int segments = 12, int slot = 0)
    {
        CheckPosition(center);
        CheckLength(radius); CheckLength(tube); CheckSides(sides); CheckSides(segments);
        if (tube >= radius) throw new InvalidDataException("圆环管半径必须小于环半径。");
        var shape = new Shape(this, slot);
        int[] Ring(int i)
        {
            float f = (float)i / sides;
            var (sin, cos) = MathF.SinCos(f * MathF.Tau);
            var radial = new Vector3(cos, 0, sin);
            return shape.Ring(segments, center + radius*radial, radial, Vector3.UnitY, tube, f);
        }
        var first = Ring(0);
        var previous = first;
        for (int i = 1; i < sides; i++)
        {
            var ring = Ring(i);
            shape.Join(previous, ring);
            previous = ring;
        }
        shape.Join(previous, first);
        return shape.Append();
    }

    public static Vector3[] QuadraticPath(Vector3 start, Vector3 control, Vector3 end, int segments = 24)
    {
        CheckPosition(start); CheckPosition(control); CheckPosition(end);
        if (segments is < 2 or > 256) throw new InvalidDataException("曲线分段数应在 2 到 256 之间。");
        var path = new Vector3[segments+1];
        path[0] = start;
        path[^1] = end;
        for (int i = 1; i < segments; i++)
        {
            float t = (float)i / segments;
            path[i] = Vector3.Lerp(Vector3.Lerp(start, control, t), Vector3.Lerp(control, end, t), t);
        }
        return path;
    }

    public int AddTube(IReadOnlyList<Vector3> path, float radius, int sides = 12, int ribs = 0, int slot = 0)
    {
        CheckLength(radius);
        return SweepTube(path, new(radius, radius, radius, 1), sides, ribs, slot);
    }

    int SweepTube(IReadOnlyList<Vector3> path, TubeProfile profile, int sides, int ribs, int slot)
    {
        CheckSides(sides);
        if (path == null || path.Count < 2 || path.Count > MaxVertices / sides)
            throw new InvalidDataException("管道路径至少需要两个点，且不能超出顶点上限。");
        if (ribs < 0 || ribs > MaxVertices / sides / 8)
            throw new InvalidDataException("波纹数量不能为负数或超出顶点上限。");
        var shape = new Shape(this, slot);
        var tangent = new Vector3[path.Count];
        var distance = new double[path.Count];
        CheckPosition(path[0]);
        for (int i = 1; i < path.Count; i++)
        {
            CheckPosition(path[i]);
            var step = path[i] - path[i-1];
            float length = step.Length();
            if (!float.IsFinite(length) || length < 1e-6f) throw new InvalidDataException("管道路径相邻点过近。");
            distance[i] = distance[i-1] + length;
            var direction = step / length;
            var average = tangent[i-1] + direction;
            if (average.LengthSquared() < 1e-6f) throw new InvalidDataException("管道路径不能原路折返。");
            tangent[i-1] = Vector3.Normalize(average);
            tangent[i] = direction;
        }
        var axis = tangent[0];
        var u = Vector3.Normalize(Vector3.Cross(MathF.Abs(axis.Y) > .9f ? Vector3.UnitX : Vector3.UnitY, axis));
        // Flatten perpendicular to the bend plane. Straight paths keep the fallback frame.
        var normal = Vector3.Cross(axis, tangent[^1]);
        if (profile.Aspect < 1 && normal.LengthSquared() > 1e-8f) u = Vector3.Normalize(normal);
        var v = Vector3.Cross(axis, u);
        int[]? previous = null;
        float startCap = ribs > 0 ? profile.Start * .8f : profile.Start;
        float endCap = ribs > 0 ? profile.End * .8f : profile.End;
        double lengthWithCaps = distance[^1] + startCap + endCap;
        void Ring(Vector3 p, float r, double d)
        {
            var next = shape.Ring(sides, p, u * profile.Aspect, v, r, (float)((d + startCap) / lengthWithCaps));
            if (previous != null) shape.Join(previous, next);
            previous = next;
        }
        int steps = Math.Clamp((sides + 3) / 4, 2, 16);
        void Cap(int index, int k, int sign, float cap)
        {
            var (sin, cos) = MathF.SinCos(k * MathF.PI / (2*steps));
            float offset = sign * cap * cos;
            Ring(path[index] + offset * axis, cap * sin, distance[index] + offset);
        }
        if (startCap > 0)
            for (int k = 0; k < steps; k++) Cap(0,k,-1,startCap);
        Ring(path[0], startCap, 0);
        for (int i = 1; i < path.Count; i++)
        {
            double span = distance[i] - distance[i-1];
            int count = Math.Max(1, (int)Math.Ceiling(8*ribs*span / distance[^1]));
            for (int j = 1; j <= count; j++)
            {
                float t = (float)j / count;
                var next = Vector3.Normalize(Vector3.Lerp(tangent[i-1], tangent[i], t));
                // Parallel transport avoids a twist when the path crosses a
                // world axis or changes curvature at an inflection point.
                var turn = Quaternion.Normalize(new(Vector3.Cross(axis, next), 1 + Vector3.Dot(axis, next)));
                v = Vector3.Normalize(Vector3.Cross(next, Vector3.Transform(u, turn)));
                u = Vector3.Cross(v, next);
                axis = next;
                double d = distance[i-1] + span * t;
                float r = ribs == 0 ? profile.Radius((i - 1 + t) / (path.Count - 1))
                    : profile.Middle * (.8f + .2f * (float)Math.Abs(Math.Sin(Math.PI * ribs * d / distance[^1])));
                Ring(Vector3.Lerp(path[i-1], path[i], t), r, d);
            }
        }
        if (endCap > 0)
            for (int k = steps-1; k >= 0; k--) Cap(path.Count-1,k,1,endCap);
        return shape.Append();
    }
}
