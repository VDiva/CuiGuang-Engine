using System.Numerics;
using CuiGuang.Core;

static class NavigationRefreshBench
{
    static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    static GameObject Wall(float x, float z, float width, float depth = 1) =>
        new("wall") { Position = new(x,.5f,z),
            Components = { new ColliderComponent { Static = true, Size = new(width,1,depth) } } };

    public static void Check()
    {
        CompareSearch();
        CheckLongGridPaths();
        CheckDistantObstacles();
        CheckFairness(false);
        CheckFairness(true);
        CheckGate(fast: false);
        CheckGate(fast: true);
        CheckRetryCadence();
        CheckFailedSearch(false);
        CheckFailedSearch(true);
        CheckWideBarriers();
        CheckNarrowRailDetour();
        CheckPathSnapshots();
        CheckSpawn();
        Console.WriteLine("PASS  Detour window / fair refreshes / deferred motion and gate changes");
    }

    static void CheckDistantObstacles()
    {
        var scene = new Scene();
        var actor = new GameObject("agent");
        var nav = actor.Add(new NavAgentComponent());
        scene.AddObject(actor);
        for (int i=0; i<64; i++) scene.AddObject(Wall(1000+i, 8, 1));
        var index = new NavAgentComponent.ObstacleIndex();
        index.Build(scene);
        bool Blocked(float x) => index.Blocked(nav, actor, null, new(x,0,16));
        Require(!Blocked(0), "Distant static group in clear corridor");
        // A later route in the same batch needs the previously unused buckets.
        actor.Position = new(1001,0,0);
        Require(Blocked(1001), "Missed first local route after distant rejection");
        actor.Position = Vector3.Zero;
        var gate = scene.Objects[1];
        gate.Position = new(0,.5f,8);
        index.Build(scene);
        Require(Blocked(0), "Stale extent after moving a wall");
        gate.Components.Clear();
        index.Build(scene);
        Require(!Blocked(0), "Stale extent after direct removal");
        var parent = new GameObject("moving") { Position = new(1000,0,0) };
        parent.Add(new NavAgentComponent());
        var child = Wall(0,8,1);
        child.Parent = parent;
        scene.AddObject(parent);
        scene.AddObject(child);
        index.Build(scene);
        Require(!Blocked(0), "Distant child blocked path");
        parent.Position = Vector3.Zero;
        Require(Blocked(0), "Movable child rejected by original static extent");
    }

    static void CheckFailedSearch(bool indexed)
    {
        var scene = new Scene();
        var actor = new GameObject("agent");
        var goal = new GameObject("goal") { Position = new(0,0,42) };
        var nav = actor.Add(new NavAgentComponent { Target="goal", Speed=0 });
        // Exercise actual failed A* searches, below the wide-wall cutoff.
        var door = Wall(0,30,180);
        var parent = new GameObject("moving parent");
        door.Parent = parent;
        scene.AddObject(parent);
        scene.AddObject(actor);
        scene.AddObject(goal);
        scene.AddObject(door);
        if (indexed) for (int i = 0; i < 64; i++) scene.AddObject(Wall(2000+i,0,1));
        using var play = new PlaySession(scene);
        play.Start();
        scene.Update(.01f);
        Require(nav.IsBlocked && nav.LastExpandedNodes > 64, "Expected a failed search");
        scene.Update(.5f);
        Require(nav.PlanCount == 2 && nav.LastExpandedNodes == 0 && nav.IsBlocked,
            "Unchanged retry repeated the search");
        // Both shifts are smaller than the normal target movement threshold.
        goal.Position += new Vector3(.1f,0,0);
        scene.Update(.5f);
        Require(nav.LastExpandedNodes > 0 && nav.IsBlocked, "Missed small target change");
        actor.Position += new Vector3(.1f,0,0);
        scene.Update(.5f);
        Require(nav.LastExpandedNodes > 0 && nav.IsBlocked, "Missed changed start");
        scene.Update(.5f);
        Require(nav.LastExpandedNodes == 0, "Failed to reuse second search");
        // The direct segment is still blocked. A shortcut based on the
        // segment alone would keep the previously failed path.
        door.Get<ColliderComponent>()!.Size = new(2,1,1);
        scene.Update(.5f);
        Require(!nav.IsBlocked && nav.RemainingPathCount > 1 && nav.LastExpandedNodes > 0,
            "Shrinking a gate did not unlock a detour");
        door.Get<ColliderComponent>()!.Size = new(180,1,1);
        scene.Update(2);
        Require(nav.IsBlocked, "Gate did not close");
        parent.Position = new(0,0,-4);
        scene.Update(.5f);
        Require(nav.LastExpandedNodes > 0, "Missed parent movement");
        door.Get<ColliderComponent>()!.Trigger = true;
        scene.Update(.5f);
        Require(!nav.IsBlocked && nav.RemainingPathCount == 1, "Gate did not reopen");
    }

    static void CheckWideBarriers()
    {
        foreach (bool alongX in new[] { false, true })
        foreach (int sign in new[] { -1, 1 })
        foreach (float cell in new[] { .15f, .5f, 1.5f, 5f })
        {
            var scene = new Scene();
            Vector3 At(float lateral, float along) => cell * (alongX
                ? new Vector3(along * sign,0,lateral) : new Vector3(lateral,0,along * sign));
            var start = new Vector3(36.25f,0,-40.75f);
            var actor = new GameObject("actor") { Position = start };
            var nav = actor.Add(new NavAgentComponent { CellSize=cell, StopDistance=cell });
            scene.AddObject(actor);
            var goal = start + At(7,84);
            var wall = Wall(0,0,alongX ? cell : 1000*cell,alongX ? 1000*cell : cell);
            wall.Position += start + At(2,60);
            scene.AddObject(wall);
            var search = new NavAgentComponent.GridSearch();
            var index = new NavAgentComponent.ObstacleIndex();
            var path = new Queue<Vector3>();
            index.Build(scene);
            Require(search.Detour(nav,index,actor,null,goal,path) == 0 && path.Count == 0,
                "Did not reject an unreachable wall end");
            // Small obstacles behind us leave enough one-turn paths.
            var extra = Wall(12000,12000,1);
            scene.AddObject(extra);
            index.Build(scene);
            Require(search.Detour(nav,index,actor,null,goal,path) == 0 && path.Count == 0,
                "A distant obstacle should not prevent the early exit");
            extra.Position = start + At(0,-25) + new Vector3(0,.5f,0);
            index.Build(scene);
            Require(search.Detour(nav,index,actor,null,goal,path) == 0 && path.Count == 0,
                "A small prop disabled the full-scan wall test");
            for (int i = 0; i < 40; i++) scene.AddObject(Wall(14000+i,12000,1));
            index.Build(scene);
            Require(search.Detour(nav,index,actor,null,goal,path) == 0 && path.Count == 0,
                "Indexed obstacle scan missed the wide wall");
            // A second wall behind us can leave too few reachable cells.
            // A blocked start row must also cut off all columns beyond it.
            extra.Position = start + At(0,-19) + new Vector3(0,.5f,0);
            extra.Get<ColliderComponent>()!.Size = alongX ? new(cell,1,200*cell) : new(200*cell,1,cell);
            index.Build(scene);
            Require(search.Detour(nav,index,actor,null,goal,path) > 0 && path.Count == 0,
                "Wide barrier disagrees with full search");
            extra.Position = start + At(6,0) + new Vector3(0,.5f,0);
            extra.Get<ColliderComponent>()!.Size = new(cell,1,cell);
            var opposite = Wall(0,0,cell,cell);
            opposite.Position = start + At(-6,0) + new Vector3(0,.5f,0);
            scene.AddObject(opposite);
            index.Build(scene);
            Require(search.Detour(nav,index,actor,null,goal,path) > 0 && path.Count == 0,
                "Counted columns across a blocked start row");
            float radius = nav.Radius;
            nav.Radius = 0;
            extra.Position = start + At(.5f,0) + new Vector3(0,.5f,0);
            opposite.Position = start + At(-.5f,0) + new Vector3(0,.5f,0);
            extra.Get<ColliderComponent>()!.Size = opposite.Get<ColliderComponent>()!.Size =
                new(.1f*cell,1,.1f*cell);
            index.Build(scene);
            Require(search.Detour(nav,index,actor,null,goal,path) > 0 && path.Count == 0,
                "Counted a horizontal edge across a sub-cell blocker");
            nav.Radius = radius;
            scene.RemoveObject(opposite);
            scene.RemoveObject(extra);
            nav.StopDistance = 32 * cell;
            index.Build(scene);
            Require(search.Detour(nav,index,actor,null,goal,path) > 0 && path.Count != 0,
                "Goal tolerance reaches the start side");
            path.Clear();
            nav.StopDistance = cell;
            wall.Position += At(490,0);
            index.Build(scene);
            Require(search.Detour(nav,index,actor,null,goal,path) > 0 && path.Count != 0,
                "An accessible end of a wide wall was skipped");
        }

        var level = new Scene();
        level.AddObject(new GameObject("goal") { Position = new(0,0,42) });
        var gate = Wall(0,30,500);
        level.AddObject(gate);
        var owner = new GameObject("actor");
        var agent = owner.Add(new NavAgentComponent { Target="goal" });
        level.AddObject(owner);
        using var play = new PlaySession(level);
        play.Start();
        level.Update(.01f);
        Require(agent.PlanCount == 1 && agent.IsBlocked && agent.LastExpandedNodes == 0, "Initial wall test");
        gate.Get<ColliderComponent>()!.Size = new(2,1,1);
        level.Update(.5f);
        Require(!agent.IsBlocked && agent.RemainingPathCount > 0 && owner.Position != default,
            "Missed a newly opened passage");
    }

    static void CheckNarrowRailDetour()
    {
        var search = new NavAgentComponent.GridSearch();
        var index = new NavAgentComponent.ObstacleIndex();
        var blocks = new List<NavAgentComponent.Block>();
        foreach (bool alongX in new[] { false, true })
        foreach (int sign in new[] { -1, 1 })
        foreach (float cell in new[] { .5f, 1f })
        {
            var scene = new Scene();
            var start = new Vector3(13.25f,0,-32.5f);
            Vector3 At(float lateral, float along) => cell * (alongX
                ? new Vector3(sign*along,0,lateral) : new Vector3(lateral,0,sign*along));
            void Rail(float left, float right, float back, float front)
            {
                var center = start + At((left+right)*.5f,(back+front)*.5f);
                var size = Vector3.Abs(At(right-left,front-back));
                scene.AddObject(Wall(center.X,center.Z,size.X,size.Z));
            }

            var actor = new GameObject("actor") { Position=start };
            var nav = actor.Add(new NavAgentComponent { CellSize=cell, Radius=.02f*cell, StopDistance=0 });
            scene.AddObject(actor);
            var goal = start + At(0,5);
            // The two side rails cut start-row edges without covering grid
            // points. The narrow passage keeps a 300-cell detour affordable.
            Rail(-1100,300,1.4f,2.7f);
            Rail(-.6f,-.4f,-2,.6f);
            Rail(.4f,.6f,-2,.6f);
            Rail(-.6f,.6f,-1.6f,-1.4f);
            Rail(-1100,-.5f,.4f,.6f);
            Rail(.5f,1100,.4f,.6f);
            Rail(-1100,1100,5.4f,5.6f);
            foreach (bool indexed in new[] { false, true })
            {
                if (indexed) for (int i=0;i<40;i++) Rail(2000+i,2001+i,2000,2001);
                index.Build(scene);
                var path = new Queue<Vector3>();
                int expanded = search.Detour(nav,index,actor,null,goal,path);
                Require(expanded > 0 && path.Count > 0 && path.Last() == goal &&
                    path.Any(p => (alongX ? p.Z-start.Z : p.X-start.X) > 300*cell),
                    "Thin rails hid a reachable detour around the wide wall");
                index.Collect(nav,actor,null,blocks);
                var from = start;
                foreach (var point in path)
                {
                    foreach (var block in blocks)
                        Require(!block.Cuts(from,point), "Narrow-rail detour crossed a wall");
                    from = point;
                }
            }
        }
    }

    static void CheckPathSnapshots()
    {
        var scene = new Scene();
        var actor = new GameObject("agent");
        var nav = actor.Add(new NavAgentComponent { Target="goal", Speed=100, StopDistance=0 });
        var goal = new GameObject("goal") { Position = new(0,0,2) };
        scene.AddObject(actor);
        scene.AddObject(goal);
        using var play = new PlaySession(scene);
        play.Start();
        scene.Update(.1f);
        var first = nav.CurrentPath;
        Require(nav.RemainingPathCount == 0 && first.Count == 1 && first[0] == goal.Position &&
            ReferenceEquals(first, nav.CurrentPath), "First read after consuming direct path");
        goal.Position = new(4,0,2);
        scene.Update(.01f);
        Require(nav.RemainingPath.Count == 1 && nav.RemainingPath[0] == goal.Position &&
            first[0] == new Vector3(0,0,2), "Replanned route mutated a published snapshot");
        goal.Enabled = false;
        scene.Update(.01f);
        Require(nav.CurrentPath.Count == 0 && nav.RemainingPath.Count == 0, "Reset kept a direct route");
    }

    static void CheckSpawn()
    {
        var scene = new Scene { NavigationRefreshBudget = 1, BudgetInitialNavigation = true };
        scene.AddObject(new GameObject("goal") { Position = new(0,0,8) });
        scene.AddObject(Wall(0,4,2));
        var actors = new GameObject[12];
        for (int i = 0; i < actors.Length; i++)
        {
            var actor = actors[i] = new GameObject("actor") { Position = new(i == 11 ? 8 : 0,0,0) };
            actor.Add(new NavAgentComponent { Target="goal", CrowdAvoidance=false, Speed=5 });
            scene.AddObject(actor);
        }
        using var play = new PlaySession(scene);
        play.Start();
        scene.Update(.05f);
        Require(actors[0].Position.Z > 0 && actors[^1].Position.Z > 0 &&
            actors[1].Position == default && actors[1].Get<NavAgentComponent>()!.DeferredPlanSteps == 1,
            "Spawn scheduling delayed a straight path or moved a waiting actor");
        for (int step = 0; step < 70; step++) scene.Update(.05f);
        Require(actors.All(a => Vector3.Distance(a.Position,new(0,0,8)) <= .801f),
            "Failed to arrive after staggered spawn");
    }

    static void CheckRetryCadence()
    {
        var scene = new Scene { NavigationRefreshBudget = 1 };
        scene.AddObject(new GameObject("goal") { Position = new(0,0,6) });
        // Start inside a closed gate so failed paths are very cheap.
        var gate = Wall(0,0,4);
        scene.AddObject(gate);
        var group = new GameObject[6];
        for (int i=0; i<group.Length; i++)
        {
            var actor = group[i] = new GameObject("waiting");
            actor.Add(new NavAgentComponent { Target="goal", CrowdAvoidance=false });
            scene.AddObject(actor);
        }
        using var play = new PlaySession(scene);
        play.Start();
        for (int step=0; step<45; step++) scene.Update(1f/60);
        Require(group.All(actor => actor.Position == default && actor.Get<NavAgentComponent>()!.PlanCount == 2),
            "Unexpected failed-route retry count");
        scene.RemoveObject(gate);
        for (int step=0; step<12; step++) scene.Update(1f/60);
        Require(group.All(actor => actor.Position.Z > 0), "Deferred time was added to the next retry interval");
    }

    static void CheckLongGridPaths()
    {
        // Cross the width of the slot table many times. Neighbouring rows
        // can map to the same slot, including the start slot. Keep the entire
        // parent chain visible and reuse the scratch table between searches.
        var scene = new Scene();
        var actor = new GameObject("long grid");
        var nav = actor.Add(new NavAgentComponent { SmoothPath=false, StopDistance=0, CellSize=1 });
        scene.AddObject(actor);
        var index = new NavAgentComponent.ObstacleIndex();
        index.Build(scene);
        var search = new NavAgentComponent.GridSearch();
        var path = new Queue<Vector3>();
        foreach (var axis in new[] { Vector3.UnitZ, -Vector3.UnitX, -Vector3.UnitZ, Vector3.UnitX })
        {
            const int distance = 1024;
            int expanded = search.Detour(nav, index, actor, null, axis * distance, path);
            Require(expanded == distance+1 && path.Count == distance, "Unexpected long grid search");
            for (int step=1; step<=distance; step++)
                Require(path.Dequeue() == axis * step, "Lost predecessor on a long grid path");
        }
    }

    static void CompareSearch()
    {
        // The route must leave the initial window. A second obstacle beyond
        // that window must be considered both during A* and string pulling.
        var scene = new Scene();
        var actor = new GameObject("actor");
        var nav = actor.Add(new NavAgentComponent { StopDistance = .2f, CellSize = .6f });
        scene.AddObject(actor);
        scene.AddObject(Wall(0, 8, 35));
        scene.AddObject(Wall(18, 10, 2, 3));
        scene.AddObject(Wall(-18, 10, 2, 3));
        var reference = new NavAgentComponent.ObstacleIndex();
        var indexed = new NavAgentComponent.ObstacleIndex();
        var search = new NavAgentComponent.GridSearch();
        reference.Build(scene);
        for (int i = 0; i < 200; i++) scene.AddObject(Wall(1024 + i, i%16, 2));
        indexed.Build(scene);
        var goal = new Vector3(0,0,18);
        foreach (var smooth in new[] { true, false })
        foreach (float x in new[] { -1.75f, 0, 1.75f })
        {
            nav.SmoothPath = smooth;
            actor.Position = new(x,0,0);
            var expected = new Queue<Vector3>();
            var actual = new Queue<Vector3>();
            int before = search.Detour(nav,reference,actor,null,goal,expected);
            int after = search.Detour(nav,indexed,actor,null,goal,actual);
            Require(expected.Any(p => Math.Abs(p.X) > 17.5f) && before == after && expected.SequenceEqual(actual),
                $"Detour mismatch at {x}, smoothing {smooth}: nodes {before}/{after}, points {expected.Count}/{actual.Count}");
        }
    }

    static void CheckFairness(bool behavior)
    {
        // All agents become due on every step. Without age ordering the
        // first object would get the entire budget forever.
        var scene = new Scene { NavigationRefreshBudget = 1 };
        var agents = new NavAgentComponent[8];
        scene.AddObject(new GameObject("goal") { Position = new(0,0,8) });
        scene.AddObject(Wall(0,4,2));
        for (int i = 0; i < agents.Length; i++)
        {
            var owner = new GameObject("actor");
            agents[i] = owner.Add(new NavAgentComponent { Target="goal", Speed=0 });
            if (behavior) owner.Add(new LogicAssetsComponent
            {
                Behavior = new BehaviorAsset { Interval=.02f, Root=new() { Op=BehaviorOp.Chase, Target="goal", Value=0 } }
            });
            owner.Add(new AnimatorComponent());
            scene.AddObject(owner);
        }
        using var play = new PlaySession(scene);
        play.Start();
        scene.Update(.03f);
        Require(agents.All(a => a.PlanCount == 1 && a.RemainingPathCount > 1), "Deferred initial route");
        for (int t=0; t<agents.Length; t++)
        {
            scene.Update(2);
            Require(agents.Sum(a => a.PlanCount) == agents.Length + t + 1, "Wrong refresh count");
        }
        Require(agents.All(a => a.PlanCount == 2) && agents[^1].LastPlanDelaySteps == agents.Length-1,
            "Starved an older request");
        scene.NavigationRefreshBudget = 0;
        scene.Update(2);
        Require(agents.All(a => a.PlanCount == 3 && a.DeferredPlanSteps == 0), "Unlimited mode");
    }

    static void CheckGate(bool fast)
    {
        var scene = new Scene { NavigationRefreshBudget = 1 };
        scene.AddObject(new GameObject("goal") { Position = new(0,0,8) });
        var gate = Wall(0,4,2);
        scene.AddObject(gate);
        var agents = new GameObject[3];
        for (int i=0; i<agents.Length; i++)
        {
            var actor = agents[i] = new GameObject("agent");
            actor.Add(new NavAgentComponent { Target="goal", Speed=0, CrowdAvoidance=false });
            scene.AddObject(actor);
        }
        using var play = new PlaySession(scene);
        play.Start();
        scene.Update(.01f);
        var last = agents[^1].Get<NavAgentComponent>()!;
        scene.Update(2);
        Require(last.DeferredPlanSteps == 1 && last.RemainingPathCount > 0, "Lost previous route");
        // Use both a budget-consuming search (movement must catch the gate)
        // and an early rejection (the pending refresh can finish immediately).
        var barrier = Wall(0, .8f, fast ? 500 : 180, .05f);
        scene.AddObject(barrier);
        last.Speed = 100;
        scene.Update(.05f);
        Require(agents[^1].Position == default && last.IsBlocked &&
            last.LastPlanReason == (fast ? NavPlanReason.Periodic : NavPlanReason.Blocked) &&
            last.DeferredPlanSteps == 0, "Deferred movement ignored new barrier");
        if (!fast)
        {
            scene.Update(2);
            Require(last.DeferredPlanSteps == 1 && last.IsBlocked, "Expected a pending retry");
        }
        scene.RemoveObject(barrier);
        scene.RemoveObject(gate);
        scene.Update(fast ? .5f : .01f);
        Require(!last.IsBlocked && last.LastPlanReason == NavPlanReason.Retry && last.DeferredPlanSteps == 0 &&
            agents[^1].Position.Z > 0, "Failed to recover through an opened gate");
    }

    public static void Run(bool stages = false)
    {
        foreach (var (kind, n, far) in new[] { ("emptyAnimator",128,1024), ("narrow",256,0),
                     ("distantX",64,1024), ("noRoute",64,0) })
        {
            bool animated = kind == "emptyAnimator", sealedPath = kind == "noRoute";
            var scene = new Scene();
            scene.AddObject(new GameObject("goal") { Position = new(0,0,animated?200:42) });
            var agents = new NavAgentComponent[n];
            for (int i=0; i<n; i++)
            {
                var owner = new GameObject("agent") { Position = new((i%8-3.5f)*1.2f,0,-(i/8)*1.2f) };
                agents[i] = owner.Add(new NavAgentComponent { Target="goal" });
                if (animated) owner.Add(new AnimatorComponent());
                else owner.Add(new MeshRendererComponent());
                scene.AddObject(owner);
            }
            if (!animated) scene.AddObject(Wall(0,30,sealedPath?500:6));
            for (int i=0; i<far; i++) scene.AddObject(Wall(1000+i%32,i/32,1));
            using var play = new PlaySession(scene) { ProfileStep = true };
            play.Start();
            int maxDelay = 0;
            FrameBudgetBench.Measure($"Crowd {n} {kind}", _ =>
            {
                play.Step(1f/60);
                var info = play.LastStepTimes;
                if (info.navPlans > 0)
                    foreach (var agent in agents) maxDelay = Math.Max(maxDelay, agent.LastPlanDelaySteps);
                return (info.navPlans,info.navMs,info.navExpanded);
            }, stages ? play : null);
            Require(agents.All(a => a.PlanCount >= 6 && (sealedPath ? a.IsBlocked : a.RemainingPathCount > 0)),
                "Missing refreshes, retry or route");
            Console.WriteLine($"Refresh {kind} maxDelay={maxDelay} steps minPlans={agents.Min(a => a.PlanCount)}");
        }
    }
}
