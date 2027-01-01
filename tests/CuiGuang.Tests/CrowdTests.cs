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
