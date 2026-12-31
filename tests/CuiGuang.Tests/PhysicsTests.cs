using System.Numerics;
using CuiGuang;
using CuiGuang.Core;

public static class PhysicsTests
{
    const float Step = Time.fixedDeltaTime;

    static void Check(bool result, string message)
    {
        if (!result) throw new InvalidOperationException(message);
    }

    static GameObject Box(Scene scene, Vector3 position, Vector3 size, bool fixedBody = true)
    {
        var obj = new GameObject("碰撞体") { Position = position };
        obj.Add(new ColliderComponent { Static = fixedBody, Size = size });
        if (!fixedBody) obj.Add(new RigidBodyComponent { Drag = 0 });
        scene.Objects.Add(obj);
        return obj;
    }

    // These checks exercise the lightweight solver's exact one-step impulses and contact order.
    static PlaySession Begin(Scene scene, bool bepu = false)
    {
        var game = new PlaySession(scene);
        game.Start();
        game.Physics.UseBepu3D = bepu;
        return game;
    }

    public static void Run()
    {
        var owner = new GameObject("component lookup");
        owner.Add(new ColliderComponent { Enabled = false });
        var first = owner.Add(new ColliderComponent());
        var second = owner.Add(new ColliderComponent());
        Check(owner.Get<ColliderComponent>() == first && owner.Get<RigidBodyComponent>() == null, "Component lookup order");
        first.Enabled = false;
        Check(owner.Get<ColliderComponent>() == second, "Component lookup after disable");
        FixedRate();
        Character();
        Contacts();
        FastMotion();
        Triggers();
        Navigation();
        ManyStatics();
        OrderedContacts();
        CompoundContactAcrossGroups();
        NonFiniteNeighbor(bepu: false);
        NonFiniteNeighbor(bepu: true);
        Input.Sample([]); Input.Sample([]);
    }

    static void FixedRate()
    {
        static Vector3 Travel(int count, float frameTime)
        {
            var scene = new Scene();
            var o = Box(scene, Vector3.Zero, Vector3.One, false);
            var rb = o.Get<RigidBodyComponent>()!;
            rb.Gravity = false; rb.Velocity = new(2, -1, 1);
            using var game = Begin(scene);
            for (int i = 0; i < count; i++) game.Step(frameTime);
            Check(Time.deltaTime == frameTime, "FixedUpdate did not restore render delta");
            return o.WorldPosition;
        }
        var at120 = Travel(240, Step / 2);
        var at10 = Travel(20, .1f);
        Check(Vector3.Distance(at120, new(4, -2, 2)) < 1e-4f && at120 == at10, "Physics rate depends on rendering");
    }

    static void Character()
    {
        var scene = new Scene();
        var floor = Box(scene, new(0, -.1f, 0), new(20, .2f, 20));
        floor.Add(new RigidBodyComponent { Gravity = true, Velocity = new(0, 50, 0) });
        var player = Box(scene, new(0, .5f, 0), Vector3.One, false);
        player.Get<ColliderComponent>()!.Shape = CollisionShape.Sphere;
        var rb = player.Get<RigidBodyComponent>()!;
        var controls = player.Add(new CharacterComponent { Speed = 4, JumpSpeed = 6 });
        using var session = Begin(scene);
        session.Step(Step);
        Check(rb.Grounded && Math.Abs(player.Position.Y - .5f) < 1e-5f, "Standing sphere");
        Input.Sample(["Space", "W", "D"]);
        session.Step(Step / 2);
        Input.Sample(["W", "D"]);
        session.Step(Step / 2);
        Check(!rb.Grounded && rb.Velocity.Y > 5 && player.Position.Y > .5f, "Buffered jump between two fixed frames");
        Check(Math.Abs(new Vector2(rb.Velocity.X, rb.Velocity.Z).Length() - controls.Speed) < 1e-4f &&
            rb.Velocity.X > 0 && rb.Velocity.Z < 0, "Normalized diagonal input");
        Input.Sample([]);
        for (int i = 0; i < 10; i++) session.Step(Step);
        float before = rb.Velocity.Y;
        Input.Sample(["Space"]); session.Step(Step);
        Check(rb.Velocity.Y < before, "Cannot jump again in mid-air");
        Input.Sample([]);
        for (int i = 0; i < 100; i++) session.Step(Step);
        Check(rb.Grounded && Math.Abs(player.Position.Y - .5f) < 1e-5f && floor.Position.Y == -.1f,
            "Landing and immovable floor");
    }

    static void Contacts()
    {
        var scene = new Scene();
        var first = Box(scene, new(-.51f, 0, 0), Vector3.One, false);
        var other = Box(scene, new(.51f, 0, 0), Vector3.One, false);
        var a = first.Get<RigidBodyComponent>()!;
        var b = other.Get<RigidBodyComponent>()!;
        a.Gravity = b.Gravity = false;
        a.Velocity = new(3, 0, 0); b.Mass = 2;
        first.Get<ColliderComponent>()!.Bounce = 1;
        first.Add(new VisualLogicComponent { Event = EventKind.Collision, Action = GameAction.AddScore });
        using (var session = Begin(scene))
        {
            session.Step(Step);
            Check(Math.Abs(a.Velocity.X + 1) < 1e-4f && Math.Abs(b.Velocity.X - 2) < 1e-4f &&
                other.Position.X - first.Position.X >= .99999f && session.Score == 1,
                "Elastic unequal mass collision and enter event");
        }

        scene = new Scene();
        var ball = Box(scene, new(0, .55f, 0), Vector3.One, false);
        var rb = ball.Get<RigidBodyComponent>()!;
        rb.Gravity = false; rb.Velocity = new(0, -6, 0);
        ball.Get<ColliderComponent>()!.Shape = CollisionShape.Sphere;
        var floor = Box(scene, new(0, -.5f, 0), new(10, 1, 10));
        floor.Get<ColliderComponent>()!.Bounce = .75f;
        using var bounce = Begin(scene);
        bounce.Step(Step);
        Check(Math.Abs(rb.Velocity.Y - 4.5f) < 1e-4f && !rb.Grounded && ball.Position.Y >= .49999f, "Sphere bounce");
    }

    static void FastMotion()
    {
        var scene = new Scene();
        var projectile = Box(scene, new(-2, 0, 0), new(.4f), false);
        projectile.Get<ColliderComponent>()!.Shape = CollisionShape.Sphere;
        var rb = projectile.Get<RigidBodyComponent>()!;
        rb.Gravity = false; rb.Velocity = new(240, 0, 0);
        Box(scene, Vector3.Zero, new(.04f, 4, 4));
        using var session = Begin(scene);
        session.Step(Step);
        Check(projectile.Position.X <= -.2199f && rb.Velocity.X < .001f, "Fast object crossed a thin wall");
    }

    static void Triggers()
    {
        var scene = new Scene();
        var area = Box(scene, Vector3.Zero, new(2));
        area.Get<ColliderComponent>()!.Trigger = true;
        area.Add(new VisualLogicComponent { Event = EventKind.Trigger, Action = GameAction.AddScore });
        var other = Box(scene, Vector3.Zero, Vector3.One, false);
        other.Get<RigidBodyComponent>()!.Gravity = false;
        var hidden = Box(scene, Vector3.Zero, Vector3.One);
        hidden.Enabled = false;
        using var session = Begin(scene);
        for (int i = 0; i < 8; i++) session.Step(Step);
        Check(other.Position == Vector3.Zero && session.Score == 1, "Trigger entered repeatedly or applied impulse");
        other.Position = new(4, 0, 0); session.Step(Step);
        other.Position = Vector3.Zero; session.Step(Step);
        Check(session.Score == 2, "Missing trigger reentry");
    }

    static void Navigation()
    {
        var scene = new Scene();
        Box(scene, new(0, -.48f, 0), new(30, 1, 30)); // Ground top 0.02
        Box(scene, new(0, 3, 0), new(30, 1, 30));     // Overhead
        for (int i = 0; i < 100; i++)
            Box(scene, new(i % 10, .5f, 20 + i / 10), Vector3.One); // Distant obstacles in other grid bands
        Box(scene, new(.02f, .6f, 0), new(.04f, 1.2f, 2)); // Thin wall between cells
        var marker = Box(scene, new(-1, 0, 0), new(.3f, 2, 30));
        marker.Get<ColliderComponent>()!.Trigger = true;
        var target = Box(scene, new(3.19f, .5f, .07f), Vector3.One);
        target.Name = "目标";
        var mover = new GameObject("寻路") { Position = new(-3.25f, 0, 0) };
        var nav = mover.Add(new NavAgentComponent { Target = target.Name, Speed = 3.5f, Radius = .1f, CellSize = .5f, StopDistance = .02f });
        scene.Objects.Add(mover);
        using var session = Begin(scene);
        float widest = 0;
        for (int i = 0; i < 300; i++)
        {
            session.Step(Step);
            widest = Math.Max(widest, Math.Abs(mover.Position.Z));
            Check(Math.Abs(mover.Position.X - .02f) >= .1199f || Math.Abs(mover.Position.Z) >= 1.0999f,
                "A* crossed a thin wall or ignored clearance");
        }
        float Distance() => new Vector2(mover.Position.X - target.Position.X, mover.Position.Z - target.Position.Z).Length();
        Check(widest > 1.09f && Distance() <= nav.StopDistance + .001f, $"Navigation failed to arrive ({Distance()})");
        target.Position += new Vector3(0, 0, 1.05f);
        for (int i = 0; i < 60; i++) session.Step(Step);
        Check(Distance() <= nav.StopDistance + .001f, "Moving goal");
    }

    static void ManyStatics()
    {
        var scene = new Scene();
        for (int i = 0; i < 3000; i++)
            Box(scene, new(3 + i % 100, 0, i / 100), Vector3.One);
        var player = Box(scene, new(0, .5f, 0), Vector3.One, false);
        Box(scene, new(0, -.5f, 0), new(10, 1, 10));
        using var session = Begin(scene);
        for (int i = 0; i < 12; i++) session.Step(Step);
        Check(player.Get<RigidBodyComponent>()!.Grounded && player.Position == new Vector3(0, .5f, 0), "Static world collision");
    }

    static void OrderedContacts()
    {
        // The first contact pushes the mover into a previously separate collider
        // at the end of the array. A single frozen pair list would miss it.
        var scene = new Scene();
        var mover = Box(scene, new(.75f, 0, 0), Vector3.One, false);
        mover.Get<RigidBodyComponent>()!.Gravity = false;
        mover.Add(new VisualLogicComponent { Event = EventKind.Collision, Action = GameAction.AddScore });
        Box(scene, Vector3.Zero, Vector3.One);
        for (int i = 0; i < 143; i++)
        {
            var box = Box(scene, new(5 + i * 2, 0, 0), Vector3.One, i >= 7);
            if (i < 7) box.Get<RigidBodyComponent>()!.Gravity = false;
        }
        Box(scene, new(1.89f, 0, 0), Vector3.One);
        using var session = Begin(scene);
        session.Step(Step);
        Check(session.Score == 2 && Math.Abs(mover.Position.X - .89f) < .00001f,
            "A later contact used stale bounds or changed order");
    }

    static void CompoundContactAcrossGroups()
    {
        // Body 0 pushes body 15 to the right. Its sensor at index 16 is
        // in a different group and only now overlaps detector 1.
        var scene = new Scene();
        var pusher = Box(scene, Vector3.Zero, Vector3.One, false);
        pusher.Get<RigidBodyComponent>()!.Gravity = false;
        var detector = Box(scene, new(11.625f, 0, 0), Vector3.One);
        detector.Get<ColliderComponent>()!.Trigger = true;
        for (int i = 2; i < 15; i++) Box(scene, new(-4 * i, 0, 0), Vector3.One);
        var compound = Box(scene, new(.5f, 0, 0), Vector3.One, false);
        compound.Get<RigidBodyComponent>()!.Gravity = false;
        compound.Add(new ColliderComponent { Center = new(10, 0, 0), Size = Vector3.One, Trigger = true });
        for (int i = 17; i < 129; i++)
        {
            var filler = Box(scene, new(-4 * i, 0, 0), Vector3.One);
            if (i < 21) filler.Get<ColliderComponent>()!.Trigger = true;
        }
        using var game = Begin(scene);
        int entered = 0;
        game.ContactEntered += (owner, other, trigger) =>
        {
            if (owner == detector && other == compound && trigger) entered++;
        };
        game.Step(Step);
        Check(entered == 1, "Correcting a compound body did not update its sensor in the next group");
    }

    static void NonFiniteNeighbor(bool bepu)
    {
        // One invalid script transform must not hide the floor in its group.
        var scene = new Scene();
        Box(scene, Vector3.Zero, Vector3.One);
        Box(scene, new(float.NaN, 100, 0), Vector3.One);
        for (int i = 2; i < 128; i++) Box(scene, new(100 + 2 * i, 0, 0), Vector3.One);
        var player = Box(scene, Vector3.UnitY, Vector3.One, false);
        for (int i = 0; i < 7; i++) Box(scene, new(500 + 2 * i, 0, 0), Vector3.One, false);
        using var game = Begin(scene, bepu);
        game.Step(Step);
        // Bepu resolves contacts with a spring, allowing slight compression at rest.
        bool supported = bepu ? Vector3.Distance(player.Position, Vector3.UnitY) < .001f : player.Position == Vector3.UnitY;
        Check(player.Get<RigidBodyComponent>()!.Grounded && supported,
            "Non-finite collider suppressed an unrelated floor contact");
    }
}
