using System.Buffers;
using System.Numerics;

namespace CuiGuang.Core.Navigation;

/// <summary>Traversal type of an edge connecting two walkable NavMesh nodes.</summary>
public enum NavLinkKind
{
    Floor,
    Slope,
    Stair,
    Jump,
    Lift,
    Drop,
    Portal
}

/// <summary>Directed connection between two walkable NavMesh triangles/nodes.</summary>
public readonly record struct NavEdge(
    int To,
    float Cost,
    NavLinkKind Kind,
    Vector3 PortalLeft,
    Vector3 PortalRight,
    bool HasPortal);

/// <summary>Single walkable 3D triangle baked into a <see cref="RuntimeNavMesh"/>.</summary>
public readonly record struct NavTriangle(Vector3 A, Vector3 B, Vector3 C, Vector3 Normal, int AreaId = 0)
{
    public Vector3 Center => (A + B + C) * (1f / 3f);

    public float SampleHeight(float x, float z)
    {
        if (MathF.Abs(Normal.Y) < 1e-5f) return Center.Y;
        float d = Vector3.Dot(Normal, A);
        return (d - Normal.X * x - Normal.Z * z) / Normal.Y;
    }

    public Vector3 ClosestPoint(Vector3 p)
    {
        // Real-Time Collision Detection (Ericson) closest point on triangle in 3D.
        var ab = B - A;
        var ac = C - A;
        var ap = p - A;
        float d1 = Vector3.Dot(ab, ap);
        float d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0f && d2 <= 0f) return A;

        var bp = p - B;
        float d3 = Vector3.Dot(ab, bp);
        float d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0f && d4 <= d3) return B;

        float vc = d1 * d4 - d3 * d2;
        if (vc <= 0f && d1 >= 0f && d3 <= 0f)
        {
            float v = d1 / (d1 - d3);
            return A + v * ab;
        }

        var cp = p - C;
        float d5 = Vector3.Dot(ab, cp);
        float d6 = Vector3.Dot(ac, cp);
        if (d6 >= 0f && d5 <= d6) return C;

        float vb = d5 * d2 - d1 * d6;
        if (vb <= 0f && d2 >= 0f && d6 <= 0f)
        {
            float w = d2 / (d2 - d6);
            return A + w * ac;
        }

        float va = d3 * d6 - d5 * d4;
        if (va <= 0f && (d4 - d3) >= 0f && (d5 - d6) >= 0f)
        {
            float w = (d4 - d3) / ((d4 - d3) + (d5 - d6));
            return B + w * (C - B);
        }

        float denom = 1f / (va + vb + vc);
        float vFinal = vb * denom;
        float wFinal = vc * denom;
        return A + ab * vFinal + ac * wFinal;
    }
}

/// <summary>Explicit multi-level link connecting arbitrary walkable positions (ladders, jumps, lifts, portals).</summary>
public readonly record struct OffMeshLink(
    Vector3 Start,
    Vector3 End,
    NavLinkKind Kind = NavLinkKind.Jump,
    float CostMultiplier = 1f,
    bool Bidirectional = true);

/// <summary>Configuration controlling runtime NavMesh baking.</summary>
public sealed class NavBakeSettings
{
    public float MaxSlopeDegrees { get; set; } = 45f;
    public float MinEdgeClearance { get; set; } = 0.08f;
    public float WeldPrecision { get; set; } = 0.005f;
    public float StepHeight { get; set; } = 0.45f;
    public float MaxStepGapXZ { get; set; } = 0.35f;
    public bool IncludeStaticMeshes { get; set; } = true;
    public bool IncludeColliderBoxes { get; set; } = true;
    public bool AutoLinkSteps { get; set; } = true;
}

/// <summary>
/// Pure, WPF-free multi-level 3D Navigation Mesh with triangle baking, slope filtering,
/// 3D vertex welding (preserving stacked floors), off-mesh links, A*/Dijkstra + funnel smoothing,
/// and multi-floor crowd separation.
/// </summary>
public sealed class RuntimeNavMesh
{
    // A snapshot keeps parallel and one-way edges verbatim, including the
    // orientation of every portal. Restoring it must not re-run the bake.
    internal sealed record Snapshot(Vector3[] Nodes, NavTriangle[] Triangles, NavEdge[][] Links,
        int[] Blocked, Dictionary<int, float> Costs);

    internal Snapshot Capture() => new([.. nodes], [.. triangles], adjacency.Select(row => row.ToArray()).ToArray(),
        BlockedNodes.Order().ToArray(), new(NodeCostMultipliers));

    internal static RuntimeNavMesh Restore(Snapshot data)
    {
        static bool Finite(Vector3 value) =>
            float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
        if (data.Nodes == null || data.Triangles == null || data.Links == null ||
            data.Blocked == null || data.Costs == null || data.Nodes.Length != data.Triangles.Length ||
            data.Nodes.Length != data.Links.Length) throw new InvalidDataException("导航网格数据不完整。");
        var result = new RuntimeNavMesh();
        int count = data.Nodes.Length;
        for (int i = 0; i < count; i++)
        {
            var triangle = data.Triangles[i];
            if (!Finite(data.Nodes[i]) || !Finite(triangle.A) || !Finite(triangle.B) ||
                !Finite(triangle.C) || !Finite(triangle.Normal) || data.Links[i] == null)
                throw new InvalidDataException("导航网格节点无效。");
            result.AddNode(data.Nodes[i], triangle);
            foreach (var edge in data.Links[i])
            {
                if ((uint)edge.To >= count || !float.IsFinite(edge.Cost) || edge.Cost <= 0 ||
                    !Finite(edge.PortalLeft) || !Finite(edge.PortalRight) || !Enum.IsDefined(edge.Kind))
                    throw new InvalidDataException("导航网格连接无效。");
                result.adjacency[i].Add(edge);
                if (edge.Kind == NavLinkKind.Portal || edge.Cost < Vector3.Distance(data.Nodes[i], data.Nodes[edge.To]))
                    result.hasShortcutLink = true;
            }
        }
        foreach (int node in data.Blocked)
        {
            if ((uint)node >= count) throw new InvalidDataException("导航网格禁行节点无效。");
            result.BlockedNodes.Add(node);
        }
        foreach (var (node, cost) in data.Costs)
        {
            if ((uint)node >= count || !float.IsFinite(cost)) throw new InvalidDataException("导航网格区域代价无效。");
            result.NodeCostMultipliers[node] = cost;
        }
        return result;
    }

    readonly List<NavTriangle> triangles = [];
    readonly List<Vector3> nodes = [];
    readonly List<List<NavEdge>> adjacency = [];
    bool hasShortcutLink;

    public IReadOnlyList<NavTriangle> Triangles => triangles;
    public IReadOnlyList<Vector3> Nodes => nodes;
    public IReadOnlyList<IReadOnlyList<NavEdge>> Links => adjacency;
    public HashSet<int> BlockedNodes { get; } = [];
    public Dictionary<int, float> NodeCostMultipliers { get; } = [];
    public int NodeCount => nodes.Count;

    public int AddNode(Vector3 center, NavTriangle? triangle = null)
    {
        int id = nodes.Count;
        nodes.Add(center);
        adjacency.Add([]);
        triangles.Add(triangle ?? new NavTriangle(center, center, center, Vector3.UnitY));
        return id;
    }

    public void AddEdge(int from, int to, NavLinkKind kind = NavLinkKind.Floor, float costMultiplier = 1f,
        bool bidirectional = true, Vector3? portalLeft = null, Vector3? portalRight = null)
    {
        if ((uint)from >= (uint)nodes.Count || (uint)to >= (uint)nodes.Count)
            throw new ArgumentOutOfRangeException(nameof(from));
        if (!float.IsFinite(costMultiplier) || costMultiplier <= 0f)
            throw new ArgumentOutOfRangeException(nameof(costMultiplier));

        if (costMultiplier < 1f || kind == NavLinkKind.Portal) hasShortcutLink = true;
        float dist = MathF.Max(0.01f, Vector3.Distance(nodes[from], nodes[to])) * costMultiplier;
        bool hasPortal = portalLeft.HasValue && portalRight.HasValue;
        Vector3 pl = portalLeft ?? nodes[to];
        Vector3 pr = portalRight ?? nodes[to];
        if (hasPortal && kind is NavLinkKind.Floor or NavLinkKind.Slope)
            OrientPortal(nodes[from], nodes[to], ref pl, ref pr);
        adjacency[from].Add(new NavEdge(to, dist, kind, pl, pr, hasPortal));
        if (bidirectional)
        {
            Vector3 rl = pr, rr = pl;
            adjacency[to].Add(new NavEdge(from, dist, kind, rl, rr, hasPortal));
        }
    }

    public bool AddOffMeshLink(OffMeshLink link, float maxSnapDistance = 3f) =>
        AddOffMeshLink(link.Start, link.End, link.Kind, link.CostMultiplier, link.Bidirectional, maxSnapDistance);

    public bool AddOffMeshLink(Vector3 start, Vector3 end, NavLinkKind kind = NavLinkKind.Jump,
        float costMultiplier = 1f, bool bidirectional = true, float maxSnapDistance = 3f)
    {
        int a = FindNearestNode(start, maxSnapDistance);
        int b = FindNearestNode(end, maxSnapDistance);
        if (a < 0 || b < 0 || a == b) return false;
        AddEdge(a, b, kind, costMultiplier, bidirectional, start, end);
        return true;
    }

    public void SetRegionBlocked(Vector3 center, float radius, bool blocked)
    {
        float r2 = radius * radius;
        for (int i = 0; i < nodes.Count; i++)
        {
            if (Vector3.DistanceSquared(nodes[i], center) <= r2)
            {
                if (blocked) BlockedNodes.Add(i);
                else BlockedNodes.Remove(i);
            }
        }
    }

    public static RuntimeNavMesh BakeTriangles(IEnumerable<(Vector3 A, Vector3 B, Vector3 C)> sourceTriangles,
        NavBakeSettings? settings = null)
    {
        settings ??= new NavBakeSettings();
        var nav = new RuntimeNavMesh();
        float minNormalY = MathF.Cos(Math.Clamp(settings.MaxSlopeDegrees, 1f, 89f) * MathF.PI / 180f);
        float minEdgeLen = MathF.Max(0.001f, settings.MinEdgeClearance * 2f);
        float invWeld = 1f / MathF.Max(1e-4f, settings.WeldPrecision);

        (long X, long Y, long Z) WeldKey(Vector3 v) =>
            ((long)MathF.Round(v.X * invWeld), (long)MathF.Round(v.Y * invWeld), (long)MathF.Round(v.Z * invWeld));

        var openEdges = new Dictionary<((long, long, long) U, (long, long, long) V), (int Node, Vector3 P0, Vector3 P1)>();
        var boundaryEdges = new List<(int Node, Vector3 P0, Vector3 P1)>();

        foreach (var (a, b, c) in sourceTriangles)
        {
            var rawNormal = Vector3.Cross(b - a, c - a);
            float area2 = rawNormal.Length();
            if (area2 < 1e-6f) continue;
            var normal = rawNormal / area2;
            // Support either winding if upward face is inverted? Standard CCW up has normal.Y > 0.
            if (normal.Y < minNormalY) continue;

            var tri = new NavTriangle(a, b, c, normal);
            int idx = nav.AddNode(tri.Center, tri);
            NavLinkKind edgeKind = normal.Y < 0.96f ? NavLinkKind.Slope : NavLinkKind.Floor;

            ReadOnlySpan<(Vector3 P0, Vector3 P1)> triEdges = [(a, b), (b, c), (c, a)];
            foreach (var (p0, p1) in triEdges)
            {
                if (Vector3.Distance(p0, p1) < minEdgeLen) continue;
                var k0 = WeldKey(p0);
                var k1 = WeldKey(p1);
                if (k0 == k1) continue;

                if (openEdges.Remove((k1, k0), out var match) || openEdges.Remove((k0, k1), out match))
                {
                    if (match.Node != idx)
                        nav.AddEdge(match.Node, idx, edgeKind, 1f, true, p0, p1);
                }
                else
                {
                    openEdges[(k0, k1)] = (idx, p0, p1);
                }
            }
        }

        // Auto-link step/stair edges between adjacent ledges within StepHeight.
        if (settings.AutoLinkSteps && settings.StepHeight > 0.01f && openEdges.Count > 1 && openEdges.Count <= 8192)
        {
            foreach (var kv in openEdges) boundaryEdges.Add(kv.Value);
            float maxGapXZ2 = settings.MaxStepGapXZ * settings.MaxStepGapXZ;
            for (int i = 0; i < boundaryEdges.Count; i++)
            {
                var e0 = boundaryEdges[i];
                var m0 = (e0.P0 + e0.P1) * 0.5f;
                for (int j = i + 1; j < boundaryEdges.Count; j++)
                {
                    var e1 = boundaryEdges[j];
                    if (e0.Node == e1.Node) continue;
                    var m1 = (e1.P0 + e1.P1) * 0.5f;
                    float dy = MathF.Abs(m0.Y - m1.Y);
                    if (dy < 0.01f || dy > settings.StepHeight) continue;
                    float dx = m0.X - m1.X, dz = m0.Z - m1.Z;
                    if (dx * dx + dz * dz > maxGapXZ2) continue;
                    nav.AddEdge(e0.Node, e1.Node, NavLinkKind.Stair, 1.15f, true, m0, m1);
                }
            }
        }

        return nav;
    }

    public static RuntimeNavMesh BakeScene(Scene scene, NavBakeSettings? settings = null,
        IEnumerable<OffMeshLink>? offMeshLinks = null)
    {
        ArgumentNullException.ThrowIfNull(scene);
        settings ??= new NavBakeSettings();

        IEnumerable<(Vector3, Vector3, Vector3)> Extract()
        {
            foreach (var obj in scene.Objects)
            {
                if (!obj.ActiveInHierarchy) continue;
                if (!obj.Components.Any(c => c is ColliderComponent { Enabled: true, Trigger: false } col &&
                    (col.Static || col.Shape == CollisionShape.StaticMesh))) continue;
                var world = obj.World;

                bool emittedMesh = false;
                if (settings.IncludeStaticMeshes && obj.Meshes.Count > 0)
                {
                    foreach (var mesh in obj.Meshes)
                    {
                        var verts = mesh.Vertices;
                        var idx = mesh.Indices;
                        for (int i = 0; i + 2 < idx.Length; i += 3)
                        {
                            int i0 = idx[i], i1 = idx[i + 1], i2 = idx[i + 2];
                            if ((uint)i0 >= verts.Length || (uint)i1 >= verts.Length || (uint)i2 >= verts.Length) continue;
                            yield return (
                                Vector3.Transform(verts[i0].Position, world),
                                Vector3.Transform(verts[i1].Position, world),
                                Vector3.Transform(verts[i2].Position, world));
                            emittedMesh = true;
                        }
                    }
                }

                if (emittedMesh || !settings.IncludeColliderBoxes) continue;
                foreach (var component in obj.Components)
                {
                    if (component is not ColliderComponent
                        { Enabled: true, Static: true, Trigger: false, Shape: CollisionShape.Box } col) continue;
                    var half = Vector3.Max(Vector3.Abs(col.Size) * 0.5f, new Vector3(0.001f));
                    var c = col.Center;
                    // Emit top face of the box collider in world space (supports rotated ramps too).
                    var p0 = Vector3.Transform(c + new Vector3(-half.X, half.Y, -half.Z), world);
                    var p1 = Vector3.Transform(c + new Vector3(-half.X, half.Y, half.Z), world);
                    var p2 = Vector3.Transform(c + new Vector3(half.X, half.Y, half.Z), world);
                    var p3 = Vector3.Transform(c + new Vector3(half.X, half.Y, -half.Z), world);
                    yield return (p0, p1, p2);
                    yield return (p0, p2, p3);
                }
            }
        }

        var nav = BakeTriangles(Extract(), settings);
        foreach (var owner in scene.Objects)
            if (owner.ActiveInHierarchy)
                foreach (var component in owner.Components)
                    if (component is NavLinkComponent { Enabled: true } link)
                        nav.AddOffMeshLink(link.Resolve(owner));
        if (offMeshLinks != null)
            foreach (var link in offMeshLinks)
                nav.AddOffMeshLink(link);
        return nav;
    }

    public int FindNearestNode(Vector3 point, float maxDistance = float.PositiveInfinity)
    {
        if (nodes.Count == 0) return -1;
        int best = -1;
        float bestDistSq = float.IsInfinity(maxDistance) ? float.PositiveInfinity : maxDistance * maxDistance;
        for (int i = 0; i < triangles.Count; i++)
        {
            if (BlockedNodes.Contains(i)) continue;
            var closest = triangles[i].ClosestPoint(point);
            float d2 = Vector3.DistanceSquared(closest, point);
            if (d2 < bestDistSq || (best < 0 && d2 == bestDistSq))
            {
                bestDistSq = d2;
                best = i;
            }
        }
        return best;
    }

    public bool SamplePosition(Vector3 point, out Vector3 snapped, out int nodeIndex, float maxDistance = 5f)
    {
        nodeIndex = FindNearestNode(point, maxDistance);
        if (nodeIndex < 0)
        {
            snapped = point;
            return false;
        }
        snapped = triangles[nodeIndex].ClosestPoint(point);
        return true;
    }

    /// <summary>Find optimal sequence of node indices using A* (or Dijkstra when shortcut portals exist).</summary>
    public int[] FindNodePath(int from, int to, Func<int, NavEdge, bool>? permit = null) =>
        FindNodePath(from, to, permit, null, out _);

    int[] FindNodePath(int from, int to, Func<int, NavEdge, bool>? permit, int[]? incoming, out int expanded)
    {
        expanded = 0;
        if ((uint)from >= (uint)nodes.Count || (uint)to >= (uint)nodes.Count || BlockedNodes.Contains(to))
            return [];
        if (from == to) return [from];

        int count = nodes.Count;
        // A permission callback can perform a nested query. Borrow scratch per
        // query and keep only the final path in the returned, caller-owned array.
        var parent = ArrayPool<int>.Shared.Rent(count);
        var gScore = ArrayPool<float>.Shared.Rent(count);
        try
        {
            Array.Fill(parent, -1, 0, count);
            Array.Fill(gScore, float.PositiveInfinity, 0, count);
            return SearchNodes(from, to, permit, incoming, parent, gScore, out expanded);
        }
        finally
        {
            ArrayPool<int>.Shared.Return(parent);
            ArrayPool<float>.Shared.Return(gScore);
        }
    }

    int[] SearchNodes(int from, int to, Func<int, NavEdge, bool>? permit, int[]? incoming,
        int[] parent, float[] gScore, out int expanded)
    {
        expanded = 0;
        var open = new PriorityQueue<int, float>();
        var goalPos = nodes[to];
        bool useHeuristic = !hasShortcutLink && !NodeCostMultipliers.Values.Any(cost => cost < 1f);
        gScore[from] = 0f;
        open.Enqueue(from, useHeuristic ? Vector3.Distance(nodes[from], goalPos) : 0f);

        while (open.TryDequeue(out int current, out float priority))
        {
            if (current == to)
            {
                expanded++;
                var path = new List<int>();
                for (int n = current; n >= 0; n = parent[n]) path.Add(n);
                path.Reverse();
                return path.ToArray();
            }

            float curG = gScore[current];
            float expectedF = useHeuristic ? curG + Vector3.Distance(nodes[current], goalPos) : curG;
            if (priority > expectedF + 1e-4f) continue;
            expanded++;

            var edges = adjacency[current];
            for (int i = 0; i < edges.Count; i++)
            {
                var edge = edges[i];
                if (BlockedNodes.Contains(edge.To) || permit?.Invoke(current, edge) == false) continue;
                float areaCost = MathF.Max(0.01f, NodeCostMultipliers.GetValueOrDefault(edge.To, 1f));
                float tentative = curG + edge.Cost * areaCost;
                if (tentative >= gScore[edge.To] || !float.IsFinite(tentative)) continue;
                parent[edge.To] = current;
                if (incoming != null) incoming[edge.To] = i;
                gScore[edge.To] = tentative;
                float f = useHeuristic ? tentative + Vector3.Distance(nodes[edge.To], goalPos) : tentative;
                open.Enqueue(edge.To, f);
            }
        }
        return [];
    }

    /// <summary>Compute a smoothed 3D waypoint path across floors and off-mesh links using funnel string-pulling.</summary>
    public Vector3[] FindPath(Vector3 start, Vector3 goal, float maxSnapDistance = 5f,
        Func<int, NavEdge, bool>? permit = null) => FindPath(start, goal, out _, maxSnapDistance, permit);

    internal Vector3[] FindPath(Vector3 start, Vector3 goal, out int expanded, float maxSnapDistance = 5f,
        Func<int, NavEdge, bool>? permit = null)
    {
        expanded = 0;
        if (!SamplePosition(start, out var startSnap, out int from, maxSnapDistance) ||
            !SamplePosition(goal, out var goalSnap, out int to, maxSnapDistance))
            return [];

        if (from == to) return [goalSnap];

        // Parallel edges may enter a different lift or require different permissions.
        var incoming = ArrayPool<int>.Shared.Rent(nodes.Count);
        try
        {
            var nodePath = FindNodePath(from, to, permit, incoming, out expanded);
            return Waypoints(nodePath, incoming, startSnap, goalSnap);
        }
        finally { ArrayPool<int>.Shared.Return(incoming); }
    }

    Vector3[] Waypoints(int[] nodePath, int[] incoming, Vector3 startSnap, Vector3 goalSnap)
    {
        if (nodePath.Length == 0) return [];

        var waypoints = new List<Vector3>();
        var portals = new List<(Vector3 Left, Vector3 Right)>();
        var segmentStart = startSnap;

        for (int i = 0; i < nodePath.Length - 1; i++)
        {
            int u = nodePath[i], v = nodePath[i + 1];
            var chosen = adjacency[u][incoming[v]];
            bool isOffMesh = !chosen.HasPortal || chosen.Kind is NavLinkKind.Stair or NavLinkKind.Jump or NavLinkKind.Lift or NavLinkKind.Drop or NavLinkKind.Portal;
            if (isOffMesh)
            {
                // Flush current walkable corridor up to off-mesh entry, then emit entry -> exit.
                var entryPoint = chosen.HasPortal ? chosen.PortalLeft : nodes[u];
                var exitPoint = chosen.HasPortal ? chosen.PortalRight : nodes[v];
                FunnelCorridor(segmentStart, entryPoint, portals, waypoints);
                AddWaypoint(waypoints, entryPoint);
                AddWaypoint(waypoints, exitPoint);
                portals.Clear();
                segmentStart = exitPoint;
            }
            else
            {
                portals.Add((chosen.PortalLeft, chosen.PortalRight));
            }
        }

        FunnelCorridor(segmentStart, goalSnap, portals, waypoints);
        if (waypoints.Count == 0 || Vector3.DistanceSquared(waypoints[^1], goalSnap) > 1e-4f)
            AddWaypoint(waypoints, goalSnap);
        return waypoints.ToArray();
    }

    static void AddWaypoint(List<Vector3> output, Vector3 pt)
    {
        if (output.Count == 0 || Vector3.DistanceSquared(output[^1], pt) > 1e-4f)
            output.Add(pt);
    }

    static void OrientPortal(Vector3 from, Vector3 to, ref Vector3 left, ref Vector3 right)
    {
        // Orient portal so (left - from) is to the left of (right - from) in XZ.
        if (TriArea2XZ(from, right, left) < 0f)
            (left, right) = (right, left);
    }

    static float TriArea2XZ(Vector3 a, Vector3 b, Vector3 c) =>
        (c.X - a.X) * (b.Z - a.Z) - (b.X - a.X) * (c.Z - a.Z);

    static bool EqualXZ(Vector3 a, Vector3 b)
    {
        float dx = a.X - b.X, dz = a.Z - b.Z;
        return dx * dx + dz * dz < 1e-6f;
    }

    static void FunnelCorridor(Vector3 start, Vector3 end, List<(Vector3 Left, Vector3 Right)> portals, List<Vector3> output)
    {
        if (portals.Count == 0)
        {
            AddWaypoint(output, end);
            return;
        }

        // Append degenerate goal portal at the end of the corridor.
        int n = portals.Count + 1;
        var lefts = new Vector3[n];
        var rights = new Vector3[n];
        for (int i = 0; i < portals.Count; i++)
        {
            lefts[i] = portals[i].Left;
            rights[i] = portals[i].Right;
        }
        lefts[n - 1] = end;
        rights[n - 1] = end;

        Vector3 portalApex = start;
        Vector3 portalLeft = start;
        Vector3 portalRight = start;
        int apexIndex = -1, leftIndex = -1, rightIndex = -1;

        for (int i = 0; i < n; i++)
        {
            var left = lefts[i];
            var right = rights[i];

            // Tighten right side of funnel.
            if (TriArea2XZ(portalApex, portalRight, right) <= 0f)
            {
                if (EqualXZ(portalApex, portalRight) || TriArea2XZ(portalApex, portalLeft, right) > 0f)
                {
                    portalRight = right;
                    rightIndex = i;
                }
                else
                {
                    AddWaypoint(output, portalLeft);
                    portalApex = portalLeft;
                    apexIndex = leftIndex;
                    portalLeft = portalApex;
                    portalRight = portalApex;
                    leftIndex = apexIndex;
                    rightIndex = apexIndex;
                    i = apexIndex;
                    continue;
                }
            }

            // Tighten left side of funnel.
            if (TriArea2XZ(portalApex, portalLeft, left) >= 0f)
            {
                if (EqualXZ(portalApex, portalLeft) || TriArea2XZ(portalApex, portalRight, left) < 0f)
                {
                    portalLeft = left;
                    leftIndex = i;
                }
                else
                {
                    AddWaypoint(output, portalRight);
                    portalApex = portalRight;
                    apexIndex = rightIndex;
                    portalLeft = portalApex;
                    portalRight = portalApex;
                    leftIndex = apexIndex;
                    rightIndex = apexIndex;
                    i = apexIndex;
                    continue;
                }
            }
        }
        AddWaypoint(output, end);
    }

    /// <summary>Multi-floor crowd separation steering (ignores neighbors separated vertically by more than <paramref name="verticalSeparation"/>).</summary>
    public static Vector3 Avoid(Vector3 position, Vector3 desiredVelocity, IEnumerable<Vector3> neighbors,
        float radius, float verticalSeparation = -1f)
    {
        if (radius <= 1e-5f) return desiredVelocity;
        float maxY = verticalSeparation > 0f ? verticalSeparation : radius * 2.5f;
        float desiredSpeed = desiredVelocity.Length();
        var steering = desiredVelocity;
        // The live crowd query supplies a reused list. Keep its struct enumerator
        // on the stack, including when a waypoint is crossed within the step.
        if (neighbors is List<Vector3> list)
        {
            foreach (var other in list) Separate(other);
        }
        else
        {
            foreach (var other in neighbors) Separate(other);
        }
        void Separate(Vector3 other)
        {
            var delta = position - other;
            if (MathF.Abs(delta.Y) > maxY) return;
            delta.Y = 0f;
            float dist = delta.Length();
            if (dist < 1e-5f || dist >= radius * 2f) return;
            float push = (2f - dist / radius) * MathF.Max(1f, desiredSpeed);
            steering += (delta / dist) * push;
        }
        float outSpeed = steering.Length();
        if (desiredSpeed > 1e-5f && outSpeed > desiredSpeed)
            return steering * (desiredSpeed / outSpeed);
        return steering;
    }
}
