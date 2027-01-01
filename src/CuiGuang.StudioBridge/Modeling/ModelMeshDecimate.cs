using System.Numerics;
using static CuiGuang.Modeling.TriangleEdges;

namespace CuiGuang.StudioBridge.Modeling;

internal static partial class ModelMeshExchange
{
    // Local plane quadrics. Measuring displacements from each endpoint avoids
    // loss of precision when the part is far from the document origin.
    struct PlaneError
    {
        Vector3 square, mixed;
        public void Add(Vector3 normal)
        {
            square += normal * normal;
            mixed += normal * new Vector3(normal.Y, normal.Z, normal.X);
        }

        public readonly float Cost(Vector3 offset)
        {
            var cross = offset * new Vector3(offset.Y, offset.Z, offset.X);
            return Math.Max(0, Vector3.Dot(square, offset * offset) + 2 * Vector3.Dot(mixed, cross));
        }
    }

    readonly record struct Collapse(int A, int B, float Ratio, float Cost);

    static void Decimate(ModelDocument mesh, float ratio)
    {
        if (ratio is <= 0 or > 1) throw new InvalidOperationException("减面保留比例应大于 0 且不超过 1。");
        int start = mesh.FaceCount;
        int goal = Math.Max(1, (int)MathF.Round(start * ratio));
        while (mesh.FaceCount > goal && ReducePass(mesh, goal)) { }
        if (mesh.FaceCount == start && start > goal)
            throw new InvalidOperationException("无法继续安全减面，请检查网格是否存在孤立三角面或非流形边。");
    }

    static bool ReducePass(ModelDocument mesh, int goal)
    {
        var opposite = Opposites(mesh.Indices);
        var incident = new List<int>?[mesh.Vertices.Count];
        var boundary = new bool[incident.Length];
        var errors = new PlaneError[incident.Length];
        var ids = mesh.Indices;
        var points = mesh.Vertices;
        for (int k = 0; k < ids.Count; k++)
        {
            int a = ids[k], b = ids[Next(k)];
            (incident[a] ??= []).Add(k);
            var normal = mesh.FaceNormal(k/3);
            errors[a].Add(normal);
            if (opposite[k] >= 0) continue;
            boundary[a] = boundary[b] = true;
            var tangent = points[b] - points[a];
            if (tangent.LengthSquared() == 0) continue;
            var constraint = 4 * Vector3.Cross(Vector3.Normalize(tangent), normal);
            errors[a].Add(constraint);
            errors[b].Add(constraint);
        }

        var candidates = new List<Collapse>();
        for (int k = 0; k < ids.Count; k++)
        {
            int a = ids[k], b = ids[Next(k)];
            if (opposite[k] >= 0 && (k > opposite[k] || boundary[a] && boundary[b])) continue;
            var ab = points[b] - points[a];
            float regularizer = .001f * ab.LengthSquared();
            float left = errors[a].Cost(ab) + regularizer;
            float right = errors[b].Cost(ab) + regularizer;
            float t = left + right > 0 ? right / (left + right) : .5f;
            if (boundary[a] != boundary[b]) t = boundary[a] ? 0 : 1;
            float cost = left * t * t + right * (1-t) * (1-t);
            if (opposite[k] >= 0 && mesh.FaceMaterials[k/3] != mesh.FaceMaterials[opposite[k]/3])
                cost += ab.LengthSquared() * 16;
            candidates.Add(new(a, b, t, cost));
        }
        candidates.Sort((x,y) => x.Cost.CompareTo(y.Cost));

        var locked = new bool[incident.Length];
        var deleted = new bool[mesh.FaceCount];
        var removed = new List<int>();
        var neighbors = new HashSet<int>();
        var rim = new HashSet<(int,int)>();
        foreach (var (a,b,t,_) in candidates)
        {
            if (locked[a] || locked[b] || a == b) continue;
            var point = Vector3.Lerp(points[a], points[b], t);
            int shared = 0, common = 0;
            neighbors.Clear();
            rim.Clear();
            // The vertex links must intersect in exactly the edge link.
            // Reject pinches, flipped triangles and duplicate faces (tetrahedra).
            bool CheckFan(int vertex, int other)
            {
                foreach (int k in incident[vertex]!)
                {
                    if (deleted[k/3]) continue;
                    int i = ids[Next(k)], j = ids[Prev(k)];
                    if (vertex == a)
                    {
                        neighbors.Add(i);
                        neighbors.Add(j);
                    }
                    else
                    {
                        if (neighbors.Remove(i)) common++;
                        if (neighbors.Remove(j)) common++;
                    }
                    if (i == other || j == other)
                    {
                        if (vertex == a) shared++;
                        continue;
                    }
                    if (!rim.Add(Edge(i,j))) return false;
                    var old = Vector3.Cross(points[i]-points[vertex], points[j]-points[vertex]);
                    var next = Vector3.Cross(points[i]-point, points[j]-point);
                    if (Vector3.Dot(old, next) <= 1e-6f * old.LengthSquared()) return false;
                }
                return true;
            }
            if (!CheckFan(a,b) || !CheckFan(b,a) || shared is < 1 or > 2 || shared != common ||
                rim.Count == 0 || mesh.FaceCount - removed.Count - shared < goal) continue;
            foreach (int k in incident[b]!)
            {
                if (deleted[k/3]) continue;
                if (ids[Next(k)] == a || ids[Prev(k)] == a)
                {
                    deleted[k/3] = true;
                    removed.Add(k/3);
                }
                else ids[k] = a;
            }
            points[a] = point;
            mesh.UV[a] = Vector2.Lerp(mesh.UV[a], mesh.UV[b], t);
            mesh.Weights[a] = mesh.MixWeight(a,b,t);
            locked[a] = locked[b] = true;
            if (mesh.FaceCount - removed.Count <= goal) break;
        }
        if (removed.Count == 0) return false;
        mesh.DeleteFaces([.. removed]);
        return true;
    }
}
