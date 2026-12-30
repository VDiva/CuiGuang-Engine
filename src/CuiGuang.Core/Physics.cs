using System.Numerics;

namespace CuiGuang.Core;

internal sealed class Physics
{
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
    }
    readonly List<Body> bodies = [];
    HashSet<(GameObject, GameObject)> previous = [], contacts = [];
    readonly HashSet<GameObject> jumps = [];
    float accumulated;

    public void Step(PlaySession session, float dt)
    {
        if (Input.GetKeyDown("Space"))
            foreach (var obj in session.Scene.Objects)
                if (obj.ActiveInHierarchy && obj.Get<CharacterComponent>() != null) jumps.Add(obj);
        accumulated += Math.Min(.1f, dt);
        while (accumulated >= Time.fixedDeltaTime)
        {
            session.Scripts.Event("FixedUpdate");
            Tick(session, Time.fixedDeltaTime);
            accumulated -= Time.fixedDeltaTime;
        }
    }

    void Tick(PlaySession session, float step)
    {
        bodies.Clear();
        foreach (var obj in session.Scene.Objects)
        {
            if (!obj.ActiveInHierarchy) continue;
            var rb = obj.Get<RigidBodyComponent>();
            var col = obj.Get<ColliderComponent>();
            if (col != null) bodies.Add(new(obj, col, rb));
            if (rb == null || col?.Static == true) continue;
            var velocity = rb.Velocity;
            if (obj.Get<CharacterComponent>() is { } actor)
            {
                var move = new Vector2(Input.GetAxis("Horizontal"), Input.GetAxis("Vertical"));
                if (move.LengthSquared() > 1) move = Vector2.Normalize(move);
                velocity.X = move.X * actor.Speed;
                velocity.Z = -move.Y * actor.Speed;
                if (actor.FaceMovement && move.LengthSquared() > .01f)
                    obj.Rotation = new(0, MathF.Atan2(-move.X, move.Y) / GameObject.Rad, 0);
                if (rb.Grounded && jumps.Contains(obj)) velocity.Y = actor.JumpSpeed;
            }
            rb.Grounded = false;
            if (rb.Gravity) velocity.Y -= 15 * step;
            rb.Velocity = velocity / (1 + Math.Max(0, rb.Drag) * step);
            obj.TrySetWorldPosition(obj.WorldPosition + rb.Velocity * step);
        }
        jumps.Clear();
        contacts.Clear();
        for (int i = 0; i < bodies.Count; i++)
        {
            var a = bodies[i];
            if (!a.Owner.ActiveInHierarchy) continue;
            for (int j = i + 1; j < bodies.Count; j++)
            {
                var b = bodies[j];
                if (!b.Owner.ActiveInHierarchy || !a.Owner.ActiveInHierarchy) continue;
                bool trigger = a.Collider.Trigger || b.Collider.Trigger;
                float sum = a.InverseMass + b.InverseMass;
                if (sum == 0 && !trigger) continue;
                if (!Contact(Bounds.From(a.Owner, a.Collider), Bounds.From(b.Owner, b.Collider), out var n, out var depth)) continue;
                var key = (a.Owner, b.Owner);
                contacts.Add(key);
                if (!trigger)
                {
                    if (a.InverseMass > 0) a.Owner.TrySetWorldPosition(a.Owner.WorldPosition + n * (depth * a.InverseMass / sum));
                    if (b.InverseMass > 0) b.Owner.TrySetWorldPosition(b.Owner.WorldPosition - n * (depth * b.InverseMass / sum));
                    var speed = Vector3.Dot((a.Rb?.Velocity ?? default) - (b.Rb?.Velocity ?? default), n);
                    float e = Math.Clamp(Math.Max(a.Collider.Bounce, b.Collider.Bounce), 0, 1);
                    float impulse = -(1 + e) * Math.Min(0, speed) / sum;
                    if (a.InverseMass > 0)
                    {
                        a.Rb!.Velocity += n * (impulse * a.InverseMass);
                        if (n.Y > .55f) a.Rb.Grounded = true;
                    }
                    if (b.InverseMass > 0)
                    {
                        b.Rb!.Velocity -= n * (impulse * b.InverseMass);
                        if (n.Y < -.55f) b.Rb.Grounded = true;
                    }
                }
                if (!previous.Contains(key))
                {
                    session.Contact(a.Owner, b.Owner, trigger);
                    session.Contact(b.Owner, a.Owner, trigger);
                }
            }
        }
        (previous, contacts) = (contacts, previous);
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
    float wait;
    public override void Start(GameObject owner) { wait = 0; route = new(); }
    public override void Update(GameObject owner, float dt)
    {
        if (PlaySession.Current is not { } game || game.Find(Target) is not { } target) return;
        var goal = target.WorldPosition; goal.Y = owner.WorldPosition.Y;
        if (Vector3.Distance(goal, owner.WorldPosition) <= StopDistance) return;
        if ((wait -= dt) <= 0)
        {
            route = Plan(game.Scene, owner, goal);
            wait = .45f;
        }
        if (route == null || !route.TryPeek(out var point)) return;
        var dir = point - owner.WorldPosition; dir.Y = 0;
        var len = dir.Length();
        float step = Math.Min(len, Math.Max(0, Speed) * dt);
        if (len > .001f) owner.TrySetWorldPosition(owner.WorldPosition + dir * (step / len));
        if (len <= step + .005f) route.Dequeue();
    }
    Queue<Vector3> Plan(Scene scene, GameObject agent, Vector3 goal)
    {
        var start = agent.WorldPosition;
        float cell = Math.Clamp(CellSize, .15f, 5);
        var obstacles = new List<Physics.Bounds>();
        foreach (var obj in scene.Objects)
        {
            if (obj == agent || !obj.ActiveInHierarchy || obj.Get<ColliderComponent>() is not { Trigger:false } c
                || (!c.Static && obj.Get<RigidBodyComponent>() != null)) continue;
            var b = Physics.Bounds.From(obj, c);
            if (Math.Abs(start.Y - b.Center.Y) < b.Half.Y) obstacles.Add(b);
        }
        var open = new PriorityQueue<(int x, int z), float>();
        var cost = new Dictionary<(int,int), int> { [default] = 0 };
        var from = new Dictionary<(int,int), (int,int)>();
        Vector3 Pos((int x, int z) p) => start + new Vector3(p.x * cell, 0, p.z * cell);
        open.Enqueue(default, 0);
        ReadOnlySpan<(int,int)> offsets = [(1,0),(-1,0),(0,1),(0,-1)];
        while (open.TryDequeue(out var p, out _) && cost.Count < 4096)
        {
            if (Vector3.Distance(Pos(p), goal) < .75f * cell)
            {
                var path = new Stack<Vector3>();
                for (; p != default; p = from[p]) path.Push(Pos(p));
                return new Queue<Vector3>(path);
            }
            foreach (var (dx,dz) in offsets)
            {
                var next = (p.x + dx, p.z + dz);
                int n = cost[p] + 1;
                if (cost.TryGetValue(next, out int known) && known <= n) continue;
                var point = Pos(next);
                bool blocked = false;
                foreach (var b in obstacles)
                    if (Math.Abs(point.X - b.Center.X) < b.Half.X + Radius && Math.Abs(point.Z - b.Center.Z) < b.Half.Z + Radius)
                    { blocked = true; break; }
                if (blocked) continue;
                cost[next] = n;
                from[next] = p;
                open.Enqueue(next, n + Vector3.Distance(point, goal) / cell);
            }
        }
        return new();
    }
}
