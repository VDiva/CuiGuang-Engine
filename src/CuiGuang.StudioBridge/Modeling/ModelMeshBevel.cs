using System.Numerics;
using static CuiGuang.Modeling.TriangleEdges;

namespace CuiGuang.StudioBridge.Modeling;

internal static partial class ModelMeshExchange
{
    static void Bevel(ModelDocument source, HashSet<(int,int)> selected, float width, int segments)
    {
        if (width <= 0 || segments is < 1 or > 64)
            throw new InvalidOperationException("倒角宽度必须大于零，分段数应为 1 至 64。");
        var ids = source.Indices;
        var points = source.Vertices;
        var opposite = Opposites(ids);
        var bevel = new bool[ids.Count];
        var active = new bool[points.Count];
        int total = 0;
        for (int k = 0; k < ids.Count; ++k)
        {
            int j = opposite[k];
            if (j <= k) continue;
            int a = ids[k], b = ids[Next(k)];
            if (selected.Count > 0 ? !selected.Contains(Edge(a,b)) :
                Vector3.Dot(source.FaceNormal(k/3), source.FaceNormal(j/3)) >= .8660254f) continue;
            bevel[j] = bevel[k] = active[a] = active[b] = true;
            total++;
        }
        if (total == 0) throw new InvalidOperationException("请选择两面共有的边，或使用夹角超过 30° 的锐边。");
        if (total * 2L * segments + source.FaceCount > ModelDocument.MaxFaces)
            throw new InvalidOperationException("倒角将超出工作台三角面上限，请减少分段。");

        // Cut a short distance along each spoke of an affected vertex. Both
        // sides of an unselected edge must use exactly the same cut point.
        var distance = new Dictionary<(int,int),float>();
        var corners = new float[ids.Count];
        var normals = new Vector3[points.Count];
        for (int k = 0; k < ids.Count; ++k)
        {
            int a = ids[k], b = ids[Next(k)], c = ids[Prev(k)];
            if (!active[a]) continue;
            var ab = points[b] - points[a];
            var ac = points[c] - points[a];
            float lb = ab.Length(), lc = ac.Length();
            float sine = Vector3.Cross(ab,ac).Length() / (lb*lc);
            if (!(sine > 1e-6f)) throw new InvalidOperationException("倒角选区含退化三角面。");
            float angle = MathF.Atan2(sine, Vector3.Dot(ab,ac)/(lb*lc));
            normals[a] += source.FaceNormal(k/3) * angle;
            float cut = Math.Min(width / sine, .24f * Math.Min(lb,lc));
            corners[k] = cut;
            if (!bevel[k] && bevel[Prev(k)])
                distance[(a,b)] = Math.Max(distance.GetValueOrDefault((a,b)), cut);
            if (bevel[k] && !bevel[Prev(k)])
                distance[(a,c)] = Math.Max(distance.GetValueOrDefault((a,c)), cut);
        }

        var result = new ModelDocument();
        var split = new Dictionary<(int,int),int>();
        var caps = new List<(int A,int B,int Slot)>?[points.Count];
        void Gap(int corner, int a, int b, int slot) => (caps[corner] ??= []).Add((a,b,slot));
        int Cut(int a, int b)
        {
            if (split.TryGetValue((a,b), out int index)) return index;
            if (a == b) return split[(a,b)] = AddPoint(result, points[a], source.UV[a], source.Weights[a]);
            float t = Math.Min(.45f, distance.GetValueOrDefault((a,b), width) / Vector3.Distance(points[a], points[b]));
            return split[(a,b)] = AddPoint(result, Vector3.Lerp(points[a], points[b], t),
                Vector2.Lerp(source.UV[a], source.UV[b], t), source.MixWeight(a,b,t));
        }
        int Miter(int a, int b, int c, float d)
        {
            float s = d / Vector3.Distance(points[a], points[b]);
            float t = d / Vector3.Distance(points[a], points[c]);
            var position = points[a] * (1-s-t) + points[b]*s + points[c]*t;
            var tex = source.UV[a] * (1-s-t) + source.UV[b]*s + source.UV[c]*t;
            var skin = Blend(source, [a,b,c], [1-s-t,s,t]);
            return AddPoint(result, position, tex, skin);
        }

        var endpoint = new int[ids.Count];
        Span<int> polygon = stackalloc int[6];
        for (int f = 0; f < source.FaceCount; ++f)
        {
            int count = 0, slot = source.FaceMaterials[f];
            for (int k = 3*f; k < 3*f+3; ++k)
            {
                int a = ids[k], b = ids[Next(k)], c = ids[Prev(k)];
                bool before = bevel[Prev(k)], after = bevel[k];
                int first, last;
                if (!active[a]) first = last = Cut(a,a);
                else if (before && after) first = last = Miter(a,b,c,corners[k]);
                else if (before || after) first = last = Cut(a, before ? b : c);
                else
                {
                    first = Cut(a,c);
                    last = Cut(a,b);
                    Gap(a,last,first,slot);
                }
                polygon[count++] = endpoint[k] = first;
                if (last != first) polygon[count++] = last;
            }
            for (int j = 2; j < count; ++j)
                AddFace(result, polygon[0], polygon[j-1], polygon[j], slot);
        }

        // Bridge the two trimmed faces with a quadratic profile tangent to
        // both incident planes. Keep the original winding around each rim.
        int Profile(int a, int b, int control, float t)
        {
            if (t == 1) return b;
            var p = Vector3.Lerp(Vector3.Lerp(result.Vertices[a],points[control],t),
                Vector3.Lerp(points[control],result.Vertices[b],t),t);
            return AddPoint(result,p,Vector2.Lerp(result.UV[a],result.UV[b],t),result.MixWeight(a,b,t));
        }
        for (int k = 0; k < ids.Count; ++k)
        {
            int j = opposite[k];
            if (!bevel[k] || k > j) continue;
            int a = ids[k], b = ids[Next(k)];
            int left = endpoint[k], right = endpoint[Next(k)];
            for (int s = 1; s <= segments; ++s)
            {
                float t = (float)s / segments;
                int x = Profile(endpoint[k],endpoint[Next(j)],a,t);
                int y = Profile(endpoint[Next(k)],endpoint[j],b,t);
                int slot = source.FaceMaterials[(2*s <= segments+1 ? k : j)/3];
                AddFace(result,right,left,x,slot);
                AddFace(result,right,x,y,slot);
                Gap(a,x,left,slot);
                Gap(b,right,y,slot);
                left = x;
                right = y;
            }
        }

        // At a junction the missing cap consists of the reversed boundary
        // edges of the strips and clipped triangles.
        for (int vertex = 0; vertex < caps.Length; vertex++)
        {
            var rim = caps[vertex];
            if (rim == null) continue;
            if (rim.Count == 2 && rim[0].A == rim[1].B && rim[0].B == rim[1].A) continue;
            var ring = new HashSet<int>();
            foreach (var (a,b,_) in rim) { ring.Add(a); ring.Add(b); }
            if (ring.Count > rim.Count)
            {
                // An open fan terminates at the original boundary corner.
                int tip = Cut(vertex,vertex);
                foreach (var (a,b,slot) in rim) AddFace(result,a,b,tip,slot);
                continue;
            }
            if (ring.Count == 3 && rim.Count == 3)
            {
                int a = rim[0].A, b = rim[0].B;
                AddFace(result,a,b,ring.First(i => i != a && i != b),rim[0].Slot);
                continue;
            }
            // A curved profile can make the rim concave. Move the average
            // toward the old corner until it lies inside all projected edges.
            var origin = points[vertex];
            Vector3 offset = default, normal = normals[vertex];
            Vector2 tex = default;
            foreach (int i in ring) { offset += result.Vertices[i]-origin; tex += result.UV[i]; }
            offset /= ring.Count;
            float fraction = 1;
            foreach (var (a,b,_) in rim)
            {
                var left = result.Vertices[a]-origin;
                var right = result.Vertices[b]-origin;
                float start = Vector3.Dot(normal,Vector3.Cross(left,right));
                float change = Vector3.Dot(normal,Vector3.Cross(right-left,offset));
                if (start > 0 && change < -.8f*start) fraction = Math.Min(fraction,-.8f*start/change);
            }
            var uv = Vector2.Lerp(source.UV[vertex],tex/ring.Count,fraction);
            var center = AddPoint(result,origin+offset*fraction,uv,Blend(result,[.. ring],[]));
            foreach (var (a,b,slot) in rim) AddFace(result,a,b,center,slot);
        }
        source.Vertices = result.Vertices;
        source.UV = result.UV;
        source.Weights = result.Weights;
        source.Indices = result.Indices;
        source.FaceMaterials = result.FaceMaterials;
    }

    static ModelWeight Blend(ModelDocument mesh, ReadOnlySpan<int> vertices, ReadOnlySpan<float> factors)
    {
        Span<float> value = stackalloc float[ModelDocument.MaxBones];
        Span<int> bone = stackalloc int[ModelDocument.MaxBones];
        value.Clear();
        int last = 0;
        for (int i = 0; i < vertices.Length; ++i)
        {
            var skin = mesh.Weights[vertices[i]];
            for (int j = 0; j < skin.Count; ++j)
            {
                int id = skin.Joint(j);
                bone[id] = id;
                value[id] += (factors.IsEmpty ? 1 : factors[i]) * skin.Weight(j);
                last = Math.Max(id,last);
            }
        }
        return ModelWeight.From(bone[..(last+1)],value[..(last+1)]);
    }
}
