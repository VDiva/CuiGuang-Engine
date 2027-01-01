using System.Numerics;

namespace CuiGuang.StudioBridge.Modeling;

internal static class ModelFiberFuzz
{
    // A strand is two three-sided cones meeting at the bend. The root also
    // splits a surface triangle, so the tuft remains part of its source mesh.
    internal static int Capacity(ModelDocument doc) => Math.Min((ModelDocument.MaxVertices - doc.Vertices.Count) / 5,
        (ModelDocument.MaxFaces - doc.FaceCount) / 8);

    internal static int Add(ModelDocument doc, int[] faces, int count, float length, float width, int seed = 91)
    {
        if (faces == null || faces.Length == 0 || faces.Any(f => (uint)f >= doc.FaceCount))
            throw new InvalidOperationException("请先选择要生长绒毛的表面。");
        if (count < 1 || !(length > 0 && width > 0 && width <= length && float.IsFinite(length)))
            throw new InvalidDataException("绒毛根数、长度和宽度应为正数，宽度不能超过长度。");
        int limit = Capacity(doc);
        if (count > limit) throw new InvalidOperationException($"当前模型最多还能增加 {limit} 根绒毛。");

        // Stratified allocation across the selected area, independent of pick order.
        var selected = faces.Distinct().Where(f => !doc.Mask.Contains(doc.Indices[3*f])
            && !doc.Mask.Contains(doc.Indices[3*f+1]) && !doc.Mask.Contains(doc.Indices[3*f+2])).Order().ToArray();
        if (selected.Length == 0) throw new InvalidOperationException("选区已被雕刻遮罩保护，请调整遮罩。");
        var areas = new double[selected.Length];
        double total = 0;
        for (int i = 0; i < selected.Length; ++i)
        {
            int k = 3 * selected[i];
            var a = doc.Vertices[doc.Indices[k]];
            var b = doc.Vertices[doc.Indices[k+1]];
            var c = doc.Vertices[doc.Indices[k+2]];
            total += Vector3.Cross(b-a, c-a).Length();
            areas[i] = total;
        }
        if (!(total > 0 && double.IsFinite(total))) throw new InvalidDataException("选区没有有效面积。");
        var mesh = doc.Clone();
        int vertexCount = mesh.Vertices.Count + count*5;
        mesh.Vertices.EnsureCapacity(vertexCount);
        mesh.Weights.EnsureCapacity(vertexCount);
        mesh.UV.EnsureCapacity(vertexCount);
        mesh.FaceMaterials.EnsureCapacity(mesh.FaceCount + count*8);
        mesh.Indices.EnsureCapacity(mesh.Indices.Count + count*24);
        // The undo snapshot shares saved UV arrays with the document.
        var saved = new List<Vector2[]>();
        for (int i = 0; i < mesh.UvSets.Count; ++i)
        {
            var set = mesh.UvSets[i];
            if (set.Coordinates.Length != doc.Vertices.Count) continue;
            var copy = new Vector2[vertexCount];
            set.Coordinates.CopyTo(copy, 0);
            mesh.UvSets[i] = set with { Coordinates = copy };
            saved.Add(copy);
        }
        var random = new Random(seed);
        double offset = random.NextDouble();
        int placed = 0;
        for (int i = 0; i < selected.Length; ++i)
        {
            int next = (int)(count * (areas[i] / total) + offset);
            if (next > placed) Grow(selected[i], next - placed, doc.FaceNormal(selected[i]));
            placed = next;
        }
        mesh.Validate();
        doc.Vertices = mesh.Vertices;
        doc.Weights = mesh.Weights;
        doc.UV = mesh.UV;
        doc.UvSets = mesh.UvSets;
        doc.Indices = mesh.Indices;
        doc.FaceMaterials = mesh.FaceMaterials;
        doc.Quads = mesh.Quads;
        doc.Polygons = mesh.Polygons;
        return placed;

        void Grow(int face, int n, Vector3 normal)
        {
            if (n == 0) return;
            int k = face * 3, a = mesh.Indices[k], b = mesh.Indices[k+1], c = mesh.Indices[k+2];
            // Leave a margin around edges to avoid slivers during recursive splits.
            float u = random.NextSingle(), v = random.NextSingle();
            if (u + v > 1) { u = 1 - u; v = 1 - v; }
            float margin = n > 1 ? .19f : .025f;
            float x = margin + (1 - 3*margin)*u, y = margin + (1 - 3*margin)*v, z = 1-x-y;
            var p = mesh.Vertices[a]*x + mesh.Vertices[b]*y + mesh.Vertices[c]*z;
            var uv = mesh.UV[a]*x + mesh.UV[b]*y + mesh.UV[c]*z;
            var weights = Blend(mesh.Weights[a], mesh.Weights[b], mesh.Weights[c], x, y, z);
            int Point(Vector3 position)
            {
                mesh.Vertices.Add(position);
                mesh.UV.Add(uv);
                mesh.Weights.Add(weights);
                return mesh.Vertices.Count - 1;
            }
            void Triangle(int i, int j, int h)
            {
                mesh.Indices.Add(i); mesh.Indices.Add(j); mesh.Indices.Add(h);
                mesh.FaceMaterials.Add(mesh.FaceMaterials[face]);
            }

            int root = Point(p);
            foreach (var set in saved)
                Array.Fill(set, set[a]*x + set[b]*y + set[c]*z, root, 5);
            mesh.Indices[k+2] = root;
            int second = mesh.FaceCount;
            Triangle(b,c,root);
            Triangle(c,a,root);
            // Bias the nap downward, with independent curl, lift, thickness and twist.
            var t = Vector3.Normalize(Vector3.Cross(normal, MathF.Abs(normal.Y) < .95f ? Vector3.UnitY : Vector3.UnitX));
            var (sin, cos) = MathF.SinCos(random.NextSingle() * MathF.Tau);
            var along = Vector3.Normalize(t*cos + Vector3.Cross(normal,t)*(sin+.38f));
            var side = Vector3.Cross(normal,along);
            float l = length * (.72f + .48f*random.NextSingle());
            float lift = .32f + .36f*random.NextSingle();
            float curl = .36f*(random.NextSingle() - .5f);
            var bend = p + l*(.42f*along + .39f*lift*normal + curl*side);
            var axis = Vector3.Normalize(.85f*along + lift*normal);
            var across = Vector3.Cross(axis,side);
            float r = width * (.38f + .18f*random.NextSingle());
            float twist = random.NextSingle()*MathF.Tau;
            for (int i = 0; i < 3; ++i)
            {
                var (s, co) = MathF.SinCos(twist + i*(MathF.Tau/3));
                Point(bend + r*(s*across + co*side));
            }
            int tip = Point(p + l*axis);
            for (int i = 0; i < 3; ++i)
            {
                int j = root+1+i, h = root+1+(i+1)%3;
                Triangle(root,h,j);
                Triangle(tip,j,h);
            }
            for (int i = 0; i <= 8; ++i)
            {
                int f = i == 0 ? face : second+i-1;
                if (mesh.FaceNormal(f) == Vector3.Zero)
                    throw new InvalidDataException("绒毛网格退化，请增大尺寸或减少根数。");
            }
            // Barycentric coordinates are also the relative child triangle areas.
            double shift = random.NextDouble();
            int firstCount = (int)((n-1)*z + shift);
            int lastStart = (int)((n-1)*(z+x) + shift);
            Grow(face, firstCount, normal);
            Grow(second, lastStart-firstCount, normal);
            Grow(second+1, n-1-lastStart, normal);
        }
    }

    static ModelWeight Blend(ModelWeight a, ModelWeight b, ModelWeight c, float x, float y, float z)
    {
        if (a == b && b == c) return a;
        Span<int> ids = stackalloc int[a.Count + b.Count + c.Count];
        Span<float> weights = stackalloc float[ids.Length];
        ReadOnlySpan<ModelWeight> corners = [a, b, c];
        ReadOnlySpan<float> factors = [x, y, z];
        int index = 0;
        for (int i = 0; i < corners.Length; ++i)
        for (int j = 0; j < corners[i].Count; ++j)
        {
            ids[index] = corners[i].Joint(j);
            weights[index++] = corners[i].Weight(j) * factors[i];
        }
        return ModelWeight.From(ids,weights);
    }
}
