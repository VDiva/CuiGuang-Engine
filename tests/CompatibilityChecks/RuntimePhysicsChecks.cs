using System.Numerics;
using CuiGuang;
using CuiGuang.Core;
using CuiGuang.Core.Navigation;
using CuiGuang.Core.PhysicsEngine;
using CuiGuang.Runtime;

static class RuntimePhysicsChecks
{
    static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    internal static void Run(string folder)
    {
        var project = Directory.CreateDirectory(Path.Combine(folder, "simulation-project")).FullName;
        var stage = Directory.CreateDirectory(Path.Combine(folder, "simulation-stage")).FullName;
        Check(ProjectSettings.Load(project).UseBepu3D, "new projects default to BepuPhysics");
        TestContacts(project, true);
        var legacy = Directory.CreateDirectory(Path.Combine(project, "ProjectSettings"));
        File.WriteAllText(Path.Combine(legacy.FullName, "Player.json"), "{}");
        Check(ProjectSettings.Load(project).UseBepu3D, "missing solver setting defaults to BepuPhysics");
        new ProjectSettings { UseBepu3D = false }.Save(project);
        Check(!ProjectSettings.Load(project).UseBepu3D, "explicit lightweight solver survives save and reload");
        TestContacts(project, false);
        TestCompound(project, false);
        TestLayerMatrix(project);
        var lightweightStage = Directory.CreateDirectory(Path.Combine(folder, "lightweight-stage")).FullName;
        RuntimeAssets.ExportGameData(World.Create(empty: true), project, lightweightStage, null);
        TestContacts(lightweightStage, false);
        var settings = new ProjectSettings
        {
            PhysicsLayers = new PhysicsLayers
            {
                Names = { [3] = "玩家", [31] = "敌人" },
                DisabledCollisions = [new(3, 31), new(31, 31)]
            }
        };
        (settings with { UseBepu3D = false }).Save(project);
        TestLayerMatrix(project, settings.PhysicsLayers);
        settings.Save(project);
        var exportScene = World.Create(empty: true);
        var agent = new GameObject("agent") { Layer = 31 };
        agent.Add(new NavAgentComponent { SmoothPath = false, CrowdAvoidance = false, AvoidanceRadius = .7f });
        exportScene.AddObject(agent);
        RuntimeAssets.ExportGameData(exportScene, project, stage, null);
        var snapshot = SceneFile.Load(Path.Combine(stage, "Game.cgs"));
        var restored = snapshot.Objects.Single(obj => obj.Name == "agent");
        Check(restored.Layer == 31, "exported object layer");
        Check(restored.Get<NavAgentComponent>()
              is { SmoothPath: false, CrowdAvoidance: false, AvoidanceRadius: .7f }, "persist agent settings");
        TestContacts(stage, true);
        TestCompound(stage, true);
        TestLayerMatrix(stage, settings.PhysicsLayers);
        Console.WriteLine("PASS  project layer names, symmetric collision matrix, 2D and both 3D solvers, runtime overrides");
        TestAdvancedShapes(stage);
        Console.WriteLine("PASS  both backends: compound solids, independent sensors, resize, cleanup and advanced scene shapes");
        TestConstraints();
        Console.WriteLine("PASS  exported physics settings, contacts, teleports, hierarchy, body lifetime, constraints");
        TestNavigation(folder);
        Console.WriteLine("PASS  stacked navigation, parallel link permissions, weighted route and agent traversal");
    }

    static void TestLayerMatrix(string root, PhysicsLayers? expected = null)
    {
        var scene = new Scene();
        var actor = new GameObject("actor") { Layer = 31 };
        actor.Add(new RigidBodyComponent { Gravity = false });
        actor.Add(new ColliderComponent());
        var sprite = new GameObject("sprite") { Layer = 31 };
        sprite.Add(new Rigidbody2DComponent { GravityScale = 0 });
        sprite.Add(new Collider2DComponent());
        var wall = new GameObject("wall") { Layer = 3, Position = new(.75f, 0, 0) };
        wall.Add(new ColliderComponent { Static = true });
        wall.Add(new Collider2DComponent());
        var sensor = new GameObject("sensor") { Layer = 31, Position = new(-.75f, 0, 0) };
        sensor.Add(new ColliderComponent { Static = true, Trigger = true });
        sensor.Add(new Collider2DComponent { Trigger = true });
        scene.Objects.AddRange([actor, sprite, wall, sensor]);

        using var game = new PlaySession(scene);
        game.Start(projectRoot: root);
        var physics = game.Physics;
        var hits = new HashSet<(GameObject Other, bool Trigger)>();
        var hits2D = new HashSet<(GameObject Other, bool Trigger)>();
        game.ContactEntered += (a, b, trigger) => { if (a == actor) hits.Add((b, trigger)); };
        game.ContactEntered2D += (a, b, trigger) => { if (a == sprite) hits2D.Add((b, trigger)); };
        bool legacy = expected == null;
        Check(physics.GetLayerCollision(3, 31) == legacy && physics.GetLayerCollision(31, 3) == legacy &&
            physics.GetLayerCollision(31, 31) == legacy && physics.GetLayerCollision(3, 3), "initial layer matrix");
        if (!legacy)
        {
            var layers = game.Settings.PhysicsLayers;
            Check(layers.GetLabel(3).Contains("玩家") && layers.GetLabel(31).Contains("敌人"),
                "project layer names");
            game.Step(Time.fixedDeltaTime);
            Check(hits.Count == 0 && hits2D.Count == 0 && actor.Position == default && sprite.Position == default,
                "disabled layer pairs must suppress trigger events and solid response");
            physics.SetLayerCollision(31, 31, true);
            physics.SetLayerCollision(31, 3, true);
            Check(game.Settings.PhysicsLayers == expected && ProjectSettings.Load(root).PhysicsLayers == expected,
                "runtime overrides must leave project settings intact");
        }
        game.Step(Time.fixedDeltaTime);
        Check(hits.SetEquals([(wall, false), (sensor, true)]) && actor.Position.X < 0, "3D solid and sensor contacts");
        Check(hits2D.SetEquals([(wall, false), (sensor, true)]) && sprite.Position.X < 0, "2D solid and sensor contacts");
    }

    static void TestCompound(string root, bool bepu)
    {
        var scene = new Scene();
        var actor = new GameObject("compound");
        var left = actor.Add(new ColliderComponent { Trigger = true, Center = new(-4, 0, 0) });
        actor.Add(new ColliderComponent());
        // Resolving the wing shifts the root by -0.1. A sensor at +4 would then
        // touch C exactly and correctly produce an extra trigger on the light solver.
        var right = actor.Add(new ColliderComponent { Trigger = true, Shape = CollisionShape.Sphere, Center = new(5, 0, 0) });
        var wing = actor.Add(new ColliderComponent { Center = new(2, 0, 0) });
        actor.Add(new RigidBodyComponent { Gravity = false, Drag = 0 });
        scene.AddObject(actor);
        GameObject Wall(string name, float x)
        {
            var obj = new GameObject(name) { Position = new(x, 0, 0) };
            obj.Add(new ColliderComponent { Static = true });
            scene.AddObject(obj);
            return obj;
        }
        var wallA = Wall("A", -4);
        var wallB = Wall("B", 5);
        var wallC = Wall("C", 2.9f);
        using var game = new PlaySession(scene);
        game.Start(projectRoot: root);
        var events = new List<string>();
        game.ContactEntered += (a, b, t) => { if (a == actor) events.Add($"+{b.Name}:{t}"); };
        game.ContactExited += (a, b, t) => { if (a == actor) events.Add($"-{b.Name}:{t}"); };
        game.Step(Time.fixedDeltaTime);
        Check(events.Count == 3 && events.Contains("+A:True") && events.Contains("+B:True") && events.Contains("+C:False"),
            $"compound collision events ({bepu}): {string.Join(",", events)}");
        Check(actor.Position.X < 0, "second solid moves root");
        var ray = actor.WorldPosition + new Vector3(2, 0, -3);
        Check(Physics.Raycast(ray, Vector3.UnitZ, out var hit) && hit.Collider == wing, "scene query hits second solid");
        if (bepu)
        {
            var native = game.Physics.BepuBackend!;
            Check(native.Raycast(ray, Vector3.UnitZ, 10, out hit) && hit.Collider == wing,
                "native query identifies compound child");
            Check(native.SphereCast(ray, .1f, Vector3.UnitZ, 10, out hit) && hit.Collider == wing &&
                native.BoxCast(ray, new(.1f), Quaternion.Identity, Vector3.UnitZ, 10, out hit) && hit.Collider == wing,
                "sweeps identify second compound child");
            var hits = new List<PhysicsHit>();
            var target = actor.WorldPosition + Vector3.UnitX * 2;
            Check(native.OverlapSphere(target, .1f, hits) == 1 && hits[0].Collider == wing &&
                native.OverlapBox(target, new(.1f), Quaternion.Identity, hits) == 1 && hits[1].Collider == wing,
                "overlaps identify second compound child");
            Check(native.OverlapSphere(target - Vector3.UnitX, .1f, hits) == 0 &&
                native.OverlapBox(target - Vector3.UnitX, new(.1f), Quaternion.Identity, hits) == 0,
                "empty space between compound children");
        }
        left.Enabled = false;
        right.Center = Vector3.Zero;
        game.Step(Time.fixedDeltaTime);
        Check(events.Contains("-A:True") && events.Contains("-B:True") && !events.Any(e => e.Contains("compound")),
            "sensors rebuild and do not contact siblings");
        actor.Enabled = false;
        game.Step(Time.fixedDeltaTime);
        if (bepu) Check(game.Physics.BepuBackend!.BodyCount == 3, "compound cleanup");
    }

    static void TestAdvancedShapes(string root)
    {
        var scene = World.Create(empty: true);
        int x = 0;
        foreach (var shape in new[] { CollisionShape.Cylinder, CollisionShape.ConvexHull, CollisionShape.StaticMesh })
        {
            var owner = World.Primitive("立方体");
            owner.Name = shape.ToString();
            owner.Position = new(x, 0, 0);
            x += 5;
            owner.Add(new ColliderComponent { Shape = shape, Static = true });
            scene.AddObject(owner);
        }
        string path = Path.Combine(root, "shapes.cgs");
        SceneFile.Save(scene, path);
        var loaded = SceneFile.Load(path);
        using var world = Physics.CreateBepuWorld(loaded);
        foreach (var obj in loaded.Objects.Where(obj => obj.Get<ColliderComponent>() != null))
        {
            var col = obj.Get<ColliderComponent>()!;
            Check(col.Shape.ToString() == obj.Name && world.Raycast(obj.Position - Vector3.UnitZ * 3,
                Vector3.UnitZ, 5, out var hit) && hit.Collider == col, $"scene shape {obj.Name}");
            Check(Physics.Raycast(loaded, obj.Position - Vector3.UnitZ * 3, Vector3.UnitZ, out var sceneHit, 5)
                && sceneHit.Collider == col, $"managed scene query {obj.Name}");
        }
        Check(!world.Raycast(new(.45f, 3, .45f), -Vector3.UnitY, 5, out _), "cylinder is not a box");
        Check(!Physics.Raycast(loaded, new(.45f, 3, .45f), -Vector3.UnitY, out _, 5), "managed cylinder ray");
    }

    static void TestContacts(string root, bool bepu)
    {
        var scene = new Scene();
        var volume = new GameObject("trigger");
        var box = volume.Add(new ColliderComponent { Static = true, Trigger = true, Size = new(3) });
        var body = new GameObject("body") { Layer = 3 };
        body.Add(new ColliderComponent { Shape = CollisionShape.Sphere });
        body.Add(new RigidBodyComponent { Gravity = false });
        var free = new GameObject("free") { Position = new(1, 2, 0) };
        free.Add(new RigidBodyComponent());
        var parent = new GameObject("parent") { Position = new(20, 0, 0), Scale = new(2), Rotation = new(20, 30, 10) };
        var child = new GameObject("child") { Position = new(0, 1, 0), Rotation = new(10, 40, 0) };
        child.Add(new ColliderComponent { Center = new(1, 2, 3) });
        child.Add(new RigidBodyComponent { Gravity = false });
        foreach (var obj in new[] { body, volume, free, parent, child }) scene.AddObject(obj);
        Check(scene.Reparent(child, parent, false), "parent setup");
        var orientation = child.WorldRotation;
        var position = child.WorldPosition;
        using var session = new PlaySession(scene);
        session.Start(projectRoot: root);
        Check(session.Physics.UseBepu3D == bepu, "preview/export backend");
        var events = new List<string>();
        session.ContactEntered += (a, b, trigger) => { if (a == body && b == volume && trigger) events.Add("enter"); };
        session.ContactStayed += (a, b, trigger) => { if (a == body && b == volume && trigger) events.Add("stay"); };
        session.ContactExited += (a, b, trigger) => { if (a == body && b == volume && trigger) events.Add("exit"); };
        void Tick() => session.Step(Time.fixedDeltaTime);
        Tick();
        Tick();
        body.Position = new(10, 0, 0);
        Tick();
        Check(events.SequenceEqual(["enter", "stay", "exit"]), "contact phases " + string.Join(",", events));
        Check(body.Position.X == 10 && free.Position.Y < 2, "teleport and free fall without a shape");
        Check(Vector3.Distance(child.WorldPosition, position) < 1e-4f &&
            MathF.Abs(Quaternion.Dot(orientation, child.WorldRotation)) > .99999f, "parented collider transform");
        volume.Position = body.Position;
        Tick();
        Check(events.Count == 4 && events[^1] == "enter", "move static trigger");
        session.Physics.SetLayerCollision(0, 3, false);
        Tick();
        Check(events.Count == 5 && events[^1] == "exit", "disable layer collision");
        body.Layer = 4;
        Tick();
        Check(events.Count == 6 && events[^1] == "enter", "live collision layer");
        body.Position += new Vector3(3, 0, 0);
        Tick();
        box.Size = new(7);
        Tick();
        Check(events.Count == 8 && events[^1] == "enter", "resize static collider");
        body.Enabled = false;
        Tick();
        Check(events.Count == 9 && events[^1] == "exit", "remove disabled bodies");
        if (bepu)
        {
            Check(session.Physics.BepuBackend?.BodyCount == 2, "stale body");
            Check(!session.Physics.TryGetBepuBody(body, out _), "disabled handle");
            volume.Position = new(float.NaN, 0, 0);
            Tick();
            Check(!session.Physics.TryGetBepuBody(volume, out _), "invalid transform drops cached collider");
            volume.Position = body.Position;
            body.Enabled = true;
            Tick();
            Check(session.Physics.TryGetBepuBody(volume, out _) && events[^1] == "enter",
                "restoring a valid transform restores contacts");
            Check(session.Physics.TryGetBepuBody(child, out var handle), "scene body lookup");
            session.Physics.BepuBackend!.ApplyImpulse(handle, Vector3.UnitY);
            Tick();
            Check(child.WorldPosition.Y > position.Y, "scene preserves native impulse");
            session.Physics.UseBepu3D = false;
            Check(session.Physics.BepuBackend == null, "backend release");
        }
    }

    static void TestConstraints()
    {
        using var world = new BepuWorld(Vector3.Zero);
        Check(PhysicsMaterial.Default.SpringFrequency == 32f && PhysicsMaterial.Default.Friction > 0,
              "default contact material");
        var a = world.AddBody(new());
        var b = world.AddBody(new() { Position = new(2, 0, 0) });
        Check(!world.AddWeld(a, a).IsValid, "self constraint");
        var joint = world.AddWeld(a, b);
        Check(joint.IsValid, "create weld");
        world.ApplyImpulse(b, Vector3.UnitY);
        world.Step(Time.fixedDeltaTime);
        Check(world.TryGetPose(b, out var moved, out _) && moved.Y > 0, "impulse");
        Check(world.RemoveBody(b) && !world.RemoveJoint(joint), "release attached constraint");
        var c = world.AddBody(new() { Position = new(2, 0, 0) });
        Check(world.RemoveJoint(world.AddHinge(a, c, Vector3.UnitX, Vector3.UnitY)), "reused solver slot");
    }

    static void TestNavigation(string folder)
    {
        var scene = World.Create(empty: true);
        foreach (int floor in new[] { 0, 4 })
        {
            var obj = new GameObject($"floor-{floor}") { Position = new(0, floor - .5f, 0) };
            obj.Add(new ColliderComponent { Static = true, Size = new(4, 1, 4) });
            scene.AddObject(obj);
        }
        var mesh = RuntimeNavMesh.BakeScene(scene);
        var start = new Vector3(-1, 0, 1);
        var end = start + new Vector3(0, 4, 0);
        Check(mesh.NodeCount == 4 && mesh.FindPath(start, end).Length == 0, "separate stacked floors");
        var offset = new Vector3(.15f, 0, 0);
        Check(mesh.AddOffMeshLink(start + offset, end + offset, NavLinkKind.Jump, 2) &&
              mesh.AddOffMeshLink(start, end, NavLinkKind.Lift), "create parallel connections");
        var path = mesh.FindPath(start, end, permit: (_, edge) => edge.Kind != NavLinkKind.Jump);
        Check(path.Contains(end) && !path.Contains(start + offset), "use the selected allowed edge");
        Check(mesh.FindPath(start, end, permit: (_, _) => false).Length == 0, "denied edges");
        var agent = new GameObject("traveller") { Position = start };
        agent.Add(new NavAgentComponent { Target = "goal", NavMesh = mesh, Speed = 1, StopDistance = .01f });
        scene.AddObject(agent);
        scene.AddObject(new GameObject("goal") { Position = end });
        var lift = new GameObject("lift") { Position = start };
        lift.Add(new NavLinkComponent { EndOffset = end - start, Bidirectional = false });
        scene.AddObject(lift);
        var automatic = new GameObject("automatic") { Position = start };
        automatic.Add(new NavAgentComponent { AutoBakeNavMesh = true, Target = "goal", CrowdAvoidance = false });
        scene.AddObject(automatic);
        mesh.NodeCostMultipliers[1] = .75f;
        mesh.BlockedNodes.Add(1);
        string file = Path.Combine(folder, "navigation.cgs");
        SceneFile.Save(scene, file);
        scene = SceneFile.Load(file);
        agent = scene.Objects.Single(o => o.Name == "traveller");
        var restored = agent.Get<NavAgentComponent>()!.NavMesh!;
        Check(restored != null && restored.NodeCount == mesh.NodeCount &&
            restored.BlockedNodes.Contains(1) && restored.NodeCostMultipliers[1] == .75f &&
            restored.FindPath(start, end, permit: (_, edge) => edge.Kind != NavLinkKind.Jump).SequenceEqual(path),
            "persist exact baked graph and permissions");
        using var binary = new MemoryStream();
        SceneFile.Write(scene, binary);
        binary.Position = 0;
        scene = SceneFile.Read(binary);
        agent = scene.Objects.Single(o => o.Name == "traveller");
        automatic = scene.Objects.Single(o => o.Name == "automatic");
        using var session = new PlaySession(scene);
        session.Start();
        var baked = automatic.Get<NavAgentComponent>()!.NavMesh!;
        Check(baked != null && baked.FindPath(start, end).Length > 0 && baked.FindPath(end, start).Length == 0,
            "automatic shared bake restores directional off-mesh link");
        automatic.Enabled = false;
        for (int i = 0; i < 270; i++) session.Step(Time.fixedDeltaTime);
        Check(Vector3.Distance(agent.WorldPosition, end) < .02f, "agent traverses lift");

        var graph = new RuntimeNavMesh();
        int a = graph.AddNode(default), b = graph.AddNode(new(100, 0, 0)), c = graph.AddNode(new(3, 0, 0));
        graph.AddEdge(a, c, costMultiplier: 100);
        graph.AddEdge(a, b);
        graph.AddEdge(b, c);
        graph.NodeCostMultipliers[b] = graph.NodeCostMultipliers[c] = .01f;
        Check(graph.FindNodePath(a, c).SequenceEqual([a, b, c]), "discounted area cost");
    }
}
