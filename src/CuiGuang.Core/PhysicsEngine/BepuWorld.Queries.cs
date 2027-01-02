using System.Numerics;
using BepuPhysics;
using BepuPhysics.Collidables;
using BepuPhysics.Trees;
using BepuUtilities;

namespace CuiGuang.Core.PhysicsEngine;

public sealed partial class BepuWorld
{
    // Bepu stores a compound pose at its center of mass. Keep child poses
    // relative to that center, independently of mutable scene components.
    internal readonly record struct QueryShape(PhysicsShapeKind ShapeKind, Vector3 Size, float Radius,
        float Length, Vector3 Offset, Quaternion Rotation, ColliderComponent? Collider)
    {
        public static QueryShape Create(PhysicsBodyDesc shape, Vector3 offset, Quaternion rotation,
            Vector3 size, float radius, float length)
        {
            var kind = shape.Shape;
            if (kind is PhysicsShapeKind.ConvexHull or PhysicsShapeKind.StaticMesh)
            {
                // Use the bounds of each individual mesh for overlap tests.
                // The compound's broad-phase box includes gaps between parts.
                if (shape.MeshVertices is { Length: > 0 } points)
                {
                    Vector3 min = points[0], max = points[0];
                    foreach (var p in points) { min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
                    size = max - min;
                    offset += Vector3.Transform((min + max) * .5f, rotation);
                }
                kind = PhysicsShapeKind.Box;
            }
            return new(kind, size, radius, length, offset, rotation, shape.Collider);
        }

        public RigidPose World(in RigidPose body) => new(body.Position + Vector3.Transform(Offset, body.Orientation),
            body.Orientation * Rotation);
    }

    RigidPose BodyPose(Entry entry) =>
        entry.IsStatic ? sim.Statics[entry.StaticHandle].Pose : sim.Bodies[entry.BodyHandle].Pose;

    // ISweepHitHandler reports a contact point but no child index.
    ColliderComponent? SweepCollider(Entry entry, Vector3 point)
    {
        if (entry.Parts.Length == 1) return entry.Collider;
        var body = BodyPose(entry);
        var collider = entry.Collider;
        float best = float.PositiveInfinity;
        foreach (var part in entry.Parts)
        {
            SphereIntersectsEntry(point, float.PositiveInfinity, part, part.World(body), out _, out _, out float distance);
            if (distance >= best) continue;
            best = distance;
            collider = part.Collider;
        }
        return collider;
    }

    static bool MatchesFilter(Entry? entry, int layerMask, bool hitTriggers) =>
        entry != null && (hitTriggers || !entry.IsTrigger) && (layerMask & (1 << entry.Layer)) != 0;

    struct SingleRayHandler(SharedState state, int layerMask, bool hitTriggers) : IRayHitHandler
    {
        public Entry? HitEntry;
        public int Child;
        public float Distance;
        public Vector3 Normal;

        public bool AllowTest(CollidableReference collidable) =>
            MatchesFilter(state.Lookup(collidable), layerMask, hitTriggers);

        public bool AllowTest(CollidableReference collidable, int childIndex) => true;

        public void OnRayHit(in RayData ray, ref float maximumT, float t, in Vector3 normal,
            CollidableReference collidable, int childIndex)
        {
            maximumT = t;
            HitEntry = state.Lookup(collidable);
            Child = childIndex;
            Distance = t;
            Normal = normal;
        }
    }

    struct MultiRayHandler(SharedState state, Vector3 origin, Vector3 dir, int layerMask, bool hitTriggers, List<PhysicsHit> output) : IRayHitHandler
    {
        public bool AllowTest(CollidableReference collidable) =>
            MatchesFilter(state.Lookup(collidable), layerMask, hitTriggers);

        public bool AllowTest(CollidableReference collidable, int childIndex) => true;

        public void OnRayHit(in RayData ray, ref float maximumT, float t, in Vector3 normal,
            CollidableReference collidable, int childIndex)
        {
            var entry = state.Lookup(collidable);
            if (entry == null) return;
            output.Add(new PhysicsHit(entry.Owner, entry.ColliderAt(childIndex), entry.UserData,
                origin + dir * t, normal, t, entry.Handle));
        }
    }

    struct SweepHandler(SharedState state, Vector3 startPos, Vector3 dir, int layerMask, bool hitTriggers, GameObject? ignore = null) : ISweepHitHandler
    {
        public Entry? HitEntry;
        public float Distance;
        public Vector3 Point;
        public Vector3 Normal;

        public bool AllowTest(CollidableReference collidable)
        {
            var entry = state.Lookup(collidable);
            return MatchesFilter(entry, layerMask, hitTriggers) && !Physics.InIgnoredHierarchy(entry?.Owner, ignore);
        }

        public bool AllowTest(CollidableReference collidable, int childIndex) => true;

        public void OnHit(ref float maximumT, float t, in Vector3 hitLocation, in Vector3 hitNormal, CollidableReference collidable)
        {
            maximumT = t;
            HitEntry = state.Lookup(collidable);
            Distance = t;
            Point = hitLocation;
            Normal = hitNormal;
        }

        public void OnHitAtZeroT(ref float maximumT, CollidableReference collidable)
        {
            maximumT = 0f;
            HitEntry = state.Lookup(collidable);
            Distance = 0f;
            Point = startPos;
            Normal = -dir;
        }
    }

    struct BroadPhaseCollector(SharedState state, int layerMask, bool hitTriggers, List<Entry> candidates)
        : IBreakableForEach<CollidableReference>
    {
        public bool LoopBody(CollidableReference collidable)
        {
            var entry = state.Lookup(collidable);
            if (MatchesFilter(entry, layerMask, hitTriggers))
                candidates.Add(entry!);
            return true;
        }
    }

    public bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, out PhysicsHit hit,
        int layerMask = -1, bool hitTriggers = true)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        hit = default;
        float len = direction.Length();
        if (solver == null || !float.IsFinite(len) || len <= 1e-9f || !(maxDistance >= 0f)) return false;
        var dir = direction / len;
        var handler = new SingleRayHandler(state, layerMask, hitTriggers);
        sim.RayCast(origin, dir, float.IsInfinity(maxDistance) ? 1e6f : maxDistance, ref handler);
        if (handler.HitEntry == null) return false;
        hit = new PhysicsHit(handler.HitEntry.Owner, handler.HitEntry.ColliderAt(handler.Child), handler.HitEntry.UserData,
            origin + dir * handler.Distance, handler.Normal, handler.Distance, handler.HitEntry.Handle);
        return true;
    }

    public int RaycastAll(Vector3 origin, Vector3 direction, float maxDistance, List<PhysicsHit> results,
        int layerMask = -1, bool hitTriggers = true)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(results);
        int startCount = results.Count;
        float len = direction.Length();
        if (solver == null || !float.IsFinite(len) || len <= 1e-9f || !(maxDistance >= 0f)) return 0;
        var dir = direction / len;
        var handler = new MultiRayHandler(state, origin, dir, layerMask, hitTriggers, results);
        sim.RayCast(origin, dir, float.IsInfinity(maxDistance) ? 1e6f : maxDistance, ref handler);
        int added = results.Count - startCount;
        if (added > 1)
            results.Sort(startCount, added, Comparer<PhysicsHit>.Create((a, b) => a.Distance.CompareTo(b.Distance)));
        return added;
    }

    public bool SphereCast(Vector3 origin, float radius, Vector3 direction, float maxDistance, out PhysicsHit hit,
        int layerMask = -1, bool hitTriggers = true, GameObject? ignore = null)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        hit = default;
        float len = direction.Length();
        if (solver == null || !float.IsFinite(len) || len <= 1e-9f || !(radius > 0f) || !(maxDistance >= 0f)) return false;
        var dir = direction / len;
        var shape = new Sphere(radius);
        var pose = new RigidPose(origin, Quaternion.Identity);
        var vel = new BodyVelocity(dir, Vector3.Zero);
        var handler = new SweepHandler(state, origin, dir, layerMask, hitTriggers, ignore);
        sim.Sweep(in shape, in pose, in vel, float.IsInfinity(maxDistance) ? 1e6f : maxDistance, pool, ref handler);
        if (handler.HitEntry == null) return false;
        hit = new PhysicsHit(handler.HitEntry.Owner, SweepCollider(handler.HitEntry, handler.Point), handler.HitEntry.UserData,
            handler.Point, handler.Normal, handler.Distance, handler.HitEntry.Handle);
        return true;
    }

    public bool BoxCast(Vector3 center, Vector3 halfExtents, Quaternion orientation, Vector3 direction,
        float maxDistance, out PhysicsHit hit, int layerMask = -1, bool hitTriggers = true)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        hit = default;
        float len = direction.Length();
        if (solver == null || !float.IsFinite(len) || len <= 1e-9f || !(maxDistance >= 0f)) return false;
        var half = Vector3.Max(Vector3.Abs(halfExtents), new Vector3(0.001f));
        var rot = orientation.LengthSquared() > 1e-12f ? Quaternion.Normalize(orientation) : Quaternion.Identity;
        var dir = direction / len;
        var shape = new Box(half.X * 2f, half.Y * 2f, half.Z * 2f);
        var pose = new RigidPose(center, rot);
        var vel = new BodyVelocity(dir, Vector3.Zero);
        var handler = new SweepHandler(state, center, dir, layerMask, hitTriggers);
        sim.Sweep(in shape, in pose, in vel, float.IsInfinity(maxDistance) ? 1e6f : maxDistance, pool, ref handler);
        if (handler.HitEntry == null) return false;
        hit = new PhysicsHit(handler.HitEntry.Owner, SweepCollider(handler.HitEntry, handler.Point), handler.HitEntry.UserData,
            handler.Point, handler.Normal, handler.Distance, handler.HitEntry.Handle);
        return true;
    }

    public int OverlapSphere(Vector3 center, float radius, List<PhysicsHit> results,
        int layerMask = -1, bool hitTriggers = true)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(results);
        if (solver == null || !(radius >= 0f)) return 0;
        var min = center - new Vector3(radius);
        var max = center + new Vector3(radius);
        var candidates = new List<Entry>();
        var collector = new BroadPhaseCollector(state, layerMask, hitTriggers, candidates);
        sim.BroadPhase.GetOverlaps(in min, in max, ref collector);

        int added = 0;
        foreach (var entry in candidates)
        {
            var body = BodyPose(entry);
            foreach (var part in entry.Parts)
            {
                if (!SphereIntersectsEntry(center, radius, part, part.World(body), out var closest, out var normal, out float dist))
                    continue;
                results.Add(new PhysicsHit(entry.Owner, part.Collider, entry.UserData, closest, normal, dist, entry.Handle));
                added++;
            }
        }
        return added;
    }

    public int OverlapBox(Vector3 center, Vector3 halfExtents, Quaternion orientation, List<PhysicsHit> results,
        int layerMask = -1, bool hitTriggers = true)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(results);
        if (solver == null) return 0;
        var half = Vector3.Max(Vector3.Abs(halfExtents), new Vector3(0.0001f));
        var rot = orientation.LengthSquared() > 1e-12f ? Quaternion.Normalize(orientation) : Quaternion.Identity;
        var worldHalf = WorldHalfExtents(half, rot);
        var min = center - worldHalf;
        var max = center + worldHalf;

        var candidates = new List<Entry>();
        var collector = new BroadPhaseCollector(state, layerMask, hitTriggers, candidates);
        sim.BroadPhase.GetOverlaps(in min, in max, ref collector);

        int added = 0;
        foreach (var entry in candidates)
        {
            var body = BodyPose(entry);
            foreach (var part in entry.Parts)
            {
                var pose = part.World(body);
                if (!BoxIntersectsEntry(center, half, rot, part, pose)) continue;
                var delta = pose.Position - center;
                float dist = delta.Length();
                var normal = dist > 1e-6f ? delta / dist : Vector3.UnitY;
                results.Add(new PhysicsHit(entry.Owner, part.Collider, entry.UserData, pose.Position, normal, dist, entry.Handle));
                added++;
            }
        }
        return added;
    }

    static Vector3 WorldHalfExtents(Vector3 half, Quaternion rot)
    {
        var m = Matrix4x4.CreateFromQuaternion(rot);
        var rx = new Vector3(MathF.Abs(m.M11), MathF.Abs(m.M12), MathF.Abs(m.M13)) * half.X;
        var ry = new Vector3(MathF.Abs(m.M21), MathF.Abs(m.M22), MathF.Abs(m.M23)) * half.Y;
        var rz = new Vector3(MathF.Abs(m.M31), MathF.Abs(m.M32), MathF.Abs(m.M33)) * half.Z;
        return rx + ry + rz;
    }

    static bool SphereIntersectsEntry(Vector3 center, float radius, in QueryShape entry, RigidPose pose,
        out Vector3 closest, out Vector3 normal, out float distance)
    {
        var local = Vector3.Transform(center - pose.Position, Quaternion.Conjugate(pose.Orientation));
        switch (entry.ShapeKind)
        {
            case PhysicsShapeKind.Sphere:
            {
                float d = local.Length();
                float sum = radius + entry.Radius;
                if (d > sum) { closest = default; normal = default; distance = 0; return false; }
                var dir = d > 1e-6f ? local / d : Vector3.UnitY;
                normal = Vector3.Transform(dir, pose.Orientation);
                closest = pose.Position + normal * MathF.Min(d, entry.Radius);
                distance = MathF.Max(0f, d - entry.Radius);
                return true;
            }
            case PhysicsShapeKind.Capsule:
            {
                float halfLen = entry.Length * 0.5f;
                var segPt = new Vector3(0, Math.Clamp(local.Y, -halfLen, halfLen), 0);
                var diff = local - segPt;
                float d = diff.Length();
                float sum = radius + entry.Radius;
                if (d > sum) { closest = default; normal = default; distance = 0; return false; }
                var dir = d > 1e-6f ? diff / d : Vector3.UnitY;
                normal = Vector3.Transform(dir, pose.Orientation);
                closest = pose.Position + Vector3.Transform(segPt + dir * MathF.Min(d, entry.Radius), pose.Orientation);
                distance = MathF.Max(0f, d - entry.Radius);
                return true;
            }
            case PhysicsShapeKind.Cylinder:
            {
                float halfLen = entry.Length * 0.5f;
                float clampedY = Math.Clamp(local.Y, -halfLen, halfLen);
                var radial = new Vector2(local.X, local.Z);
                float rLen = radial.Length();
                if (rLen > entry.Radius) radial *= entry.Radius / rLen;
                var localClosest = new Vector3(radial.X, clampedY, radial.Y);
                var diff = local - localClosest;
                float d = diff.Length();
                if (d > radius) { closest = default; normal = default; distance = 0; return false; }
                normal = d > 1e-6f ? Vector3.Transform(diff / d, pose.Orientation) : Vector3.UnitY;
                closest = pose.Position + Vector3.Transform(localClosest, pose.Orientation);
                distance = d;
                return true;
            }
            default:
            {
                var half = entry.Size * 0.5f;
                var localClosest = Vector3.Clamp(local, -half, half);
                var diff = local - localClosest;
                float d = diff.Length();
                if (d > radius) { closest = default; normal = default; distance = 0; return false; }
                normal = d > 1e-6f ? Vector3.Transform(diff / d, pose.Orientation) : Vector3.UnitY;
                closest = pose.Position + Vector3.Transform(localClosest, pose.Orientation);
                distance = d;
                return true;
            }
        }
    }

    static bool BoxIntersectsEntry(Vector3 center, Vector3 half, Quaternion rot, in QueryShape entry, RigidPose pose)
    {
        switch (entry.ShapeKind)
        {
            case PhysicsShapeKind.Sphere:
            {
                var local = Vector3.Transform(pose.Position - center, Quaternion.Conjugate(rot));
                var closest = Vector3.Clamp(local, -half, half);
                return (local - closest).LengthSquared() <= entry.Radius * entry.Radius;
            }
            case PhysicsShapeKind.Capsule:
            case PhysicsShapeKind.Cylinder:
            {
                var approxHalf = new Vector3(entry.Radius, entry.Length * 0.5f + (entry.ShapeKind == PhysicsShapeKind.Capsule ? entry.Radius : 0f), entry.Radius);
                return ObbIntersectsObb(center, half, rot, pose.Position, approxHalf, pose.Orientation);
            }
            default:
                return ObbIntersectsObb(center, half, rot, pose.Position, entry.Size * 0.5f, pose.Orientation);
        }
    }

    internal static bool ObbIntersectsObb(Vector3 cA, Vector3 hA, Quaternion qA, Vector3 cB, Vector3 hB, Quaternion qB)
    {
        var mA = Matrix4x4.CreateFromQuaternion(qA);
        var mB = Matrix4x4.CreateFromQuaternion(qB);
        ReadOnlySpan<Vector3> a =
        [
            new(mA.M11, mA.M12, mA.M13),
            new(mA.M21, mA.M22, mA.M23),
            new(mA.M31, mA.M32, mA.M33)
        ];
        ReadOnlySpan<Vector3> b =
        [
            new(mB.M11, mB.M12, mB.M13),
            new(mB.M21, mB.M22, mB.M23),
            new(mB.M31, mB.M32, mB.M33)
        ];
        var tWorld = cB - cA;
        Span<float> t = [Vector3.Dot(tWorld, a[0]), Vector3.Dot(tWorld, a[1]), Vector3.Dot(tWorld, a[2])];
        Span<float> r = stackalloc float[9];
        Span<float> absR = stackalloc float[9];
        const float eps = 1e-6f;
        for (int i = 0; i < 3; i++)
            for (int j = 0; j < 3; j++)
            {
                float dot = Vector3.Dot(a[i], b[j]);
                r[i * 3 + j] = dot;
                absR[i * 3 + j] = MathF.Abs(dot) + eps;
            }

        // Test axes L = A0, A1, A2
        for (int i = 0; i < 3; i++)
        {
            float ra = hA[i];
            float rb = hB.X * absR[i * 3] + hB.Y * absR[i * 3 + 1] + hB.Z * absR[i * 3 + 2];
            if (MathF.Abs(t[i]) > ra + rb) return false;
        }
        // Test axes L = B0, B1, B2
        for (int j = 0; j < 3; j++)
        {
            float ra = hA.X * absR[j] + hA.Y * absR[3 + j] + hA.Z * absR[6 + j];
            float rb = hB[j];
            float proj = t[0] * r[j] + t[1] * r[3 + j] + t[2] * r[6 + j];
            if (MathF.Abs(proj) > ra + rb) return false;
        }
        // Test 9 cross-product axes A_i x B_j
        for (int i = 0; i < 3; i++)
        {
            int i1 = (i + 1) % 3, i2 = (i + 2) % 3;
            for (int j = 0; j < 3; j++)
            {
                int j1 = (j + 1) % 3, j2 = (j + 2) % 3;
                float ra = hA[i1] * absR[i2 * 3 + j] + hA[i2] * absR[i1 * 3 + j];
                float rb = hB[j1] * absR[i * 3 + j2] + hB[j2] * absR[i * 3 + j1];
                float proj = MathF.Abs(t[i2] * r[i1 * 3 + j] - t[i1] * r[i2 * 3 + j]);
                if (proj > ra + rb) return false;
            }
        }
        return true;
    }
}
