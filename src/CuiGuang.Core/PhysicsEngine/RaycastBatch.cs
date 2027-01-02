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

        hits[..requests.Length].Clear();
        return TraverseCasts(scene, requests, hits);
    }

    // In all-hits mode the caller finishes sorting and counts the output.
    // Otherwise keep only the nearest contact and return the number of hits.
    static int TraverseCasts<T>(Scene scene, ReadOnlySpan<T> requests, Span<PhysicsHit> hits,
        Span<RayHits> all = default, int capacity = 0) where T : struct, ISceneCast
    {
        // Index the rays, not the colliders. This keeps memory proportional to
        // the batch and preserves scene/component order even for exact ties.
        var rays = ArrayPool<BatchRay>.Shared.Rent(requests.Length);
        // Each leaf of a split has at least two rays, so even a full
        // binary tree fits in one node per request.
        var nodes = ArrayPool<RayNode>.Shared.Rent(requests.Length);
        // Indexed by original request slot, independent of tree partitioning.
        var boxes = T.Kind == SceneCastKind.Box ? ArrayPool<QueryBox>.Shared.Rent(requests.Length) : null;
        try
        {
            int count = 0, finiteCount = 0;
            float reach = 0, shortest = float.PositiveInfinity;
            Vector3 anchor = default, axis = default;
            float spreadSquared = 0, lateral = 0;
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
                    var box = boxes![i] = new QueryBox(q.HalfExtents, q.Orientation);
                    area = area.ExpandedForBox(box);
                }
                // Keep the bounded prefix contiguous so one infinite request
                // cannot disable distance rejection for the rest of the batch.
                // BoxCast uses only the existing projected box test.
                float distance = q.MaxDistance + q.Radius;
                int index = count++;
                if (T.Kind != SceneCastKind.Box && distance <= 1e16f && q.Origin.LengthSquared() <= 1e32f)
                {
                    if (finiteCount == 0)
                    {
                        anchor = q.Origin;
                        // Axis-aligned rays already have tight bounds.
                        var d = Vector3.Abs(dir);
                        if (MathF.Max(d.X, MathF.Max(d.Y, d.Z)) < .9999f) axis = dir;
                    }
                    else spreadSquared = MathF.Max(spreadSquared, Vector3.DistanceSquared(anchor, q.Origin));
                    if (axis != default)
                    {
                        // Distance to the reference line grows by at most
                        // |axis x direction| * travel. Include the projected
                        // sweep and room for rounding over a long segment.
                        float drift = (Vector3.Cross(axis, dir).Length() + .0001f) * q.MaxDistance;
                        lateral = MathF.Max(lateral, drift + 1.733f * q.Radius);
                    }
                    reach = MathF.Max(reach, distance);
                    shortest = MathF.Min(shortest, distance);
                    if (finiteCount != index) rays[index] = rays[finiteCount];
                    index = finiteCount++;
                }
                rays[index] = new(i, dir, q.MaxDistance, area, Reach: distance);
            }
            if (count == 0) return 0;
            // Separate outliers without sorting the common uniform case.
            // Each group owns a contiguous tree with at most one node per ray.
            bool split = reach > MathF.Max(.001f, shortest) * 2;
            if (split) rays.AsSpan(0, finiteCount).Sort(static (a,b) => a.Reach.CompareTo(b.Reach));
            int end = 0, finiteEnd = 0, layers = 0, triggers = 0;
            var bounds = rays[0].Area;
            for (int start = 0; start < count;)
            {
                int limit = start < finiteCount ? finiteCount : count;
                float groupReach = start < finiteCount ? reach : float.PositiveInfinity;
                if (split && start < finiteCount)
                {
                    float max = MathF.Max(.001f, rays[start].Reach) * 2;
                    limit = start + 1;
                    while (limit < finiteCount && rays[limit].Reach <= max) limit++;
                    groupReach = rays[limit-1].Reach;
                }
                int root = end;
                end = BuildRayTree(rays, nodes, requests, root, start, limit);
                // This is a node offset. The bounded prefix can contain
                // multiple trees, with fewer nodes than input requests.
                if (limit == finiteCount) finiteEnd = end;
                nodes[root] = nodes[root] with { Reach = groupReach };
                layers |= nodes[root].Layers;
                triggers |= nodes[root].TriggerLayers;
                bounds = bounds.Union(nodes[root].Area);
                start = limit;
            }
            float spread = MathF.Sqrt(spreadSquared);
            // Only the bounded rays contributed to axis, spread and lateral.
            float width = axis != default && lateral + spread < reach
                ? (spread + lateral) * 1.001f + .001f : 0;
            // The unbounded tail has its own origins, direction and sweep
            // radii. Even a single infinite query can dominate a mixed batch.
            var infinite = finiteCount < count && count > 1 && T.Kind != SceneCastKind.Box
                ? ParallelBounds(rays.AsSpan(finiteCount, count - finiteCount), requests) : default;
            var batch = new CastBounds(bounds, finiteEnd, new(anchor, spread, axis, width), infinite);
            foreach (var obj in scene.Objects)
            {
                if (!MatchesQueryFilter(obj, layers)) continue;
                int layer = 1 << obj.Layer;
                foreach (var component in obj.Components)
                {
                    if (component is not ColliderComponent { Enabled: true } col ||
                        (col.Trigger && (layer & triggers) == 0)) continue;
                    TestCollider(obj, col, layer, nodes.AsSpan(0, end), rays, requests, hits, boxes, all, capacity, in batch);
                }
            }
            if (!all.IsEmpty) return 0;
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
            if (boxes != null) ArrayPool<QueryBox>.Shared.Return(boxes);
        }
    }

    static int BuildRayTree<T>(BatchRay[] items, RayNode[] tree, ReadOnlySpan<T> requests,
        int nodeIndex, int start, int limit) where T : struct, ISceneQuery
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

    // Infinite rays have no endpoint error bound. Only exactly parallel
    // normalized directions (including reversals) allow a constant width.
    // A single exceptional input leaves the entire group on its old path.
    static CastLine ParallelBounds<T>(ReadOnlySpan<BatchRay> rays,
        ReadOnlySpan<T> requests) where T : struct, ISceneCast
    {
        var anchor = requests[rays[0].Index].Origin;
        var axis = rays[0].Direction;
        if (MathF.Abs(axis.LengthSquared() - 1f) > 1e-5f) return default;
        float spreadSquared = 0, radius = 0;
        foreach (ref readonly var ray in rays)
        {
            ref readonly var q = ref requests[ray.Index];
            if (!float.IsPositiveInfinity(q.MaxDistance) || !(q.Origin.LengthSquared() <= 1e24f) ||
                !(q.Radius <= 1e12f) || (ray.Direction != axis && ray.Direction != -axis)) return default;
            spreadSquared = MathF.Max(spreadSquared, Vector3.DistanceSquared(anchor, q.Origin));
            radius = MathF.Max(radius, q.Radius);
        }
        float spread = MathF.Sqrt(spreadSquared);
        return new(anchor, spread, axis, spread * 1.001f + 2f * radius + .001f);
    }

    readonly record struct CastBounds(RayArea Area, int FiniteEnd, CastLine Finite, CastLine Infinite);

    readonly record struct CastLine(Vector3 Anchor, float Spread, Vector3 Axis, float Width)
    {
        // Use the infinite line, not a fitted hit point. A sphere of twice
        // the padded half-extent covers all corners of the target cube.
        public bool OutsideLine(Vector3 center, float extent)
        {
            float limit = Width + 2f * extent;
            return Vector3.Cross(Axis, center - Anchor).LengthSquared() > limit * limit;
        }

        // Every origin is within Spread of Anchor. Retain at least D/4
        // beyond the shape for cancellation in squared distances, where
        // D bounds the distance from any origin to this target. In
        // particular, never reject on an exact tangent or a tight AABB.
        public bool OutsideParallel(Vector3 center, float radius) =>
            center.LengthSquared() + radius * radius <= 1e24f &&
            OutsideLine(center, 4f * radius + .125f * (Vector3.Distance(center, Anchor) + Spread));
    }

    static void TestCollider<T>(GameObject obj, ColliderComponent col, int layer, ReadOnlySpan<RayNode> nodes,
        Span<BatchRay> rays, ReadOnlySpan<T> requests, Span<PhysicsHit> hits, ReadOnlySpan<QueryBox> boxes,
        Span<RayHits> all, int capacity, in CastBounds batch)
        where T : struct, ISceneCast
    {
        // Scene SphereCast expands the local box for *all* non-spherical
        // shapes, even at radius zero. Raycast uses actual mesh/curve tests.
        bool simple = T.Kind != SceneCastKind.Ray || col.Shape is CollisionShape.Box or CollisionShape.Sphere;
        bool axial = !simple && col.Shape is CollisionShape.Capsule or CollisionShape.Cylinder;
        BepuPhysics.RigidPose pose = default;
        BepuPhysics.Collidables.Capsule capsule = default;
        BepuPhysics.Collidables.Cylinder cylinder = default;
        bool sphere = false;
        Vector3 center = default, half = default;
        Quaternion rotation = default;
        var area = RayArea.All;
        // Mesh bounds need not match Size. Leave mesh queries unchanged.
        if (simple || axial) ExtractColliderTransform(obj, col, out center, out half, out rotation, out sphere);
        // Match RayHitShape even when the scaled parent matrix is sheared.
        if (axial)
        {
            pose = new(center, obj.WorldRotation);
            if (col.Shape == CollisionShape.Cylinder) cylinder = RayCylinder(half);
            else capsule = RayCapsule(half);
        }
        bool bounded = T.Kind == SceneCastKind.Box || (simple && !sphere);
        float baseExtent = 0, clearance = 0;
        int firstNode = 0, nextGroup = -1;
        if (bounded)
        {
            area = RayArea.ForBox(center, half, rotation);
            // Boxes use the same test for every group. Reject once, even
            // when the request set contains infinite and finite distances.
            if (!batch.Area.Overlaps(area)) return;
            if ((batch.Finite.Width > 0 || batch.Infinite.Width > 0) &&
                center.LengthSquared() + half.LengthSquared() <= 1e32f &&
                MathF.Abs(rotation.LengthSquared() - 1f) <= 1e-5f)
            {
                float radius = half.Length();
                if (batch.Finite.Width > 0 && batch.Finite.OutsideLine(center, radius)) firstNode = batch.FiniteEnd;
                if (batch.Infinite.Width > 0 && batch.Infinite.OutsideParallel(center, radius))
                    nodes = nodes[..batch.FiniteEnd];
            }
        }
        else if (sphere || axial)
        {
            float radius = !axial ? half.X : col.Shape == CollisionShape.Cylinder
                ? cylinder.HalfLength + cylinder.Radius : capsule.HalfLength + capsule.Radius;
            // Only discard the infinite suffix. Its roots share no reach
            // limit with the finite prefix. Keep rotated Bepu primitives and
            // near-parallel cylinder caps (which may divide by a subnormal).
            if (batch.Infinite.Width > 0 &&
                (sphere || (pose.Orientation == Quaternion.Identity &&
                    (col.Shape == CollisionShape.Capsule || batch.Infinite.Axis.Y == 0f ||
                    MathF.Abs(batch.Infinite.Axis.Y) >= 1e-4f))) &&
                batch.Infinite.OutsideParallel(center, radius))
            {
                if (batch.FiniteEnd == 0) return;
                nodes = nodes[..batch.FiniteEnd];
            }
            // Do not cull at a tight sphere AABB. Cancellation in b²-c can
            // make a grazing ray hit outside it. Every node contains its ray
            // origins. If the origin-center distance D exceeds 3*(r+travel),
            // c >= 8D²/9 and |b| <= D for a unit direction. Even allowing
            // 0.1% rounding error, a real forward root is > 0.59D, beyond
            // travel. Bound magnitudes above to exclude overflow and add
            // an absolute floor so this argument never relies on subnormals.
            // For Bepu axial primitives use half length plus radius, including
            // the minimum capsule shaft, and leave another full radius/step
            // for local-space rotation, ray-origin shifting and end-cap tests.
            if (batch.FiniteEnd != 0 && center.LengthSquared() + radius * radius <= 1e32f &&
                (!axial || MathF.Abs(pose.Orientation.LengthSquared() - 1f) <= 1e-5f))
            {
                float factor = axial ? 4f : 3f;
                nextGroup = nodes[0].Next;
                var extent = new Vector3(factor * (nodes[0].Reach + radius) + .001f);
                area = new(center - extent, center + extent);
                bounded = true;
                if (nextGroup == nodes.Length && !batch.Area.Overlaps(area)) return;
                // The ray bounds already contain the entire segment. A long
                // segment should not expand a small target by its full length
                // on both transverse axes. D is bounded, by the triangle
                // inequality, by the center-anchor distance plus start spread.
                // Allow D/8 for grazing roots (the discriminant loses precision
                // on the scale of sqrt(unit roundoff)*D), in addition to the
                // original several radii. Retain the tighter travel cap on
                // short rays and never apply this test to exceptional inputs.
                baseExtent = factor * radius + .001f;
                clearance = (Vector3.Distance(center, batch.Finite.Anchor) + batch.Finite.Spread) * .125f;
                if (clearance < factor * nodes[0].Reach)
                {
                    extent = new Vector3(baseExtent + clearance);
                    area = new(center - extent, center + extent);
                    if (batch.FiniteEnd == nodes.Length && !batch.Area.Overlaps(area)) return;
                }
                if (batch.Finite.Width > 0 && batch.Finite.OutsideLine(center, baseExtent + clearance))
                {
                    // Infinite and exceptional rays still need the original
                    // curve test. Do not pass a finite group's area to them.
                    firstNode = batch.FiniteEnd;
                    bounded = false;
                    nextGroup = -1;
                }
            }
        }
        for (int n = firstNode; n < nodes.Length;)
        {
            if (n == nextGroup)
            {
                nextGroup = nodes[n].Next;
                float reach = nodes[n].Reach;
                bounded = float.IsFinite(reach);
                if (bounded)
                {
                    var extent = new Vector3(baseExtent + MathF.Min(clearance, (axial ? 4f : 3f) * reach));
                    area = new(center - extent, center + extent);
                }
            }
            ref readonly var node = ref nodes[n++];
            if (!node.Accepts(layer, col.Trigger) || (bounded && !node.Area.Overlaps(area)))
            {
                n = node.Next;
                continue;
            }
            for (int i = node.Start; i < node.End; i++)
            {
                ref var ray = ref rays[i];
                ref readonly var q = ref requests[ray.Index];
                if ((q.LayerMask & layer) == 0 || (!q.HitTriggers && col.Trigger) ||
                    (bounded && !ray.Area.Overlaps(area)) || InIgnoredHierarchy(obj, q.Ignore)) continue;
                bool hit;
                float t;
                Vector3 normal;
                if (T.Kind == SceneCastKind.Box)
                    hit = boxes[ray.Index].Intersects(q.Origin, ray.Direction, center, half, rotation, sphere, out t, out normal);
                else if (simple)
                    hit = RayHitCollider(q.Origin, ray.Direction, center, half, rotation, sphere, q.Radius, out t, out normal);
                else if (axial)
                    hit = col.Shape == CollisionShape.Cylinder
                        ? cylinder.RayTest(pose, q.Origin, ray.Direction, out t, out normal)
                        : capsule.RayTest(pose, q.Origin, ray.Direction, out t, out normal);
                else
                    hit = RayHitShape(obj, col, q.Origin, ray.Direction, out t, out normal);
                if (!hit || t > ray.Best) continue;
                var point = q.Origin + ray.Direction * t;
                if (T.Kind == SceneCastKind.Sphere) point -= normal * q.Radius;
                var contact = new PhysicsHit(obj, col, null, point, normal, t, PhysicsBodyHandle.Invalid);
                if (!all.IsEmpty)
                {
                    // Keep the original distance limit so later hits are included.
                    all[ray.Index].Append(hits.Slice(ray.Index * capacity, capacity), contact);
                    continue;
                }
                if (float.IsNaN(t)) ray.Retry = true;
                ray.Best = t;
                hits[ray.Index] = contact;
            }
        }
    }

    readonly record struct RayNode(RayArea Area, int Layers, int TriggerLayers, int Start, int End, int Next, float Reach = 0)
    {
        public bool Accepts(int layer, bool trigger) => (layer & (trigger ? TriggerLayers : Layers)) != 0;
    }
    record struct BatchRay(int Index, Vector3 Direction, float Best, RayArea Area, bool Retry = false, float Reach = 0);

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
        public RayArea ExpandedForBox(in QueryBox box)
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
