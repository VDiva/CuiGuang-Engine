using System.Numerics;
using BepuPhysics;
using BepuPhysics.Collidables;
using BepuPhysics.CollisionDetection;
using BepuPhysics.Constraints;
using BepuUtilities;
using BepuUtilities.Memory;

namespace CuiGuang.Core.PhysicsEngine;

/// <summary>
/// Pure, WPF-free BepuPhysics 2.4 3D rigid body simulation engine.
/// Supports full 3D dynamics (position + Quaternion rotation, angular velocity, inertia tensors,
/// Coulomb friction, restitution, linear/angular damping, sleeping, CCD), Box/Sphere/Capsule/Cylinder/
/// ConvexHull/StaticMesh shapes, triggers, joints, and O(log N) BVH-accelerated spatial queries.
/// </summary>
public sealed partial class BepuWorld : IDisposable
{
    internal sealed class Entry
    {
        public PhysicsBodyHandle Handle;
        public bool IsStatic;
        public bool IsKinematic;
        public bool IsTrigger;
        public BodyHandle BodyHandle;
        public StaticHandle StaticHandle;
        public TypedIndex ShapeIndex;
        public Vector3 CenterOffset;
        public PhysicsMaterial Material;
        public int Layer;
        public object? UserData;
        public GameObject? Owner;
        public ColliderComponent? Collider;
        public required QueryShape[] Parts;
        public ColliderComponent? ColliderAt(int index) =>
            (uint)index < Parts.Length ? Parts[index].Collider : Collider;
    }

    internal struct BodyDynamics
    {
        public bool UseGravity;
        public float LinearDamping;
        public float AngularDamping;
    }

    readonly record struct BounceRequest(BodyHandle Body, Vector3 Normal, float TargetNormalSpeed);

    sealed class SharedState
    {
        public readonly Dictionary<int, Entry> EntriesById = [];
        public readonly Dictionary<int, Entry> DynamicByHandle = [];
        public readonly Dictionary<int, Entry> StaticByHandle = [];
        public readonly List<PhysicsContactEvent> Contacts = [];
        public readonly List<BounceRequest> Bounces = [];
        public readonly int[] LayerIgnoreMasks = new int[32];
        public BodyDynamics[] DynamicsByHandle = new BodyDynamics[64];
        public Vector3 Gravity = new(0, -9.81f, 0);

        public void SetDynamics(BodyHandle handle, BodyDynamics dyn)
        {
            int idx = handle.Value;
            if (idx < 0) return;
            if (idx >= DynamicsByHandle.Length)
                Array.Resize(ref DynamicsByHandle, Math.Max(idx + 1, DynamicsByHandle.Length * 2));
            DynamicsByHandle[idx] = dyn;
        }

        public BodyDynamics GetDynamics(int handleValue) =>
            (uint)handleValue < (uint)DynamicsByHandle.Length
                ? DynamicsByHandle[handleValue]
                : new BodyDynamics { UseGravity = true, LinearDamping = 0.04f, AngularDamping = 0.08f };

        public Entry? Lookup(CollidableReference reference) =>
            reference.Mobility == CollidableMobility.Static
                ? StaticByHandle.GetValueOrDefault(reference.StaticHandle.Value)
                : DynamicByHandle.GetValueOrDefault(reference.BodyHandle.Value);

        public bool LayersCollide(int layerA, int layerB) =>
            (LayerIgnoreMasks[layerA & 31] & (1 << (layerB & 31))) == 0;
    }

    readonly struct NarrowPhaseCallbacks(SharedState state) : INarrowPhaseCallbacks
    {
        Simulation? sim => SimulationHolder.Current;
        internal sealed class Holder { public Simulation? Current; }
        public Holder SimulationHolder { get; } = new();

        public void Initialize(Simulation simulation) => SimulationHolder.Current = simulation;
        public void Dispose() { }

        public bool AllowContactGeneration(int workerIndex, CollidableReference a, CollidableReference b, ref float speculativeMargin)
        {
            if (a.Mobility != CollidableMobility.Dynamic && b.Mobility != CollidableMobility.Dynamic)
            {
                // Allow trigger overlaps involving kinematics against statics/kinematics if desired;
                // standard Bepu skips non-dynamic pairs unless at least one is dynamic.
                var ea0 = state.Lookup(a);
                var eb0 = state.Lookup(b);
                if (ea0 == null || eb0 == null || (!ea0.IsTrigger && !eb0.IsTrigger)) return false;
            }
            var ea = state.Lookup(a);
            var eb = state.Lookup(b);
            if (ea == null || eb == null || ea.Owner != null && ea.Owner == eb.Owner) return false;
            return state.LayersCollide(ea.Layer, eb.Layer);
        }

        public bool AllowContactGeneration(int workerIndex, CollidablePair pair, int childIndexA, int childIndexB) => true;

        public bool ConfigureContactManifold(int workerIndex, CollidablePair pair, int childIndexA, int childIndexB, ref ConvexContactManifold manifold) => true;

        public bool ConfigureContactManifold<TManifold>(int workerIndex, CollidablePair pair, ref TManifold manifold, out PairMaterialProperties pairMaterial)
            where TManifold : unmanaged, IContactManifold<TManifold>
        {
            var a = state.Lookup(pair.A);
            var b = state.Lookup(pair.B);
            if (a == null || b == null)
            {
                pairMaterial = new PairMaterialProperties(0.6f, 2f, new SpringSettings(32f, 1f));
                return false;
            }

            bool isTrigger = a.IsTrigger || b.IsTrigger;
            float friction = MathF.Sqrt(MathF.Max(0f, a.Material.Friction) * MathF.Max(0f, b.Material.Friction));
            float restitution = Math.Clamp(MathF.Max(a.Material.Restitution, b.Material.Restitution), 0f, 1f);
            float freq = MathF.Max(1f, (a.Material.SpringFrequency + b.Material.SpringFrequency) * 0.5f);
            float damp = Math.Clamp((a.Material.SpringDamping + b.Material.SpringDamping) * 0.5f, 0.05f, 10f);
            pairMaterial = new PairMaterialProperties(friction, MathF.Max(2f, 2f + restitution * 8f), new SpringSettings(freq, damp));

            if (manifold.Count > 0 && sim != null)
            {
                Vector3 posA = a.IsStatic ? sim.Statics[a.StaticHandle].Pose.Position : sim.Bodies[a.BodyHandle].Pose.Position;
                int deepestIdx = -1;
                float deepestDepth = float.NegativeInfinity;
                Vector3 deepestOffset = default, deepestNormal = Vector3.UnitY;
                for (int i = 0; i < manifold.Count; i++)
                {
                    manifold.GetContact(i, out var offset, out var normal, out var depth, out _);
                    if (depth > deepestDepth)
                    {
                        deepestDepth = depth;
                        deepestOffset = offset;
                        deepestNormal = normal;
                        deepestIdx = i;
                    }
                }
                if (deepestIdx >= 0 && deepestDepth >= -0.01f)
                {
                    lock (state.Contacts)
                    {
                        state.Contacts.Add(new PhysicsContactEvent(
                            a.Handle, b.Handle, a.Owner, b.Owner, a.UserData, b.UserData,
                            posA + deepestOffset, deepestNormal, deepestDepth, isTrigger));
                    }

                    if (!isTrigger && restitution > 0.01f)
                    {
                        Vector3 velA = a.IsStatic ? Vector3.Zero : sim.Bodies[a.BodyHandle].Velocity.Linear;
                        Vector3 velB = b.IsStatic ? Vector3.Zero : sim.Bodies[b.BodyHandle].Velocity.Linear;
                        // Normal in Bepu points from B toward A (or A toward B depending on pair order;
                        // check sign against relative approach along deepestNormal).
                        float rel = Vector3.Dot(velA - velB, deepestNormal);
                        if (rel < -0.5f)
                        {
                            float bounceSpeed = -rel * restitution;
                            lock (state.Bounces)
                            {
                                if (!a.IsStatic && !a.IsKinematic)
                                    state.Bounces.Add(new BounceRequest(a.BodyHandle, deepestNormal, bounceSpeed));
                                if (!b.IsStatic && !b.IsKinematic)
                                    state.Bounces.Add(new BounceRequest(b.BodyHandle, -deepestNormal, bounceSpeed));
                            }
                        }
                    }
                }
            }

            return !isTrigger;
        }
    }

    struct PoseCallbacks(SharedState state) : IPoseIntegratorCallbacks
    {
        Simulation? simulation;
        public AngularIntegrationMode AngularIntegrationMode => AngularIntegrationMode.Nonconserving;
        public bool AllowSubstepsForUnconstrainedBodies => false;
        public bool IntegrateVelocityForKinematics => false;

        public void Initialize(Simulation sim) => simulation = sim;
        public void PrepareForIntegration(float dt) { }

        public void IntegrateVelocity(Vector<int> bodyIndices, Vector3Wide position, QuaternionWide orientation,
            BodyInertiaWide localInertia, Vector<int> integrationMask, int workerIndex, Vector<float> dt,
            ref BodyVelocityWide velocity)
        {
            if (simulation == null) return;
            int lanes = Vector<float>.Count;
            Span<float> gScale = stackalloc float[lanes];
            Span<float> linDamp = stackalloc float[lanes];
            Span<float> angDamp = stackalloc float[lanes];
            var activeHandles = simulation.Bodies.ActiveSet.IndexToHandle;
            for (int i = 0; i < lanes; i++)
            {
                if (integrationMask[i] == 0)
                {
                    gScale[i] = 0f;
                    linDamp[i] = 1f;
                    angDamp[i] = 1f;
                    continue;
                }
                int handleVal = activeHandles[bodyIndices[i]].Value;
                var dyn = state.GetDynamics(handleVal);
                float laneDt = dt[i];
                gScale[i] = dyn.UseGravity ? laneDt : 0f;
                linDamp[i] = MathF.Exp(-MathF.Max(0f, dyn.LinearDamping) * laneDt);
                angDamp[i] = MathF.Exp(-MathF.Max(0f, dyn.AngularDamping) * laneDt);
            }
            var gDt = new Vector<float>(gScale);
            velocity.Linear.X += gDt * state.Gravity.X;
            velocity.Linear.Y += gDt * state.Gravity.Y;
            velocity.Linear.Z += gDt * state.Gravity.Z;
            var ld = new Vector<float>(linDamp);
            var ad = new Vector<float>(angDamp);
            velocity.Linear.X *= ld;
            velocity.Linear.Y *= ld;
            velocity.Linear.Z *= ld;
            velocity.Angular.X *= ad;
            velocity.Angular.Y *= ad;
            velocity.Angular.Z *= ad;
        }
    }

    readonly BufferPool pool = new();
    readonly SharedState state = new();
    // Scene worlds exist even in navigation-only and 2D levels. Keep their
    // public state available without starting the solver until the first body.
    const int DefaultIterations = 8, DefaultSubsteps = 1;
    Simulation? solver;
    Simulation sim => solver ?? CreateSolver(DefaultIterations, DefaultSubsteps);
    internal bool SolverInitialized => solver != null;
    // Scene-owned statics cannot move during integration. A public pose edit
    // or removal must still be observed at the next scene synchronization.
    internal ulong StaticRevision { get; private set; }
    bool deterministic = true;
    readonly Dictionary<int, (ConstraintHandle Constraint, PhysicsBodyHandle A, PhysicsBodyHandle B)> joints = [];
    // Solver constraints require body handles. Static distance endpoints use an
    // inert, shapeless kinematic proxy, invisible to queries and public body IDs.
    readonly Dictionary<int, (PhysicsBodyHandle Owner, BodyHandle Proxy)> anchors = [];
    int nextBodyId = 1;
    int nextJointId = 1;
    bool disposed;

    public Vector3 Gravity
    {
        get => state.Gravity;
        set => state.Gravity = value;
    }

    public bool Deterministic
    {
        get => deterministic;
        set
        {
            deterministic = value;
            if (solver != null) solver.Deterministic = value;
        }
    }

    public int BodyCount => state.EntriesById.Count;
    internal bool HasMovingBodies => state.DynamicByHandle.Count != 0;
    public IReadOnlyList<PhysicsContactEvent> LastStepContacts => state.Contacts;

    public BepuWorld(Vector3? gravity = null, int velocityIterations = DefaultIterations,
        int substepCount = DefaultSubsteps, bool deterministic = true)
    {
        if (gravity.HasValue) state.Gravity = gravity.Value;
        this.deterministic = deterministic;
        CreateSolver(velocityIterations, substepCount);
    }

    private BepuWorld(Vector3 gravity, bool deterministic)
    {
        state.Gravity = gravity;
        this.deterministic = deterministic;
    }

    internal static BepuWorld ForScene(Vector3 gravity) => new(gravity, deterministic: true);

    internal void PrepareSolver()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        _ = sim;
    }

    Simulation CreateSolver(int velocityIterations, int substepCount)
    {
        var result = Simulation.Create(pool, new NarrowPhaseCallbacks(state), new PoseCallbacks(state),
            new SolveDescription(velocityIterations, substepCount));
        result.Deterministic = deterministic;
        return solver = result;
    }

    public void SetLayerCollision(int layerA, int layerB, bool collide)
    {
        int a = layerA & 31, b = layerB & 31;
        if (collide)
        {
            state.LayerIgnoreMasks[a] &= ~(1 << b);
            state.LayerIgnoreMasks[b] &= ~(1 << a);
        }
        else
        {
            state.LayerIgnoreMasks[a] |= 1 << b;
            state.LayerIgnoreMasks[b] |= 1 << a;
        }
    }

    public bool GetLayerCollision(int layerA, int layerB) => state.LayersCollide(layerA, layerB);

    public PhysicsBodyHandle AddBody(PhysicsBodyDesc desc)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(desc);

        var rotation = desc.Rotation.LengthSquared() > 1e-12f ? Quaternion.Normalize(desc.Rotation) : Quaternion.Identity;
        var size = Vector3.Max(Vector3.Abs(desc.Size), new Vector3(0.002f));
        float radius = desc.Radius > 0 ? desc.Radius : MathF.Max(0.001f, MathF.Max(size.X, size.Z) * 0.5f);
        float length = desc.Length > 0 ? desc.Length : MathF.Max(0.002f, desc.Shape == PhysicsShapeKind.Capsule ? MathF.Max(0.002f, size.Y - 2f * radius) : size.Y);
        float mass = MathF.Max(0.001f, desc.Mass);
        bool isStatic = desc.IsStatic || desc.Shape == PhysicsShapeKind.StaticMesh;
        var continuity = desc.ContinuousDetection ? ContinuousDetection.Continuous() : ContinuousDetection.Passive;

        TypedIndex shapeIndex;
        BodyInertia inertia = default;
        Vector3 centerOffset = Vector3.Zero;

        if (desc.Parts is { Length: > 1 } parts)
        {
            var builder = new CompoundBuilder(pool, sim.Shapes, parts.Length);
            try
            {
                float weight = mass / parts.Length;
                foreach (var part in parts)
                {
                    var local = new RigidPose(part.Position, part.Rotation);
                    switch (part.Shape)
                    {
                        case PhysicsShapeKind.Sphere:
                            builder.Add(new Sphere(part.Radius), local, weight);
                            break;
                        case PhysicsShapeKind.Capsule:
                            builder.Add(new Capsule(part.Radius, part.Length), local, weight);
                            break;
                        case PhysicsShapeKind.Cylinder:
                            builder.Add(new Cylinder(part.Radius, part.Length), local, weight);
                            break;
                        case PhysicsShapeKind.ConvexHull:
                            var hull = new ConvexHull(part.MeshVertices!.AsSpan(), pool, out var offset);
                            local.Position += Vector3.Transform(offset, local.Orientation);
                            builder.Add(hull, local, weight);
                            break;
                        default:
                            builder.Add(new Box(part.Size.X, part.Size.Y, part.Size.Z), local, weight);
                            break;
                    }
                }
                builder.BuildDynamicCompound(out var children, out inertia, out centerOffset);
                shapeIndex = sim.Shapes.Add(new Compound(children));
            }
            finally { builder.Dispose(); }
        }
        else switch (desc.Shape)
        {
            case PhysicsShapeKind.Sphere:
                var sphere = new Sphere(radius);
                shapeIndex = sim.Shapes.Add(sphere);
                if (!isStatic && !desc.IsKinematic) inertia = sphere.ComputeInertia(mass);
                break;

            case PhysicsShapeKind.Capsule:
                var capsule = new Capsule(radius, length);
                shapeIndex = sim.Shapes.Add(capsule);
                if (!isStatic && !desc.IsKinematic) inertia = capsule.ComputeInertia(mass);
                break;

            case PhysicsShapeKind.Cylinder:
                var cylinder = new Cylinder(radius, length);
                shapeIndex = sim.Shapes.Add(cylinder);
                if (!isStatic && !desc.IsKinematic) inertia = cylinder.ComputeInertia(mass);
                break;

            case PhysicsShapeKind.ConvexHull when desc.MeshVertices is { Length: >= 4 } hullPts:
                var copy = (Vector3[])hullPts.Clone();
                var hull = new ConvexHull(copy.AsSpan(), pool, out centerOffset);
                shapeIndex = sim.Shapes.Add(hull);
                if (!isStatic && !desc.IsKinematic) inertia = hull.ComputeInertia(mass);
                break;

            case PhysicsShapeKind.StaticMesh when desc.MeshVertices is { Length: >= 3 } meshVerts:
                shapeIndex = AddStaticMeshShape(meshVerts, desc.MeshIndices);
                isStatic = true;
                break;

            default:
                var box = new Box(size.X, size.Y, size.Z);
                shapeIndex = sim.Shapes.Add(box);
                if (!isStatic && !desc.IsKinematic) inertia = box.ComputeInertia(mass);
                break;
        }

        var worldPos = desc.Position + Vector3.Transform(centerOffset, rotation);
        var pose = new RigidPose(worldPos, rotation);
        var handle = new PhysicsBodyHandle(nextBodyId++);

        var entry = new Entry
        {
            Handle = handle,
            IsStatic = isStatic,
            IsKinematic = !isStatic && desc.IsKinematic,
            IsTrigger = desc.IsTrigger,
            ShapeIndex = shapeIndex,
            CenterOffset = centerOffset,
            Material = desc.Material,
            Layer = desc.Layer & 31,
            UserData = desc.UserData,
            Owner = desc.Owner,
            Collider = desc.Collider,
            Parts = desc.Parts is { Length: > 1 } childrenForQuery
                ? Array.ConvertAll(childrenForQuery, p => QueryShape.Create(p, p.Position - centerOffset,
                    p.Rotation, p.Size, p.Radius, p.Length))
                : [QueryShape.Create(desc, -centerOffset, Quaternion.Identity, size, radius, length)]
        };

        if (isStatic)
        {
            var staticDesc = new StaticDescription(worldPos, rotation, shapeIndex, continuity);
            entry.StaticHandle = sim.Statics.Add(staticDesc);
            state.StaticByHandle[entry.StaticHandle.Value] = entry;
        }
        else
        {
            var activity = desc.AllowSleep
                ? new BodyActivityDescription(MathF.Max(0.0001f, desc.SleepThreshold))
                : new BodyActivityDescription(-1f);
            var collidable = new CollidableDescription(shapeIndex, continuity);
            var vel = new BodyVelocity(desc.LinearVelocity, desc.AngularVelocity);
            if (desc.LockRotation) inertia.InverseInertiaTensor = default;
            var bodyDesc = desc.IsKinematic
                ? BodyDescription.CreateKinematic(pose, vel, collidable, activity)
                : BodyDescription.CreateDynamic(pose, vel, inertia, collidable, activity);
            entry.BodyHandle = sim.Bodies.Add(bodyDesc);
            state.DynamicByHandle[entry.BodyHandle.Value] = entry;
            state.SetDynamics(entry.BodyHandle, new BodyDynamics
            {
                UseGravity = desc.UseGravity,
                LinearDamping = desc.LinearDamping,
                AngularDamping = desc.AngularDamping
            });
        }

        state.EntriesById[handle.Id] = entry;
        return handle;
    }

    TypedIndex AddStaticMeshShape(Vector3[] vertices, int[]? indices)
    {
        int triCount = indices != null ? indices.Length / 3 : vertices.Length / 3;
        if (triCount <= 0)
            return sim.Shapes.Add(new Box(0.01f, 0.01f, 0.01f));

        pool.Take<Triangle>(triCount, out var triangles);
        int written = 0;
        for (int i = 0; i < triCount; i++)
        {
            Vector3 a, b, c;
            if (indices != null)
            {
                int i0 = indices[i * 3], i1 = indices[i * 3 + 1], i2 = indices[i * 3 + 2];
                if ((uint)i0 >= vertices.Length || (uint)i1 >= vertices.Length || (uint)i2 >= vertices.Length) continue;
                a = vertices[i0]; b = vertices[i1]; c = vertices[i2];
            }
            else
            {
                a = vertices[i * 3]; b = vertices[i * 3 + 1]; c = vertices[i * 3 + 2];
            }
            if (Vector3.Cross(b - a, c - a).LengthSquared() < 1e-12f) continue;
            triangles[written++] = new Triangle(a, b, c);
        }
        if (written == 0)
        {
            pool.Return(ref triangles);
            return sim.Shapes.Add(new Box(0.01f, 0.01f, 0.01f));
        }
        if (written < triCount)
        {
            pool.Take<Triangle>(written, out var exact);
            triangles.CopyTo(0, exact, 0, written);
            pool.Return(ref triangles);
            triangles = exact;
        }
        var mesh = new BepuPhysics.Collidables.Mesh(triangles, Vector3.One, pool);
        return sim.Shapes.Add(mesh);
    }

    // Sensors have no inertia and do not enter a solid compound's contact
    // manifold. Keep them on the same frame as their parent, including teleports.
    readonly Dictionary<PhysicsBodyHandle, List<(PhysicsBodyHandle Handle, Vector3 Offset)>> attachments = [];

    internal void AttachShape(PhysicsBodyHandle parent, PhysicsBodyHandle child)
    {
        if (!TryGetPose(parent, out var origin, out var rotation) || !TryGetPose(child, out var position, out _))
            throw new ArgumentException("碰撞体不存在。");
        if (!attachments.TryGetValue(parent, out var shapes)) attachments[parent] = shapes = [];
        shapes.Add((child, Vector3.Transform(position - origin, Quaternion.Conjugate(rotation))));
    }

    void SyncAttachments()
    {
        foreach (var (parent, shapes) in attachments)
        {
            if (!TryGetPose(parent, out var position, out var rotation)) continue;
            bool moving = TryGetVelocity(parent, out var linear, out var angular);
            foreach (var (handle, offset) in shapes)
            {
                var relative = Vector3.Transform(offset, rotation);
                var center = position + relative;
                if (TryGetPose(handle, out var old, out var orientation) &&
                    (Vector3.DistanceSquared(old, center) > 1e-10f || MathF.Abs(Quaternion.Dot(rotation, orientation)) < .9999999f))
                    SetPose(handle, center, rotation);
                if (moving) SetVelocity(handle, linear + Vector3.Cross(angular, relative), angular);
            }
        }
    }

    public bool RemoveBody(PhysicsBodyHandle handle)
    {
        if (disposed || !state.EntriesById.Remove(handle.Id, out var entry)) return false;
        if (attachments.Remove(handle, out var shapes))
            foreach (var child in shapes) RemoveBody(child.Handle);
        // Remove attached joints before either endpoint's solver handle can be recycled.
        foreach (var (id, joint) in joints)
            if (joint.A == handle || joint.B == handle) RemoveJoint(new(id));
        if (entry.IsStatic)
        {
            StaticRevision++;
            state.StaticByHandle.Remove(entry.StaticHandle.Value);
            sim.Statics.Remove(entry.StaticHandle);
        }
        else
        {
            state.DynamicByHandle.Remove(entry.BodyHandle.Value);
            sim.Bodies.Remove(entry.BodyHandle);
        }
        sim.Shapes.RecursivelyRemoveAndDispose(entry.ShapeIndex, pool);
        return true;
    }

    public bool TryGetPose(PhysicsBodyHandle handle, out Vector3 position, out Quaternion rotation)
    {
        position = default;
        rotation = Quaternion.Identity;
        if (disposed || !state.EntriesById.TryGetValue(handle.Id, out var entry)) return false;
        var pose = entry.IsStatic ? sim.Statics[entry.StaticHandle].Pose : sim.Bodies[entry.BodyHandle].Pose;
        rotation = pose.Orientation;
        position = pose.Position - Vector3.Transform(entry.CenterOffset, pose.Orientation);
        return true;
    }

    public void SetPose(PhysicsBodyHandle handle, Vector3 position, Quaternion rotation, bool wake = true)
    {
        if (disposed || !state.EntriesById.TryGetValue(handle.Id, out var entry)) return;
        rotation = rotation.LengthSquared() > 1e-12f ? Quaternion.Normalize(rotation) : Quaternion.Identity;
        var worldPos = position + Vector3.Transform(entry.CenterOffset, rotation);
        if (entry.IsStatic)
        {
            StaticRevision++;
            var sref = sim.Statics[entry.StaticHandle];
            sref.Pose = new RigidPose(worldPos, rotation);
            sref.UpdateBounds();
            foreach (var anchor in anchors.Values)
            {
                if (anchor.Owner != handle) continue;
                var proxy = sim.Bodies[anchor.Proxy];
                if (wake) proxy.Awake = true;
                proxy.Pose = sref.Pose;
            }
        }
        else
        {
            var bref = sim.Bodies[entry.BodyHandle];
            bref.Pose = new RigidPose(worldPos, rotation);
            if (wake) bref.Awake = true;
            bref.UpdateBounds();
        }
    }

    public bool TryGetVelocity(PhysicsBodyHandle handle, out Vector3 linear, out Vector3 angular)
    {
        linear = angular = Vector3.Zero;
        if (disposed || !state.EntriesById.TryGetValue(handle.Id, out var entry) || entry.IsStatic) return false;
        var vel = sim.Bodies[entry.BodyHandle].Velocity;
        linear = vel.Linear;
        angular = vel.Angular;
        return true;
    }

    public void SetVelocity(PhysicsBodyHandle handle, Vector3 linear, Vector3? angular = null, bool wake = true)
    {
        if (disposed || !state.EntriesById.TryGetValue(handle.Id, out var entry) || entry.IsStatic) return;
        var bref = sim.Bodies[entry.BodyHandle];
        bref.Velocity.Linear = linear;
        if (angular.HasValue) bref.Velocity.Angular = angular.Value;
        if (wake) bref.Awake = true;
    }

    public void ApplyImpulse(PhysicsBodyHandle handle, Vector3 linearImpulse, Vector3? worldOffset = null)
    {
        if (disposed || !state.EntriesById.TryGetValue(handle.Id, out var entry) || entry.IsStatic || entry.IsKinematic) return;
        var bref = sim.Bodies[entry.BodyHandle];
        bref.Awake = true;
        if (worldOffset.HasValue) bref.ApplyImpulse(linearImpulse, worldOffset.Value);
        else bref.ApplyLinearImpulse(linearImpulse);
    }

    public void ApplyAngularImpulse(PhysicsBodyHandle handle, Vector3 angularImpulse)
    {
        if (disposed || !state.EntriesById.TryGetValue(handle.Id, out var entry) || entry.IsStatic || entry.IsKinematic) return;
        var bref = sim.Bodies[entry.BodyHandle];
        bref.Awake = true;
        bref.ApplyAngularImpulse(angularImpulse);
    }

    public bool IsAwake(PhysicsBodyHandle handle) =>
        !disposed && state.EntriesById.TryGetValue(handle.Id, out var e) && !e.IsStatic && sim.Bodies[e.BodyHandle].Awake;

    public void SetAwake(PhysicsBodyHandle handle, bool awake)
    {
        if (!disposed && state.EntriesById.TryGetValue(handle.Id, out var e) && !e.IsStatic)
        {
            var body = sim.Bodies[e.BodyHandle];
            body.Awake = awake;
        }
    }

    public PhysicsJointHandle AddHinge(PhysicsBodyHandle bodyA, PhysicsBodyHandle bodyB, Vector3 worldPivot, Vector3 worldAxis,
        float springFrequency = 30f, float dampingRatio = 1f)
    {
        if (!TryGetDynamicPair(bodyA, bodyB, out var a, out var b)) return PhysicsJointHandle.Invalid;
        var axis = worldAxis.LengthSquared() > 1e-12f ? Vector3.Normalize(worldAxis) : Vector3.UnitY;
        var poseA = sim.Bodies[a.BodyHandle].Pose;
        var poseB = sim.Bodies[b.BodyHandle].Pose;
        var invA = Quaternion.Conjugate(poseA.Orientation);
        var invB = Quaternion.Conjugate(poseB.Orientation);
        var constraint = sim.Solver.Add(a.BodyHandle, b.BodyHandle, new Hinge
        {
            LocalOffsetA = Vector3.Transform(worldPivot - poseA.Position, invA),
            LocalOffsetB = Vector3.Transform(worldPivot - poseB.Position, invB),
            LocalHingeAxisA = Vector3.Transform(axis, invA),
            LocalHingeAxisB = Vector3.Transform(axis, invB),
            SpringSettings = new SpringSettings(springFrequency, dampingRatio)
        });
        return RegisterJoint(constraint, bodyA, bodyB);
    }

    public PhysicsJointHandle AddBallSocket(PhysicsBodyHandle bodyA, PhysicsBodyHandle bodyB, Vector3 worldAnchor,
        float springFrequency = 30f, float dampingRatio = 1f)
    {
        if (!TryGetDynamicPair(bodyA, bodyB, out var a, out var b)) return PhysicsJointHandle.Invalid;
        var poseA = sim.Bodies[a.BodyHandle].Pose;
        var poseB = sim.Bodies[b.BodyHandle].Pose;
        var constraint = sim.Solver.Add(a.BodyHandle, b.BodyHandle, new BallSocket
        {
            LocalOffsetA = Vector3.Transform(worldAnchor - poseA.Position, Quaternion.Conjugate(poseA.Orientation)),
            LocalOffsetB = Vector3.Transform(worldAnchor - poseB.Position, Quaternion.Conjugate(poseB.Orientation)),
            SpringSettings = new SpringSettings(springFrequency, dampingRatio)
        });
        return RegisterJoint(constraint, bodyA, bodyB);
    }

    public PhysicsJointHandle AddWeld(PhysicsBodyHandle bodyA, PhysicsBodyHandle bodyB,
        float springFrequency = 35f, float dampingRatio = 1f)
    {
        if (!TryGetDynamicPair(bodyA, bodyB, out var a, out var b)) return PhysicsJointHandle.Invalid;
        var poseA = sim.Bodies[a.BodyHandle].Pose;
        var poseB = sim.Bodies[b.BodyHandle].Pose;
        var invA = Quaternion.Conjugate(poseA.Orientation);
        var constraint = sim.Solver.Add(a.BodyHandle, b.BodyHandle, new Weld
        {
            LocalOffset = Vector3.Transform(poseB.Position - poseA.Position, invA),
            LocalOrientation = Quaternion.Normalize(invA * poseB.Orientation),
            SpringSettings = new SpringSettings(springFrequency, dampingRatio)
        });
        return RegisterJoint(constraint, bodyA, bodyB);
    }

    public PhysicsJointHandle AddDistance(PhysicsBodyHandle bodyA, PhysicsBodyHandle bodyB,
        Vector3 worldAnchorA, Vector3 worldAnchorB, float minDistance, float maxDistance,
        float springFrequency = 25f, float dampingRatio = 1f)
    {
        if (disposed || bodyA == bodyB ||
            !state.EntriesById.TryGetValue(bodyA.Id, out var a) ||
            !state.EntriesById.TryGetValue(bodyB.Id, out var b) ||
            ((a.IsStatic || a.IsKinematic) && (b.IsStatic || b.IsKinematic)) ||
            !float.IsFinite(minDistance) || !float.IsFinite(maxDistance) ||
            !float.IsFinite(springFrequency) || springFrequency <= 0 ||
            !float.IsFinite(dampingRatio) || dampingRatio < 0 ||
            !float.IsFinite(worldAnchorA.LengthSquared()) || !float.IsFinite(worldAnchorB.LengthSquared()))
            return PhysicsJointHandle.Invalid;
        BodyHandle Endpoint(Entry entry) => entry.IsStatic
            ? sim.Bodies.Add(BodyDescription.CreateKinematic(sim.Statics[entry.StaticHandle].Pose,
                default, new BodyActivityDescription(-1f)))
            : entry.BodyHandle;

        var handleA = Endpoint(a);
        var handleB = Endpoint(b);
        var poseA = sim.Bodies[handleA].Pose;
        var poseB = sim.Bodies[handleB].Pose;
        var localA = Vector3.Transform(worldAnchorA - poseA.Position, Quaternion.Conjugate(poseA.Orientation));
        var localB = Vector3.Transform(worldAnchorB - poseB.Position, Quaternion.Conjugate(poseB.Orientation));
        var spring = new SpringSettings(springFrequency, dampingRatio);
        float lo = MathF.Max(0f, minDistance), hi = MathF.Max(lo, maxDistance);
        var constraint = MathF.Abs(hi - lo) < 1e-4f
            ? sim.Solver.Add(handleA, handleB, new DistanceServo(localA, localB, hi, spring, ServoSettings.Default))
            : sim.Solver.Add(handleA, handleB, new DistanceLimit(localA, localB, lo, hi, spring));
        var joint = RegisterJoint(constraint, bodyA, bodyB);
        if (a.IsStatic) anchors.Add(joint.Id, (bodyA, handleA));
        if (b.IsStatic) anchors.Add(joint.Id, (bodyB, handleB));
        return joint;
    }

    public bool RemoveJoint(PhysicsJointHandle handle)
    {
        if (disposed || !joints.Remove(handle.Id, out var c)) return false;
        if (sim.Solver.ConstraintExists(c.Constraint)) sim.Solver.Remove(c.Constraint);
        if (anchors.Remove(handle.Id, out var anchor)) sim.Bodies.Remove(anchor.Proxy);
        return true;
    }

    bool TryGetDynamicPair(PhysicsBodyHandle bodyA, PhysicsBodyHandle bodyB, out Entry a, out Entry b)
    {
        a = b = null!;
        if (disposed || !state.EntriesById.TryGetValue(bodyA.Id, out var ea) || !state.EntriesById.TryGetValue(bodyB.Id, out var eb))
            return false;
        if (ea.IsStatic || eb.IsStatic || bodyA == bodyB || (ea.IsKinematic && eb.IsKinematic)) return false;
        a = ea; b = eb;
        return true;
    }

    PhysicsJointHandle RegisterJoint(ConstraintHandle constraint, PhysicsBodyHandle a, PhysicsBodyHandle b)
    {
        var handle = new PhysicsJointHandle(nextJointId++);
        joints[handle.Id] = (constraint, a, b);
        return handle;
    }

    public void Step(float dt)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (solver == null || !float.IsFinite(dt) || dt <= 0f) return;
        state.Contacts.Clear();
        state.Bounces.Clear();
        SyncAttachments();
        // Statics are inserted into the query tree immediately. There are no
        // contact pairs or constraints to solve until a non-static body joins.
        // DynamicByHandle also includes kinematics and trigger proxies.
        if (state.DynamicByHandle.Count == 0) return;
        sim.Timestep(dt);
        SyncAttachments();
        // Apply post-solver restitution impulses without injecting energy beyond target normal speed.
        foreach (var bounce in state.Bounces)
        {
            if (!sim.Bodies.BodyExists(bounce.Body)) continue;
            var bref = sim.Bodies[bounce.Body];
            if (bref.Kinematic) continue;
            float vn = Vector3.Dot(bref.Velocity.Linear, bounce.Normal);
            if (vn < bounce.TargetNormalSpeed)
            {
                bref.Velocity.Linear += bounce.Normal * (bounce.TargetNormalSpeed - vn);
                bref.Awake = true;
            }
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        StaticRevision++;
        solver?.Dispose();
        pool.Clear();
        state.EntriesById.Clear();
        state.DynamicByHandle.Clear();
        state.StaticByHandle.Clear();
        state.Contacts.Clear();
        state.Bounces.Clear();
        joints.Clear();
        anchors.Clear();
        attachments.Clear();
    }
}
