using System.Numerics;
using System.Runtime.CompilerServices;
using CuiGuang.Core.PhysicsEngine;

namespace CuiGuang.Core;

public sealed partial class Physics
{
    static bool MatchesQueryFilter(GameObject obj, int layerMask) =>
        obj.Components.Count != 0 &&
        obj.ActiveInHierarchy &&
        (layerMask & (1 << obj.Layer)) != 0;

    static void ExtractColliderTransform(GameObject owner, ColliderComponent col,
        out Vector3 center, out Vector3 half, out Quaternion rotation, out bool isSphere)
    {
        var w = owner.World;
        center = Vector3.Transform(col.Center, w);
        var s = Vector3.Max(Vector3.Abs(col.Size) * 0.5f, new Vector3(0.0001f));
        isSphere = col.Shape == CollisionShape.Sphere;
        // A translated unit basis needs neither three vector lengths nor
        // reconstruction and normalization of a rotation quaternion.
        w.Translation = default;
        if (w.IsIdentity)
        {
            half = isSphere ? new Vector3(MathF.Max(s.X, MathF.Max(s.Y, s.Z))) : s;
            rotation = Quaternion.Identity;
            return;
        }
        var x = new Vector3(w.M11, w.M12, w.M13);
        var y = new Vector3(w.M21, w.M22, w.M23);
        var z = new Vector3(w.M31, w.M32, w.M33);
        float lx = x.Length(), ly = y.Length(), lz = z.Length();
        if (isSphere)
        {
            float r = MathF.Max(lx * s.X, MathF.Max(ly * s.Y, lz * s.Z));
            half = new Vector3(r);
            rotation = Quaternion.Identity;
        }
        else
        {
            half = new Vector3(MathF.Max(0.0001f, lx * s.X), MathF.Max(0.0001f, ly * s.Y), MathF.Max(0.0001f, lz * s.Z));
            if (lx > 1e-6f && ly > 1e-6f && lz > 1e-6f)
            {
                var rotMat = new Matrix4x4(
                    x.X / lx, x.Y / lx, x.Z / lx, 0,
                    y.X / ly, y.Y / ly, y.Z / ly, 0,
                    z.X / lz, z.Y / lz, z.Z / lz, 0,
                    0, 0, 0, 1);
                rotation = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(rotMat));
            }
            else
            {
                rotation = Quaternion.Identity;
            }
        }
    }

    static bool RayHitCollider(Vector3 origin, Vector3 dir, Vector3 center, Vector3 half, Quaternion rot, bool isSphere,
        float expandRadius, out float distance, out Vector3 normal)
    {
        normal = default;
        distance = 0f;
        if (isSphere)
        {
            float r = half.X + expandRadius;
            var p = origin - center;
            float b = Vector3.Dot(p, dir);
            float c = p.LengthSquared() - r * r;
            if (c <= 0f)
            {
                distance = 0f;
                normal = p.LengthSquared() > 1e-10f ? Vector3.Normalize(p) : -dir;
                return true;
            }
            float det = b * b - c;
            if (b >= 0f || det < 0f) return false;
            distance = -b - MathF.Sqrt(det);
            if (distance < 0f) return false;
            normal = Vector3.Normalize(p + dir * distance);
            return true;
        }

        // Transform ray into OBB local space for exact rotated-box intersection.
        var lp = origin - center;
        var ld = dir;
        if (rot != Quaternion.Identity)
        {
            var invRot = Quaternion.Conjugate(rot);
            lp = Vector3.Transform(lp, invRot);
            ld = Vector3.Transform(ld, invRot);
        }
        var ext = half + new Vector3(expandRadius);

        float near = float.NegativeInfinity, far = float.PositiveInfinity;
        int hitAxis = 0;
        for (int i = 0; i < 3; i++)
        {
            if (MathF.Abs(ld[i]) < 1e-9f)
            {
                if (MathF.Abs(lp[i]) > ext[i]) return false;
                continue;
            }
            float t0 = (-ext[i] - lp[i]) / ld[i];
            float t1 = (ext[i] - lp[i]) / ld[i];
            if (t1 < t0) (t0, t1) = (t1, t0);
            if (t0 > near) { near = t0; hitAxis = i; }
            far = MathF.Min(far, t1);
            if (far < near) return false;
        }
        if (far < 0f) return false;
        if (near < 0f)
        {
            distance = 0f;
            normal = -dir;
            return true;
        }
        Vector3 localNormal = default;
        localNormal[hitAxis] = ld[hitAxis] > 0f ? -1f : 1f;
        normal = Vector3.Normalize(Vector3.Transform(localNormal, rot));
        distance = near;
        return true;
    }

    public static bool Raycast(Vector3 origin, Vector3 direction, out PhysicsHit hit,
        float maxDistance = float.PositiveInfinity, int layerMask = -1, bool hitTriggers = true)
    {
        if (PlaySession.Current?.Scene is not { } scene) { hit = default; return false; }
        return Raycast(scene, origin, direction, out hit, maxDistance, layerMask, hitTriggers);
    }

    public static bool Raycast(Scene scene, Vector3 origin, Vector3 direction, out PhysicsHit hit,
        float maxDistance = float.PositiveInfinity, int layerMask = -1, bool hitTriggers = true) =>
        RaycastIgnoring(scene, origin, direction, out hit, maxDistance, layerMask, hitTriggers, null);

    internal static bool RaycastIgnoring(Scene scene, Vector3 origin, Vector3 direction, out PhysicsHit hit,
        float maxDistance, int layerMask, bool hitTriggers, GameObject? ignore)
    {
        hit = default;
        float len = direction.Length();
        if (!float.IsFinite(len) || len <= 1e-9f || !(maxDistance >= 0f)) return false;
        var dir = direction / len;
        float best = maxDistance;
        bool found = false;

        foreach (var obj in scene.Objects)
        {
            if (!MatchesQueryFilter(obj, layerMask) || InIgnoredHierarchy(obj,ignore)) continue;
            foreach (var c in obj.Components)
            {
                if (c is not ColliderComponent { Enabled: true } col || (!hitTriggers && col.Trigger)) continue;
                if (!RayHitShape(obj, col, origin, dir, out float t, out var n) || t > best)
                    continue;
                best = t;
                found = true;
                hit = new PhysicsHit(obj, col, null, origin + dir * t, n, t, PhysicsBodyHandle.Invalid);
            }
        }
        return found;
    }

    public static PhysicsHit[] RaycastAll(Vector3 origin, Vector3 direction,
        float maxDistance = float.PositiveInfinity, int layerMask = -1, bool hitTriggers = true) =>
        PlaySession.Current?.Scene is { } scene
            ? RaycastAll(scene, origin, direction, maxDistance, layerMask, hitTriggers)
            : [];

    public static PhysicsHit[] RaycastAll(Scene scene, Vector3 origin, Vector3 direction,
        float maxDistance = float.PositiveInfinity, int layerMask = -1, bool hitTriggers = true)
    {
        float len = direction.Length();
        if (!float.IsFinite(len) || len <= 1e-9f || !(maxDistance >= 0f)) return [];
        var dir = direction / len;
        var hits = new List<PhysicsHit>();

        foreach (var obj in scene.Objects)
        {
            if (!MatchesQueryFilter(obj, layerMask)) continue;
            foreach (var c in obj.Components)
            {
                if (c is not ColliderComponent { Enabled: true } col || (!hitTriggers && col.Trigger)) continue;
                if (!RayHitShape(obj, col, origin, dir, out float t, out var n) || t > maxDistance)
                    continue;
                hits.Add(new PhysicsHit(obj, col, null, origin + dir * t, n, t, PhysicsBodyHandle.Invalid));
            }
        }
        hits.Sort((a, b) => a.Distance.CompareTo(b.Distance));
        return hits.ToArray();
    }

    internal static bool InIgnoredHierarchy(GameObject? obj, GameObject? ignore)
    {
        if (ignore == null) return false;
        for (var node = obj; node != null; node = node.Parent)
            if (node == ignore) return true;
        return false;
    }

    public static bool SphereCast(Vector3 origin, float radius, Vector3 direction, out PhysicsHit hit,
        float maxDistance = float.PositiveInfinity, int layerMask = -1, bool hitTriggers = true, GameObject? ignore = null)
    {
        if (PlaySession.Current?.Scene is not { } scene) { hit = default; return false; }
        return SphereCast(scene, origin, radius, direction, out hit, maxDistance, layerMask, hitTriggers, ignore);
    }

    public static bool SphereCast(Scene scene, Vector3 origin, float radius, Vector3 direction, out PhysicsHit hit,
        float maxDistance = float.PositiveInfinity, int layerMask = -1, bool hitTriggers = true, GameObject? ignore = null)
    {
        hit = default;
        float len = direction.Length();
        if (!float.IsFinite(len) || len <= 1e-9f || !(radius >= 0f) || !(maxDistance >= 0f)) return false;
        var dir = direction / len;
        float best = maxDistance;
        bool found = false;

        foreach (var obj in scene.Objects)
        {
            if (!MatchesQueryFilter(obj, layerMask) || InIgnoredHierarchy(obj, ignore)) continue;
            foreach (var c in obj.Components)
            {
                if (c is not ColliderComponent { Enabled: true } col || (!hitTriggers && col.Trigger)) continue;
                ExtractColliderTransform(obj, col, out var center, out var half, out var rot, out bool isSphere);
                if (!RayHitCollider(origin, dir, center, half, rot, isSphere, radius, out float t, out var n) || t > best)
                    continue;
                best = t;
                found = true;
                var contactPoint = origin + dir * t - n * radius;
                hit = new PhysicsHit(obj, col, null, contactPoint, n, t, PhysicsBodyHandle.Invalid);
            }
        }
        return found;
    }

    public static bool BoxCast(Vector3 center, Vector3 halfExtents, Quaternion orientation, Vector3 direction,
        out PhysicsHit hit, float maxDistance = float.PositiveInfinity, int layerMask = -1, bool hitTriggers = true)
    {
        if (PlaySession.Current?.Scene is not { } scene) { hit = default; return false; }
        return BoxCast(scene, center, halfExtents, orientation, direction, out hit, maxDistance, layerMask, hitTriggers);
    }

    public static bool BoxCast(Scene scene, Vector3 center, Vector3 halfExtents, Quaternion orientation, Vector3 direction,
        out PhysicsHit hit, float maxDistance = float.PositiveInfinity, int layerMask = -1, bool hitTriggers = true) =>
        BoxCastIgnoring(scene, center, halfExtents, orientation, direction, out hit, maxDistance, layerMask, hitTriggers, null);

    // Normalize once per request. The scalar and indexed paths use the same
    // projection for sweeps and the same shape tests for overlaps.
    readonly struct QueryBox(Vector3 halfExtents, Quaternion orientation)
    {
        public readonly Vector3 Half = Vector3.Max(Vector3.Abs(halfExtents), new Vector3(0.0001f));
        public readonly Quaternion Rotation = orientation.LengthSquared() > 1e-12f ? Quaternion.Normalize(orientation) : Quaternion.Identity;

        public bool Intersects(Vector3 center, Vector3 dir, Vector3 targetCenter, Vector3 targetHalf,
            Quaternion targetRot, bool isSphere, out float t, out Vector3 normal)
        {
            var invTarget = Quaternion.Conjugate(targetRot);
            var relRot = Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(invTarget * Rotation));
            var projected =
                new Vector3(MathF.Abs(relRot.M11), MathF.Abs(relRot.M12), MathF.Abs(relRot.M13)) * Half.X +
                new Vector3(MathF.Abs(relRot.M21), MathF.Abs(relRot.M22), MathF.Abs(relRot.M23)) * Half.Y +
                new Vector3(MathF.Abs(relRot.M31), MathF.Abs(relRot.M32), MathF.Abs(relRot.M33)) * Half.Z;
            var combined = isSphere ? new Vector3(targetHalf.X) + projected : targetHalf + projected;
            return RayHitCollider(center, dir, targetCenter, combined, targetRot, false, 0f, out t, out normal);
        }

        public bool Overlaps(Vector3 center, Vector3 targetCenter, Vector3 targetHalf, Quaternion targetRot, bool isSphere)
        {
            if (!isSphere)
                return BepuWorld.ObbIntersectsObb(center, Half, Rotation, targetCenter, targetHalf, targetRot);
            var local = Vector3.Transform(targetCenter - center, Quaternion.Conjugate(Rotation));
            var closest = Vector3.Clamp(local, -Half, Half);
            return (local - closest).LengthSquared() <= targetHalf.X * targetHalf.X;
        }
    }

    internal static bool BoxCastIgnoring(Scene scene, Vector3 center, Vector3 halfExtents, Quaternion orientation,
        Vector3 direction, out PhysicsHit hit, float maxDistance, int layerMask, bool hitTriggers, GameObject? ignore)
    {
        hit = default;
        float len = direction.Length();
        if (!float.IsFinite(len) || len <= 1e-9f || !(maxDistance >= 0f)) return false;
        var dir = direction / len;
        var query = new QueryBox(halfExtents, orientation);
        float best = maxDistance;
        bool found = false;

        foreach (var obj in scene.Objects)
        {
            if (!MatchesQueryFilter(obj, layerMask) || InIgnoredHierarchy(obj, ignore)) continue;
            foreach (var c in obj.Components)
            {
                if (c is not ColliderComponent { Enabled: true } col || (!hitTriggers && col.Trigger)) continue;
                ExtractColliderTransform(obj, col, out var targetCenter, out var targetHalf, out var targetRot, out bool isSphere);
                if (!query.Intersects(center, dir, targetCenter, targetHalf, targetRot, isSphere, out float t, out var n) || t > best)
                    continue;
                best = t;
                found = true;
                hit = new PhysicsHit(obj, col, null, center + dir * t, n, t, PhysicsBodyHandle.Invalid);
            }
        }
        return found;
    }

    public static PhysicsHit[] OverlapSphere(Vector3 position, float radius, int layerMask = -1, bool hitTriggers = true) =>
        PlaySession.Current?.Scene is { } scene
            ? OverlapSphere(scene, position, radius, layerMask, hitTriggers)
            : [];

    public static PhysicsHit[] OverlapSphere(Scene scene, Vector3 position, float radius, int layerMask = -1, bool hitTriggers = true)
    {
        var results = new List<PhysicsHit>();
        CollectOverlaps(scene, new OverlapSphereRequest(position, radius, layerMask, hitTriggers), default, results);
        return results.ToArray();
    }

    public static int OverlapSphere(Vector3 position, float radius, Span<PhysicsHit> hits, int layerMask = -1, bool hitTriggers = true) =>
        PlaySession.Current?.Scene is { } scene ? OverlapSphere(scene, position, radius, hits, layerMask, hitTriggers) : 0;

    /// <summary>Writes matches in scene order up to hits.Length. Unused slots are untouched.</summary>
    // Preserve calls that passed an untyped default for the existing layer mask.
    [OverloadResolutionPriority(-1)]
    public static int OverlapSphere(Scene scene, Vector3 position, float radius, Span<PhysicsHit> hits,
        int layerMask = -1, bool hitTriggers = true) =>
        hits.IsEmpty ? 0 : CollectOverlaps(scene, new OverlapSphereRequest(position, radius, layerMask, hitTriggers), hits);

    // Keep the original distance comparisons and inside-contact normals for
    // sphere and box targets. Count-only queries skip constructing the hit.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static bool SphereOverlap(GameObject obj, ColliderComponent col, Vector3 position, float radius,
        Vector3 center, Vector3 half, Quaternion rot, bool isSphere, bool store, out PhysicsHit hit)
    {
        hit = default;
        if (isSphere)
        {
            var delta = position - center;
            float d = delta.Length();
            if (d > radius + half.X) return false;
            if (store)
            {
                var n = d > 1e-6f ? delta / d : Vector3.UnitY;
                hit = new PhysicsHit(obj, col, null, center + n * MathF.Min(d, half.X), n, MathF.Max(0f, d - half.X), PhysicsBodyHandle.Invalid);
            }
        }
        else
        {
            var local = Vector3.Transform(position - center, Quaternion.Conjugate(rot));
            var closestLocal = Vector3.Clamp(local, -half, half);
            var diff = local - closestLocal;
            float d = diff.Length();
            if (d > radius) return false;
            if (store)
            {
                var n = d > 1e-6f ? Vector3.Transform(diff / d, rot) : Vector3.UnitY;
                hit = new PhysicsHit(obj, col, null, center + Vector3.Transform(closestLocal, rot), n, d, PhysicsBodyHandle.Invalid);
            }
        }
        return true;
    }

    public static PhysicsHit[] OverlapBox(Vector3 center, Vector3 halfExtents, Quaternion orientation,
        int layerMask = -1, bool hitTriggers = true) =>
        PlaySession.Current?.Scene is { } scene
            ? OverlapBox(scene, center, halfExtents, orientation, layerMask, hitTriggers)
            : [];

    public static PhysicsHit[] OverlapBox(Scene scene, Vector3 center, Vector3 halfExtents, Quaternion orientation,
        int layerMask = -1, bool hitTriggers = true)
    {
        var results = new List<PhysicsHit>();
        CollectOverlaps(scene, new OverlapBoxRequest(center, halfExtents, orientation, layerMask, hitTriggers), default, results);
        return results.ToArray();
    }

    /// <summary>Writes matches in scene order up to hits.Length. Returns the number written.</summary>
    public static int OverlapBox(Vector3 center, Vector3 halfExtents, Quaternion orientation, Span<PhysicsHit> hits,
        int layerMask = -1, bool hitTriggers = true) =>
        PlaySession.Current?.Scene is { } scene ? OverlapBox(scene, center, halfExtents, orientation, hits, layerMask, hitTriggers) : 0;

    /// <summary>Writes matches in scene order up to hits.Length. Unused slots are untouched.</summary>
    public static int OverlapBox(Scene scene, Vector3 center, Vector3 halfExtents, Quaternion orientation,
        Span<PhysicsHit> hits, int layerMask = -1, bool hitTriggers = true) =>
        hits.IsEmpty ? 0 : CollectOverlaps(scene, new OverlapBoxRequest(center, halfExtents, orientation, layerMask, hitTriggers), hits);

    static PhysicsHit BoxOverlapHit(GameObject obj, ColliderComponent col, Vector3 center, Vector3 targetCenter)
    {
        var delta = targetCenter - center;
        float d = delta.Length();
        var n = d > 1e-6f ? delta / d : Vector3.UnitY;
        return new PhysicsHit(obj, col, null, targetCenter, n, d, PhysicsBodyHandle.Invalid);
    }

    static int CollectOverlaps<T>(Scene scene, in T query, Span<PhysicsHit> hits,
        List<PhysicsHit>? results = null, bool countAll = false) where T : struct, ISceneOverlap
    {
        if (T.IsSphere && !(query.Radius >= 0f)) return 0;
        var box = T.IsSphere ? default : new QueryBox(query.HalfExtents, query.Orientation);
        int count = 0;
        foreach (var obj in scene.Objects)
        {
            if (!MatchesQueryFilter(obj, query.LayerMask) || InIgnoredHierarchy(obj, query.Ignore)) continue;
            foreach (var c in obj.Components)
            {
                if (c is not ColliderComponent { Enabled: true } col || (!query.HitTriggers && col.Trigger)) continue;
                ExtractColliderTransform(obj, col, out var targetCenter, out var targetHalf, out var targetRot, out bool isSphere);
                bool store = results != null || count < hits.Length;
                PhysicsHit hit;
                if (T.IsSphere)
                {
                    if (!SphereOverlap(obj, col, query.Center, query.Radius, targetCenter, targetHalf, targetRot, isSphere, store, out hit))
                        continue;
                }
                else
                {
                    if (!box.Overlaps(query.Center, targetCenter, targetHalf, targetRot, isSphere)) continue;
                    hit = store ? BoxOverlapHit(obj, col, query.Center, targetCenter) : default;
                }
                if (store)
                {
                    if (results != null) results.Add(hit);
                    else hits[count] = hit;
                }
                count++;
                if (!countAll && results == null && count == hits.Length) return count;
            }
        }
        return count;
    }

    /// <summary>Builds a standalone BepuPhysics 3D simulation populated from all active colliders in a scene.</summary>
    public static BepuWorld CreateBepuWorld(Scene scene, Vector3? gravity = null)
    {
        ArgumentNullException.ThrowIfNull(scene);
        var world = new BepuWorld(gravity ?? new Vector3(0, -9.81f, 0));
        foreach (var obj in scene.Objects)
        {
            if (!obj.ActiveInHierarchy) continue;
            if (PrimaryCollider(obj) is { } col) RegisterShapes(world, obj, col, MovableBody(obj));
        }
        return world;
    }
}
