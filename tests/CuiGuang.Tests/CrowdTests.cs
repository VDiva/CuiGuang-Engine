using System.Numerics;
using CuiGuang.Core;
using CuiGuang.Core.Navigation;

static class CrowdTests
{
    static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    public static void Run()
    {
        CheckIndex();
        CheckBatch();
        CheckNavMeshScratch();
        var reference = Simulate(false);
        Check(reference.SequenceEqual(Simulate(true)), "Crowd changed an agent trajectory");
        Console.WriteLine("PASS  Crowd grid / live transforms / ordered steering / scene edits");
    }

    static void CheckIndex()
    {
        var scene = new Scene();
        var grid = new CrowdGrid();
        var actor = new GameObject("agent") { Position = new(-.01f, 0, .01f) };
        actor.Add(new NavAgentComponent());
        scene.AddObject(actor);
        var parent = new GameObject("parent") { Position = new(50, 0, 30) };
        scene.AddObject(parent);
        for (int i = 0; i < 80; i++)
        {
            var obj = new GameObject("neighbor") { Position = new((i % 10 - 5) * .71f, i % 3, (i / 10 - 4) * .51f) };
            obj.Add(new NavAgentComponent { CrowdAvoidance = false });
            scene.AddObject(obj);
        }
        var near = scene.Objects[2];
        near.Parent = parent;
        near.Position = new(.21f, 0, -.09f);

        void Verify(float radius = .42f, float travel = .1f)
        {
            var expected = scene.Objects.Where(x => x != actor && x.ActiveInHierarchy && x.Get<NavAgentComponent>() != null)
                .Select(x => x.WorldPosition).ToArray();
            var actual = grid.Query(scene, actor, radius, travel, true);
            Check(actual != null, "Missing neighbors");
            foreach (var direction in new[] { Vector3.UnitZ, -Vector3.UnitX, Vector3.UnitX })
            {
                var position = actor.WorldPosition + direction * travel;
                var velocity = direction * 2;
                Check(RuntimeNavMesh.Avoid(position, velocity, expected, radius) ==
                      RuntimeNavMesh.Avoid(position, velocity, actual!, radius), "Stale or reordered neighbors");
            }
        }
        try
        {
            Verify();
            Check(near.CrowdMember != null, "Spatial query did not run");
            parent.Position = Vector3.Zero;
            Verify();
            near.Position = new(-.3f, 0, -.1f);
            near.Position = new(-.4f, 0, -.05f);
            Verify();
            parent.Enabled = false;
            Verify();
            parent.Enabled = true;
            near.Get<NavAgentComponent>()!.Enabled = false;
            Verify();
            near.Components[0].Enabled = true;
            Verify(.6f, 3);
            scene.RemoveObject(near);
            Verify();
            scene.AddObject(near);
            Verify(30);
            foreach (var other in scene.Objects.Skip(2)) other.WorldPosition = new(.22f, 0, -.13f);
            Verify();
        }
        finally { grid.Clear(); }
        Check(scene.Objects.All(o => o.CrowdMember == null), "Grid held a scene after update");
    }

    sealed class Edit(Action change) : Component
    {
        public override void Update(GameObject owner, float dt) => change();
    }

    static void CheckBatch()
    {
        var scene = new Scene();
        var wall = new GameObject("wall") { Position = new(0,.5f,4) };
        var goal = new GameObject("goal") { Position = new(0,0,10) };
        var other = new GameObject("other") { Position = new(0,0,12) };
        NavAgentComponent Walker()
        {
            var actor = new GameObject("agent");
            scene.Objects.Add(actor);
            return actor.Add(new NavAgentComponent { Target = "goal", CrowdAvoidance = false, Speed = 0 });
        }
        var direct = Walker();
        var edit = new GameObject("block");
        scene.Objects.Add(edit);
        edit.Add(new Edit(() =>
        {
            // Same number of objects, and no structure notifications.
            wall.Components.Add(new ColliderComponent { Static = true, Size = new(3,1,1) });
            other.Name = "goal";
        }));
        var detour = Walker();
        var remove = new GameObject("unblock");
        scene.Objects.Add(remove);
        remove.Add(new Edit(() => wall.Components.Clear()));
        var after = Walker();
        scene.Objects.AddRange([wall, other, goal]);
        using var game = new PlaySession(scene) { ProfileStep = true };
        game.Start();
        game.Step(1f/60);
        Check(direct.CurrentPath is [var before] && before == goal.Position, "Wrong original target");
        Check(detour.CurrentPath.Count > 1 && detour.CurrentPath.Any(p => Math.Abs(p.X) > 1.5f), "Missed inserted obstacle");
        Check(after.CurrentPath is [var end] && end == other.Position, "Failed to clear obstacle or honor duplicate names");
        Check(game.LastStepTimes is { navPlans: 3, navExpanded: >0 }, "Missing plan counters");
        var initial = after.CurrentPath;
        other.Position = new(2,0,13);
        game.Step(1f/60);
        Check(after.CurrentPath is [var moved] && moved == other.Position && initial[0] == new Vector3(0,0,12),
            "Moving target or previously published path changed");
        game.Step(1f/60);
        Check(game.LastStepTimes.navPlans == 0, "Stale planning counters");
    }

    static void CheckNavMeshScratch()
    {
        var mesh = new RuntimeNavMesh();
        mesh.AddNode(Vector3.Zero);
        mesh.AddNode(new(0,3,0));
        mesh.AddNode(new(2,3,0));
        mesh.AddEdge(0,1,NavLinkKind.Lift);
        mesh.AddEdge(1,2);
        var expected = mesh.FindPath(mesh.Nodes[0], mesh.Nodes[2]);
        Check(expected.Length > 0, "Missing lift path");
        bool Nested(int from, NavEdge edge)
        {
            Check(mesh.FindNodePath(2,0).SequenceEqual([2,1,0]), "Nested route failed");
            return true;
        }
        var result = mesh.FindPath(mesh.Nodes[0], mesh.Nodes[2], out int expanded, permit:Nested);
        Check(expanded == 3 && result.SequenceEqual(expected), "Nested query damaged a live path");
        mesh.BlockedNodes.Add(1);
        Check(mesh.FindPath(mesh.Nodes[0], mesh.Nodes[2]).Length == 0, "Reused stale route through blocked node");
        mesh.BlockedNodes.Clear();
        Check(mesh.FindPath(mesh.Nodes[0], mesh.Nodes[2]).SequenceEqual(expected), "Failed to restore lift path");
    }

    // Outside Scene.Update a direct agent update uses the original ordered, full scan.
    // Compare every position, including path refreshes and changes within the same step.
    static Vector3[] Simulate(bool indexed)
    {
        const int frames = 155;
        const float dt = 1f / 60;
        var scene = new Scene();
        var goal = new GameObject("goal") { Position = new(15, 0, 9) };
        scene.AddObject(goal);
        var agents = new GameObject[80];
        for (int i = 0; i < agents.Length; i++)
        {
            var owner = agents[i] = new GameObject("walker")
                { Position = new((i % 10 - 5) * .49f, i % 7 == 0 ? 4 : 0, (i / 10 - 4) * .54f) };
            owner.Add(new NavAgentComponent
            {
                Target = "goal", AvoidanceRadius = .21f + i % 6 * .08f,
                Speed = i % 9 == 0 ? 15 : 1 + i % 3, CrowdAvoidance = i % 11 != 0
            });
            scene.AddObject(owner);
        }
        int frame = 0;
        var editor = new GameObject("edit");
        var saved = agents[2].Components[0];
        editor.Add(new Edit(() =>
        {
            if (frame == 7) agents[0].Position = agents[45].Position + new Vector3(.1f, 0, .1f);
            if (frame == 19) agents[2].Components.Clear();
            if (frame == 21) agents[2].Components.Add(saved);
            if (frame == 37) agents[3].Enabled = false;
            if (frame == 42) agents[3].Enabled = true;
        }));
        scene.Objects.Insert(41, editor);
        using var game = new PlaySession(scene);
        game.Start();
        var positions = new Vector3[frames * agents.Length];
        for (; frame < frames; frame++)
        {
            if (frame == 110) goal.Position = new(-8, 0, 10);
            if (indexed) scene.Update(dt);
            else foreach (var owner in scene.Objects)
                if (owner.ActiveInHierarchy)
                    foreach (var component in owner.Components)
                        if (component.Enabled) component.Update(owner, dt);
            for (int i = 0; i < agents.Length; i++) positions[frame * agents.Length + i] = agents[i].WorldPosition;
        }
        Check(agents[1].Position.X > -1.9f, "Crowd did not move");
        Check(agents.All(o => o.CrowdMember == null), "Leaked crowd membership");
        return positions;
    }
}
