using System.Buffers;
using System.Numerics;
using CuiGuang.Core.PhysicsEngine;

namespace CuiGuang.Core;

public sealed partial class Physics
{
    /// <summary>Uses the active play session. Outside play all ranges are empty.</summary>
    public static int OverlapBoxBatch(ReadOnlySpan<OverlapBoxRequest> requests, Span<PhysicsHit> hits,
        int maxHitsPerQuery, Span<OverlapRange> ranges) =>
        CollectOverlapBatch(PlaySession.Current?.Scene, requests, hits, maxHitsPerQuery, ranges);

    /// <summary>
    /// Reserves maxHitsPerQuery consecutive output slots per request. Each range
    /// reports the offset, number written in scene order, and untruncated count.
    /// Pass zero capacity for counts only. Returns the total number written.
    /// Unused hit slots and ranges beyond the last request are untouched.
    /// </summary>
    public static int OverlapBoxBatch(Scene scene, ReadOnlySpan<OverlapBoxRequest> requests, Span<PhysicsHit> hits,
        int maxHitsPerQuery, Span<OverlapRange> ranges)
    {
        ArgumentNullException.ThrowIfNull(scene);
        return CollectOverlapBatch(scene, requests, hits, maxHitsPerQuery, ranges);
    }

    /// <summary>Uses the active play session. Outside play all ranges are empty.</summary>
    public static int OverlapSphereBatch(ReadOnlySpan<OverlapSphereRequest> requests, Span<PhysicsHit> hits,
        int maxHitsPerQuery, Span<OverlapRange> ranges) =>
        CollectOverlapBatch(PlaySession.Current?.Scene, requests, hits, maxHitsPerQuery, ranges);

    /// <summary>
    /// Writes sphere overlaps in scene order into fixed-size output segments.
    /// Returns the total written. Each range includes the full match count
    /// even if maxHitsPerQuery is zero. Unused output slots are untouched.
    /// </summary>
    public static int OverlapSphereBatch(Scene scene, ReadOnlySpan<OverlapSphereRequest> requests, Span<PhysicsHit> hits,
        int maxHitsPerQuery, Span<OverlapRange> ranges)
    {
        ArgumentNullException.ThrowIfNull(scene);
        return CollectOverlapBatch(scene, requests, hits, maxHitsPerQuery, ranges);
    }

    static int CollectOverlapBatch<T>(Scene? scene, ReadOnlySpan<T> requests, Span<PhysicsHit> hits,
        int capacity, Span<OverlapRange> ranges) where T : struct, ISceneOverlap
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity, "maxHitsPerQuery");
        if (ranges.Length < requests.Length)
            throw new ArgumentException("Each query needs an output range.", nameof(ranges));
        if (capacity != 0 && requests.Length > hits.Length / capacity)
            throw new ArgumentException("Each query needs maxHitsPerQuery output slots.", nameof(hits));

        int written = 0;
        if (requests.Length <= 1 || scene == null || scene.Objects.Count == 0 ||
            (scene.Objects.Count == 1 && scene.Objects[0].Components.Count <= 1))
        {
            for (int i = 0; i < requests.Length; i++)
            {
                int start = i * capacity;
                int total = scene == null ? 0 : CollectOverlaps(scene, requests[i], hits.Slice(start, capacity), countAll: true);
                int stored = Math.Min(total, capacity);
                ranges[i] = new(start, stored, total);
                written += stored;
            }
            return written;
        }

        // Reuse the cast tree with a stationary center. Only numeric values
        // enter the pool. Output slots stay in original scene/component order.
        var items = ArrayPool<BatchRay>.Shared.Rent(requests.Length);
        var nodes = ArrayPool<RayNode>.Shared.Rent(requests.Length);
        var boxes = T.IsSphere ? null : ArrayPool<QueryBox>.Shared.Rent(requests.Length);
        try
        {
            int count = 0;
            for (int i = 0; i < requests.Length; i++)
            {
                ranges[i] = new(i * capacity, 0, 0);
                ref readonly var query = ref requests[i];
                if (query.LayerMask == 0) continue;
                RayArea bounds;
                if (T.IsSphere)
                {
                    if (!(query.Radius >= 0f)) continue;
                    bounds = RayArea.ForBox(query.Center, new Vector3(query.Radius), Quaternion.Identity);
                }
                else
                {
                    var box = boxes![i] = new(query.HalfExtents, query.Orientation);
                    // The SAT face tests bound the projection on each target
                    // axis by the query half-diagonal plus their small epsilon.
                    bounds = RayArea.ForRay(query.Center, default, 0).ExpandedForBox(box);
                }
                items[count++] = new(i, default, 0, bounds);
            }
            if (count == 0) return 0;
            int end = BuildRayTree(items, nodes, requests, 0, 0, count);
            foreach (var obj in scene.Objects)
            {
                if (!MatchesQueryFilter(obj, nodes[0].Layers)) continue;
                int layer = 1 << obj.Layer;
                foreach (var component in obj.Components)
                {
                    if (component is not ColliderComponent { Enabled: true } col || !nodes[0].Accepts(layer, col.Trigger)) continue;
                    ExtractColliderTransform(obj, col, out var center, out var half, out var rotation, out bool sphere);
                    var area = RayArea.ForBox(center, half, rotation);
                    for (int n = 0; n < end;)
                    {
                        ref readonly var node = ref nodes[n++];
                        if (!node.Accepts(layer, col.Trigger) || !node.Area.Overlaps(area))
                        {
                            n = node.Next;
                            continue;
                        }
                        for (int j = node.Start; j < node.End; j++)
                        {
                            ref readonly var item = ref items[j];
                            int index = item.Index;
                            ref readonly var query = ref requests[index];
                            if ((query.LayerMask & layer) == 0 || (!query.HitTriggers && col.Trigger) ||
                                !item.Area.Overlaps(area) || InIgnoredHierarchy(obj, query.Ignore)) continue;
                            ref var range = ref ranges[index];
                            int stored = range.Count;
                            PhysicsHit hit;
                            if (T.IsSphere)
                            {
                                if (!SphereOverlap(obj, col, query.Center, query.Radius, center, half, rotation, sphere,
                                    stored < capacity, out hit)) continue;
                            }
                            else
                            {
                                if (!boxes![index].Overlaps(query.Center, center, half, rotation, sphere)) continue;
                                hit = stored < capacity ? BoxOverlapHit(obj, col, query.Center, center) : default;
                            }
                            if (stored < capacity)
                            {
                                hits[range.Start + stored++] = hit;
                                written++;
                            }
                            range = new(range.Start, stored, range.TotalCount + 1);
                        }
                    }
                }
            }
            return written;
        }
        finally
        {
            ArrayPool<BatchRay>.Shared.Return(items);
            ArrayPool<RayNode>.Shared.Return(nodes);
            if (boxes != null) ArrayPool<QueryBox>.Shared.Return(boxes);
        }
    }
}
