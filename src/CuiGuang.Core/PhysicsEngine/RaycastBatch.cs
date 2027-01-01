using System.Buffers;
using System.Numerics;
using CuiGuang.Core.PhysicsEngine;

namespace CuiGuang.Core;

public sealed partial class Physics
{
    /// <summary>Uses the active play session, returning all misses outside play.</summary>
    public static int RaycastBatch(ReadOnlySpan<RaycastRequest> requests, Span<PhysicsHit> hits) =>
        CastBatch(PlaySession.Current?.Scene, requests, hits);

    /// <summary>
    /// Casts all rays against the current scene in one pass. Writes a hit or default
    /// (Object == null) at each corresponding index and returns the number of hits.
    /// The output must have at least one slot per request. No scene data is cached.
    /// </summary>
    public static int RaycastBatch(Scene scene, ReadOnlySpan<RaycastRequest> requests, Span<PhysicsHit> hits)
    {
        ArgumentNullException.ThrowIfNull(scene);
        return CastBatch(scene, requests, hits);
    }

    /// <summary>Uses the active play session, returning all misses outside play.</summary>
    public static int SphereCastBatch(ReadOnlySpan<SphereCastRequest> requests, Span<PhysicsHit> hits) =>
        CastBatch(PlaySession.Current?.Scene, requests, hits);

    /// <summary>
    /// Sweeps spheres against the current scene with the same shape, contact and
    /// filter semantics as SphereCast. Writes one hit or default per request in
    /// input order and returns the number of hits. No scene data is retained.
    /// </summary>
    public static int SphereCastBatch(Scene scene, ReadOnlySpan<SphereCastRequest> requests, Span<PhysicsHit> hits)
    {
        ArgumentNullException.ThrowIfNull(scene);
        return CastBatch(scene, requests, hits);
    }

    /// <summary>Uses the active play session, returning all misses outside play.</summary>
    public static int BoxCastBatch(ReadOnlySpan<BoxCastRequest> requests, Span<PhysicsHit> hits) =>
        CastBatch(PlaySession.Current?.Scene, requests, hits);

    /// <summary>
    /// Sweeps oriented boxes using the scene BoxCast projection. Writes a hit
    /// or default at each input index and returns the number of hits. The hit
    /// point is the center of the moving box at contact, as for BoxCast.
    /// </summary>
    public static int BoxCastBatch(Scene scene, ReadOnlySpan<BoxCastRequest> requests, Span<PhysicsHit> hits)
    {
        ArgumentNullException.ThrowIfNull(scene);
        return CastBatch(scene, requests, hits);
    }

    static bool CastSingle<T>(Scene scene, in T q, out PhysicsHit hit) where T : struct, ISceneCast =>
        T.Kind switch
        {
            SceneCastKind.Box => BoxCastIgnoring(scene, q.Origin, q.HalfExtents, q.Orientation, q.Direction, out hit,
                q.MaxDistance, q.LayerMask, q.HitTriggers, q.Ignore),
            SceneCastKind.Sphere => SphereCast(scene, q.Origin, q.Radius, q.Direction, out hit,
                q.MaxDistance, q.LayerMask, q.HitTriggers, q.Ignore),
            _ => RaycastIgnoring(scene, q.Origin, q.Direction, out hit,
                q.MaxDistance, q.LayerMask, q.HitTriggers, q.Ignore)
        };

    static int CastBatch<T>(Scene? scene, ReadOnlySpan<T> requests, Span<PhysicsHit> hits) where T : struct, ISceneCast
    {
        if (hits.Length < requests.Length)
            throw new ArgumentException("Each cast needs an output slot.", nameof(hits));
        if (requests.IsEmpty || scene == null || scene.Objects.Count == 0)
        {
            hits[..requests.Length].Clear();
            return 0;
        }
        if (requests.Length == 1 || (scene.Objects.Count == 1 && scene.Objects[0].Components.Count <= 1))
        {
            int found = 0;
            for (int i = 0; i < requests.Length; i++)
                if (CastSingle(scene, in requests[i], out hits[i])) found++;
            return found;
        }

        // Index the rays, not the colliders. This keeps memory proportional to
        // the batch and preserves scene/component order even for exact ties.
        var rays = ArrayPool<BatchRay>.Shared.Rent(requests.Length);
        // Each leaf of a split has at least two rays, so even a full
        // binary tree fits in one node per request.
        var nodes = ArrayPool<RayNode>.Shared.Rent(requests.Length);
        // Indexed by original request slot, independent of tree partitioning.
        var boxes = T.Kind == SceneCastKind.Box ? ArrayPool<SweepBox>.Shared.Rent(requests.Length) : null;
        try
        {
            hits[..requests.Length].Clear();
            int count = 0;
            for (int i = 0; i < requests.Length; i++)
            {
                ref readonly var q = ref requests[i];
                float length = q.Direction.Length();
                if (!float.IsFinite(length) || length <= 1e-9f || !(q.MaxDistance >= 0f) ||
                    !(q.Radius >= 0f) || q.LayerMask == 0) continue;
                var dir = q.Direction / length;
                var area = RayArea.ForRay(q.Origin, dir, q.MaxDistance);
                if (T.Kind == SceneCastKind.Sphere) area = area.ExpandedForSweep(q.Radius);
                if (T.Kind == SceneCastKind.Box)
                {
                    var box = boxes![i] = new SweepBox(q.HalfExtents, q.Orientation);
                    area = area.ExpandedForBox(box);
                }
                rays[count++] = new(i, dir, q.MaxDistance, area);
            }
            if (count == 0) return 0;
            int end = BuildRayTree(rays, nodes, requests, 0, 0, count);
            foreach (var obj in scene.Objects)
            {
                if (!MatchesQueryFilter(obj, nodes[0].Layers)) continue;
                int layer = 1 << obj.Layer;
                foreach (var component in obj.Components)
                {
                    if (component is not ColliderComponent { Enabled: true } col ||
                        (col.Trigger && (layer & nodes[0].TriggerLayers) == 0)) continue;
                    TestCollider(obj, col, layer, nodes.AsSpan(0, end), rays, requests, hits, boxes);
                }
            }
            int found = 0;
            for (int i = 0; i < count; i++)
            {
                ref readonly var ray = ref rays[i];
                // A malformed shape yielding NaN breaks the normal monotonic
                // distance bound. Match the scalar comparison sequence exactly.
                if (ray.Retry) CastSingle(scene, in requests[ray.Index], out hits[ray.Index]);
                if (hits[ray.Index].Object != null) found++;
            }
            return found;
        }
        finally
        {
            // All arrays contain only numbers, never GameObject references.
            ArrayPool<BatchRay>.Shared.Return(rays);
            ArrayPool<RayNode>.Shared.Return(nodes);
            if (boxes != null) ArrayPool<SweepBox>.Shared.Return(boxes);
        }
    }

    static int BuildRayTree<T>(BatchRay[] items, RayNode[] tree, ReadOnlySpan<T> requests,
        int nodeIndex, int start, int limit) where T : struct, ISceneCast
    {
        var bounds = items[start].Area;
        int layers = 0, triggers = 0;
        for (int i = start; i < limit; i++)
        {
            ref readonly var q = ref requests[items[i].Index];
            bounds = bounds.Union(items[i].Area);
            layers |= q.LayerMask;
            if (q.HitTriggers) triggers |= q.LayerMask;
        }
        int next = nodeIndex + 1;
        int leafEnd = limit;
        if (limit - start > 4)
        {
            var span = bounds.Max - bounds.Min;
            int axis = span.X >= span.Y ? 0 : 1;
            if (span.Z > span[axis]) axis = 2;
            float pivot = bounds.Min[axis] + bounds.Max[axis];
            int mid = start;
            for (int i = start; i < limit; i++)
            {
                var b = items[i].Area;
                if (b.Min[axis] + b.Max[axis] < pivot)
                {
                    (items[mid], items[i]) = (items[i], items[mid]);
                    mid++;
                }
            }
            // Limit tree depth for coincident, infinite or very uneven rays.
            int margin = Math.Max(2, (limit - start) / 4);
            if (mid - start < margin || limit - mid < margin) mid = start + (limit - start) / 2;
            next = BuildRayTree(items, tree, requests, next, start, mid);
            next = BuildRayTree(items, tree, requests, next, mid, limit);
            leafEnd = start;
        }
        tree[nodeIndex] = new(bounds, layers, triggers, start, leafEnd, next);
        return next;
    }

    static void TestCollider<T>(GameObject obj, ColliderComponent col, int layer, ReadOnlySpan<RayNode> nodes,
        Span<BatchRay> rays, ReadOnlySpan<T> requests, Span<PhysicsHit> hits, ReadOnlySpan<SweepBox> boxes)
        where T : struct, ISceneCast
    {
        // Scene SphereCast expands the local box for *all* non-spherical
        // shapes, even at radius zero. Raycast uses actual mesh/curve tests.
        bool simple = T.Kind != SceneCastKind.Ray || col.Shape == CollisionShape.Box;
        bool sphere = false;
        Vector3 center = default, half = default;
        Quaternion rotation = default;
        var area = RayArea.All;
        // Mesh bounds need not match Size. Curved shapes can report
        // grazing hits outside a float AABB. Keep their exact shape tests.
        if (simple) ExtractColliderTransform(obj, col, out center, out half, out rotation, out sphere);
        bool box = T.Kind == SceneCastKind.Box || (simple && !sphere);
        if (box) area = RayArea.ForBox(center, half, rotation);
        for (int n = 0; n < nodes.Length;)
        {
            ref readonly var node = ref nodes[n++];
            if ((layer & (col.Trigger ? node.TriggerLayers : node.Layers)) == 0 ||
                (box && !node.Area.Overlaps(area)))
            {
                n = node.Next;
                continue;
            }
            for (int i = node.Start; i < node.End; i++)
            {
                ref var ray = ref rays[i];
                ref readonly var q = ref requests[ray.Index];
                if ((q.LayerMask & layer) == 0 || (!q.HitTriggers && col.Trigger) ||
                    (box && !ray.Area.Overlaps(area)) || InIgnoredHierarchy(obj, q.Ignore)) continue;
                bool hit;
                float t;
                Vector3 normal;
                if (T.Kind == SceneCastKind.Box)
                    hit = boxes[ray.Index].Intersects(q.Origin, ray.Direction, center, half, rotation, sphere, out t, out normal);
                else if (simple)
                    hit = RayHitCollider(q.Origin, ray.Direction, center, half, rotation, sphere, q.Radius, out t, out normal);
                else
                    hit = RayHitShape(obj, col, q.Origin, ray.Direction, out t, out normal);
                if (!hit || t > ray.Best) continue;
                if (float.IsNaN(t)) ray.Retry = true;
                ray.Best = t;
                var point = q.Origin + ray.Direction * t;
                if (T.Kind == SceneCastKind.Sphere) point -= normal * q.Radius;
                hits[ray.Index] = new(obj, col, null, point, normal, t, PhysicsBodyHandle.Invalid);
            }
        }
    }

    readonly record struct RayNode(RayArea Area, int Layers, int TriggerLayers, int Start, int End, int Next);
    record struct BatchRay(int Index, Vector3 Direction, float Best, RayArea Area, bool Retry = false);

    readonly record struct RayArea(Vector3 Min, Vector3 Max)
    {
        public static RayArea All => new(new(float.NegativeInfinity), new(float.PositiveInfinity));
        public RayArea Union(RayArea b) => new(Vector3.Min(Min, b.Min), Vector3.Max(Max, b.Max));
        public RayArea ExpandedForSweep(float radius)
        {
            // The scalar test adds radius on each OBB-local axis. A rotated
            // corner can extend sqrt(3) * radius on one world axis.
            var margin = new Vector3(1.733f * radius);
            return new(Min - margin, Max + margin);
        }
        public RayArea ExpandedForBox(in SweepBox box)
        {
            // Every projected half-extent is bounded by the query's half
            // diagonal. The target basis may then rotate that local box again.
            float radius = box.Half.Length();
            float norm = box.Rotation.LengthSquared();
            if (!float.IsFinite(radius) || !float.IsFinite(norm) || norm == 0) return All;
            return ExpandedForSweep(radius);
        }
        public bool Overlaps(RayArea b) =>
            Vector3.LessThanOrEqualAll(Min, b.Max) && Vector3.LessThanOrEqualAll(b.Min, Max);

        // Allow for rounding when transforming a distant ray into box space.
        static float Margin(Vector3 v) => .001f + 1e-5f * MathF.Max(MathF.Abs(v.X), MathF.Max(MathF.Abs(v.Y), MathF.Abs(v.Z)));

        public static RayArea ForRay(Vector3 origin, Vector3 direction, float distance)
        {
            if (!float.IsFinite(origin.LengthSquared())) return All;
            if (float.IsPositiveInfinity(distance))
            {
                var min = origin - new Vector3(Margin(origin));
                var max = origin + new Vector3(Margin(origin));
                for (int i = 0; i < 3; i++)
                {
                    if (direction[i] < 0) min[i] = float.NegativeInfinity;
                    if (direction[i] > 0) max[i] = float.PositiveInfinity;
                }
                return new(min, max);
            }
            var tip = origin + direction * distance;
            if (!float.IsFinite(tip.LengthSquared())) return All;
            var pad = new Vector3(Margin(Vector3.Max(Vector3.Abs(origin), Vector3.Abs(tip))));
            return new(Vector3.Min(origin, tip) - pad, Vector3.Max(origin, tip) + pad);
        }

        public static RayArea ForBox(Vector3 center, Vector3 half, Quaternion rotation)
        {
            // Bound the OBB actually used by RayHitCollider, including sheared
            // parent transforms for which the scene basis is not orthogonal.
            if (!float.IsFinite(center.LengthSquared() + half.LengthSquared() + rotation.LengthSquared())) return All;
            var extent = rotation == Quaternion.Identity ? half : new Vector3(half.Length());
            var pad = new Vector3(Margin(center) + Margin(extent));
            return new(center - extent - pad, center + extent + pad);
        }
    }
}
