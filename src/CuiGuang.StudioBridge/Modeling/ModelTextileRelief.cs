using System.Numerics;
using static CuiGuang.StudioBridge.Modeling.QuadFace;

namespace CuiGuang.StudioBridge.Modeling;

// Bake actual geometry. UV splits keep separate indices and skin weights, but
// matching positions share a displacement so the seam stays closed.
internal static class ModelTextileRelief
{
    public static void Apply(ModelDocument doc, int[] faces, TextileKind kind, float depth, int subdivisions)
    {
        if (faces.Length == 0 || faces.Any(f => (uint)f >= doc.FaceCount))
            throw new InvalidOperationException("请先选择要生成起伏的面或材质。");
        if (kind is not (TextileKind.Yarn or TextileKind.Knit or TextileKind.Terry) ||
            !float.IsFinite(depth) || depth == 0 || subdivisions is < 0 or > 8)
            throw new InvalidOperationException("请设置有效的织物、非零起伏高度和 0 至 8 级细分。");

        // Work on a private copy until all levels fit and the mesh validates.
        var mesh = doc.Clone();
        var selected = faces.Distinct().ToList();
        var groups = PositionGroups(mesh.Vertices);
        var pinned = new HashSet<int>();
        var border = new HashSet<(int,int)>();
        var active = new bool[doc.FaceCount];
        var touches = new bool[groups.Count];
        foreach (int f in selected)
        {
            active[f] = true;
            for (int k = 3*f; k < 3*f+3; k++) touches[groups[doc.Indices[k]]] = true;
        }
        for (int f = 0; f < doc.FaceCount; f++)
        {
            if (active[f]) continue;
            for (int i = 0; i < 3; i++)
            {
                int a = groups[doc.Indices[3*f+i]];
                if (!touches[a]) continue;
                pinned.Add(a);
                int b = groups[doc.Indices[3*f+(i+1)%3]];
                if (subdivisions > 0 && touches[b]) border.Add(Order(a,b));
            }
        }
        var sources = new List<(int A,int B,int C)>();
        for (int i = 0; i < subdivisions; i++) Refine(mesh, selected, groups, border, sources);
        foreach (int id in mesh.Mask) pinned.Add(groups[id]);

        Displace(mesh,selected,groups,pinned,kind,depth);
        // Saved UV sets are shared with undo snapshots. Replace their arrays.
        for (int i = 0; i < mesh.UvSets.Count && sources.Count > 0; i++)
        {
            var set = mesh.UvSets[i];
            if (set.Coordinates.Length != doc.Vertices.Count) continue;
            var uv = new Vector2[groups.Count];
            set.Coordinates.CopyTo(uv,0);
            int id = doc.Vertices.Count;
            foreach (var (a,b,c) in sources)
                uv[id++] = c < 0 ? (uv[a]+uv[b])*.5f : (uv[a]+uv[b]+uv[c])/3;
            mesh.UvSets[i] = set with { Coordinates=uv };
        }
        mesh.Validate();
        doc.Vertices = mesh.Vertices;
        if (subdivisions == 0) return;
        doc.UV = mesh.UV;
        doc.UvSets = mesh.UvSets;
        doc.Weights = mesh.Weights;
        doc.Indices = mesh.Indices;
        doc.FaceMaterials = mesh.FaceMaterials;
        doc.Mask = mesh.Mask;
        doc.Quads = mesh.Quads;
        doc.Polygons = mesh.Polygons;
    }

    static void Displace(ModelDocument mesh,List<int> selected,List<int> groups,HashSet<int> pinned,
        TextileKind kind,float depth)
    {
        var normals = mesh.Normals();
        var sum = new (Vector3 Normal,float Height,int Count,bool Fade)[mesh.Vertices.Count];
        var used = new bool[mesh.Vertices.Count];
        foreach (int f in selected)
        {
            int a = groups[mesh.Indices[3*f]], b = groups[mesh.Indices[3*f+1]], c = groups[mesh.Indices[3*f+2]];
            bool fade = pinned.Contains(a) || pinned.Contains(b) || pinned.Contains(c);
            var slot = mesh.Materials[mesh.FaceMaterials[f]].Engine?.Slots[0];
            for (int k = 3*f; k < 3*f+3; k++)
            {
                int id = mesh.Indices[k], g = groups[id];
                if (pinned.Contains(g)) continue;
                var uv = mesh.UV[id];
                if (slot != null) uv = uv * slot.Tiling + slot.Offset;
                sum[g].Height += ModelTextile.Height(kind,uv) - .5f;
                sum[g].Count++;
                sum[g].Fade |= fade;
                if (!used[id]) sum[g].Normal += normals[id];
                used[id] = true;
            }
        }
        var offsets = new Vector3[groups.Count];
        for (int i = 0; i < groups.Count; i++)
        {
            var (normal,height,count,fade) = sum[i];
            if (count == 0 || normal.LengthSquared() < 1e-12f) continue;
            // Feather the first ring inside a selection boundary or sculpt mask.
            offsets[i] = Vector3.Normalize(normal) * (height/count * depth * (fade ? .5f : 1));
        }
        PreventFolds(mesh,selected,groups,offsets);
        bool moved = false;
        for (int i = 0; i < groups.Count; i++)
        {
            if (!used[i]) continue;
            var p = mesh.Vertices[i];
            mesh.MoveVertex(i,offsets[groups[i]]);
            moved |= mesh.Vertices[i] != p;
        }
        if (!moved) throw new InvalidOperationException("选区内没有可移动的顶点，请增加细分、扩大选区或检查遮罩。");
    }

    // At a tightly curved tip the pile can be thicker than the local radius.
    // Reduce only the offending offsets, including their duplicates across UV seams.
    static void PreventFolds(ModelDocument mesh,List<int> faces,List<int> groups,Vector3[] offsets)
    {
        for (int pass = 0; pass < 12; pass++)
        {
            bool changed = false;
            foreach (int f in faces)
            {
                int a = mesh.Indices[3*f], b = mesh.Indices[3*f+1], c = mesh.Indices[3*f+2];
                var p = mesh.Vertices[a]; var q = mesh.Vertices[b]; var r = mesh.Vertices[c];
                var n = Vector3.Cross(q-p,r-p);
                if (n.LengthSquared() == 0) continue;
                int i = groups[a], j = groups[b], k = groups[c];
                p += offsets[i]; q += offsets[j]; r += offsets[k];
                if (Vector3.Dot(n,Vector3.Cross(q-p,r-p)) > 0) continue;
                offsets[i] *= .5f; offsets[j] *= .5f; offsets[k] *= .5f;
                changed = true;
            }
            if (!changed) return;
        }
        throw new InvalidOperationException("局部网格过于密集或弯曲，请降低起伏高度。");
    }

    static List<int> PositionGroups(List<Vector3> points)
    {
        var lo = points.Aggregate(Vector3.Min);
        var span = points.Aggregate(Vector3.Max) - lo;
        float eps = Math.Max(1e-12f,span.Length()*1e-7f);
        var cells = new Dictionary<Vector3,int>();
        var groups = new List<int>(points.Count);
        for (int i = 0; i < points.Count; i++)
        {
            var p = (points[i]-lo)/eps;
            var cell = new Vector3(MathF.Floor(p.X),MathF.Floor(p.Y),MathF.Floor(p.Z));
            int group = i;
            for (int x = -1; x <= 1 && group == i; x++)
            for (int y = -1; y <= 1 && group == i; y++)
            for (int z = -1; z <= 1; z++)
            {
                if (!cells.TryGetValue(cell+new Vector3(x,y,z),out int j)) continue;
                if (Vector3.DistanceSquared(points[i],points[j]) <= eps*eps) { group = j; break; }
            }
            if (group == i) cells[cell] = i;
            groups.Add(group);
        }
        return groups;
    }

    // Like Subdivide, insert shared edge midpoints. Where a neighbour is outside
    // the selection, leave the entire common edge intact to avoid T-junctions.
    static void Refine(ModelDocument mesh, List<int> faces, List<int> groups,
        HashSet<(int,int)> border, List<(int A,int B,int C)> sources)
    {
        static InvalidOperationException Limit() => new("细分超过 25 万顶点或 50 万三角面，请降低细分级别或缩小选区。");
        if (mesh.FaceCount + 2*faces.Count > ModelDocument.MaxFaces) throw Limit();
        var midpoints = new Dictionary<(int,int),int>();
        var seams = new Dictionary<(int,int),int>();
        int Add(int a,int b,int c=-1)
        {
            int id = mesh.Vertices.Count;
            if (id >= ModelDocument.MaxVertices) throw Limit();
            var p = (mesh.Vertices[a]+mesh.Vertices[b])*.5f;
            var uv = (mesh.UV[a]+mesh.UV[b])*.5f;
            mesh.Weights.Add(ModelWeight.Midpoint(mesh.Weights[a],mesh.Weights[b]));
            if (c >= 0)
            {
                p = Vector3.Lerp(p,mesh.Vertices[c],1f/3);
                uv = Vector2.Lerp(uv,mesh.UV[c],1f/3);
                mesh.Weights[id] = mesh.MixWeight(id,c,1f/3);
            }
            mesh.Vertices.Add(p);
            mesh.UV.Add(uv);
            if (mesh.Mask.Contains(a) && mesh.Mask.Contains(b) && (c < 0 || mesh.Mask.Contains(c))) mesh.Mask.Add(id);
            sources.Add((a,b,c));
            groups.Add(id);
            return id;
        }
        int Mid(int a,int b)
        {
            var edge = Order(a,b);
            if (midpoints.TryGetValue(edge,out int id)) return id;
            var key = Order(groups[a],groups[b]);
            if (border.Contains(key)) return -1;
            id = Add(a,b);
            midpoints.Add(edge,id);
            if (!seams.TryAdd(key,id)) groups[id] = seams[key];
            return id;
        }
        int count = faces.Count;
        for (int i = 0; i < count; i++)
        {
            int f = faces[i], k = 3*f;
            int a = mesh.Indices[k], b = mesh.Indices[k+1], c = mesh.Indices[k+2];
            int ab = Mid(a,b), bc = Mid(b,c), ca = Mid(c,a);
            bool first = true;
            void Tri(int x,int y,int z)
            {
                if (first)
                {
                    mesh.Indices[k] = x; mesh.Indices[k+1] = y; mesh.Indices[k+2] = z;
                    first = false;
                    return;
                }
                if (mesh.FaceCount >= ModelDocument.MaxFaces) throw Limit();
                faces.Add(mesh.FaceCount);
                mesh.Indices.AddRange([x,y,z]);
                mesh.FaceMaterials.Add(mesh.FaceMaterials[f]);
            }
            if (ab >= 0 && bc >= 0 && ca >= 0)
            {
                Tri(a,ab,ca); Tri(ab,b,bc); Tri(ca,bc,c); Tri(ab,bc,ca);
                continue;
            }
            // A single selected triangle can have three protected edges.
            int center = Add(a,b,c);
            void Fan(int x,int y,int mid)
            {
                if (mid < 0) Tri(x,y,center);
                else { Tri(x,mid,center); Tri(mid,y,center); }
            }
            Fan(a,b,ab); Fan(b,c,bc); Fan(c,a,ca);
        }
    }
}
