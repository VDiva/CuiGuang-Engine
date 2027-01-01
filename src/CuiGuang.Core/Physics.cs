using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using CuiGuang.Core.Navigation;
using CuiGuang.Core.PhysicsEngine;

namespace CuiGuang.Core;

public sealed partial class Physics : IDisposable
{
    // Blittable 28-byte FFI struct matching Rust simulation::Bounds (explicit byte flag, no CLR bool).
    [StructLayout(LayoutKind.Sequential)]
    public readonly struct Bounds : IEquatable<Bounds>
    {
        public readonly Vector3 Center;
        public readonly Vector3 Half;
        internal readonly byte SphereFlag;
        readonly byte pad0, pad1, pad2;

        public bool Sphere => SphereFlag != 0;

        public Bounds(Vector3 center, Vector3 half, bool sphere)
        {
            Center = center;
            Half = half;
            SphereFlag = sphere ? (byte)1 : (byte)0;
            pad0 = pad1 = pad2 = 0;
        }

        public static Bounds From(GameObject owner, ColliderComponent collider)
        {
            var w = owner.World;
            if (collider.Shape is CollisionShape.ConvexHull or CollisionShape.StaticMesh &&
                owner.Meshes.Count != 0)
            {
                var shape = MeshGeometry.For(owner);
                if (shape.Vertices.Length != 0)
                {
                    var local = shape.Half;
                    return new(Vector3.Transform(collider.Center + shape.Center, w),
                        Vector3.Abs(new Vector3(w.M11, w.M12, w.M13)) * local.X +
                        Vector3.Abs(new Vector3(w.M21, w.M22, w.M23)) * local.Y +
                        Vector3.Abs(new Vector3(w.M31, w.M32, w.M33)) * local.Z, false);
                }
            }
            var s = Vector3.Max(Vector3.Abs(collider.Size) * .5f, new(.0001f));
            var x = new Vector3(w.M11, w.M12, w.M13) * s.X;
            var y = new Vector3(w.M21, w.M22, w.M23) * s.Y;
            var z = new Vector3(w.M31, w.M32, w.M33) * s.Z;
            bool ball = collider.Shape == CollisionShape.Sphere;
            var half = ball ? new Vector3(Math.Max(x.Length(), Math.Max(y.Length(), z.Length())))
                            : Vector3.Abs(x) + Vector3.Abs(y) + Vector3.Abs(z);
            return new(Vector3.Transform(collider.Center, w), half, ball);
        }

        public bool Equals(Bounds other) => Center == other.Center && Half == other.Half && SphereFlag == other.SphereFlag;
        public override bool Equals(object? obj) => obj is Bounds other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(Center, Half, SphereFlag);
        public static bool operator ==(Bounds a, Bounds b) => a.Equals(b);
        public static bool operator !=(Bounds a, Bounds b) => !a.Equals(b);
    }

    readonly record struct Body(GameObject Owner, ColliderComponent Collider, RigidBodyComponent? Rb)
    {
        public float InverseMass => Rb == null || Collider.Static ? 0 : 1 / Math.Max(.001f, Rb.Mass);
        public bool ActivePair => Rb != null || Collider.Trigger;
    }

    readonly List<Body> bodies = [];
    readonly List<Bounds> bounds = [];
    readonly List<int> active = [];
    readonly NativeSimulation.Broadphase broadphase = new();
    readonly List<(GameObject Owner, RigidBodyComponent Body, int First, int End)> moving = [];
    readonly HashSet<ulong> substepSeen = [];
    byte[] activeFlags = [];
    byte[] movedFlags = [];
    byte[] nextMovedFlags = [];
    // Compound children may report A/B in either order. Public events describe
    // owner pairs and are sent once for each kind (solid and sensor).
    sealed class PairComparer : IEqualityComparer<(GameObject A, GameObject B, bool Trigger)>
    {
        public bool Equals((GameObject A, GameObject B, bool Trigger) x, (GameObject A, GameObject B, bool Trigger) y) =>
            x.Trigger == y.Trigger && ((x.A == y.A && x.B == y.B) || (x.A == y.B && x.B == y.A));
        public int GetHashCode((GameObject A, GameObject B, bool Trigger) pair) =>
            HashCode.Combine(pair.A.GetHashCode() ^ pair.B.GetHashCode(), pair.Trigger);
    }
    HashSet<(GameObject A, GameObject B, bool Trigger)> previous = new(new PairComparer()), contacts = new(new PairComparer());
    readonly List<(CharacterComponent Actor, RigidBodyComponent Body)> characters = [];
    readonly List<(GameObject Owner, RigidBodyComponent Body, RopeComponent Rope)> ropes = [];
    readonly List<WaterFlow.Volume> water = [];
    readonly record struct BepuConfig(ColliderComponent Collider, RigidBodyComponent? Body, int Revision,
        int Layer, float Mass, bool Gravity, float Drag, bool Character);
    // Only a single static primitive is fully described by these mutable fields.
    // Triggers, compound shapes and mesh-backed colliders use the full revision check.
    readonly record struct StaticShape(ulong WorldRevision, CollisionShape Shape, Vector3 Center, Vector3 Size, float Bounce);
    sealed class BepuBinding(PhysicsBodyHandle handle, BepuConfig config, Vector3 half)
    {
        public readonly PhysicsBodyHandle Handle = handle;
        public readonly BepuConfig Config = config;
        public readonly Vector3 Half = half;
        public Vector3 Velocity;
        public StaticShape? Static;
        public ulong LastSeen;
    }
    readonly Dictionary<GameObject, BepuBinding> bepuHandles = [];
    ulong syncStep;
    readonly List<(GameObject Owner, RigidBodyComponent Body, BepuBinding Binding)> actors = [];
    bool useBepu3D = ProjectSettings.DefaultUseBepu3D;
    double accumulated;

    // Elapsed already includes the full frame. Subtract whole and fractional
    // steps still pending after the current step, also during FixedUpdate.
    internal float SampleTime(float elapsed) => elapsed - (float)Math.Max(0, accumulated - Time.fixedDeltaTime);

    /// <summary>When enabled, routes simulation through the full 3D BepuPhysics 2.4 backend (Quaternion rotation, friction, OBBs).</summary>
    public bool UseBepu3D { get => useBepu3D; set => EnableBepu3D(value); }
    /// <summary>Active BepuPhysics 3D world when <see cref="UseBepu3D"/> is enabled.</summary>
    public BepuWorld? BepuBackend { get; private set; }
    /// <summary>Lookup after a fixed step. A collider rebuild or backend switch invalidates the old handle.</summary>
    public bool TryGetBepuBody(GameObject owner, out PhysicsBodyHandle handle)
    {
        handle = bepuHandles.TryGetValue(owner, out var body) ? body.Handle : PhysicsBodyHandle.Invalid;
        return handle.IsValid;
    }

    /// <summary>Gravity vector used by simulation steps (default -15 m/s^2 on Y).</summary>
    public Vector3 Gravity { get; set; } = new(0, -15f, 0);

    readonly int[] layerMasks = new int[32];

    public void SetLayerCollision(int first, int second, bool collide)
    {
        if ((uint)first >= 32 || (uint)second >= 32) throw new ArgumentOutOfRangeException();
        if (collide)
        {
            layerMasks[first] &= ~(1 << second);
            layerMasks[second] &= ~(1 << first);
        }
        else
        {
            layerMasks[first] |= 1 << second;
            layerMasks[second] |= 1 << first;
        }
        BepuBackend?.SetLayerCollision(first, second, collide);
    }

    public bool GetLayerCollision(int first, int second)
    {
        if ((uint)first >= 32 || (uint)second >= 32) throw new ArgumentOutOfRangeException();
        return (layerMasks[first] & (1 << second)) == 0;
    }

    bool Ignored(GameObject a, GameObject b) => !GetLayerCollision(a.Layer, b.Layer);

    public void EnableBepu3D(bool enabled = true)
    {
        useBepu3D = enabled;
        if (!enabled)
        {
            BepuBackend?.Dispose();
            BepuBackend = null;
            bepuHandles.Clear();
            actors.Clear();
        }
    }

    internal void Forget(HashSet<GameObject> removed)
    {
        previous.RemoveWhere(p => removed.Contains(p.A) || removed.Contains(p.B));
        contacts.Clear();
        foreach (var obj in removed)
        {
            if (bepuHandles.Remove(obj, out var binding))
                BepuBackend?.RemoveBody(binding.Handle);
        }
        bodies.Clear();
        moving.Clear();
    }

    public void Dispose()
    {
        EnableBepu3D(false);
        previous.Clear();
        contacts.Clear();
        bodies.Clear();
        moving.Clear();
        characters.Clear();
        ropes.Clear();
        water.Clear();
        accumulated = 0;
    }

    public void Step(PlaySession session, float dt)
    {
        if (Input.GetButtonDown("Jump"))
        {
            foreach (var obj in session.Scene.Objects)
                if (obj.ActiveInHierarchy && obj.Get<CharacterComponent>() is { UseLocalInput: true } actor &&
                    obj.Get<RigidBodyComponent>() != null) actor.RequestJump();
        }
        if (!float.IsFinite(dt)) throw new ArgumentOutOfRangeException(nameof(dt));
        // PlaySession clamps real frame time before applying the game clock scale.
        accumulated += Math.Clamp(dt, 0f, 10f);
        var frameTime = Time.deltaTime;
        try
        {
            // FixedUpdate should see the physics interval, even on a 30 Hz display.
            Time.deltaTime = Time.fixedDeltaTime;
            while (accumulated + 1e-8 >= Time.fixedDeltaTime)
            {
                session.Scripts.Event("FixedUpdate");
                PrepareMotion(session.Scene, Time.fixedDeltaTime, SampleTime(session.Elapsed));
                if (UseBepu3D) TickBepu3D(session, Time.fixedDeltaTime);
                else Tick(session, Time.fixedDeltaTime);
                foreach (var (actor, body) in characters) actor.EndMotion(body);
                session.Physics2D.Step(session, Time.fixedDeltaTime);
                session.Scripts.Jobs("Fixed");
                accumulated = Math.Max(0, accumulated - Time.fixedDeltaTime);
            }
        }
        finally { Time.deltaTime = frameTime; }
    }

    void EnsureFlagBuffers(int count)
    {
        if (activeFlags.Length < count)
        {
            int cap = Math.Max(count, Math.Max(64, activeFlags.Length * 2));
            activeFlags = new byte[cap];
            movedFlags = new byte[cap];
            nextMovedFlags = new byte[cap];
        }
    }

    void Tick(PlaySession session, float step)
    {
        bodies.Clear(); bounds.Clear(); active.Clear(); moving.Clear();
        int subdivisions = 1;
        foreach (var obj in session.Scene.Objects)
        {
            if (obj.Components.Count == 0 || !obj.ActiveInHierarchy) continue;
            var rb = MovableBody(obj);
            int first = bodies.Count;
            foreach (var component in obj.Components)
            {
                if (component is not ColliderComponent { Enabled: true } col) continue;
                int index = bodies.Count;
                var body = new Body(obj, col, rb);
                bodies.Add(body);
                bounds.Add(Bounds.From(obj, col));
                if (body.ActivePair) active.Add(index);
            }
            if (rb == null) continue;
            ApplyGravity(rb, step);
            moving.Add((obj, rb, first, bodies.Count));
            for (int index = first; index < bodies.Count; index++)
            {
                var half = Vector3.Max(bounds[index].Half, new(.01f));
                var travel = Vector3.Abs(rb.Velocity) * step / half;
                float max = Math.Max(travel.X, Math.Max(travel.Y, travel.Z));
                subdivisions = Math.Max(subdivisions, (int)Math.Min(24, MathF.Ceiling(max)));
            }
        }

        EnsureFlagBuffers(bodies.Count);
        for (int i = 0; i < bodies.Count; i++)
            activeFlags[i] = bodies[i].ActivePair ? (byte)1 : (byte)0;

        for (int sub = 0; sub < subdivisions; sub++)
        {
            foreach (var (owner, body, first, end) in moving)
            {
                if (!owner.ActiveInHierarchy) continue;
                owner.TrySetWorldPosition(owner.WorldPosition + body.Velocity * (step / subdivisions));
                for (int index = first; index < end; index++)
                    bounds[index] = Bounds.From(owner, bodies[index].Collider);
            }
            contacts.Clear();

            if (active.Count > 0 && bodies.Count >= 2 &&
                broadphase.QueryPairs(bounds, activeFlags.AsSpan(0, bodies.Count), out var sapPairs))
            {
                ResolveSapBatches(session, sapPairs, sub == 0);
            }
            else
            {
                broadphase.PrepareGroups(bounds, active.Count);
                foreach (int candidate in active)
                {
                    if (!bodies[candidate].Owner.ActiveInHierarchy) continue;
                    for (int other = broadphase.NextManaged(bounds, candidate, 0);
                         other < bodies.Count; other = broadphase.NextManaged(bounds, candidate, other + 1))
                    {
                        if (other < candidate && bodies[other].ActivePair) continue;
                        Resolve(session, Math.Min(candidate, other), Math.Max(candidate, other), sub == 0, out _, out _);
                    }
                }
            }

            if (moving.Count != 0) WorldKitComponent.SupportTerrain(session.Scene);
            FinishContacts(session);
        }
    }

    void ResolveSapBatches(PlaySession session, ReadOnlySpan<NativeSimulation.BroadphasePair> initialPairs, bool firstSubstep)
    {
        substepSeen.Clear();
        Array.Clear(movedFlags, 0, bodies.Count);
        bool anyMoved = false;

        for (int p = 0; p < initialPairs.Length; p++)
        {
            var pair = initialPairs[p];
            ulong key = ((ulong)(uint)pair.A << 32) | (uint)pair.B;
            if (!substepSeen.Add(key)) continue;
            Resolve(session, pair.A, pair.B, firstSubstep, out bool movedA, out bool movedB);
            if (movedA) { MarkMoved(pair.A, movedFlags); anyMoved = true; }
            if (movedB) { MarkMoved(pair.B, movedFlags); anyMoved = true; }
        }

        // Secondary passes catch chained contacts when a resolution pushes a body into a new neighbor.
        for (int iter = 0; anyMoved && iter < 4; iter++)
        {
            if (!broadphase.QueryPairs(bounds, movedFlags.AsSpan(0, bodies.Count), out var followPairs))
                break;
            Array.Clear(nextMovedFlags, 0, bodies.Count);
            anyMoved = false;
            int resolvedNew = 0;
            for (int p = 0; p < followPairs.Length; p++)
            {
                var pair = followPairs[p];
                ulong key = ((ulong)(uint)pair.A << 32) | (uint)pair.B;
                if (!substepSeen.Add(key)) continue;
                resolvedNew++;
                Resolve(session, pair.A, pair.B, firstSubstep, out bool movedA, out bool movedB);
                if (movedA) { MarkMoved(pair.A, nextMovedFlags); anyMoved = true; }
                if (movedB) { MarkMoved(pair.B, nextMovedFlags); anyMoved = true; }
            }
            if (resolvedNew == 0) break;
            (movedFlags, nextMovedFlags) = (nextMovedFlags, movedFlags);
        }
    }

    void MarkMoved(int index, byte[] flags)
    {
        var owner = bodies[index].Owner;
        while (index > 0 && bodies[index - 1].Owner == owner) index--;
        for (; index < bodies.Count && bodies[index].Owner == owner; index++) flags[index] = 1;
    }

    // Prepare all participants before solving a rope so that a dynamic endpoint
    // receives its reaction in the same step regardless of scene object order.
    void PrepareMotion(Scene scene, float step, float time)
    {
        characters.Clear();
        ropes.Clear();
        water.Clear();
        GameObject? camera = null;
        foreach (var obj in scene.Objects)
        {
            if (obj.Components.Count == 0 || !obj.ActiveInHierarchy) continue;
            if (obj.Get<WaterFlowComponent>() is { } flow && WaterFlow.Volume.TryCreate(obj, flow, time, out var volume))
                water.Add(volume);
            if (MovableBody(obj) is not { } body) continue;

            if (BepuBackend != null && bepuHandles.TryGetValue(obj, out var binding) &&
                binding.Config.Body == body && BepuBackend.TryGetVelocity(binding.Handle, out var live, out _))
                body.Velocity += live - binding.Velocity;
            if (obj.Get<CharacterComponent>() is { } actor)
            {
                if (actor.CameraRelative) camera ??= World.FindMainCamera(scene);
                actor.BeginMotion(obj, body, step, camera);
                if (actor.StepHeight > 0 && body.Grounded && !actor.Jumped && body.Velocity.Y <= .15f)
                    TryStepUp(scene, obj, body, actor, step);
                characters.Add((actor, body));
            }
            body.Grounded = false;
            foreach (var component in obj.Components)
                if (component is RopeComponent { Enabled: true } rope) ropes.Add((obj, body, rope));
        }
        if (water.Count > 0) ApplyWater(scene, step);
        foreach (var (owner, body, rope) in ropes) rope.Solve(scene, owner, body, Gravity, step);
    }

    static void CheckSupport(GameObject owner, RigidBodyComponent body, GameObject support, Vector3 normal, float tolerance)
    {
        if (normal.Y <= 0) return;
        if (owner.Get<CharacterComponent>() is { } actor)
        {
            var velocity = MovableBody(support)?.Velocity ?? default;
            if (actor.TryStandOn(support, normal, body.Velocity - velocity, tolerance)) body.Grounded = true;
        }
        else if (normal.Y > .55f && body.Velocity.Y <= tolerance) body.Grounded = true;
    }

    void ApplyGravity(RigidBodyComponent rb, float step) =>
        rb.Velocity = PredictVelocity(rb, rb.Velocity, step, false);

    internal Vector3 PredictVelocity(RigidBodyComponent rb, Vector3 velocity, float step, bool bepu)
    {
        if (rb.Gravity) velocity += Gravity * step;
        float drag = Math.Max(0, rb.Drag) * step;
        return bepu ? velocity * MathF.Exp(-drag) : velocity / (1 + drag);
    }

    void TickBepu3D(PlaySession session, float step)
    {
        if (BepuBackend == null)
        {
            BepuBackend = new BepuWorld(Gravity);
            for (int i = 0; i < 32; i++)
                for (int j = i; j < 32; j++)
                    if (!GetLayerCollision(i,j)) BepuBackend.SetLayerCollision(i,j,false);
        }
        BepuBackend.Gravity = Gravity;

        ulong stepId = ++syncStep;
        actors.Clear();
        bool moved = false;

        foreach (var obj in session.Scene.Objects)
        {
            if (obj.Components.Count == 0 || !obj.ActiveInHierarchy) continue;
            var col = PrimaryCollider(obj, out bool multiple);
            var rb = col is { Static: true, Trigger: false } ? null : MovableBody(obj);
            if (col == null)
            {
                if (rb != null)
                {
                    ApplyGravity(rb, step);
                    obj.TrySetWorldPosition(obj.WorldPosition + rb.Velocity * step);
                    moved = true;
                }
                continue;
            }
            var actor = obj.Get<CharacterComponent>();
            bepuHandles.TryGetValue(obj, out var cached);
            StaticShape? simple = null;
            if (!multiple && col.Static && !col.Trigger && col.Shape is not (CollisionShape.StaticMesh or CollisionShape.ConvexHull))
            {
                simple = new(obj.WorldRevision, col.Shape, col.Center, col.Size, col.Bounce);
                if (cached != null && cached.Config.Collider == col && cached.Config.Layer == obj.Layer &&
                    cached.Config.Character == (actor != null) && cached.Static == simple &&
                    BepuBackend.TryGetPose(cached.Handle, out var pos, out var rotation))
                {
                    // The public backend permits SetPose and RemoveBody between fixed steps.
                    SyncPose(cached.Handle, Vector3.Transform(col.Center, obj.World), obj.WorldRotation, pos, rotation);
                    cached.LastSeen = stepId;
                    continue;
                }
            }
            ExtractColliderTransform(obj, col, out var center, out var half, out _, out _);
            var rot = obj.WorldRotation;
            // Invalid script transforms can corrupt Bepu's broad phase. Leave the body out
            // of this step so a cached collider is removed until the values recover.
            if (!float.IsFinite(center.LengthSquared()) || !float.IsFinite(half.LengthSquared()) ||
                !float.IsFinite(rot.LengthSquared()) || rb != null && !float.IsFinite(rb.Velocity.LengthSquared()))
                continue;
            var config = new BepuConfig(col, rb, ShapeRevision(obj), obj.Layer, rb?.Mass ?? 1,
                rb?.Gravity ?? false, rb?.Drag ?? .04f, actor != null);
            // Recreate the shape only if its size or simulation properties changed.
            // A rotated transform can change the measured extents by a few ulps.
            if (cached == null || cached.Config != config ||
                Vector3.DistanceSquared(half, cached.Half) > 1e-10f * MathF.Max(1f, half.LengthSquared()) ||
                !BepuBackend.TryGetPose(cached.Handle, out var oldPosition, out var oldRotation))
            {
                if (cached != null) BepuBackend.RemoveBody(cached.Handle);
                var handle = RegisterShapes(BepuBackend, obj, col, rb);
                bepuHandles[obj] = cached = new(handle, config, half);
            }
            else
            {
                SyncPose(cached.Handle, center, rot, oldPosition, oldRotation);
                // Only forward changes from the scene. Replaying the last velocity here
                // would cancel direct impulses applied through BepuBackend between steps.
                if (rb != null && (actor != null || rb.Velocity != cached.Velocity))
                    BepuBackend.SetVelocity(cached.Handle, rb.Velocity, actor != null ? Vector3.Zero : null);
            }
            cached.Static = simple;
            cached.LastSeen = stepId;
            if (rb != null) actors.Add((obj, rb, cached));
        }

        // Marking the binding avoids rebuilding and probing a second hash table every step.
        // Dictionary.Remove does not invalidate its enumerator on .NET 8.
        foreach (var (obj, cached) in bepuHandles)
            if (cached.LastSeen != stepId)
            {
                bepuHandles.Remove(obj);
                BepuBackend.RemoveBody(cached.Handle);
            }

        BepuBackend.Step(step);

        // Sync transforms & velocities back to scene GameObjects.
        foreach (var (obj, rb, binding) in actors)
        {
            var handle = binding.Handle;
            if (BepuBackend.TryGetPose(handle, out var pos, out var rot))
            {
                if (!binding.Config.Character) obj.WorldRotation = rot;
                var col = binding.Config.Collider;
                obj.TrySetWorldPosition(pos - Vector3.TransformNormal(col.Center, obj.World));
            }
            if (BepuBackend.TryGetVelocity(handle, out var linVel, out _))
                rb.Velocity = binding.Velocity = linVel;
        }

        contacts.Clear();
        var stepContacts = BepuBackend.LastStepContacts;
        for (int i = 0; i < stepContacts.Count; i++)
        {
            var ev = stepContacts[i];
            if (ev.ObjectA == null || ev.ObjectB == null) continue;
            if (Ignored(ev.ObjectA, ev.ObjectB)) continue;
            var key = (ev.ObjectA, ev.ObjectB, ev.IsTrigger);
            if (!ev.IsTrigger)
            {
                if (MovableBody(ev.ObjectA) is { } rbA)
                    CheckSupport(ev.ObjectA, rbA, ev.ObjectB, ev.Normal, .15f);
                if (MovableBody(ev.ObjectB) is { } rbB)
                    CheckSupport(ev.ObjectB, rbB, ev.ObjectA, -ev.Normal, .15f);
            }
            if (contacts.Add(key)) DispatchContact(session, key, true);
        }

        if (moved || actors.Count != 0) WorldKitComponent.SupportTerrain(session.Scene);
        FinishContacts(session);

        void SyncPose(PhysicsBodyHandle handle, Vector3 center, Quaternion rotation, Vector3 oldPosition, Quaternion oldRotation)
        {
            if (Vector3.DistanceSquared(center, oldPosition) > 1e-10f ||
                MathF.Abs(Quaternion.Dot(rotation, oldRotation)) < .9999999f)
                BepuBackend.SetPose(handle, center, rotation);
        }
    }

    void DispatchContact(PlaySession session, (GameObject A, GameObject B, bool Trigger) pair, bool firstSubstep)
    {
        var (a, b, trigger) = pair;
        if (!previous.Contains(pair))
        {
            session.Contact(a, b, trigger);
            session.Contact(b, a, trigger);
        }
        else if (firstSubstep && session.ObservesStay)
        {
            session.ContactStay(a, b, trigger);
            session.ContactStay(b, a, trigger);
        }
    }

    void FinishContacts(PlaySession session)
    {
        if (session.ObservesExit)
            foreach (var pair in previous)
                if (!contacts.Contains(pair))
                {
                    session.ContactExit(pair.A, pair.B, pair.Trigger);
                    session.ContactExit(pair.B, pair.A, pair.Trigger);
                }
        (previous, contacts) = (contacts, previous);
    }

    void Resolve(PlaySession session, int i, int j, bool firstSubstep, out bool movedA, out bool movedB)
    {
        movedA = movedB = false;
        var a = bodies[i];
        var b = bodies[j];
        if (a.Owner == b.Owner || Ignored(a.Owner, b.Owner)) return;
        if (!a.Owner.ActiveInHierarchy || !b.Owner.ActiveInHierarchy ||
            !Contact(bounds[i], bounds[j], out var n, out var depth)) return;
        bool trigger = a.Collider.Trigger || b.Collider.Trigger;
        var key = (a.Owner, b.Owner, trigger);
        bool firstPair = contacts.Add(key);
        if (!trigger)
        {
            float ma = a.InverseMass, mb = b.InverseMass, sum = ma + mb;
            if (sum <= 0) return;
            var speed = Vector3.Dot((a.Rb?.Velocity ?? default) - (b.Rb?.Velocity ?? default), n);
            float e = Math.Clamp(Math.Max(a.Collider.Bounce, b.Collider.Bounce), 0, 1);
            float impulse = -(1 + e) * Math.Min(0, speed) / sum;
            if (ma > 0)
            {
                if (depth > 0)
                {
                    a.Owner.TrySetWorldPosition(a.Owner.WorldPosition + n * (depth * ma / sum));
                    RefreshBounds(i);
                    movedA = true;
                }
                a.Rb!.Velocity += n * (impulse * ma);
            }
            if (mb > 0)
            {
                if (depth > 0)
                {
                    b.Owner.TrySetWorldPosition(b.Owner.WorldPosition - n * (depth * mb / sum));
                    RefreshBounds(j);
                    movedB = true;
                }
                b.Rb!.Velocity -= n * (impulse * mb);
            }
            if (ma > 0) CheckSupport(a.Owner, a.Rb!, b.Owner, n, .05f);
            if (mb > 0) CheckSupport(b.Owner, b.Rb!, a.Owner, -n, .05f);
        }
        if (firstPair) DispatchContact(session, key, firstSubstep);
    }

    // Colliders of one owner occupy a contiguous run. A correction to any one of
    // them moves the entire body, including its sensors, for later pairs.
    void RefreshBounds(int index)
    {
        var owner = bodies[index].Owner;
        while (index > 0 && bodies[index - 1].Owner == owner) index--;
        for (; index < bodies.Count && bodies[index].Owner == owner; index++)
        {
            var current = Bounds.From(owner, bodies[index].Collider);
            bounds[index] = current;
            broadphase.Moved(index, current);
        }
    }

    // Normal points out of B and into A. Boxes conservatively enclose transformed corners.
    static bool Contact(Bounds a, Bounds b, out Vector3 normal, out float penetration)
    {
        var d = a.Center - b.Center;
        if (a.Sphere || b.Sphere)
        {
            bool reverse = !a.Sphere;
            var sphere = reverse ? b : a;
            var other = reverse ? a : b;
            var delta = sphere.Center - other.Center;
            if (!other.Sphere) delta -= Vector3.Clamp(delta, -other.Half, other.Half);
            float length = delta.Length();
            if (length > 1e-6f || other.Sphere)
            {
                penetration = sphere.Half.X + (other.Sphere ? other.Half.X : 0) - length;
                normal = length < 1e-6f ? Vector3.UnitY : delta / length;
                if (reverse) normal = -normal;
                return penetration >= 0;
            }
        }
        var overlap = a.Half + b.Half - Vector3.Abs(d);
        int axis = overlap.X < overlap.Y ? 0 : 1;
        if (overlap.Z < overlap[axis]) axis = 2;
        penetration = overlap[axis];
        normal = default; normal[axis] = d[axis] < 0 ? -1 : 1;
        return penetration >= 0;
    }
}

/// <summary>
/// Runtime navigation agent supporting multi-level 3D <see cref="RuntimeNavMesh"/> pathing
/// and upgraded 8-way diagonal A* with string-pulling path smoothing and crowd separation.
/// </summary>
public sealed class NavAgentComponent : GameComponent
{
    public string Target { get; set; } = "玩家";
    public float Speed { get; set; } = 2;
    public float CellSize { get; set; } = .5f;
    public float Radius { get; set; } = .25f;
    public float StopDistance { get; set; } = .8f;
    public bool SmoothPath { get; set; } = true;
    public bool CrowdAvoidance { get; set; } = true;
    public float AvoidanceRadius { get; set; } = 0.4f;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AutoBakeNavMesh { get; set; }
    RuntimeNavMesh? assigned, automatic;

    [JsonIgnore]
    public RuntimeNavMesh? NavMesh
    {
        get => assigned ?? (AutoBakeNavMesh ? automatic : null);
        set { assigned = value; automatic = null; ResetPath(); }
    }

    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal RuntimeNavMesh.Snapshot? BakedNavMesh
    {
        get => assigned?.Capture();
        set => NavMesh = value == null ? null : RuntimeNavMesh.Restore(value);
    }
    [JsonIgnore] public IReadOnlyList<Vector3> CurrentPath => pathView;
    internal IReadOnlyList<Vector3> RemainingPath => route is {Count:>0}
        ? new ArraySegment<Vector3>(pathView,pathView.Length-route.Count,route.Count) : [];

    Queue<Vector3>? route;
    Vector3[] pathView = [];
    Vector3 plannedGoal;
    float wait;

    public override Component Clone() => new NavAgentComponent
    {
        Enabled = Enabled, Target = Target, Speed = Speed, CellSize = CellSize,
        Radius = Radius, StopDistance = StopDistance, SmoothPath = SmoothPath,
        CrowdAvoidance = CrowdAvoidance, AvoidanceRadius = AvoidanceRadius,
        AutoBakeNavMesh = AutoBakeNavMesh, BakedNavMesh = BakedNavMesh
    };

    void ResetPath() { wait = 0; route = null; pathView = []; }

    void RefreshNavigation(PlaySession session)
    {
        var current = assigned == null && AutoBakeNavMesh ? SceneNavigation.For(session) : null;
        if (current == automatic) return;
        automatic = current;
        ResetPath();
    }

    public override void Start(GameObject owner)
    {
        ResetPath();
        if (PlaySession.Current is { } game) RefreshNavigation(game);
    }

    public override void Update(GameObject owner, float dt)
    {
        if (PlaySession.Current is not { } game) return;
        if (owner.Get<LogicAssetsComponent>()?.Agent?.ControlsMotion == true) return;
        if (game.Find(Target) is not { ActiveInHierarchy: true } target) return;
        AdvanceTo(game, owner, target, target.WorldPosition, dt, Speed);
    }

    internal void AdvanceTo(PlaySession game, GameObject owner, GameObject? target, Vector3 goal, float dt, float speed)
    {
        RefreshNavigation(game);
        bool use3DNav = NavMesh is { NodeCount: > 0 };
        if (!use3DNav) goal.Y = owner.WorldPosition.Y;

        float stop = Math.Max(0, StopDistance);
        float distToGoal = use3DNav
            ? Vector3.Distance(goal, owner.WorldPosition)
            : Vector3.Distance(new Vector3(goal.X, owner.WorldPosition.Y, goal.Z), owner.WorldPosition);
        if (distToGoal <= stop + 1e-4f) { route = null; pathView = []; return; }

        wait -= dt;
        bool needsPlan = wait <= 0 || Vector3.DistanceSquared(plannedGoal, goal) > Math.Max(.25f, CellSize * CellSize);
        if (needsPlan && use3DNav && route is { Count: > 0 } &&
            NavMesh!.FindNearestNode(owner.WorldPosition, .02f) < 0)
        {
            // Between levels, snapping to the nearest floor may send a slow agent
            // back to its departure point indefinitely. Finish crossing first.
            wait = .25f;
            needsPlan = false;
        }
        if (route == null || needsPlan)
        {
            route = use3DNav
                ? PlanOnNavMesh(owner.WorldPosition, goal)
                : Plan(game.Scene, owner, target, goal);
            pathView = route.ToArray();
            plannedGoal = goal;
            wait = route.Count == 0 ? .45f : 1.25f;
        }

        float budget = Math.Max(0, speed) * dt;
        float radius = MathF.Max(Radius, AvoidanceRadius);
        var neighbors = CrowdAvoidance && speed > 1e-4f && budget > 0 && route.Count > 0
            ? game.Scene.CrowdNeighbors(owner, radius, budget) : null;
        while (budget > 0 && route.TryPeek(out var point))
        {
            var position = owner.WorldPosition;
            var dir = point - position;
            if (!use3DNav) dir.Y = 0;
            float length = dir.Length();
            if (length < .0001f) { route.Dequeue(); continue; }

            float distance = use3DNav
                ? Vector3.Distance(position, goal)
                : Vector3.Distance(position, new Vector3(goal.X, position.Y, goal.Z));
            if (distance <= stop + 1e-4f) break;

            var moveDir = dir / length;
            if (neighbors != null)
            {
                var steered = RuntimeNavMesh.Avoid(position, moveDir * speed, neighbors, radius);
                float sl = steered.Length();
                if (sl > 1e-4f) moveDir = steered / sl;
            }

            float step = Math.Min(length, Math.Min(budget, distance - stop));
            if (!owner.TrySetWorldPosition(position + moveDir * step)) break;
            budget -= step;
            if (length <= step + .0001f) route.Dequeue();
        }
    }

    Queue<Vector3> PlanOnNavMesh(Vector3 start, Vector3 goal)
    {
        var pts = NavMesh!.FindPath(start, goal);
        return pts.Length == 0 ? new Queue<Vector3>() : new Queue<Vector3>(pts);
    }

    readonly record struct Block(float Left, float Right, float Back, float Front)
    {
        public bool Cuts(Vector3 a, Vector3 b)
        {
            if (Math.Max(a.X, b.X) <= Left || Math.Min(a.X, b.X) >= Right ||
                Math.Max(a.Z, b.Z) <= Back || Math.Min(a.Z, b.Z) >= Front) return false;
            if (a.X == b.X || a.Z == b.Z) return true;
            float x0 = (Left - a.X) / (b.X - a.X), x1 = (Right - a.X) / (b.X - a.X);
            float z0 = (Back - a.Z) / (b.Z - a.Z), z1 = (Front - a.Z) / (b.Z - a.Z);
            return Math.Max(Math.Min(x0, x1), Math.Min(z0, z1)) < Math.Min(Math.Max(x0, x1), Math.Max(z0, z1));
        }
    }

    Queue<Vector3> Plan(Scene scene, GameObject agent, GameObject? target, Vector3 goal)
    {
        var start = agent.WorldPosition;
        float cell = Math.Clamp(CellSize, .15f, 5);
        float radius = Math.Max(0, Radius);
        float feet = start.Y, head = start.Y + Math.Max(.2f, radius * 2);
        if (agent.Get<ColliderComponent>() is { } agentCollider)
        {
            var body = Physics.Bounds.From(agent, agentCollider);
            feet = body.Center.Y - body.Half.Y; head = body.Center.Y + body.Half.Y;
        }
        var obstacles = new List<Block>();
        const float eps = 1e-4f;
        foreach (var obj in scene.Objects)
        {
            if (obj == agent || obj == target || obj.Components.Count == 0 || !obj.ActiveInHierarchy ||
                obj.Get<ColliderComponent>() is not { Trigger: false } collider ||
                (!collider.Static && obj.Get<RigidBodyComponent>() != null)) continue;
            var b = Physics.Bounds.From(obj, collider);
            float top = b.Center.Y + b.Half.Y;
            if (top <= feet + .05f || b.Center.Y - b.Half.Y >= head) continue;
            if (top <= start.Y + .05f && Math.Abs(start.X - b.Center.X) < b.Half.X &&
                Math.Abs(start.Z - b.Center.Z) < b.Half.Z) continue;
            var half = b.Half + new Vector3(radius + eps);
            obstacles.Add(new(b.Center.X - half.X, b.Center.X + half.X, b.Center.Z - half.Z, b.Center.Z + half.Z));
        }

        if (!obstacles.Any(block => block.Cuts(start, goal))) return new Queue<Vector3>([goal]);

        Dictionary<int, List<Block>>? bands = null;
        var wide = new List<Block>();
        int Band(float z) => (int)Math.Clamp(MathF.Floor((z - start.Z) / (cell * 4)), -100000, 100000);
        if (obstacles.Count > 64)
        {
            bands = new();
            foreach (var block in obstacles)
            {
                int low = Band(block.Back), high = Band(block.Front);
                if (high - low > 16) { wide.Add(block); continue; }
                for (int row = low; row <= high; row++)
                {
                    if (!bands.TryGetValue(row, out var rowBlocks)) bands[row] = rowBlocks = [];
                    rowBlocks.Add(block);
                }
            }
        }

        bool Clear(Vector3 a, Vector3 b)
        {
            foreach (var block in bands == null ? obstacles : wide)
                if (block.Cuts(a, b)) return false;
            if (bands != null)
            {
                int first = Band(a.Z), last = Band(b.Z);
                for (int i = Math.Min(first, last); i <= Math.Max(first, last); i++)
                    if (bands.TryGetValue(i, out var row))
                        foreach (var block in row)
                            if (block.Cuts(a, b)) return false;
            }
            return true;
        }

        // 8-way diagonal A* with octile heuristic and corner-cutting prevention.
        var open = new PriorityQueue<(int x, int z), float>();
        var cost = new Dictionary<(int, int), float> { [default] = 0f };
        var from = new Dictionary<(int, int), (int, int)>();
        var closed = new HashSet<(int, int)>();
        Vector3 Pos((int x, int z) p) => start + new Vector3(p.x * cell, 0, p.z * cell);
        open.Enqueue(default, 0f);

        const float DiagCost = 1.41421356f;
        ReadOnlySpan<(int dx, int dz, float stepCost)> offsets =
        [
            (1, 0, 1f), (-1, 0, 1f), (0, 1, 1f), (0, -1, 1f),
            (1, 1, DiagCost), (1, -1, DiagCost), (-1, 1, DiagCost), (-1, -1, DiagCost)
        ];

        while (open.TryDequeue(out var p, out _) && cost.Count < 4096)
        {
            if (!closed.Add(p)) continue;
            var here = Pos(p);
            float remaining = Vector3.Distance(here, goal);
            if (remaining <= StopDistance || (remaining < .9f * cell && Clear(here, goal)))
            {
                var raw = new List<Vector3>();
                for (var cur = p; cur != default; cur = from[cur]) raw.Add(Pos(cur));
                raw.Reverse();
                if (remaining > StopDistance) raw.Add(goal);
                if (SmoothPath && raw.Count > 1) raw = SmoothGridPath(start, raw, Clear);
                return new Queue<Vector3>(raw);
            }

            float curCost = cost[p];
            foreach (var (dx, dz, stepCost) in offsets)
            {
                var next = (p.x + dx, p.z + dz);
                float tentative = curCost + stepCost;
                if (cost.TryGetValue(next, out float known) && known <= tentative) continue;
                var point = Pos(next);
                if (!Clear(here, point)) continue;
                // Prevent diagonal corner cutting around tight obstacles.
                if (dx != 0 && dz != 0)
                {
                    var cornerX = Pos((p.x + dx, p.z));
                    var cornerZ = Pos((p.x, p.z + dz));
                    if (!Clear(here, cornerX) || !Clear(here, cornerZ)) continue;
                }
                cost[next] = tentative;
                from[next] = p;
                open.Enqueue(next, tentative + Vector3.Distance(point, goal) / cell);
            }
        }
        return new();
    }

    static List<Vector3> SmoothGridPath(Vector3 start, List<Vector3> raw, Func<Vector3, Vector3, bool> clear)
    {
        var smoothed = new List<Vector3>(raw.Count);
        var anchor = start;
        int i = 0;
        while (i < raw.Count)
        {
            int farthest = i;
            for (int j = raw.Count - 1; j > i; j--)
            {
                if (clear(anchor, raw[j]))
                {
                    farthest = j;
                    break;
                }
            }
            smoothed.Add(raw[farthest]);
            anchor = raw[farthest];
            i = farthest + 1;
        }
        return smoothed;
    }
}
