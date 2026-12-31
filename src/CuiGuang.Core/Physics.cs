using System.Numerics;
using System.Runtime.InteropServices;

namespace CuiGuang.Core;

internal sealed class Physics
{
    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Bounds(Vector3 Center, Vector3 Half, bool Sphere)
    {
        public static Bounds From(GameObject owner, ColliderComponent collider)
        {
            var w = owner.World;
            var s = Vector3.Max(Vector3.Abs(collider.Size) * .5f, new(.0001f));
            var x = new Vector3(w.M11, w.M12, w.M13) * s.X;
            var y = new Vector3(w.M21, w.M22, w.M23) * s.Y;
            var z = new Vector3(w.M31, w.M32, w.M33) * s.Z;
            bool ball = collider.Shape == CollisionShape.Sphere;
            var half = ball ? new Vector3(Math.Max(x.Length(), Math.Max(y.Length(), z.Length())))
                            : Vector3.Abs(x) + Vector3.Abs(y) + Vector3.Abs(z);
            return new(Vector3.Transform(collider.Center, w), half, ball);
        }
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
    readonly List<(GameObject Owner, RigidBodyComponent Body, int Index)> moving = [];
    HashSet<(GameObject A, GameObject B, bool Trigger)> previous = [], contacts = [];
    readonly Dictionary<GameObject, float> jumps = [];
    double accumulated;
    internal void Forget(HashSet<GameObject> removed)
    {
        previous.RemoveWhere(p => removed.Contains(p.A) || removed.Contains(p.B));
        contacts.Clear();
        foreach (var obj in removed) jumps.Remove(obj);
        bodies.Clear();
        moving.Clear();
    }

    public void Step(PlaySession session, float dt)
    {
        if (UnityEngine.Input.GetButtonDown("Jump"))
        {
            jumps.Clear();
            foreach (var obj in session.Scene.Objects)
                if (obj.ActiveInHierarchy && obj.Get<CharacterComponent>() != null &&
                    obj.Get<RigidBodyComponent>() != null) jumps[obj] = .1f;
        }
        accumulated += Math.Min(.1f, dt);
        var frameTime = Time.deltaTime;
        try
        {
            // FixedUpdate should see the physics interval, even on a 30 Hz display.
            Time.deltaTime = Time.fixedDeltaTime;
            while (accumulated + 1e-8 >= Time.fixedDeltaTime)
            {
                session.Scripts.Event("FixedUpdate");
                global::FrameWork.FrameworkLauncher.FixedUpdate(session.Scene);
                Tick(session, Time.fixedDeltaTime);
                session.Scripts.Jobs("Fixed");
                accumulated = Math.Max(0, accumulated - Time.fixedDeltaTime);
            }
        }
        finally { Time.deltaTime = frameTime; }
    }

    void Tick(PlaySession session, float step)
    {
        bodies.Clear(); bounds.Clear(); active.Clear(); moving.Clear();
        int subdivisions = 1;
        foreach (var obj in session.Scene.Objects)
        {
            if (obj.Components.Count == 0 || !obj.ActiveInHierarchy) continue;
            RigidBodyComponent? rb = null;
            ColliderComponent? col = null;
            CharacterComponent? actor = null;
            foreach (var component in obj.Components)
            {
                if (!component.Enabled) continue;
                if (component is RigidBodyComponent body) rb ??= body;
                if (component is ColliderComponent shape) col ??= shape;
                if (component is CharacterComponent character) actor ??= character;
            }
            int index = -1;
            if (col != null)
            {
                index = bodies.Count;
                var body = new Body(obj, col, col.Static ? null : rb);
                bodies.Add(body);
                bounds.Add(Bounds.From(obj, col));
                if (body.ActivePair) active.Add(index);
            }
            if (rb == null || col?.Static == true) continue;
            var velocity = rb.Velocity;
            if (actor != null)
            {
                var move = new Vector2(Input.GetAxis("Horizontal"), Input.GetAxis("Vertical"));
                if (move.LengthSquared() > 1) move = Vector2.Normalize(move);
                velocity.X = move.X * actor.Speed;
                velocity.Z = -move.Y * actor.Speed;
                if (actor.FaceMovement && move.LengthSquared() > .01f)
                    obj.Rotation = new(0, MathF.Atan2(-move.X, move.Y) / GameObject.Rad, 0);
                // Retain a press that arrived between fixed updates or just before landing.
                if (jumps.TryGetValue(obj, out float remaining))
                {
                    if (rb.Grounded) velocity.Y = actor.JumpSpeed;
                    if (rb.Grounded || remaining <= step) jumps.Remove(obj);
                    else jumps[obj] = remaining - step;
                }
            }
            rb.Grounded = false;
            if (rb.Gravity) velocity.Y -= 15 * step;
            rb.Velocity = velocity / (1 + Math.Max(0, rb.Drag) * step);
            moving.Add((obj, rb, index));
            if (index < 0) continue;
            // Limit motion to one local half-extent per substep. Keep script events,
            // gravity and input at the fixed rate and cap pathological high speeds.
            var half = Vector3.Max(bounds[index].Half, new(.01f));
            var travel = Vector3.Abs(rb.Velocity) * step / half;
            float max = Math.Max(travel.X, Math.Max(travel.Y, travel.Z));
            subdivisions = Math.Max(subdivisions, (int)Math.Min(24, MathF.Ceiling(max)));
        }

        for (int sub = 0; sub < subdivisions; sub++)
        {
            foreach (var (owner, body, index) in moving)
            {
                if (!owner.ActiveInHierarchy) continue;
                owner.TrySetWorldPosition(owner.WorldPosition + body.Velocity * (step / subdivisions));
                if (index >= 0) bounds[index] = Bounds.From(owner, bodies[index].Collider);
            }
            contacts.Clear();
            // A pair must contain a moving body or a trigger. Large levels pay
            // one transform per static collider and skip static solid pairs.
            bool native = broadphase.Prepare(bounds, active.Count);
            foreach (int candidate in active)
            {
                if (!bodies[candidate].Owner.ActiveInHierarchy) continue;
                for (int other = 0; other < bodies.Count; other++)
                {
                    if (native)
                    {
                        other = broadphase.Next(bounds, candidate, other);
                        if (other == bodies.Count) break;
                    }
                    else
                    {
                        if (candidate == other) continue;
                        var a = bounds[candidate];
                        var b = bounds[other];
                        var gap = Vector3.Abs(a.Center - b.Center) - (a.Half + b.Half);
                        if (gap.X > 0 || gap.Y > 0 || gap.Z > 0) continue;
                    }
                    if (other < candidate && bodies[other].ActivePair) continue;
                    Resolve(session, Math.Min(candidate, other), Math.Max(candidate, other), sub == 0);
                }
            }
            if (moving.Count != 0) WorldKitComponent.SupportTerrain(session.Scene);
            if (session.Scripts.HasScripts)
                foreach (var pair in previous)
                    if (!contacts.Contains(pair))
                        PairEvent(session,pair.A,pair.B,pair.Trigger ? "OnTriggerExit" : "OnCollisionExit");
            (previous, contacts) = (contacts, previous);
        }
    }

    static void PairEvent(PlaySession session, GameObject a, GameObject b, string method)
    {
        session.Scripts.Event(method,a,b);
        session.Scripts.Event(method,b,a);
    }

    void Resolve(PlaySession session, int i, int j, bool firstSubstep)
    {
        var a = bodies[i];
        var b = bodies[j];
        if (UnityEngine.Physics.Ignored(session,a.Owner,b.Owner)) return;
        if (!a.Owner.ActiveInHierarchy || !b.Owner.ActiveInHierarchy ||
            !Contact(bounds[i], bounds[j], out var n, out var depth)) return;
        bool trigger = a.Collider.Trigger || b.Collider.Trigger;
        var key = (a.Owner, b.Owner, trigger);
        contacts.Add(key);
        if (!trigger)
        {
            float ma = a.InverseMass, mb = b.InverseMass, sum = ma + mb;
            if (sum <= 0) return;
            var speed = Vector3.Dot((a.Rb?.Velocity ?? default) - (b.Rb?.Velocity ?? default), n);
            float e = Math.Clamp(Math.Max(a.Collider.Bounce, b.Collider.Bounce), 0, 1);
            float impulse = -(1 + e) * Math.Min(0, speed) / sum;
            if (ma > 0)
            {
                a.Owner.TrySetWorldPosition(a.Owner.WorldPosition + n * (depth * ma / sum));
                bounds[i] = Bounds.From(a.Owner, a.Collider);
                broadphase.Moved(i, bounds[i]);
                a.Rb!.Velocity += n * (impulse * ma);
                if (n.Y > .55f && a.Rb.Velocity.Y <= .05f) a.Rb.Grounded = true;
            }
            if (mb > 0)
            {
                b.Owner.TrySetWorldPosition(b.Owner.WorldPosition - n * (depth * mb / sum));
                bounds[j] = Bounds.From(b.Owner, b.Collider);
                broadphase.Moved(j, bounds[j]);
                b.Rb!.Velocity -= n * (impulse * mb);
                if (n.Y < -.55f && b.Rb.Velocity.Y <= .05f) b.Rb.Grounded = true;
            }
        }
        if (!previous.Contains(key))
        {
            session.Contact(a.Owner, b.Owner, trigger);
            session.Contact(b.Owner, a.Owner, trigger);
        }
        else if (firstSubstep && session.Scripts.HasScripts)
            PairEvent(session,a.Owner,b.Owner,trigger ? "OnTriggerStay" : "OnCollisionStay");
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

// Plan on the XZ plane around static colliders. Re-plan periodically as the goal moves.
public sealed class NavAgentComponent : GameComponent
{
    public string Target { get; set; } = "玩家";
    public float Speed { get; set; } = 2;
    public float CellSize { get; set; } = .5f;
    public float Radius { get; set; } = .25f;
    public float StopDistance { get; set; } = .8f;
    Queue<Vector3>? route;
    Vector3 plannedGoal;
    float wait;

    public override Component Clone() => new NavAgentComponent
    {
        Enabled = Enabled, Target = Target, Speed = Speed, CellSize = CellSize,
        Radius = Radius, StopDistance = StopDistance
    };

    public override void Start(GameObject owner) { wait = 0; route = null; }

    public override void Update(GameObject owner, float dt)
    {
        if (PlaySession.Current is not { } game || game.Find(Target) is not { ActiveInHierarchy: true } target) return;
        var goal = target.WorldPosition; goal.Y = owner.WorldPosition.Y;
        float stop = Math.Max(0, StopDistance);
        if (Vector3.Distance(goal, owner.WorldPosition) <= stop + 1e-4f) { route = null; return; }
        wait -= dt;
        if (route == null || wait <= 0 || Vector3.DistanceSquared(plannedGoal, goal) > Math.Max(.25f, CellSize * CellSize))
        {
            route = Plan(game.Scene, owner, target, goal);
            plannedGoal = goal;
            wait = route.Count == 0 ? .45f : 1.25f;
        }
        // A fast agent can consume more than one waypoint in a rendered frame.
        float budget = Math.Max(0, Speed) * dt;
        while (budget > 0 && route.TryPeek(out var point))
        {
            var position = owner.WorldPosition;
            var dir = point - position; dir.Y = 0;
            var length = dir.Length();
            if (length < .0001f) { route.Dequeue(); continue; }
            float distance = Vector3.Distance(position, goal);
            if (distance <= stop + 1e-4f) break;
            float step = Math.Min(length, Math.Min(budget, distance - stop));
            if (!owner.TrySetWorldPosition(position + dir * (step / length))) break;
            budget -= step;
            if (length <= step + .0001f) route.Dequeue();
        }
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

    Queue<Vector3> Plan(Scene scene, GameObject agent, GameObject target, Vector3 goal)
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
        foreach (var obj in scene.Objects)
        {
            if (obj == agent || obj == target || obj.Components.Count == 0 || !obj.ActiveInHierarchy ||
                obj.Get<ColliderComponent>() is not { Trigger: false } collider ||
                (!collider.Static && obj.Get<RigidBodyComponent>() != null)) continue;
            var b = Physics.Bounds.From(obj, collider);
            // Ignore floor tiles and overhead geometry. A pivot very slightly
            // inside its supporting surface should not block every grid cell.
            float top = b.Center.Y + b.Half.Y;
            if (top <= feet + .05f || b.Center.Y - b.Half.Y >= head) continue;
            if (top <= start.Y + .05f && Math.Abs(start.X - b.Center.X) < b.Half.X &&
                Math.Abs(start.Z - b.Center.Z) < b.Half.Z) continue;
            var half = b.Half + new Vector3(radius);
            obstacles.Add(new(b.Center.X - half.X, b.Center.X + half.X, b.Center.Z - half.Z, b.Center.Z + half.Z));
        }

        // For a clear line of sight we can walk straight there, with no grid allocation.
        if (!obstacles.Any(block => block.Cuts(start, goal))) return new Queue<Vector3>([goal]);

        // Every explored A* edge spans at most one cell per axis. Partition high
        // obstacle counts into bands so unrelated scenery isn't tested for every edge.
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

        var open = new PriorityQueue<(int x, int z), float>();
        var cost = new Dictionary<(int, int), int> { [default] = 0 };
        var from = new Dictionary<(int, int), (int, int)>();
        var closed = new HashSet<(int, int)>();
        Vector3 Pos((int x, int z) p) => start + new Vector3(p.x * cell, 0, p.z * cell);
        open.Enqueue(default, 0);
        ReadOnlySpan<(int, int)> offsets = [(1, 0), (-1, 0), (0, 1), (0, -1)];
        while (open.TryDequeue(out var p, out _) && cost.Count < 4096)
        {
            if (!closed.Add(p)) continue;
            var here = Pos(p);
            float remaining = Vector3.Distance(here, goal);
            if (remaining <= StopDistance || (remaining < .75f * cell && Clear(here, goal)))
            {
                var path = new Stack<Vector3>();
                if (remaining > StopDistance) path.Push(goal);
                for (; p != default; p = from[p]) path.Push(Pos(p));
                return new Queue<Vector3>(path);
            }
            foreach (var (dx, dz) in offsets)
            {
                var next = (p.x + dx, p.z + dz);
                int n = cost[p] + 1;
                if (cost.TryGetValue(next, out int known) && known <= n) continue;
                var point = Pos(next);
                // Test the entire edge. Thin fences can lie between cell centres.
                if (!Clear(here, point)) continue;
                cost[next] = n;
                from[next] = p;
                open.Enqueue(next, n + Vector3.Distance(point, goal) / cell);
            }
        }
        return new();
    }
}
