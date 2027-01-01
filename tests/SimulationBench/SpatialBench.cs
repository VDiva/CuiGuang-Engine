using System.Numerics;
using CuiGuang.Core;

static partial class SpatialBench
{
    const float Step = 1f / 60;

    static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    static void Props(Scene scene, int count, bool colliders)
    {
        for (int i = 0; i < count; i++)
        {
            var obj = new GameObject("prop") { Position = new(100+i%32,0,i/32) };
            if (colliders) obj.Add(new ColliderComponent { Static = true });
            else obj.Add(new MeshRendererComponent());
            scene.AddObject(obj);
        }
    }

    static TilemapComponent Columns(GameObject owner, int size, int maps = 1)
    {
        var map = owner.Add(new TilemapComponent { SolidLayer = 0 });
        map.Resize(size/maps,size);
        for (int x = 0; x < size/maps; x += 2)
            for (int y = 0; y < size; y++) map.SetTile(x,y,0);
        return map;
    }

    public static void Obstacles()
    {
        foreach (int count in new[] { 0, 1024 })
        {
            var scene = new Scene();
            var goal = new GameObject("goal") { Position = new(0,0,64) };
            scene.AddObject(goal);
            for (int i = 0; i < 128; i++)
            {
                var actor = new GameObject("actor") { Position = new(i%16,0,i/16) };
                actor.Add(new NavAgentComponent { Target = "goal", Speed = 0, CrowdAvoidance = false });
                scene.AddObject(actor);
            }
            Props(scene,1024,count != 0);
            using var play = new PlaySession(scene) { ProfileStep = true };
            play.Start();
            FrameBudgetBench.Measure($"Obstacles agents=128 colliders={count}", i =>
            {
                goal.Position = new(i%2,0,64);
                play.LastStepTimes = default;
                scene.Update(Step);
                var info = play.LastStepTimes;
                Require(info.navPlans == 128 && info.navExpanded == 0,"Unexpected obstacle query count");
                return (info.navPlans,info.navMs,info.navExpanded);
            });
        }
    }

    public static void TilesLong()
    {
        foreach (var (count,mode) in new[] {
            (0,""), (1,""), (48,""), (48,"mixed"), (48,"repaint"), (1,"toggle"), (1,"substeps") })
        {
            var scene = new Scene();
            var terrain = new GameObject("columns");
            var map = Columns(terrain,256,mode=="mixed" ? 2 : 1);
            scene.AddObject(terrain);
            if (mode=="mixed")
            {
                var obstacle = new GameObject("static") { Position = new(2048,0,0) };
                obstacle.Add(new Collider2DComponent());
                scene.AddObject(obstacle);
                var second = new GameObject("columns2") { Position = new(128,0,0) };
                Columns(second,256,2);
                scene.AddObject(second);
            }
            if (mode=="repaint") map.Layers = 2;
            int start = scene.Objects.Count;
            bool distant = count == 1 && mode != "toggle";
            for (int i = 0; i < count; i++)
            {
                var box = new GameObject("box") { Position = new(distant ? 1024 : i*2+.5f,256.5f,0) };
                box.Add(new Rigidbody2DComponent { GravityScale = distant ? 0 : 1 });
                box.Add(new Collider2DComponent());
                scene.AddObject(box);
            }
            using var play = new PlaySession(scene) { ProfileStep = true };
            play.Start();
            FrameBudgetBench.Measure($"Tiles runs=32768 bodies={count} {mode}".TrimEnd(), i =>
            {
                int builds = play.Physics2D.TileOrderBuilds;
                if (mode=="toggle") scene.Objects[start].Enabled = i%2 == 1;
                if (mode=="substeps")
                    scene.Objects[start].Get<Rigidbody2DComponent>()!.Velocity = new(i%2==0 ? 75 : 0,0);
                if (mode=="repaint")
                {
                    map.SetTile(0,0,i%2);
                    map.SetTile(1,0,i%2-1,1);
                }
                play.Step(CuiGuang.Time.fixedDeltaTime);
                return (play.Physics2D.TileOrderBuilds-builds,play.LastStepTimes.fixedPhysics,play.Physics2D.LastTileChunksSkipped);
            });
            if (count > 0 && !distant) Require(play.Physics2D.LastTileChunksSkipped > 0 &&
                play.Physics2D.TileOrderBuilds == 1 &&
                scene.Objects.Skip(start).All(o => o.Get<Rigidbody2DComponent>()!.Grounded), "Missing or rebuilt terrain contacts");
        }
    }

    public static void Check()
    {
        CheckIndex();
        CheckWall();
        CheckRetry();
        CheckMovable();
        CheckTerrainRows();
        CheckTerrainReuse();
        CheckFocus();
        var control = TerrainTrace(false);
        Require(control.SequenceEqual(TerrainTrace(true)), "Cached terrain changed motion or contact order");
        Console.WriteLine("PASS  Obstacle updates / retries / tile edits and sweep parity / UI keyboard navigation");
    }

    static void CheckIndex()
    {
        var scene = new Scene();
        var actor = new GameObject("agent");
        var nav = actor.Add(new NavAgentComponent());
        scene.AddObject(actor);
        var random = new Random(1701);
        float Next() => random.NextSingle()*128-64;
        for (int i = 0; i < 128; i++)
        {
            var obstacle = new GameObject("wall")
            {
                Position = new(Next(), i%7 == 0 ? 8 : .5f, Next()),
                Rotation = new(0, Next(), 0)
            };
            obstacle.Add(new ColliderComponent { Static = true, Size = new(i%23 == 0 ? 128 : 1,1,2) });
            scene.AddObject(obstacle);
        }
        var index = new NavAgentComponent.ObstacleIndex();
        index.Build(scene);
        var blocks = new List<NavAgentComponent.Block>();
        int hits = 0;
        for (int i = 0; i < 256; i++)
        {
            nav.Radius = i%5 * .25f;
            actor.Position = new(i%3 == 0 ? 8 : Next(),0,Next());
            Vector3 end = i%16 == 0 ? new(-1000,0,1000) : new(Next(),0,Next());
            var target = scene.Objects[1+i%128];
            index.Collect(nav,actor,target,blocks);
            bool reference = blocks.Any(b => b.Cuts(actor.Position,end));
            if (reference) hits++;
            Require(index.Blocked(nav,actor,target,end) == reference,"Spatial query disagreed with full corridor scan");
        }
        Require(index.Count == 128 && hits is > 0 and < 256,"Incomplete index fixture");
    }

    static void CheckWall()
    {
        var scene = new Scene();
        scene.AddObject(new GameObject("goal") { Position = new(0,0,10) });
        var actor = new GameObject("actor");
        var nav = actor.Add(new NavAgentComponent { Target = "goal", Speed = 2, CrowdAvoidance = false });
        scene.AddObject(actor);
        var parent = new GameObject("parent") { Position = new(10,0,0) };
        scene.AddObject(parent);
        var wall = new GameObject("wall") { Position = new(0,.5f,1.25f) };
        wall.Add(new ColliderComponent { Static = true, Size = new(1.5f,1,.5f) });
        scene.AddObject(wall);
        scene.Reparent(wall,parent,false);
        Props(scene,80,true);
        using var play = new PlaySession(scene);
        play.Start();
        play.Step(Step);
        Require(nav.LastPlanReason == NavPlanReason.Initial && nav.RemainingPathCount == 1,"Initial route");
        parent.Position = default;
        for (int i = 0; i < 360; i++)
        {
            var from = actor.Position;
            play.Step(Step);
            var p = actor.Position;
            Require(Math.Abs(p.X) >= 1 || p.Z <= .75f || p.Z >= 1.75f,"Agent walked through a new wall");
            if (!nav.IsBlocked) continue;
            Require(p == from && nav.LastBlockedPosition == from && nav.PlanCount == 2 &&
                nav.LastPlanReason == NavPlanReason.Blocked && nav.LastExpandedNodes > 0 &&
                nav.RemainingPathCount == nav.CurrentPath.Count && nav.RemainingPathCount > 1,"Missed blocked step or detour");
        }
        Require(nav.BlockCount == 1 && !nav.IsBlocked && nav.RemainingPathCount == 0 &&
            Vector3.Distance(actor.Position,new(0,0,10)) < .81f,"Did not complete detour");
    }

    static void CheckRetry()
    {
        var scene = new Scene();
        scene.AddObject(new GameObject("goal") { Position = new(0,0,10) });
        var actor = new GameObject("actor");
        scene.AddObject(actor);
        var nav = actor.Add(new NavAgentComponent { Target = "goal", Speed = 0, CrowdAvoidance = false });
        Props(scene,40,true);
        using var play = new PlaySession(scene);
        play.Start();
        scene.Update(Step);
        nav.Radius += .1f;
        scene.Update(Step);
        Require(nav.PlanCount == 2 && nav.LastPlanReason == NavPlanReason.SettingsChanged,"Radius didn't invalidate plan");
        var wall = new GameObject("gate") { Position = new(0,.5f,2) };
        var col = wall.Add(new ColliderComponent { Size = new(1000,1,.01f) });
        scene.AddObject(wall);
        nav.Speed = 300;
        scene.Update(Step);
        Require(nav.IsBlocked && nav.LastPlanReason == NavPlanReason.Blocked && nav.RemainingPathCount == 0 &&
            actor.Position == default && nav.LastBlockedPosition == Vector3.Zero,"Fast step tunneled through a wall");
        col.Trigger = true;
        for (int i = 0; i < 32 && nav.IsBlocked; i++) scene.Update(Step);
        Require(nav.LastPlanReason == NavPlanReason.Retry && !nav.IsBlocked && Math.Abs(actor.Position.Z-5)<.001f,"No retry after trigger change");
        actor.Position = default;
        col.Trigger = false;
        col.Enabled = false;
        scene.Update(Step);
        Require(Math.Abs(actor.Position.Z-5)<.001f,"Disabled collider blocked movement");
        actor.Position = default;
        col.Enabled = true;
        scene.RemoveObject(wall);
        scene.Update(Step);
        Require(Math.Abs(actor.Position.Z-5)<.001f,"Removed collider blocked movement");
        nav.Speed = 0;
        var replacement = new GameObject("other") { Position = new(.1f,0,10) };
        scene.AddObject(replacement);
        nav.Target = "other";
        scene.Update(Step);
        Require(nav.LastPlanReason == NavPlanReason.TargetMoved && nav.CurrentPath[^1] == replacement.Position,
            "Close replacement target reused the previous path");
        replacement.Enabled = false;
        scene.Update(Step);
        Require(nav.CurrentPath.Count == 0,"Kept a path to an inactive target");
    }

    static void CheckMovable()
    {
        var scene = new Scene();
        scene.AddObject(new GameObject("right") { Position = new(10,0,0) });
        scene.AddObject(new GameObject("goal") { Position = new(0,0,10) });
        var mover = new GameObject("mover") { Position = new(-5,0,0) };
        mover.Add(new NavAgentComponent { Target = "right", Speed = 300, CrowdAvoidance = false });
        scene.AddObject(mover);
        var wall = new GameObject("moving wall") { Position = new(0,.5f,3) };
        wall.Add(new ColliderComponent { Static = true });
        scene.AddObject(wall);
        scene.Reparent(wall,mover,false);
        var actor = new GameObject("actor");
        var nav = actor.Add(new NavAgentComponent { Target = "goal", Speed = 0 });
        scene.AddObject(actor);
        Props(scene,80,true);
        using var play = new PlaySession(scene);
        play.Start();
        scene.Update(Step);
        Require(Math.Abs(wall.WorldPosition.X)<.001f && nav.LastExpandedNodes > 0 && nav.RemainingPathCount > 1,
            "Earlier agent moved a wall but the next query used stale bounds");
    }

    static List<string> TerrainTrace(bool cached)
    {
        var scene = new Scene();
        var parent = new GameObject("parent");
        // An inert kinematic ancestor forces the ordinary live sweep at the same transform.
        if (!cached) parent.Add(new Rigidbody2DComponent { Kinematic = true });
        scene.AddObject(parent);
        var actor = new GameObject("actor") { Position = new(.5f,32.5f,0) };
        var body = actor.Add(new Rigidbody2DComponent());
        actor.Add(new Collider2DComponent());
        actor.Add(new Collider2DComponent { Offset = new(2,0), Size = new(.6f,1), Trigger = true });
        scene.AddObject(actor);
        var terrain = new GameObject("terrain");
        var map = Columns(terrain,32);
        scene.AddObject(terrain);
        scene.Reparent(terrain,parent,false);
        var sensor = new GameObject("sensor") { Position = new(2.75f,31.7f,0) };
        var col = sensor.Add(new Collider2DComponent { Trigger = true });
        scene.AddObject(sensor);
        var extra = new GameObject("static") { Position = new(6.5f,31.7f,0) };
        var block = extra.Add(new Collider2DComponent());
        scene.AddObject(extra);
        var second = new GameObject("terrain2") { Position = new(0,.1f,0) };
        var right = Columns(second,32);
        scene.AddObject(second);
        scene.Reparent(second,parent,false);
        var trace = new List<string>();
        using var play = new PlaySession(scene);
        play.ContactEntered2D += (a,b,t) => trace.Add($"+{a.Name},{b.Name},{t}");
        play.ContactStayed2D += (a,b,t) => trace.Add($"={a.Name},{b.Name},{t}");
        play.ContactExited2D += (a,b,t) => trace.Add($"-{a.Name},{b.Name},{t}");
        play.Start();
        for (int i = 0; i < 55; i++)
        {
            switch (i)
            {
                case 2: sensor.Position = new(3.25f,31.7f,0); break;
                case 4: map.SetTile(0,31,-1); break;
                case 6: right.SetTile(0,31,-1); break;
                case 8: parent.Position = new(0,-.5f,0); break;
                case 11: map.TileSize = 1.01f; break;
                case 15: map.Enabled = false; break;
                case 16: map.Enabled = true; break;
                case 18: block.Trigger = true; break;
                case 19: block.Trigger = false; break;
                case 20: second.Scale = new(1.2f,1,1); break;
                case 23: sensor.Position = new(4.5f,31,0); break;
                case 24: extra.Position = new(4.5f,31,0); break;
                case 25: second.Enabled = false; break;
                case 26: col.Trigger = false; break;
                case 27: col.Trigger = true; break;
                case 28: second.Enabled = true; break;
                case 32: body.Velocity = new(0,-60); break;
                case 35: body.Velocity = new(2,0); break;
                case 44: map.SolidLayer = -1; break;
                case 46: map.SolidLayer = 0; break;
                case 49: actor.Enabled = sensor.Enabled = false; break;
            }
            play.Step(CuiGuang.Time.fixedDeltaTime);
            if (i == 3)
            {
                Require(body.Grounded && trace.Any(x => x.StartsWith("+sensor")),"Expected solid and trigger contacts");
                Require(play.Physics2D.TileOrderBuilds == (cached ? 1 : 0) &&
                    (!cached || play.Physics2D.LastTileChunksSkipped > 0),"Tile order or chunk cache unused");
            }
            trace.Add($"{actor.Position:R}|{body.Velocity:R}|{body.Grounded}");
        }
        return trace;
    }
}
