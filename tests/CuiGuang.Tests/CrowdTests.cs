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
        CheckPairSnapshot();
        CheckEmptyPhysics();
        CheckLate2DContacts();
        CheckGridTransitions();
        CheckMovingHierarchy();
        CheckBatch();
        CheckObstacleFreeBatch();
        CheckSearchNeighborhood();
        CheckSnapshotSearchScratch();
        CheckSoloTargetChanges();
        CheckDistinctTargets();
        CheckMovingObstacleBatch();
        CheckSharedObstacleBounds();
        CheckOwnerReplacement();
        CheckNavMeshScratch();
        var reference = Simulate(false);
        Check(reference.SequenceEqual(Simulate(true)), "Crowd changed an agent trajectory");
        Console.WriteLine("PASS  Crowd grid / live transforms / ordered steering / scene edits");
    }

    static void CheckSearchNeighborhood()
    {
        // A thin wall between rows must stop both diagonal and axial moves.
        // Additional boxes share its search window and span multiple bands,
        // but lie beyond every viable detour in this setup.
        var scene = new Scene();
        var actor = new GameObject("runner");
        var nav = actor.Add(new NavAgentComponent { CellSize=.5f, Radius=.03f, StopDistance=0 });
        scene.AddObject(actor);
        void Wall(float x, float z, float width, float depth) => scene.AddObject(new GameObject("wall")
        {
            Position = new(x,.5f,z),
            Components = { new ColliderComponent { Static=true, Size=new(width,1,depth) } }
        });
        Wall(0,3.25f,2.2f,.01f);
        var goal = new Vector3(0,0,7);
        var index = new NavAgentComponent.ObstacleIndex();
        var search = new NavAgentComponent.GridSearch();
        (int Expanded, Vector3[] Path) Route(bool smooth)
        {
            nav.SmoothPath = smooth;
            var path = new Queue<Vector3>();
            int count = search.Detour(nav,index,actor,null,goal,path);
            return (count,path.ToArray());
        }
        index.Build(scene);
        var raw = Route(false);
        var smooth = Route(true);
        var queries = new[]
        {
            new PathQuery(Vector3.Zero,goal),
            new PathQuery(goal,Vector3.Zero,PathOptions.Default with { AllowDiagonal=false }),
            new PathQuery(Vector3.Zero,goal,PathOptions.Default with { AllowPartialPath=true, MaxExpandedNodes=3 })
        };
        var original = new PathGrid(scene,.5f,.03f);
        var reference = queries.Select(q=>PathfindingSystem.FindPathSync(original,q)).ToArray();
        Check(raw.Path.Length>2 && smooth.Path.Length>1 && reference[0].VisitedNodes>0 &&
            reference[2].Status==PathStatus.PartialPath, "Thin test wall did not force a detour");
        for (int i=1; i<=72; i++)
        {
            Wall(i%2==0 ? 7 : -7, i*.1f, .12f, i==1 ? 120 : .4f);
            if (i is not (1 or 15 or 31 or 63 or 64 or 72)) continue;
            index.Build(scene);
            foreach (bool filter in new[]{false,true})
            {
                var actual = Route(filter);
                var expected = filter ? smooth : raw;
                Check(actual.Expanded==expected.Expanded && actual.Path.SequenceEqual(expected.Path),
                    "Far boxes changed grid detour or expansion order");
            }
            var grid = new PathGrid(scene,.5f,.03f);
            var batch = PathfindingSystem.FindPathsBatchAsync(grid,queries).GetAwaiter().GetResult();
            for (int j=0; j<queries.Length; j++)
                Check(batch[j].Status==reference[j].Status && batch[j].VisitedNodes==reference[j].VisitedNodes &&
                    batch[j].TotalCost==reference[j].TotalCost && batch[j].Waypoints.SequenceEqual(reference[j].Waypoints),
                    "Far boxes changed batch detour, cost or expansion order");
        }
    }

    static void CheckSnapshotSearchScratch()
    {
        // Many expansions force the cell table to grow. The huge wall is too
        // wide to go around within the budget, but allows a partial route.
        var scene = new Scene();
        scene.AddObject(new GameObject("barrier")
        {
            Position = new(0,.5f,10.25f),
            Components = { new ColliderComponent { Static=true, Size=new(10000,1,.02f) } }
        });
        var grid = new PathGrid(scene,.5f,.1f);
        var start = Vector3.Zero;
        var goal = new Vector3(0,0,25);
        PathQuery Request(int limit, bool partial) => new(start,goal,PathOptions.Default with
            { MaxExpandedNodes=limit, AllowPartialPath=partial });
        var first = PathfindingSystem.FindPathSync(grid,Request(12,true));
        Check(first.Status==PathStatus.PartialPath && first.VisitedNodes==12 &&
            first.Waypoints.SequenceEqual(new[] { start,new Vector3(0,0,5.5f) }), "Initial partial route");
        foreach (int limit in new[]{1,100,900,6000,12})
        {
            var none = PathfindingSystem.FindPathSync(grid,Request(limit,false));
            Check(none.Status==PathStatus.Unreachable && none.VisitedNodes==limit && none.WaypointCount==0,
                "Snapshot search changed the expansion budget");
            var again = PathfindingSystem.FindPathSync(grid,Request(12,true));
            Check(again.VisitedNodes==first.VisitedNodes && again.TotalCost==first.TotalCost &&
                again.Waypoints.SequenceEqual(first.Waypoints), "Stale snapshot nodes or frontier entries");
        }
        var batch = Enumerable.Range(0,32).Select(i=>Request(12,i%2==0)).ToArray();
        var paths = PathfindingSystem.FindPathsBatchAsync(grid,batch).GetAwaiter().GetResult();
        for (int i=0; i<paths.Length; i++)
            Check(paths[i].VisitedNodes==12 && (i%2==0
                ? paths[i].Status==PathStatus.PartialPath && paths[i].Waypoints.SequenceEqual(first.Waypoints)
                : paths[i].Status==PathStatus.Unreachable && paths[i].WaypointCount==0), "Concurrent snapshot state leak");
    }

    static void CheckMovingHierarchy()
    {
        var root = new GameObject("root");
        var arm = new GameObject("arm") { Parent = root, Position = new(.25f, -.5f, 2) };
        var tip = new GameObject("tip") { Parent = arm, Position = new(-3, .75f, .5f) };
        static Matrix4x4 Local(GameObject node) => Matrix4x4.CreateScale(node.Scale) *
            Matrix4x4.CreateFromQuaternion(node.LocalRotation) * Matrix4x4.CreateTranslation(node.Position);
        void Verify()
        {
            var expected = Local(tip) * (Local(arm) * Local(root));
            var rotation = GameObject.NormalizeOrIdentity(GameObject.NormalizeOrIdentity(root.LocalRotation *
                arm.LocalRotation) * tip.LocalRotation);
            Check(tip.World == expected && tip.WorldRotation == rotation && tip.WorldPosition == expected.Translation,
                "Translation cache lost a scale, rotation or parent edit");
        }
        Verify();
        for (int i = 0; i < 128; i++)
        {
            root.Position += new Vector3(-.25f, .75f, .1f);
            if (i == 20) arm.Scale = new(-1, 0, 3);
            if (i == 40) root.Rotation = new(25, -13, 5);
            if (i == 60) arm.Scale = Vector3.One;
            if (i == 80) root.LocalRotation = Quaternion.Identity;
            if (i == 100) arm.Position = new(-.01f, .01f, 4);
            if ((i & 1) == 0) _ = arm.WorldPosition;
            Verify();
        }
        root.Position = new(float.NaN, 1, 2);
        _ = tip.World;
        root.Position = Vector3.Zero;
        Verify();
        tip.Parent = null;
        Check(tip.World == Local(tip), "Detached joint kept a previous parent");
    }

    static void CheckPairSnapshot()
    {
        foreach (var action in new[] { "replace", "move", "insert", "disable", "hide" })
        {
            var scene = new Scene();
            var owner = new GameObject("pair");
            int current = 0, added = 0;
            var second = new Edit(() => current++);
            var next = new Edit(() => added++);
            bool changed = false;
            owner.Add(new Edit(() =>
            {
                if (changed) return;
                changed = true;
                switch (action)
                {
                    case "replace": owner.Components[1] = next; break;
                    case "move": owner.Components.RemoveAt(0); break;
                    case "insert": owner.Components.Insert(0, next); break;
                    case "disable": second.Enabled = false; break;
                    case "hide": owner.Enabled = false; break;
                }
            }));
            owner.Add(second);
            scene.AddObject(owner);
            scene.Update(1f / 60);
            int expected = action is "move" or "insert" ? 1 : 0;
            Check(current == expected && second.Started == (expected == 1) && added == 0 && !next.Started,
                $"Unexpected first update after {action}");
            second.Enabled = owner.Enabled = true;
            scene.Update(1f / 60);
            Check(current == (action == "replace" ? 0 : expected + 1) &&
                added == (action is "replace" or "insert" ? 1 : 0), $"Unexpected second update after {action}");
        }
    }

    static void CheckEmptyPhysics()
    {
        var scene = new Scene();
        var obj = new GameObject("late body") { Position = new(0, 2, 0) };
        scene.AddObject(obj);
        using var game = new PlaySession(scene);
        game.Start();
        game.Physics.UseBepu3D = true;
        game.Physics.SetLayerCollision(1, 2, false);
        game.Step(1f/60);
        var world = game.Physics.BepuBackend!;
        Check(world.BodyCount == 0 && world.LastStepContacts.Count == 0 && !world.GetLayerCollision(1,2),
            "Missing empty world or collision masks");
        world.Deterministic = false;
        var hits = new List<CuiGuang.Core.PhysicsEngine.PhysicsHit> { default };
        var up = Vector3.UnitY;
        Check(!world.Raycast(default,up,10,out _) && !world.SphereCast(default,1,up,10,out _) &&
            !world.BoxCast(default,Vector3.One,Quaternion.Identity,up,10,out _) &&
            world.RaycastAll(default,up,10,hits)==0 && world.OverlapSphere(default,3,hits)==0 &&
            world.OverlapBox(default,Vector3.One,Quaternion.Identity,hits)==0 && hits.Count==1 &&
            !world.SolverInitialized,
            "Empty world query changed output");
        // Direct list edits bypass scene notifications.
        obj.Components.Add(new RigidBodyComponent());
        obj.Components.Add(new ColliderComponent());
        game.Step(1f/60);
        Check(game.Physics.BepuBackend == world && world.SolverInitialized && world.BodyCount == 1 && !world.Deterministic &&
            !world.GetLayerCollision(1,2) && obj.Position.Y < 2 && world.Raycast(default,up,10,out _),
            "Late body did not join the configured world");
        obj.Components.Clear();
        game.Step(1f/60);
        Check(world.BodyCount == 0 && !world.Raycast(default,up,10,out _), "Stale late body");
        game.Physics.UseBepu3D = false;
        Check(game.Physics.BepuBackend == null, "Empty backend was retained");
        game.Physics.UseBepu3D = true;
        game.Step(1f/60);
        var empty = game.Physics.BepuBackend!;
        game.Physics.UseBepu3D = false;
        Check(!empty.SolverInitialized, "Disposing an empty world started the solver");
        try
        {
            empty.Raycast(default, up, 1, out _);
            throw new InvalidOperationException("Query after disposal");
        }
        catch (ObjectDisposedException) { }
    }

    static void CheckLate2DContacts()
    {
        var scene = new Scene();
        var a = new GameObject("a");
        var b = new GameObject("b");
        scene.AddObject(a);
        scene.AddObject(b);
        a.Add(new ColliderComponent { Trigger = true });
        b.Add(new ColliderComponent { Static = true });
        int entered = 0, exited = 0;
        using var game = new PlaySession(scene);
        game.Start();
        game.Physics.UseBepu3D = false;
        game.ContactExited += (_, _, _) =>
        {
            if (a.Components[0] is MeshRendererComponent)
            {
                a.Components[0] = new Collider2DComponent { Trigger = true };
                b.Components[0] = new Collider2DComponent();
            }
        };
        game.ContactEntered2D += (_, _, _) => entered++;
        game.ContactExited2D += (_, _, _) => exited++;
        game.Step(1f/60);
        a.Components[0] = new MeshRendererComponent();
        b.Components[0] = new MeshRendererComponent();
        game.Step(1f/60);
        Check(entered == 2, "3D exit callback inserted a 2D pair that was not simulated");
        a.Components[0] = new MeshRendererComponent();
        b.Components[0] = new MeshRendererComponent();
        game.Step(1f/60);
        game.Step(1f/60);
        Check(exited == 2, "Empty scene lost or repeated 2D exits");
        int calls = 0;
        a.Components[0] = new Edit(() => calls++);
        game.Step(1f/60);
        Check(calls == 1, "Renderer replacement missed its update");
    }

    static void CheckGridTransitions()
    {
        var scene = new Scene();
        var grid = new CrowdGrid();
        for (int i = 0; i < 64; i++)
        {
            var node = new GameObject("moving") { Position = new(i % 8 - 4, 0, i / 8 - 4) };
            node.Add(new NavAgentComponent());
            scene.AddObject(node);
        }
        var actor = scene.Objects[0];
        var first = scene.Objects[1];
        var second = scene.Objects[2];
        void Verify()
        {
            var actual = grid.Query(scene, actor, .4f, .03f, true);
            var expected = scene.Objects.Skip(1).Select(n => n.WorldPosition)
                .Where(p => MathF.Floor(p.X) >= Math.Floor(actor.Position.X - .83) &&
                    MathF.Floor(p.X) <= Math.Floor(actor.Position.X + .83) &&
                    MathF.Floor(p.Z) >= Math.Floor(actor.Position.Z - .83) &&
                    MathF.Floor(p.Z) <= Math.Floor(actor.Position.Z + .83));
            Check(actual != null && actual.SequenceEqual(expected), "Crowd lost, duplicated or reordered a cell member");
        }
        try
        {
            Verify();
            // Walk two nodes through a shared slot far outside the original
            // rectangle and back. Exercise removal from the head and the tail.
            foreach (var destination in new[] { new Vector3(9000,0,-9000), new Vector3(-2,0,-2) })
            {
                actor.Position = destination;
                first.Position = destination + new Vector3(.1f,0,.1f);
                second.Position = destination + new Vector3(.2f,0,.2f);
                Verify();
                first.Position += new Vector3(.03f, .5f, .06f);
                _ = first.World;
                Verify();
                first.Position += Vector3.UnitX;
                Verify();
                second.Position -= Vector3.UnitZ;
                Verify();
            }
            grid.EndUpdate();
            scene.Objects[^1].Position = new(-7_000_000,0,7_000_000);
            Verify();
            grid.EndUpdate();
            scene.Objects[^1].Position = actor.Position;
            Verify();
        }
        finally { grid.EndUpdate(); }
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

    sealed class Edit(Action change, Action? start = null) : Component
    {
        public override void Start(GameObject owner) => start?.Invoke();
        public override void Update(GameObject owner, float dt) => change();
    }

    sealed class NamedAgent(string name) : GameObject(name)
    {
        public override bool Equals(object? other) => other is NamedAgent agent && agent.Name == Name;
        public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Name);
    }

    static void CheckOwnerReplacement()
    {
        var scene = new Scene();
        var editor = new GameObject("editor");
        var original = new NamedAgent("same");
        var next = new NamedAgent("same");
        int calls = 0;
        original.Add(new Edit(() => calls++, () => calls++));
        next.Add(new Edit(() => calls++, () => calls++));
        editor.Add(new Edit(() => scene.Objects[1] = original, () => scene.Objects[1] = next));
        scene.Objects.AddRange([editor, original]);
        scene.Start();
        scene.Update(0);
        Check(calls == 0, "Replaced owner ran after removal or replacement ran too early");
        scene.Update(0);
        Check(calls == 2, "Replacement did not start and update on the next step");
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

    static void CheckObstacleFreeBatch()
    {
        foreach (string mode in new[] { "single", "multiple", "callback" })
        {
            var scene = new Scene();
            var lead = new GameObject("lead") { Position = new(-10,0,0) };
            lead.Add(new NavAgentComponent { Target = "goal" });
            scene.AddObject(lead);
            var wall = new GameObject("wall") { Position = new(0,.5f,2.5f) };
            if (mode == "multiple") wall.Add(new MeshRendererComponent());
            void Insert() => wall.Components.Add(new ColliderComponent { Static=true, Size=new(3,1,1) });
            int step = 0;
            if (mode == "callback")
            {
                var edit = new GameObject("edit");
                edit.Add(new Edit(() => { if (++step == 2) Insert(); }));
                scene.AddObject(edit);
            }
            var walker = new GameObject("walker");
            var agent = walker.Add(new NavAgentComponent { Target = "goal", Speed = 60 });
            scene.AddObject(walker);
            for (int i=0;i<40;i++)
            {
                var other = new GameObject("other") { Position = new(8+i,0,4) };
                other.Add(new NavAgentComponent { Target = "missing" });
                scene.AddObject(other);
            }
            scene.Objects.AddRange([wall, new GameObject("goal") { Position=new(0,0,10) }]);
            using var game = new PlaySession(scene);
            game.Start();
            scene.Update(1f/60);
            var first = walker.Position;
            // The second step reuses the route. An unannounced insertion
            // before or inside this step must still block the next segment.
            if (mode != "callback") Insert();
            scene.Update(1f/60);
            Check(first.Z > .99f && walker.Position == first && agent.BlockCount == 1,
                $"Crowd kept an empty obstacle batch after {mode} insertion");
        }
    }

    static void CheckSoloTargetChanges()
    {
        var scene = new Scene();
        var owner = new GameObject("agent");
        var agent = owner.Add(new NavAgentComponent { Target = "goal" });
        var first = new GameObject("goal") { Position = new(5, 0, 0) };
        var second = new GameObject("goal") { Position = new(-5, 0, 0) };
        scene.Objects.AddRange([owner, first, second]);
        using var game = new PlaySession(scene);
        game.Start();
        void Step() => game.Step(1f / 60);
        Step();
        Check(agent.CurrentPath is [var right] && right == first.Position, "Wrong first solo target");
        scene.Objects.Reverse(1, 2);
        Step();
        Check(agent.CurrentPath is [var left] && left == second.Position, "Stale duplicate solo target");
        agent.Enabled = false;
        var stopped = owner.Position;
        Step();
        Check(owner.Position == stopped, "Disabled solo agent moved");
        agent.Enabled = true;
        agent.Target = "new goal";
        Step();
        Check(agent.CurrentPath.Count == 0 && owner.Position == stopped, "Solo agent followed missing target");
        first.Name = agent.Target;
        Step();
        Check(agent.CurrentPath is [var again] && again == first.Position, "Solo agent failed to reacquire target");
    }

    static void CheckDistinctTargets()
    {
        var scene = new Scene();
        var first = new GameObject("goal") { Position = new(10,0,1) };
        var second = new GameObject("goal") { Position = new(-10,0,1) };
        var upper = new GameObject("Goal") { Position = new(0,0,10) };
        var labels = new[] { "east", "west", "north" };
        var expected = new List<(NavAgentComponent agent, GameObject? goal)>();
        void Walker(string name, GameObject? goal)
        {
            var owner = new GameObject("walker");
            scene.AddObject(owner);
            expected.Add((owner.Add(new NavAgentComponent { Target=name, Speed=0 }), goal));
        }
        void Group(GameObject goal, GameObject? renamed)
        {
            foreach (var label in labels) Walker(label, scene.Objects.First(o => o.Name == label));
            // The fourth distinct lookup switches from individual name searches
            // to the batch index. Exercise both cached hits and cached misses.
            Walker("goal",goal);
            Walker("Goal",upper);
            Walker("renamed",renamed);
            Walker("renamed",renamed);
            Walker("goal",goal);
        }
        foreach (var label in labels) scene.AddObject(new GameObject(label) { Position = new(5,0,5) });
        Group(first,null);
        var edit = new GameObject("edit");
        edit.Add(new Edit(() => first.Name = "renamed"));
        scene.AddObject(edit);
        Group(second,first);
        for (int i = 0; i < 16; i++) scene.AddObject(new GameObject("prop"));
        scene.Objects.AddRange([first, second, upper]);
        using var game = new PlaySession(scene);
        game.Start();
        scene.Update(1f/60);
        foreach (var (agent, goal) in expected)
            Check(goal == null ? agent.PlanCount == 0 && agent.CurrentPath.Count == 0 :
                agent.CurrentPath is [var end] && end == goal.Position,
                $"Wrong batch target after duplicate, missing name or rename: {agent.Target}");
    }

    static void CheckMovingObstacleBatch()
    {
        foreach (int depth in new[] { 0, 1, 2, 3, 4 })
        {
            var direct = Run(depth, false);
            var rebuilt = Run(depth, true);
            Check(direct.SequenceEqual(rebuilt), "Live obstacle path differs from a rebuilt obstacle index");
        }

        static Vector3[] Run(int depth, bool rebuild)
        {
            bool child = depth != 0;
            var scene = new Scene();
            for (int i=0; i<40; i++)
            {
                var other = new GameObject("parked") { Position = new(100 + i*4,0,80) };
                other.Add(new NavAgentComponent { Target="missing" });
                other.Add(new ColliderComponent());
                scene.AddObject(other);
            }
            bool nested = depth == 4;
            float z = nested ? 22 : child ? 14 : 6;
            var mover = new NamedAgent("mover") { Position = new(-40,0,z) };
            mover.Add(new NavAgentComponent { Target="east", Speed=nested ? 1200 : 2400, CrowdAvoidance=false });
            scene.AddObject(mover);
            GameObject parent = mover;
            if (depth > 1)
            {
                parent = new GameObject("middle") { Parent = mover };
                if (depth == 3) parent.Add(new NavAgentComponent { Target="missing" });
                if (nested)
                {
                    // Parent and child each move 20 m before the walker.
                    parent.Position = new(0,0,-8);
                    parent.Add(new NavAgentComponent { Target="inner", Speed=1200, CrowdAvoidance=false });
                    scene.AddObject(new GameObject("inner") { Position=new(40,0,14) });
                }
                scene.AddObject(parent);
                var other = new GameObject("second box") { Parent=mover, Position=new(0,0,9) };
                other.Add(new ColliderComponent());
                scene.AddObject(other);
            }
            var box = child ? new GameObject("carried") { Parent=parent, Position=new(0,0,-8) } : mover;
            box.Add(new ColliderComponent());
            if (child) scene.AddObject(box);
            var sameName = new NamedAgent("mover") { Position = new(200,0,200) };
            sameName.Add(new NavAgentComponent { Target="missing" });
            sameName.Add(new ColliderComponent());
            scene.Objects.Add(sameName);
            if (rebuild)
            {
                var edit = new GameObject("rebuild");
                edit.Add(new Edit(() => { }));
                scene.AddObject(edit);
            }
            var walker = new GameObject("walker");
            var later = walker.Add(new NavAgentComponent { Target="north", Speed=480, CrowdAvoidance=false });
            walker.Add(new ColliderComponent());
            scene.AddObject(walker);
            scene.AddObject(new GameObject("east") { Position=new(40,0,z) });
            scene.AddObject(new GameObject("north") { Position=new(0,0,12) });
            using var game = new PlaySession(scene);
            game.Start();
            // Prime the direct route so the next update must sweep the actual
            // step against the box that has just crossed five obstacle cells.
            scene.Update(0);
            Check(later.CurrentPath.Count == 1 && later.BlockCount == 0, "Expected an open lane");
            scene.Update(1f/60);
            Check(MathF.Abs(box.WorldPosition.X) < .001f && box.WorldPosition.Z == 6 &&
                walker.Position == default && later.BlockCount == 1 && later.LastPlanReason == NavPlanReason.Blocked &&
                later.LastExpandedNodes > 0 && later.CurrentPath.Count > 1,
                $"Stale moving obstacle, child={child}, rebuild={rebuild}");
            return later.CurrentPath.ToArray();
        }
    }

    static void CheckSharedObstacleBounds()
    {
        foreach (int depth in new[] { 1, 2, 8, 9 })
        {
            var scene = new Scene();
            var actor = new GameObject("observer") { Position = new(2,0,0) };
            var nav = actor.Add(new NavAgentComponent { Radius = .25f });
            scene.AddObject(actor);
            for (int i = 0; i < 40; i++)
            {
                var filler = new GameObject("filler") { Position = new(120 + i*4,0,10) };
                filler.Add(new ColliderComponent());
                scene.AddObject(filler);
            }
            var chain = new List<GameObject>();
            for (int i = 0; i < depth; i++)
            {
                var mover = new GameObject("carrier") { Parent = chain.LastOrDefault() };
                mover.Add(new NavAgentComponent());
                scene.AddObject(mover);
                chain.Add(mover);
            }
            var child = new GameObject("box") { Parent=chain[^1], Position=new(4,0,3) };
            child.Add(new ColliderComponent());
            scene.AddObject(child);
            var index = new NavAgentComponent.ObstacleIndex();
            index.Build(scene, true);
            bool Blocked() => index.Blocked(nav, actor, null, new(2,0,6));
            Check(!Blocked(), "Unexpected initial obstruction");
            // Move both inside a cell and outside the supported grid. Once
            // unbounded, the obstacle must still follow every ancestor.
            foreach (float distance in new[] { 0, 32, 1_100_000f })
            {
                chain[0].Position = new(-2-distance,0,0);
                index.Moved(chain[0]);
                if (distance != 0) Check(!Blocked(), "Stale carried bounds");
                chain[^1].Position += new Vector3(distance,0,0);
                index.Moved(chain[^1]);
                Check(Blocked(), $"Missing carried obstruction at depth {depth}, distance {distance}");
                foreach (var mover in chain)
                {
                    mover.Position = default;
                    index.Moved(mover);
                }
                Check(!Blocked(), "Carried obstacle was not released");
            }
        }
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
