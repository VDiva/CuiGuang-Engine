using System.Numerics;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelDocument
{
    // Rebuild only an intact cuboid. Rotation and independent axis lengths
    // are recovered from the six planar sides, not a world-space bounding box.
    public int RoundBoxPart(int face, float radius, int segments)
    {
        static InvalidOperationException Unsupported() => new("请选择未挤出、未细分、没有变形的闭合长方体部件。");
        CheckLength(radius);
        var faces = PartFaces(face);
        if (faces.Length != 12) throw Unsupported();
        var corners = Corners(faces);
        if (corners.Count != 8) throw Unsupported();
        var weight = Weights[corners.First()];
        if (corners.Any(i => Weights[i] != weight))
            throw new InvalidOperationException("长方体各顶点的骨骼权重不同，无法安全重建圆角。");

        var z = FaceNormal(faces[0]);
        var y = faces.Select(FaceNormal).FirstOrDefault(n => MathF.Abs(Vector3.Dot(n,z)) < 1e-4f);
        if (y == default || z == default) throw Unsupported();
        var x = Vector3.Normalize(Vector3.Cross(y,z));
        y = Vector3.Cross(z,x);
        Vector3 Local(Vector3 p) => new(Vector3.Dot(p,x), Vector3.Dot(p,y), Vector3.Dot(p,z));
        Vector3 World(Vector3 p) => x*p.X + y*p.Y + z*p.Z;

        var origin = Vertices[corners.First()];
        var local = corners.ToDictionary(i => i, i => Local(Vertices[i] - origin));
        var lower = local.Values.Aggregate(Vector3.Min);
        var upper = local.Values.Aggregate(Vector3.Max);
        var size = upper - lower;
        var center = origin + World((lower + upper) * .5f);
        // Encode each of the eight min/max triples, rejecting skewed or
        // duplicated corners even when their triangle counts fit a box.
        var codes = new Dictionary<int,int>();
        foreach (var (id, point) in local)
        {
            int code = 0;
            for (int d = 0; d < 3; d++)
            {
                float tolerance = size[d] * 1e-4f;
                if (point[d] - lower[d] <= tolerance) continue;
                if (upper[d] - point[d] > tolerance) throw Unsupported();
                code |= 1 << d;
            }
            if (codes.ContainsValue(code)) throw Unsupported();
            codes.Add(id, code);
        }

        static int Side(Vector3 n)
        {
            var a = Vector3.Abs(n);
            int d = a.X >= a.Y && a.X >= a.Z ? 0 : a.Y >= a.Z ? 1 : 2;
            return 2*d + (n[d] > 0 ? 1 : 0);
        }
        var slots = Enumerable.Repeat(-1, 6).ToArray();
        var edges = new HashSet<(int A,int B)>();
        foreach (int f in faces)
        {
            int side = Side(Local(FaceNormal(f)));
            for (int k = 0; k < 3; k++)
            {
                int a = Indices[3*f+k], b = Indices[3*f+(k+1)%3];
                if (((codes[a] >> (side/2)) & 1) != (side & 1) || !edges.Add((a,b))) throw Unsupported();
            }
            if (slots[side] >= 0 && slots[side] != FaceMaterials[f])
                throw new InvalidOperationException("一个平面用了多种材质，请先为该平面指定同一种材质。");
            slots[side] = FaceMaterials[f];
        }
        if (slots.Contains(-1) || edges.Any(e => !edges.Contains((e.B,e.A)))) throw Unsupported();

        // Build and validate in isolation. The bevel inherits the nearest side
        // material, and the new surface receives the rounded box's generated UVs.
        var part = new ModelDocument();
        float limit = MathF.Min(size.X, MathF.Min(size.Y, size.Z)) * .5f;
        if (radius > limit && radius <= limit * 1.00001f) radius = limit;
        // Roundoff in a rotated frame can otherwise leave a sliver along
        // one or two axes when a full-radius fillet meets at the equator.
        for (int d = 0; d < 3; d++)
            if (MathF.Abs(size[d] - 2*radius) <= size[d] * 1e-5f) size[d] = 2*radius;
        part.AddRoundedBox(default, size, radius, segments);
        CheckSize(Vertices.Count - corners.Count + part.Vertices.Count, FaceCount - faces.Length + part.FaceCount);
        for (int i = 0; i < part.FaceCount; i++) part.FaceMaterials[i] = slots[Side(part.FaceNormal(i))];
        for (int i = 0; i < part.Vertices.Count; i++)
        {
            var p = center + World(part.Vertices[i]);
            CheckPosition(p);
            part.Vertices[i] = p;
        }
        for (int i = 0; i < part.FaceCount; i++)
            if (part.FaceNormal(i) == default) throw new InvalidOperationException("圆角太小，无法在当前位置生成有效曲面。");
        DeleteFaces(faces);
        int first = FaceCount, offset = Vertices.Count;
        Vertices.AddRange(part.Vertices);
        UV.AddRange(part.UV);
        Weights.AddRange(Enumerable.Repeat(weight, part.Vertices.Count));
        foreach (int id in part.Indices) Indices.Add(id + offset);
        FaceMaterials.AddRange(part.FaceMaterials);
        return first;
    }
}
