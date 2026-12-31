using System.Numerics;
using CuiGuang;
using CuiGuang.Core;
using CuiGuang.Core.PhysicsEngine;

static class ActionMotorChecks
{
    const float Dt = Time.fixedDeltaTime;
    static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    public static void Run()
    {
        foreach (bool bepu in new[] { false, true })
        {
            Movement(bepu);
            CameraAndWalls(bepu);
            Platform(bepu);
            Stairs(bepu, .25f, .3f, false, true);
            Stairs(bepu, .25f, .3f, false, true, CollisionShape.Capsule);
            Stairs(bepu, .25f, .3f, true, false);
            Stairs(bepu, .55f, .3f, false, false);
            Stairs(bepu, .25f, 0, false, false);
            JumpGrace(bepu);
            Tether(bepu);
            Preview(bepu);
        }
        Anchors();
        Console.WriteLine("PASS  independent character motion, impulses, platforms, jumps, capsule, ropes and static anchors");
    }

    static PlaySession Start(Scene scene, bool bepu)
    {
        var session = new PlaySession(scene);
        session.Start();
        session.Physics.UseBepu3D = bepu;
        return session;
    }

    static GameObject Player(Scene scene, Vector3 position, bool gravity = false)
    {
        var player = new GameObject($"p{scene.Objects.Count}") { Position = position };
        player.Add(new RigidBodyComponent { Gravity = gravity, Drag = 0 });
        player.Add(new ColliderComponent { Shape = CollisionShape.Capsule, Size = new(1, 2, 1) });
        player.Add(new CharacterComponent { UseLocalInput = false });
        scene.AddObject(player);
        return player;
    }

    static GameObject Floor(Scene scene)
    {
        var floor = new GameObject("platform") { Position = new(0, -.5f, 0) };
        floor.Add(new ColliderComponent { Static = true, Size = new(10, 1, 10) });
        scene.AddObject(floor);
        return floor;
    }

    static void Movement(bool bepu)
    {
        var scene = new Scene();
        var player = Player(scene, default);
        var other = Player(scene, new(0, 0, -8));
        var actor = player.Get<CharacterComponent>()!;
        var body = player.Get<RigidBodyComponent>()!;
        var second = other.Get<CharacterComponent>()!;
        using var session = Start(scene, bepu);
        body.AddImpulse(new(8, 3, 0));
        second.SetInput(Vector2.UnitY);
        second.Acceleration = 60;
        second.AirControl = .5f;
        session.Step(Dt);
        Check(Vector3.Distance(body.Velocity, new(8, 3, 0)) < 1e-5f, "character impulse");
        Check(Math.Abs(second.MoveVelocity.Z + .5f) < 1e-5f, "independent input, air control and acceleration");
        actor.SetInput(Vector2.UnitX);
        for (int i = 0; i < 80; i++) session.Step(Dt);
        Check(Math.Abs(body.Velocity.X - 12) < 1e-4f, "no accumulated movement");
        actor.SetInput(Vector2.Zero);
        session.Step(Dt);
        Check(Math.Abs(body.Velocity.X - 8) < 1e-4f, "release input, preserve impulse");

        if (!bepu) return;
        Check(session.Physics.TryGetBepuBody(player, out var handle), "actor handle");
        var world = session.Physics.BepuBackend!;
        var corner = player.WorldPosition + new Vector3(.45f, .95f, -2);
        Check(!world.Raycast(corner, Vector3.UnitZ, 4, out _), "rounded capsule end");
        Check(world.Raycast(corner - Vector3.UnitY, Vector3.UnitZ, 4, out _), "capsule cylinder");
        world.ApplyImpulse(handle, new(-3, 0, 0));
        session.Step(Dt);
        Check(Math.Abs(body.Velocity.X - 5) < 1e-4f, "native actor impulse");
    }

    static void CameraAndWalls(bool bepu)
    {
        var scene = new Scene();
        var player = Player(scene, default);
        var child = new GameObject("hat") { Position = new(0, 0, 2) };
        child.Add(new ColliderComponent { Static = true });
        scene.AddObject(child);
        Check(scene.Reparent(child, player, false), "ignore child setup");
        var wall = new GameObject("wall") { Position = new(0, 0, 4) };
        wall.Add(new ColliderComponent { Static = true, Size = new(12, 6, 1) });
        scene.AddObject(wall);
        var camera = new GameObject("camera") { Rotation = new(0, 90, 0) };
        camera.Add(new CameraComponent());
        scene.AddObject(camera);
        using var session = Start(scene, bepu);
        session.Step(Dt);
        Check(Physics.SphereCast(scene, default, .2f, Vector3.UnitZ, out var hit, 10, ignore: player) &&
              hit.Object == wall, "ignore camera target hierarchy");
        if (bepu)
            Check(session.Physics.BepuBackend!.SphereCast(default, .2f, Vector3.UnitZ, 10, out hit, ignore: player) &&
                  hit.Object == wall, "Bepu ignore camera target hierarchy");
        child.Enabled = false;
        var actor = player.Get<CharacterComponent>()!;
        actor.CameraRelative = true;
        actor.SetInput(Vector2.UnitY);
        session.Step(Dt);
        Check(actor.MoveVelocity.X < -3.9f, "camera-relative input");
        actor.CameraRelative = false;
        actor.SetInput(-Vector2.UnitY);
        for (int i = 0; i < 80; i++) session.Step(Dt);
        float rest = player.Position.Z;
        actor.SetInput(default);
        for (int i = 0; i < 10; i++) session.Step(Dt);
        Check(rest > 2.9f && Math.Abs(player.Position.Z - rest) < .02f, "no reverse recoil after contact");
    }

    static void Stairs(bool bepu, float height, float limit, bool overhead, bool climb,
        CollisionShape shape = CollisionShape.Box)
    {
        var scene = new Scene();
        Floor(scene);
        var step = new GameObject("step") { Position = new(0, height * .5f, -2.5f) };
        step.Add(new ColliderComponent { Static = true, Size = new(4, height, 3) });
        scene.AddObject(step);
        if (overhead)
        {
            var ceiling = new GameObject("ceiling") { Position = new(0, 2.3f, -1) };
            ceiling.Add(new ColliderComponent { Static = true, Size = new(4, .4f, 5) });
            scene.AddObject(ceiling);
        }
        var player = Player(scene, new(0, 1, 0), true);
        player.Get<ColliderComponent>()!.Shape = shape;
        var actor = player.Get<CharacterComponent>()!;
        actor.StepHeight = limit;
        using var session = Start(scene, bepu);
        session.Step(Dt);
        actor.SetInput(Vector2.UnitY);
        for (int i = 0; i < 33; i++) session.Step(Dt);
        Check(climb
            ? player.Position.Z < -1.55f && Math.Abs(player.Position.Y - 1 - height) < .03f
            : player.Position.Z > -.57f && Math.Abs(player.Position.Y - 1) < .03f,
            $"stair bepu={bepu} shape={shape} height={height} limit={limit} overhead={overhead} at {player.Position}");
    }

    static void Platform(bool bepu)
    {
        var scene = new Scene();
        var floor = Floor(scene);
        var player = Player(scene, new(1, 1, 0), true);
        var actor = player.Get<CharacterComponent>()!;
        var body = player.Get<RigidBodyComponent>()!;
        using var session = Start(scene, bepu);
        for (int i = 0; i < 10; i++) session.Step(Dt);
        Check(body.Grounded && actor.GroundObject == floor, "platform support");
        for (int i = 0; i < 8; i++)
        {
            floor.Position += new Vector3(.05f, 0, 0);
            session.Step(Dt);
        }
        Check(Math.Abs(player.Position.X - 1.4f) < .02f, "moving platform");
        floor.Rotation = new(0, 4, 0);
        session.Step(Dt);
        Check(player.Position.Z < -.05f, "rotating platform");
        floor.Position += new Vector3(.05f, 0, 0);
        actor.RequestJump();
        session.Step(Dt);
        session.Step(Dt);
        Check(!body.Grounded && body.Velocity.X > 2.7f && body.Velocity.Y > 5, "jump inherits platform");
    }

    static void JumpGrace(bool bepu)
    {
        var scene = new Scene();
        var platform = Floor(scene);
        var player = Player(scene, new(0, 1.02f, 0), true);
        var actor = player.Get<CharacterComponent>()!;
        var body = player.Get<RigidBodyComponent>()!;
        using var session = Start(scene, bepu);
        actor.SetInput(default, true);
        for (int i = 0; i < 6; i++) session.Step(Dt);
        Check(body.Velocity.Y > 4, "jump buffered before landing");
        actor.RequestJump();
        session.Step(Dt);
        Check(!actor.Jumped, "no double jump");
        for (int i = 0; i < 80; i++) session.Step(Dt);
        Check(body.Grounded, "jump landing");
        platform.Enabled = false;
        session.Step(Dt);
        session.Step(Dt);
        Check(!body.Grounded, "walked off edge");
        actor.RequestJump();
        session.Step(Dt);
        Check(actor.Jumped && body.Velocity.Y > 5, "coyote jump");
    }

    static void Tether(bool bepu)
    {
        var scene = new Scene();
        var player = Player(scene, new(0, -3, 0));
        var body = player.Get<RigidBodyComponent>()!;
        var rope = player.Add(new RopeComponent { Length = 3 });
        using var session = Start(scene, bepu);
        body.AddImpulse(new(5, 0, 0));
        for (int i = 0; i < 20; i++) session.Step(Dt);
        Check(Math.Abs(player.WorldPosition.Length() - 3) < .002f && rope.Tension > 0, "swing radius");
        rope.ReelSpeed = 1.5f;
        session.Step(Dt);
        Check(Math.Abs(rope.Length - 2.975f) < .001f && player.WorldPosition.Length() <= 2.976f, "reel");
        var before = body.Velocity;
        rope.Release();
        session.Step(Dt);
        Check(Vector3.Distance(body.Velocity, before) < .001f && before.Length() > 4, "swing release");
        rope.Attach(Vector3.Zero, 3);
        Check(rope.LaunchBetween(player, player.Position + new Vector3(-1, 1, 0), player.Position + new Vector3(1, 1, 0)), "launch");
        session.Step(Dt);
        Check(!rope.Attached && Math.Abs(body.Velocity.Y - before.Y - rope.LaunchSpeed) < .001f, "slingshot");

        var other = Player(scene, player.WorldPosition + new Vector3(4, 0, 0));
        var otherBody = other.Get<RigidBodyComponent>()!;
        otherBody.Mass = 2;
        body.Velocity = -Vector3.UnitX * 3;
        rope.Attach(other.Name, default, 4);
        rope.ReelSpeed = 0;
        session.Step(Dt);
        Check(Vector3.Distance(body.Velocity, -Vector3.UnitX) < .001f &&
              Vector3.Distance(otherBody.Velocity, -Vector3.UnitX) < .001f, "dynamic anchor momentum");
    }

    static void Preview(bool bepu)
    {
        var scene = new Scene();
        var player = Player(scene, new(0, 2, 0), true);
        var body = player.Get<RigidBodyComponent>()!;
        body.Drag = .5f;
        body.Velocity = new(1, 1, 0);
        var rope = player.Add(new RopeComponent { Length = 20 });
        var wall = new GameObject("barrier") { Position = new(4, 0, 0) };
        wall.Add(new ColliderComponent { Static = true, Size = new(1, 12, 10) });
        scene.AddObject(wall);
        var trigger = new GameObject("trigger") { Position = new(2, 2, 0) };
        trigger.Add(new ColliderComponent { Trigger = true, Static = true });
        scene.AddObject(trigger);
        using var session = Start(scene, bepu);
        session.Step(Dt);
        var before = body.Velocity;
        Span<Vector3> points = stackalloc Vector3[90];
        int count = rope.PreviewLaunch(session, player, Vector3.UnitX, points, out var hit, .5f);
        Check(rope.Attached && before == body.Velocity && points[0] == player.WorldPosition, "preview is read-only");
        Check(count > 10 && count < 90 && hit.Object == wall && Math.Abs(points[count - 1].X - 3) < .02f,
            "swept launch preview terminates at first solid");
        Check(rope.Launch(body, Vector3.UnitX), "launch after preview");
        for (int i = 1; i < count - 2; i++)
        {
            session.Step(Dt);
            Check(Vector3.Distance(player.WorldPosition, points[i]) < .001f, "preview includes momentum, drag and gravity");
        }
    }

    static void Anchors()
    {
        using var world = new BepuWorld(Vector3.Zero);
        var fixedPoint = world.AddBody(new() { IsStatic = true });
        var body = world.AddBody(new() { Position = new(3, 0, 0), LinearDamping = 0 });
        var joint = world.AddDistance(fixedPoint, body, default, new(3, 0, 0), 0, 3);
        Check(joint.IsValid && world.BodyCount == 2, "static distance anchor");
        world.ApplyImpulse(body, new(8, 0, 0));
        for (int i = 0; i < 20; i++) world.Step(Dt);
        Check(world.TryGetPose(body, out var pos, out _) && pos.X < 3.1f, "distance actually constrained");
        Check(world.RemoveJoint(joint), "detach static joint");
        joint = world.AddDistance(body, fixedPoint, pos, default, 3, 3);
        world.SetPose(fixedPoint, Vector3.UnitX, Quaternion.Identity);
        for (int i = 0; i < 30; i++) world.Step(Dt);
        Check(world.TryGetPose(body, out pos, out _) && Math.Abs(pos.X - 4) < .02f, "relocated static servo");
        Check(world.RemoveBody(fixedPoint) && !world.RemoveJoint(joint), "remove attached static");
        var partner = world.AddBody(new());
        var dynamicPair = world.AddDistance(body, partner, pos, default, 1, 4);
        Check(dynamicPair.IsValid && world.RemoveBody(body) && !world.RemoveJoint(dynamicPair), "dynamic distance cleanup");
    }
}
