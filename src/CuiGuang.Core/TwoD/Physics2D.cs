using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;

namespace CuiGuang.Core;

public enum CollisionShape2D { Box, Circle }

[ComponentDiscriminator("rigidbody2D")]
[DisallowMultipleComponent]
public sealed class Rigidbody2DComponent : GameComponent
{
    public Vector2 Velocity { get; set; }
    public float Mass { get; set; } = 1;
    public float GravityScale { get; set; } = 1;
    public float Drag { get; set; }
    public bool Kinematic { get; set; }
    [JsonIgnore] public bool Grounded { get; internal set; }
    public void AddImpulse(Vector2 impulse)
    {
        if (!Kinematic) Velocity += impulse / Math.Max(.001f, Mass);
    }
    public override void ResetRuntimeState() => Grounded = false;
}

[ComponentDiscriminator("collider2D")]
public sealed class Collider2DComponent : GameComponent
{
    [JsonIgnore] public GameObject? Owner { get; internal set; }
    [JsonIgnore] public TilemapComponent? Terrain { get; internal set; }
    public CollisionShape2D Shape { get; set; }
    public Vector2 Size { get; set; } = Vector2.One;
    public Vector2 Offset { get; set; }
    public float Radius { get; set; } = .5f;
    public bool Trigger { get; set; }
    public float Bounce { get; set; }
    public float Friction { get; set; } = .25f;
    public override void ResetRuntimeState() { Owner = null; Terrain = null; }
}

public readonly record struct Collision2D(GameObject Other, Collider2DComponent? Collider)
{
    public Collision2D(GameObject other) : this(other, other.Get<Collider2DComponent>()) { }
    public Rigidbody2DComponent? Body => Other.Get<Rigidbody2DComponent>();
}

public sealed partial class PlaySession
{
    public Physics2D Physics2D { get; } = new();
    public event Action<GameObject, GameObject, bool>? ContactEntered2D, ContactStayed2D, ContactExited2D;

    internal void Contact2D(GameObject a, GameObject b, Collider2DComponent other, bool trigger, int phase)
    {
        var method = (trigger, phase) switch
        {
            (true, 0) => "OnTriggerEnter2D", (true, 1) => "OnTriggerStay2D", (true, _) => "OnTriggerExit2D",
            (false, 0) => "OnCollisionEnter2D", (false, 1) => "OnCollisionStay2D", _ => "OnCollisionExit2D"
        };
        Scripts.Event(method, a, b, other);
        var callback = phase == 0 ? ContactEntered2D : phase == 1 ? ContactStayed2D : ContactExited2D;
        callback?.Invoke(a, b, trigger);
    }
}

/// <summary>Fixed-step XY dynamics, independent of the selected 3D backend. Z is preserved.</summary>
public sealed partial class Physics2D
{
    public Vector2 Gravity { get; set; } = new(0, -9.81f);
    readonly record struct Pair(GameObject A, GameObject B, Collider2DComponent First, Collider2DComponent Second, bool Trigger);
    HashSet<Pair> previous = [], contacts = [];
    readonly List<Shape> shapes = [];
    (float Left, int Index, int Next)[] sweep = [];
    readonly List<(GameObject Owner, Rigidbody2DComponent Body)> moving = [];
    readonly record struct Shape(GameObject Owner, int Order, Rigidbody2DComponent? Body, Collider2DComponent Collider,
        Vector2 Offset, Vector2 Half, Vector2 X, Vector2 Y, Vector2 Extents)
    {
        public bool Trigger => Collider.Trigger;
        public bool Circle => Collider.Shape == CollisionShape2D.Circle;
        public float Weight => Body is { Kinematic: false } body ? 1f / Math.Max(.001f, body.Mass) : 0;
        public Vector2 Center
        {
            get
            {
                var position = Owner.WorldPosition;
                return new Vector2(position.X, position.Y) + Offset;
            }
        }
        public float Project(Vector2 axis) => Math.Abs(Vector2.Dot(axis, X)) * Half.X + Math.Abs(Vector2.Dot(axis, Y)) * Half.Y;
    }

    static void Add(List<Shape> shapes, GameObject owner, int order, Rigidbody2DComponent? body, Collider2DComponent collider,
        ReadOnlySpan<(Vector2 Center, Vector2 Size)> runs = default, float tileSize = 1)
    {
        collider.Owner = owner;
        // All solid runs of a tilemap share the same world axes for this step.
        var matrix = owner.World;
        var u = new Vector2(matrix.M11, matrix.M12);
        var v = new Vector2(matrix.M21, matrix.M22);
        var scale = new Vector2(u.Length(), v.Length());
        if (!(scale.X > 1e-6f && scale.Y > 1e-6f)) return;
        var x = u / scale.X;
        var y = v / scale.Y;
        int count = runs.IsEmpty ? 1 : runs.Length;
        for (int i = 0; i < count; i++)
        {
            var center = runs.IsEmpty ? collider.Offset : runs[i].Center * tileSize;
            var size = runs.IsEmpty ? collider.Size : runs[i].Size * tileSize;
            var offset = u * center.X + v * center.Y;
            var half = Vector2.Max(Vector2.Abs(size) * scale / 2, new Vector2(.0001f));
            var extents = Vector2.Abs(x) * half.X + Vector2.Abs(y) * half.Y;
            if (collider.Shape == CollisionShape2D.Circle)
                half = extents = new Vector2(Math.Max(.0001f, collider.Radius * Math.Max(scale.X, scale.Y)));
            shapes.Add(new(owner, order, body, collider, offset, half, x, y, extents));
        }
    }

    internal void Step(PlaySession session, float dt, bool knownEmpty = false)
    {
        shapes.Clear();
        moving.Clear();
        terrain.Clear();
        int runCount = 0;
        LastTileChunksSkipped = 0;
        var objects = session.Scene.Objects;
        // An empty input still has to release terrain and send contact exits.
        int count = knownEmpty ? 0 : objects.Count;
        for (int i = 0; i < count; i++)
        {
            var obj = objects[i];
            // The public list can change in a 3D contact callback, even without a
            // scene version change. Scan it once for owners without 2D components.
            var components = obj.Components;
            int first = 0;
            while (first < components.Count &&
                components[first] is not (Rigidbody2DComponent or Collider2DComponent or TilemapComponent))
                first++;
            if (first == components.Count || !obj.ActiveInHierarchy) continue;
            var body = obj.Get<Rigidbody2DComponent>();
            if (body != null)
            {
                body.Grounded = false;
                if (!body.Kinematic)
                    body.Velocity = (body.Velocity + Gravity * (body.GravityScale * dt)) / (1 + dt * Math.Max(0, body.Drag));
                moving.Add((obj, body));
            }
            for (int j = first; j < components.Count; j++)
            {
                var component = components[j];
                if (component is Collider2DComponent { Enabled: true } col)
                    Add(shapes, obj, i, body, col);
                else if (component is TilemapComponent { Enabled: true } map && (uint)map.SolidLayer < map.Layers &&
                    map.CollisionRuns() is { Length: > 0 } runs)
                {
                    var collider = map.TerrainCollider;
                    collider.Owner = obj;
                    if (body == null &&
                        collider is { Trigger:false, Shape:CollisionShape2D.Box } && Stationary(obj))
                    {
                        terrain.Add(new(obj,i,shapes.Count,collider,runs,map.CollisionRevision,map.TileSize,obj.World,obj.Parent));
                        runCount += runs.Length;
                    }
                    else
                        Add(shapes, obj, i, body, collider, runs.Span, map.TileSize);
                }
            }
        }
        int substeps = 1;
        bool canPair = false;
        foreach (ref readonly var shape in CollectionsMarshal.AsSpan(shapes))
        {
            canPair |= shape.Body != null || shape.Trigger;
            if (shape.Body is { } body)
            {
                float unit = Math.Max(.01f, Math.Min(shape.Half.X, shape.Half.Y));
                substeps = Math.Max(substeps, (int)Math.Min(24, MathF.Ceiling(dt * body.Velocity.Length() / unit)));
            }
        }
        // No dynamic body or trigger means no pairs. Still process previous
        // contacts below so disabling the final body sends its exit events.
        bool indexed = false;
        var source = shapes;
        if (runCount > 0 && canPair)
        {
            var cache = PrepareTerrain(runCount);
            source = cache.Combined;
            indexed = runCount >= 128 && substeps == 1 && IndependentShapes();
            if (substeps > 1 && MissesTerrain(cache,substeps,dt)) canPair = false;
        }
        else tileSweep?.ReleaseActors(terrain);
        for (int sub = 0; sub < substeps; sub++)
        {
            foreach (var (owner, body) in moving)
                if (owner.ActiveInHierarchy) owner.TrySetWorldPosition(owner.WorldPosition + new Vector3(body.Velocity * (dt / substeps), 0));
            contacts.Clear();
            if (indexed) FindTerrainContacts(session.Physics, tileSweep!);
            else if (canPair && source.Count > 1) FindContacts(session.Physics,source,sub == 0);
            foreach (var pair in contacts)
            {
                bool stayed = previous.Contains(pair);
                if (!stayed || sub == 0) Send(pair, stayed ? 1 : 0);
            }
            foreach (var pair in previous)
                if (!contacts.Contains(pair)) Send(pair, 2);
            (contacts, previous) = (previous, contacts);
        }
        void Send(Pair pair, int phase)
        {
            session.Contact2D(pair.A, pair.B, pair.Second, pair.Trigger, phase);
            session.Contact2D(pair.B, pair.A, pair.First, pair.Trigger, phase);
        }
    }

    void FindContacts(Physics physics, List<Shape> source, bool firstSubstep)
    {
        var items = CollectionsMarshal.AsSpan(source);
        if (sweep.Length < items.Length) sweep = new (float, int, int)[source.Capacity];
        var order = sweep.AsSpan(0, items.Length);
        SortSweep(items,order,firstSubstep);
        SolveContacts(physics,items,order,[],default);
    }

    static void SortSweep(ReadOnlySpan<Shape> items, Span<(float Left,int Index,int Next)> order, bool firstSubstep)
    {
        // The old in-place sort used the preceding substep's order for ties.
        // Cache one sort key per shape, but use live positions in the solver.
        for (int i = 0; i < order.Length; i++)
        {
            int index = firstSubstep ? i : order[i].Index;
            ref readonly var shape = ref items[index];
            order[i] = (shape.Center.X - shape.Extents.X, index, 0);
        }
        order.Sort(static (a, b) => a.Left.CompareTo(b.Left));

        // Link runs of stationary terrain to the next potential partner. A
        // parented shape may move when a contact corrects its ancestor.
        int next = order.Length;
        for (int i = order.Length - 1; i >= 0; i--)
        {
            ref readonly var shape = ref items[order[i].Index];
            if (shape.Body != null || shape.Trigger || shape.Owner.Parent != null) next = i;
            order[i].Next = next;
        }
    }

    void SolveContacts(Physics physics, ReadOnlySpan<Shape> items, ReadOnlySpan<(float Left,int Index,int Next)> order,
        ReadOnlySpan<SweepChunk> chunks, Extent actors)
    {
        for (int i = 0; i < order.Length; i++)
        {
            if (!chunks.IsEmpty && i % ChunkSize == 0)
            {
                ref readonly var chunk = ref chunks[i / ChunkSize];
                if (!chunk.HasActor && !chunk.Area.Overlaps(actors))
                {
                    LastTileChunksSkipped++;
                    i += ChunkSize - 1;
                    continue;
                }
            }
            ref readonly var a = ref items[order[i].Index];
            for (int j = i + 1; j < order.Length; j++)
            {
                var center = a.Center;
                float right = center.X + a.Extents.X + .00001f;
                if (order[i].Next != i && order[j].Next != j)
                {
                    j = order[j].Next;
                    // Preserve the early-out of the ordered sweep even if the
                    // next mover was displaced to the left after sorting.
                    if (j == order.Length || order[j - 1].Left > right) break;
                }
                ref readonly var b = ref items[order[j].Index];
                var other = b.Center;
                if (other.X - b.Extents.X > right) break;
                if (a.Owner == b.Owner || !physics.GetLayerCollision(a.Owner.Layer, b.Owner.Layer) ||
                    a.Body == null && b.Body == null && !a.Trigger && !b.Trigger ||
                    Math.Abs(center.Y - other.Y) > a.Extents.Y + b.Extents.Y + .00001f) continue;
                if (!Contact(a, b, center - other, out var normal, out var penetration)) continue;
                bool trigger = a.Trigger || b.Trigger;
                contacts.Add(a.Order < b.Order ? new(a.Owner, b.Owner, a.Collider, b.Collider, trigger)
                    : new(b.Owner, a.Owner, b.Collider, a.Collider, trigger));
                if (!trigger)
                {
                    Resolve(a, b, normal, penetration);
                    if (!chunks.IsEmpty && penetration > 0)
                    {
                        // A preceding correction may push an actor into a later chunk.
                        if (a.Body != null) actors.IncludeBody(items,order[i].Index);
                        if (b.Body != null) actors.IncludeBody(items,order[j].Index);
                    }
                }
            }
        }
    }

    // Minimum translation axis, always pointing from B towards A.
    static bool Contact(in Shape a, in Shape b, Vector2 delta, out Vector2 normal, out float depth)
    {
        if (a.Circle && b.Circle)
        {
            float length = delta.Length();
            depth = a.Half.X + b.Half.X - length;
            normal = length < 1e-6f ? Vector2.UnitY : delta / length;
            return depth >= -.00001f;
        }
        if (a.Circle || b.Circle)
        {
            var box = a.Circle ? b : a;
            float radius = a.Circle ? a.Half.X : b.Half.X;
            var local = new Vector2(Vector2.Dot(delta, box.X), Vector2.Dot(delta, box.Y));
            var gap = local - Vector2.Clamp(local, -box.Half, box.Half);
            float distance = gap.Length();
            if (distance > 1e-6f)
            {
                normal = (box.X * gap.X + box.Y * gap.Y) / distance;
                depth = radius - distance;
                return depth >= -.00001f;
            }
            var inside = box.Half - Vector2.Abs(local);
            normal = inside.X < inside.Y ? box.X * MathF.CopySign(1, local.X) : box.Y * MathF.CopySign(1, local.Y);
            depth = Math.Min(inside.X, inside.Y) + radius;
            return true;
        }
        normal = Vector2.Zero;
        depth = float.PositiveInfinity;
        ReadOnlySpan<Vector2> axes = [a.X, a.Y, b.X, b.Y];
        foreach (var axis in axes)
        {
            float d = Vector2.Dot(delta, axis);
            float penetration = a.Project(axis) + b.Project(axis) - Math.Abs(d);
            if (penetration < -.00001f) return false;
            if (penetration >= depth) continue;
            depth = penetration;
            normal = d < 0 ? -axis : axis;
        }
        return true;
    }

    static void Resolve(Shape a, Shape b, Vector2 normal, float depth)
    {
        float total = a.Weight + b.Weight;
        if (total == 0) return;
        var relative = (a.Body?.Velocity ?? default) - (b.Body?.Velocity ?? default);
        float bounce = Math.Clamp(Math.Max(a.Collider.Bounce, b.Collider.Bounce), 0, 1);
        float impulse = -(1 + bounce) * Math.Min(0, Vector2.Dot(relative, normal)) / total;
        float limit = MathF.Sqrt(Math.Max(0, a.Collider.Friction * b.Collider.Friction)) * impulse;
        var tangent = new Vector2(-normal.Y, normal.X);
        var force = normal * impulse - tangent * Math.Clamp(Vector2.Dot(relative, tangent) / total, -limit, limit);
        Correct(a, 1);
        Correct(b, -1);
        void Correct(Shape shape, float sign)
        {
            if (shape.Weight == 0) return;
            float k = sign * shape.Weight;
            if (depth > 0) shape.Owner.TrySetWorldPosition(shape.Owner.WorldPosition + new Vector3(normal * (depth * k / total), 0));
            shape.Body!.Velocity += force * k;
            if (normal.Y * sign > .55f && shape.Body.Velocity.Y <= .05f) shape.Body.Grounded = true;
        }
    }
}
