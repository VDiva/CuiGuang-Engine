using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using CuiGuang.Core.PhysicsEngine;

namespace CuiGuang.Core;

public sealed partial class Physics
{
    /// <summary>Writes the nearest hits in RaycastAll order. Unused slots are untouched.</summary>
    [OverloadResolutionPriority(-1)]
    public static int RaycastAll(Vector3 origin, Vector3 direction, Span<PhysicsHit> hits,
        float maxDistance = float.PositiveInfinity, int layerMask = -1, bool hitTriggers = true) =>
        PlaySession.Current?.Scene is { } scene
            ? RaycastAll(scene, origin, direction, hits, maxDistance, layerMask, hitTriggers) : 0;

    /// <summary>
    /// Returns the number written. A short buffer receives the same prefix as
    /// the array overload, including the order of hits with equal distances.
    /// </summary>
    [OverloadResolutionPriority(-1)]
    public static int RaycastAll(Scene scene, Vector3 origin, Vector3 direction, Span<PhysicsHit> hits,
        float maxDistance = float.PositiveInfinity, int layerMask = -1, bool hitTriggers = true) =>
        hits.IsEmpty ? 0 : Math.Min(hits.Length, CollectRayHits(scene,
            new(origin, direction, maxDistance, layerMask, hitTriggers), hits));

    /// <summary>Uses the active play session. Outside play all ranges are empty.</summary>
    public static int RaycastAllBatch(ReadOnlySpan<RaycastRequest> requests, Span<PhysicsHit> hits,
        int maxHitsPerQuery, Span<OverlapRange> ranges) =>
        CollectAllRaycasts(PlaySession.Current?.Scene, requests, hits, maxHitsPerQuery, ranges);

    /// <summary>
    /// Writes up to maxHitsPerQuery nearest hits per ray in RaycastAll order.
    /// Each range reports Start, Count and TotalCount. Zero capacity counts
    /// all matches without writing hits. Returns the total number written.
    /// </summary>
    public static int RaycastAllBatch(Scene scene, ReadOnlySpan<RaycastRequest> requests, Span<PhysicsHit> hits,
        int maxHitsPerQuery, Span<OverlapRange> ranges)
    {
        ArgumentNullException.ThrowIfNull(scene);
        return CollectAllRaycasts(scene, requests, hits, maxHitsPerQuery, ranges);
    }

    static int CollectAllRaycasts(Scene? scene, ReadOnlySpan<RaycastRequest> requests, Span<PhysicsHit> hits,
        int capacity, Span<OverlapRange> ranges)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity, "maxHitsPerQuery");
        if (ranges.Length < requests.Length)
            throw new ArgumentException("Each ray needs an output range.", nameof(ranges));
        if (capacity != 0 && requests.Length > hits.Length / capacity)
            throw new ArgumentException("Each ray needs maxHitsPerQuery output slots.", nameof(hits));

        int written = 0;
        bool indexed = scene != null && requests.Length > 1 && scene.Objects.Count > 0 &&
            (scene.Objects.Count > 1 || scene.Objects[0].Components.Count > 1);
        var pool = indexed ? ArrayPool<RayHits>.Shared.Rent(requests.Length) : null;
        var all = pool == null ? default : pool.AsSpan(0, requests.Length);
        try
        {
            if (indexed)
            {
                all.Clear();
                TraverseCasts(scene!, requests, hits, all, capacity);
            }
            for (int i = 0; i < requests.Length; i++)
            {
                int start = i * capacity;
                var output = hits.Slice(start, capacity);
                int total = indexed ? all[i].Finish(output) :
                    scene == null ? 0 : CollectRayHits(scene, requests[i], output);
                int stored = Math.Min(capacity, total);
                ranges[i] = new(start, stored, total);
                written += stored;
            }
            return written;
        }
        finally
        {
            if (pool != null)
            {
                foreach (ref var result in all) result.Release();
                ArrayPool<RayHits>.Shared.Return(pool);
            }
        }
    }

    static int CollectRayHits(Scene scene, in RaycastRequest q, Span<PhysicsHit> output)
    {
        float length = q.Direction.Length();
        if (!float.IsFinite(length) || length <= 1e-9f || !(q.MaxDistance >= 0f) || q.LayerMask == 0) return 0;
        var dir = q.Direction / length;
        RayHits hits = default;
        try
        {
            foreach (var obj in scene.Objects)
            {
                if (!MatchesQueryFilter(obj, q.LayerMask) || InIgnoredHierarchy(obj, q.Ignore)) continue;
                foreach (var c in obj.Components)
                {
                    if (c is not ColliderComponent { Enabled: true } col || (!q.HitTriggers && col.Trigger)) continue;
                    if (!RayHitShape(obj, col, q.Origin, dir, out float t, out var normal) || t > q.MaxDistance)
                        continue;
                    hits.Append(output, new(obj, col, null, q.Origin + dir * t, normal, t, PhysicsBodyHandle.Invalid));
                }
            }
            return hits.Finish(output);
        }
        finally { hits.Release(); }
    }

    // List.Sort is not stable. In particular, sorting only the nearest k hits
    // can give different ties from sorting the full list and then taking k.
    // Use caller storage until it fills, then spill only overflowing rays.
    struct RayHits
    {
        PhysicsHit[]? overflow;
        int count;

        public void Append(Span<PhysicsHit> output, in PhysicsHit hit)
        {
            if (output.IsEmpty) { count++; return; }
            if (count < output.Length) { output[count++] = hit; return; }
            if (overflow == null || count == overflow.Length)
            {
                var expanded = ArrayPool<PhysicsHit>.Shared.Rent(checked(count + 1));
                if (overflow == null) output.CopyTo(expanded);
                else
                {
                    overflow.AsSpan().CopyTo(expanded);
                    ArrayPool<PhysicsHit>.Shared.Return(overflow, clearArray: true);
                }
                overflow = expanded;
            }
            overflow[count++] = hit;
        }

        public readonly int Finish(Span<PhysicsHit> output)
        {
            if (count > 1 && !output.IsEmpty)
            {
                var all = overflow == null ? output[..count] : overflow.AsSpan(0, count);
                all.Sort(static (a, b) => a.Distance.CompareTo(b.Distance));
                if (overflow != null) all[..output.Length].CopyTo(output);
            }
            return count;
        }

        public void Release()
        {
            if (overflow != null) ArrayPool<PhysicsHit>.Shared.Return(overflow, clearArray: true);
            this = default;
        }
    }
}
