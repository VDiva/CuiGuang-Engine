using System.Numerics;
using CuiGuang;
using CuiGuang.Core;
using CuiGuang.Core.PhysicsEngine;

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
        Prewarm();
        StaticSync();
        StaticOrderAndEdits();
        StaticContactEdit();
        Add2DInContact();
        TilemapRuns();
        OrderedContacts();
        CompoundContactAcrossGroups();
        MeshRayBlocks();
        BatchRays();
        BatchSweeps();
        BatchBoxCasts();
        OverlapBoxTests.Run();
        OverlapSphereTests.Run();
        RaycastAllTests.Run();
        SweepTrajectory();
        NonFiniteNeighbor(bepu: false);
        NonFiniteNeighbor(bepu: true);
        Input.Sample([]); Input.Sample([]);
    }

    static void Prewarm()
    {
        var scene = new Scene();
        var floor = Box(scene, Vector3.Zero, new(10, 1, 10));
        using var game = Begin(scene);
        var physics = game.Physics;
        Check(!physics.PrewarmBepu3D() && physics.BepuBackend == null, "Prewarm enabled disabled backend");
        physics.UseBepu3D = true;
        physics.SetLayerCollision(3, 5, false);
        physics.Gravity = new(0, -8, 0);
        int frame = Time.frameCount;
        Check(physics.PrewarmBepu3D(includeDynamics:true), "Prewarm unavailable");
        var world = physics.BepuBackend!;
        Check(world.SolverInitialized && world.BodyCount == 0 && world.Gravity == physics.Gravity &&
              !world.GetLayerCollision(3,5) && Time.frameCount == frame && game.Elapsed == 0, "Prewarm changed session");
        game.Step(Step);
        Check(world.BodyCount == 1 && world.Raycast(new(0,3,0), -Vector3.UnitY, 5, out _) &&
            physics.TryGetBepuBody(floor, out _), "Static body missing after prewarm");
        var body = Box(scene, new(0,3,0), Vector3.One, fixedBody:false);
        game.Step(Step);
        Check(body.Position.Y < 3 && physics.TryGetBepuBody(body, out var id) &&
            physics.PrewarmBepu3D(includeDynamics:true) && physics.BepuBackend == world && world.BodyCount == 2 &&
            physics.TryGetBepuBody(body, out var after) && id == after, "Repeated prewarm reset a live body");
        for (int i=0; i<80; i++) game.Step(Step);
        Check(body.Position.Y > .8f, "Late dynamic missed static collision");
        body.Components.Clear();
        game.Step(Step);
        Check(world.BodyCount == 1 && world.LastStepContacts.Count == 0, "Stale body or contact");
        physics.UseBepu3D = false;
        physics.UseBepu3D = true;
        Check(physics.PrewarmBepu3D() && physics.BepuBackend != world &&
            !physics.BepuBackend!.GetLayerCollision(3,5), "Prewarm after backend switch");
    }

    static void MeshRayBlocks()
    {
        var scene = new Scene();
        var surface = new GameObject("strip") { Position = new(7,2,3), Scale = new(-2,1,3) };
        var collider = surface.Add(new ColliderComponent { Static = true, Shape = CollisionShape.StaticMesh });
        scene.AddObject(surface);
        Mesh Strip(float offset)
        {
            // Include a partial last block and gaps inside the overall bounds.
            var vertices = new Vertex[133 * 3];
            for (int i = 0; i < vertices.Length; i += 3)
            {
                var p = new Vector3(i + offset,0,0);
                vertices[i] = new(p,Vector3.UnitY,Vector4.One,default);
                vertices[i+1] = new(p + Vector3.UnitZ,Vector3.UnitY,Vector4.One,default);
                vertices[i+2] = new(p + Vector3.UnitX,Vector3.UnitY,Vector4.One,default);
            }
            return new Mesh(vertices, Enumerable.Range(0,vertices.Length).ToArray(), new Material("strip"));
        }
        surface.Meshes.Add(Strip(0));
        foreach (var i in new[] { 0, 31, 32, 64, 127, 128, 132 })
        {
            var center = Vector3.Transform(new Vector3(i*3+.25f,0,.25f),surface.World);
            var top = center + Vector3.UnitY * 4;
            Check(Physics.Raycast(scene,top,-Vector3.UnitY,out var hit,4) && hit.Collider == collider &&
                hit.Distance == 4 && hit.Point == center && MathF.Abs(hit.Normal.Y) == 1, "Mesh ray at block boundary");
            Check(Physics.RaycastAll(scene,center-Vector3.UnitY,Vector3.UnitY,2).Length == 1 &&
                !Physics.Raycast(scene,top-Vector3.UnitX*3,-Vector3.UnitY,out _), "Mesh backface or gap");
        }
        surface.Meshes[0] = Strip(1);
        var moved = Vector3.Transform(new Vector3(1.25f,3,.25f),surface.World);
        Check(Physics.Raycast(scene,moved,-Vector3.UnitY,out _) &&
            !Physics.Raycast(scene,moved+2*Vector3.UnitX,-Vector3.UnitY,out _), "Replace mesh in place");
        // At a grazing edge, division in a block test and the triangle test
        // can round to different distances when the ray starts far away.
        surface.Position = default;
        surface.Scale = Vector3.One;
        var repeated = Enumerable.Repeat(new[] { 0, 1, 2 }, 128).SelectMany(t => t).ToArray();
        surface.Meshes[0] = new Mesh([
            new(Vector3.Zero,Vector3.UnitY,Vector4.One,default),
            new(Vector3.UnitX,Vector3.UnitY,Vector4.One,default),
            new(Vector3.UnitZ,Vector3.UnitY,Vector4.One,default)
        ], repeated, new Material("edge"));
        var origin = new Vector3(-301.9127f,296.66095f,.25f);
        Check(Physics.Raycast(scene,origin,new(301.9127f,-296.66095f,0),out _), "Distant mesh edge");
    }

    static void BatchRays()
    {
        var scene = new Scene();
        var parent = new GameObject("parent");
        scene.AddObject(parent);
        var a = Box(scene, Vector3.Zero, Vector3.One);
        var b = Box(scene, Vector3.Zero, Vector3.One);
        b.Layer = 31;
        b.Parent = parent;
        var last = b.Add(new ColliderComponent { Size = Vector3.One });
        var top = new Vector3(0, 5, 0);
        var down = -Vector3.UnitY;
        var rays = new List<RaycastRequest>
        {
            new(top, down, 4.5f), new(top, down, 4.4999f), new(top, down * 3),
            new(top, down, 10, 1), new(top, down, 10, int.MinValue, false),
            new(top, down, 10, Ignore: parent), new(Vector3.Zero, down, 0),
            new(top, default), new(top, new(float.NaN)), new(top, down, float.NaN),
            new(top, down, -1), new(top, down, 5, 0), new(top, down, Ignore: b),
            new(new(.5f, 5, .5f), down, 4.5f), new(new(100000,.5f,0), -Vector3.UnitX, 100000)
        };
        var hits = new PhysicsHit[512];
        var sweeps = new SphereCastRequest[hits.Length];
        var boxCasts = new BoxCastRequest[hits.Length];
        var contacts = new PhysicsHit[hits.Length];
        void Compare()
        {
            var requests = rays.ToArray();
            int count = Physics.RaycastBatch(scene,requests,hits);
            for (int i = 0; i < requests.Length; i++)
            {
                var q = requests[i];
                if (Physics.RaycastIgnoring(scene,q.Origin,q.Direction,out var hit,
                    q.MaxDistance,q.LayerMask,q.HitTriggers,q.Ignore)) count--;
                Check(hits[i] == hit, $"Batch differs from scalar at {i}: {q}");
                sweeps[i] = new(q.Origin, i % 5 * .25f, q.Direction, q.MaxDistance, q.LayerMask, q.HitTriggers, q.Ignore);
                var rotation = i % 3 == 0 ? default : Quaternion.CreateFromYawPitchRoll(.7f*i,.16f*i,-.3f*i) * 2;
                boxCasts[i] = new(q.Origin, new(.2f,-.3f,i % 7 * .15f), rotation, q.Direction,
                    q.MaxDistance, q.LayerMask, q.HitTriggers, q.Ignore);
            }
            Check(count == 0, "Batch hit count");
            CheckSweeps(scene, sweeps.AsSpan(0, requests.Length), contacts);
            CheckBoxCasts(scene, boxCasts.AsSpan(0, requests.Length), contacts);
        }
        Compare();
        Check(hits[0].Collider == last && hits[5].Object == a && hits[6].Distance == 0, "Tie, ignore, inside");
        var saved = hits[0];
        Check(Physics.RaycastBatch(scene,[],hits) == 0 && hits[0] == saved, "Empty batch");
        Check(Physics.RaycastBatch([rays[0]],hits) == 0 && hits[0] == default && hits[2] == saved, "No active scene");
        hits[0] = saved;
        Check(Physics.RaycastBatch(scene,[rays[1]],hits) == 0 && hits[0] == default && hits[2] == saved,
            "Single ray and unused output");
        try { Physics.RaycastBatch(scene,[rays[0]],[]); throw new InvalidOperationException("Short output"); }
        catch (ArgumentException) { }
        scene.Objects.Reverse();
        Compare();
        Check(hits[0].Object == a, "Scene order changed");
        scene.Objects.Reverse();
        last.Trigger = true;
        Compare();
        Check(hits[4].Collider == b.Components[0], "Trigger disabled per ray");
        last.Enabled = false;
        parent.Enabled = false;
        Compare();
        parent.Enabled = true;
        b.Components[0] = new ColliderComponent { Center = new(0,1,0), Size = new(1,2,1) };
        Compare();
        parent.Position = new(4,2,-1);
        parent.Scale = new(-3, .5f, 2);
        parent.Rotation = new(15, -28, 7);
        b.Rotation = new(-49, 18, 23);
        rays.Add(new(Vector3.Transform(Vector3.UnitY,b.World), down, 0, int.MinValue));
        scene.Objects.Remove(a);
        Compare();
        Check(hits[rays.Count-1].Object == b, "Transformed box under a non-uniform parent");

        foreach (var shape in Enum.GetValues<CollisionShape>())
        {
            int x = 8 + (int)shape * 4;
            var obj = Box(scene, new(x,0,0), Vector3.One);
            var col = obj.Get<ColliderComponent>()!;
            col.Shape = shape;
            if (shape is CollisionShape.ConvexHull or CollisionShape.StaticMesh)
            {
                // Geometry outside declared Size must still be queried.
                obj.Meshes.Add(new Mesh([
                    new(new(0,0,2),Vector3.UnitY,Vector4.One,default),
                    new(new(1,0,2),Vector3.UnitY,Vector4.One,default),
                    new(new(0,0,3),Vector3.UnitY,Vector4.One,default),
                    new(new(0,1,2),Vector3.UnitY,Vector4.One,default)
                ], [0,1,2, 0,2,3, 0,3,1, 1,3,2], new Material("tetrahedron")));
            }
            rays.Add(new(new(x+.1f,5,obj.Meshes.Count==0 ? .1f : 2.1f),down,10));
            Compare();
            Check(hits[rays.Count-1].Collider == col, $"Expected {shape} hit");
        }
        var random = new Random(17);
        Vector3 Next() => new(random.NextSingle()-.5f,random.NextSingle()-.5f,random.NextSingle()-.5f);
        for (int i = 0; i < 48; i++)
        {
            var obj = Box(scene, Next()*20, Next()*4);
            obj.Rotation = Next()*360;
            obj.Scale = Next()*5;
            if (i%3 == 0) obj.Parent = parent;
            var pos = obj.WorldPosition;
            var offset = Next()*40;
            rays.Add(new(pos+offset, -offset, offset.Length()));
            rays.Add(new(pos+offset, -offset));
            rays.Add(new(Next()*10, Next(), random.NextSingle()*30));
        }
        Compare();
        parent.Scale = new(0, .5f, 3);
        parent.Position = new(-1, 2, 7);
        Compare();
        var simple = new Scene();
        var floor = Box(simple,Vector3.Zero,Vector3.One);
        using var game = Begin(simple);
        Check(Physics.RaycastBatch([rays[0],rays[1]],hits) == 1 && hits[0].Object == floor &&
            hits[1] == default, "Batch uses current play session");
        floor.Position = new(20, 0, 0);
        Check(!Physics.Raycast(simple, top, down, out _), "Scalar query after batch sees current transform");
    }

    static void CheckSweeps(Scene scene, ReadOnlySpan<SphereCastRequest> requests, Span<PhysicsHit> hits)
    {
        int remaining = Physics.SphereCastBatch(scene, requests, hits);
        for (int i = 0; i < requests.Length; i++)
        {
            ref readonly var q = ref requests[i];
            if (Physics.SphereCast(scene, q.Origin, q.Radius, q.Direction, out var hit,
                q.MaxDistance, q.LayerMask, q.HitTriggers, q.Ignore)) remaining--;
            Check(hits[i] == hit, $"Batch sweep differs from scalar at {i}: {q}");
        }
        Check(remaining == 0, "Sweep count");
    }

    static void BatchSweeps()
    {
        var scene = new Scene();
        var tiny = Box(scene, Vector3.Zero, new(.002f));
        tiny.Rotation = new(0,45,0);
        var sphere = Box(scene, new(5,0,0), Vector3.One);
        var collider = sphere.Get<ColliderComponent>()!;
        collider.Shape = CollisionShape.Sphere;
        var top = new Vector3(5,4,0);
        var down = -Vector3.UnitY;
        SphereCastRequest[] queries = [
            new(new(1.3f,3,0),1,down,5), // Rotated local expansion exceeds one world-space radius.
            new(top,.25f,down,3.25f), new(top,.25f,down,3.249f), new(top,0,down,4),
            new(top,-.1f,down), new(top,float.NaN,down), new(top,float.PositiveInfinity,down),
            new(sphere.Position,.25f,down,0), new(top+new Vector3(.75f,0,0),.25f,down),
            new(top,.25f,down,Ignore:sphere), new(top,1,new(float.PositiveInfinity))
        ];
        var hits = new PhysicsHit[queries.Length+1];
        CheckSweeps(scene,queries,hits);
        Check(hits[0].Object == tiny && hits[1].Collider == collider && hits[1].Point == new Vector3(5,.5f,0) &&
            hits[2] == default && hits[7].Distance == 0 && hits[8].Object == sphere, "Sweep edge, contact, overlap, tangent");
        var saved = hits[1];
        hits[^1] = saved;
        Check(Physics.SphereCastBatch(scene,[],hits) == 0 && hits[1] == saved, "Empty sweep batch");
        Check(Physics.SphereCastBatch(queries,hits) == 0 && hits[1] == default && hits[^1] == saved, "No current sweep scene");
        try { Physics.SphereCastBatch(scene,queries,hits.AsSpan(0,1)); throw new InvalidOperationException("Short sweep output"); }
        catch (ArgumentException) { }
        using var game = Begin(scene);
        Check(Physics.SphereCastBatch([queries[1]],hits) == 1 && hits[0] == saved, "Active sweep scene");
        collider.Shape = CollisionShape.Capsule;
        collider.Size = new(2,1,2);
        collider.Center = new(0,2,0);
        CheckSweeps(scene,queries,hits);
        Check(hits[1].Distance == 1.25f && hits[^1] == saved, "Direct sweep shape edit and trailing output");
        collider.Trigger = true;
        queries[1] = queries[1] with { HitTriggers = false };
        CheckSweeps(scene,queries,hits);
        Check(hits[1] == default, "Live trigger edit");
    }

    static void CheckBoxCasts(Scene scene, ReadOnlySpan<BoxCastRequest> requests, Span<PhysicsHit> hits)
    {
        int remaining = Physics.BoxCastBatch(scene, requests, hits);
        for (int i = 0; i < requests.Length; i++)
        {
            ref readonly var q = ref requests[i];
            var source = scene;
            if (q.Ignore != null)
            {
                // Compare the optional exclusion against a physically filtered
                // view of the scene, without calling the batch's filter.
                source = new Scene();
                foreach (var obj in scene.Objects)
                {
                    GameObject? node = obj;
                    while (node != null && node != q.Ignore) node = node.Parent;
                    if (node == null) source.Objects.Add(obj);
                }
            }
            if (Physics.BoxCast(source,q.Center,q.HalfExtents,q.Orientation,q.Direction,out var hit,
                q.MaxDistance,q.LayerMask,q.HitTriggers)) remaining--;
            Check(hits[i] == hit, $"Box cast differs from scalar at {i}: {q}");
        }
        Check(remaining == 0, "Box cast count");
    }

    static void BatchBoxCasts()
    {
        var scene = new Scene();
        var tiny = Box(scene, Vector3.Zero, new(.002f));
        tiny.Rotation = new(0,45,0);
        var sphere = Box(scene, new(5,0,0), Vector3.One);
        var collider = sphere.Get<ColliderComponent>()!;
        collider.Shape = CollisionShape.Sphere;
        var top = new Vector3(5,4,0);
        var down = -Vector3.UnitY;
        var id = Quaternion.Identity;
        BoxCastRequest[] queries = [
            // Projecting into the target basis and rotating back can exceed
            // even the query half-diagonal on a single world axis.
            new(new(1.85f,3,0),new(1,.01f,1),id,down,5),
            new(top,new(.5f,.25f,.4f),id,down,3.25f),
            new(top,new(.5f,-.25f,.4f),default,down,3.249f),
            new(top,new(.5f,.25f,.4f),new Quaternion(0,0,0,3),down),
            new(sphere.Position,Vector3.Zero,id,down,0),
            new(top,new(1,.25f,.25f),Quaternion.CreateFromAxisAngle(Vector3.UnitZ,MathF.PI/2),down,3),
            new(top,new(.5f),id,down,Ignore:sphere), new(top,new(.25f),id,default),
            new(top,new(float.PositiveInfinity),id,down), new(top,new(float.NaN),id,down),
            new(new(999,5,1),new(.2f),new(float.MaxValue,0,0,float.MaxValue),down,4),
            new(top,new(1),new(0,0,0,float.NaN),down,4)
        ];
        var hits = new PhysicsHit[queries.Length+1];
        CheckBoxCasts(scene,queries,hits);
        Check(hits[0].Object == tiny && hits[1].Collider == collider && hits[1].Point == new Vector3(5,.75f,0)
            && hits[1].Normal == Vector3.UnitY && hits[1].Distance == 3.25f && hits[2] == default && hits[3] == hits[1]
            && hits[4].Object == sphere && hits[4].Distance == 0 && Math.Abs(hits[5].Distance - 2.5f) < 1e-5f
            && hits[6] == default, "Rotated projection, hit center, time limit and initial overlap");
        var saved = hits[1];
        hits[^1] = saved;
        Check(Physics.BoxCastBatch(scene,[],hits) == 0 && hits[1] == saved, "Empty box cast batch");
        Check(Physics.BoxCastBatch(queries,hits) == 0 && hits[1] == default && hits[^1] == saved, "No box cast scene");
        try { Physics.BoxCastBatch(scene,queries,hits.AsSpan(0,1)); throw new InvalidOperationException("Short box output"); }
        catch (ArgumentException) { }
        using var game = Begin(scene);
        Check(Physics.BoxCastBatch([queries[1]],hits) == 1 && hits[0] == saved, "Active box cast scene");
        collider.Shape = CollisionShape.Cylinder;
        collider.Center = new(0,2,0);
        collider.Size = new(2,1,2);
        CheckBoxCasts(scene,queries,hits);
        Check(hits[1].Distance == 1.25f && hits[^1] == saved, "Live edits and trailing box output");
        collider.Trigger = true;
        queries[1] = queries[1] with { HitTriggers = false };
        CheckBoxCasts(scene,queries,hits);
        Check(hits[1] == default, "Live box trigger edit");
    }

    static void SweepTrajectory()
    {
        var scene = new Scene();
        var owner = Box(scene, new(0,2,0), Vector3.One, false);
        var body = owner.Get<RigidBodyComponent>()!;
        body.Gravity = false;
        var rope = owner.Add(new RopeComponent { LaunchSpeed = 12 });
        var wall = Box(scene, new(8,2,0), new(1,3,3));
        var ignored = Box(scene, new(2,2,0), Vector3.One);
        ignored.Layer = 3;
        var trigger = Box(scene, new(4,2,0), Vector3.One);
        trigger.Get<ColliderComponent>()!.Trigger = true;
        using var game = Begin(scene);
        game.Physics.SetLayerCollision(0,3,false);
        var points = new Vector3[73];
        var marker = new Vector3(-99);
        foreach (int step in new[]{1,15,16,17,31,32,33,72,100})
        {
            float distance = (step-.5f) * rope.LaunchSpeed * Step;
            wall.Position = new(distance+.75f,2,0);
            Array.Fill(points,marker);
            int count = rope.PreviewLaunch(game,owner,Vector3.UnitX,points,out var hit,.25f);
            Check(count == Math.Min(step+1,points.Length) && points[0] == owner.WorldPosition &&
                (step>=points.Length ? hit == default : hit.Object == wall && MathF.Abs(points[count-1].X-distance)<1e-5f),
                $"Trajectory window hit at {step}");
            for (int i=count;i<points.Length;i++) Check(points[i] == marker, "Trajectory wrote beyond first obstruction");
        }
        Check(rope.Attached && body.Velocity == Vector3.Zero, "Preview is read-only");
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

    static void StaticSync()
    {
        var scene = new Scene();
        var parent = new GameObject("parent");
        scene.AddObject(parent);
        var box = Box(scene, Vector3.UnitX, Vector3.One);
        box.Parent = parent;
        box.Add(new MeshRendererComponent());
        var col = box.Get<ColliderComponent>()!;
        using var game = Begin(scene, bepu: true);
        game.Step(Step);
        var world = game.Physics.BepuBackend!;
        Check(game.Physics.TryGetBepuBody(box, out var handle), "Missing static body");
        void CheckPose(bool rebuild)
        {
            game.Step(Step);
            Check(game.Physics.TryGetBepuBody(box, out var next) && (handle != next) == rebuild &&
                world.TryGetPose(next, out var position, out var rotation) &&
                Vector3.DistanceSquared(position, Vector3.Transform(col.Center, box.World)) < 1e-8f &&
                MathF.Abs(Quaternion.Dot(rotation, box.WorldRotation)) > .9999f, "Stale static shape or pose");
            handle = next;
        }

        CheckPose(false);
        world.SetPose(handle, new(40, 20, 10), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1));
        CheckPose(false);
        world.RemoveBody(handle);
        CheckPose(true);
        parent.Position = new(1, 2, 3);
        parent.Rotation = new(0, 90, 0);
        _ = box.World; // A different consumer resolved the changed transform first.
        CheckPose(false);
        parent.Scale = new(2);
        CheckPose(true);
        col.Center = Vector3.UnitZ;
        CheckPose(true);
        col.Size = new(1, 2, 3);
        CheckPose(true);
        col.Bounce = .5f;
        CheckPose(true);
        col.Shape = CollisionShape.Sphere;
        CheckPose(true);
        box.Layer = 4;
        CheckPose(true);
        var extra = new ColliderComponent { Static = true, Trigger = true };
        box.Components.Insert(0, extra);
        CheckPose(true);
        Check(world.BodyCount == 2, "Missing extra sensor");
        extra.Enabled = false;
        CheckPose(true);
        Check(world.BodyCount == 1, "Stale extra sensor");
        box.Components[1] = col = new ColliderComponent { Static = true };
        CheckPose(true);
        parent.Enabled = false;
        game.Step(Step);
        Check(world.BodyCount == 0 && !game.Physics.TryGetBepuBody(box, out _), "Disabled static body survived");
        parent.Enabled = true;
        CheckPose(true);
        scene.Objects[1] = new GameObject("replacement");
        game.Step(Step);
        Check(world.BodyCount == 0, "Replaced object retained a static body");
    }

    static void StaticOrderAndEdits()
    {
        var scene = new Scene();
        var left = Box(scene, new(-5, 0, 0), Vector3.One);
        var right = Box(scene, new(5, 0, 0), Vector3.One);
        using var game = Begin(scene, bepu: true);
        game.Step(Step);
        var physics = game.Physics;
        var world = physics.BepuBackend!;
        Check(physics.TryGetBepuBody(left, out var a), "Missing left body");
        Check(physics.TryGetBepuBody(right, out var b), "Missing right body");
        game.Step(Step);
        Check(physics.TryGetBepuBody(right, out var stable) && b == stable, "Rebuilt unchanged static");
        world.SetPose(b, Vector3.Zero, Quaternion.Identity);
        game.Step(Step);
        Check(world.TryGetPose(b, out var p, out _) && p == right.Position, "External edit ignored");
        world.RemoveBody(b);
        game.Step(Step);
        Check(physics.TryGetBepuBody(right, out var replacement) && replacement != b, "Missing body after direct removal");
        right.Components[0] = new ColliderComponent { Static = true, Size = new(3) };
        game.Step(Step);
        Check(physics.TryGetBepuBody(right, out var resized) && resized != replacement &&
              world.Raycast(new(6, 3, 0), -Vector3.UnitY, 5, out _), "New component in stable slot ignored");
        scene.Objects.Reverse();
        right.Position = new(8, 0, 0);
        game.Step(Step);
        Check(world.TryGetPose(resized, out p, out _) && p == right.Position &&
              physics.TryGetBepuBody(left, out var unchanged) && unchanged == a, "Reorder changed ownership");
        var late = new Rigidbody2DComponent { Kinematic = true, Velocity = new(6, 0) };
        right.Components.Add(late);
        game.Step(Step);
        Check(Math.Abs(right.Position.X - (8 + 6 * Step)) < 1e-5f, "Late 2D motion lost behind a static collider");
        right.Components.Remove(late);
        scene.Objects.Remove(left);
        var next = Box(scene, new(-7, 0, 0), Vector3.One);
        game.Step(Step);
        Check(world.BodyCount == 2 && !physics.TryGetBepuBody(left, out _) &&
              physics.TryGetBepuBody(next, out _), "Stable count concealed owner replacement");
    }

    static void StaticContactEdit()
    {
        var scene = new Scene();
        var area = Box(scene, Vector3.Zero, Vector3.One);
        area.Get<ColliderComponent>()!.Trigger = true;
        var mover = Box(scene, Vector3.Zero, Vector3.One, false);
        mover.Get<RigidBodyComponent>()!.Gravity = false;
        var moved = Box(scene, new(10, 0, 0), Vector3.One);
        var removed = Box(scene, new(20, 0, 0), Vector3.One);
        using var game = Begin(scene, bepu: true);
        PhysicsBodyHandle old = default;
        bool edited = false;
        game.ContactEntered += (a, b, _) =>
        {
            if (a != area || b != mover) return;
            var backend = game.Physics.BepuBackend!;
            Check(game.Physics.TryGetBepuBody(moved, out var handle), "Missing static in contact");
            backend.SetPose(handle, new(50, 0, 0), Quaternion.Identity);
            Check(game.Physics.TryGetBepuBody(removed, out old) && backend.RemoveBody(old), "Remove in contact");
            edited = true;
        };
        game.Step(Step);
        Check(edited, "Missing trigger callback for static sync");
        game.Step(Step);
        var world = game.Physics.BepuBackend!;
        Check(game.Physics.TryGetBepuBody(moved, out var restored) &&
            world.TryGetPose(restored, out var pos, out _) && pos == moved.Position &&
            game.Physics.TryGetBepuBody(removed, out var next) && next != old &&
            world.TryGetPose(next, out var newPos, out _) && newPos == removed.Position,
            "Static edits in contact callback were not reconciled");
    }

    static void Add2DInContact()
    {
        var scene = new Scene();
        var area = Box(scene, Vector3.Zero, Vector3.One);
        area.Get<ColliderComponent>()!.Trigger = true;
        var mover = Box(scene, Vector3.Zero, Vector3.One, false);
        mover.Get<RigidBodyComponent>()!.Gravity = false;
        using var game = Begin(scene);
        int entered = 0, exited = 0;
        var trigger = new Collider2DComponent { Trigger = true };
        game.ContactEntered += (a, b, _) =>
        {
            if (a != area || b != mover) return;
            area.Components.Add(trigger);
            mover.Components.Add(new Collider2DComponent());
            mover.Components.Add(new Rigidbody2DComponent { Kinematic = true, Velocity = new(3, 0) });
        };
        game.ContactEntered2D += (a, _, _) => { if (a == area) entered++; };
        game.ContactExited2D += (a, _, _) => { if (a == area) exited++; };
        game.Step(Step);
        Check(entered == 1 && mover.Position.X == 3 * Step, "Late 2D components missed the current fixed step");
        area.Components.Remove(trigger);
        game.Step(Step);
        Check(exited == 1, "Removing the last 2D shape missed the exit event");
    }

    static void TilemapRuns()
    {
        var scene = new Scene();
        var terrain = new GameObject("terrain") { Rotation = new(0, 0, 45), Scale = new(2, .5f, 1) };
        var map = terrain.Add(new TilemapComponent { SolidLayer = 0, TileSize = 2, Tiles = "0,-1,0,0" });
        scene.AddObject(terrain);
        var probe = new GameObject("probe");
        probe.Add(new Collider2DComponent { Trigger = true, Size = new(.1f) });
        scene.AddObject(probe);
        using var game = Begin(scene);
        int entered = 0, exited = 0;
        game.ContactEntered2D += (a, b, _) => { if (a == probe && b == terrain) entered++; };
        game.ContactExited2D += (a, b, _) => { if (a == probe && b == terrain) exited++; };
        void Sample(float x)
        {
            probe.Position = Vector3.Transform(new Vector3(x, .5f, 0) * map.TileSize, terrain.World);
            game.Step(Step);
        }
        Sample(.5f);
        Sample(1.5f);
        Sample(3.8f);
        Check(entered == 2 && exited == 1, "Rotated tile runs lost a contact or filled the gap");
        map.SetTile(3, 0, -1);
        Sample(3.8f);
        Check(exited == 2, "Tile removal did not shorten the last run");
        map.TileSize = .75f;
        terrain.Scale = new(-1, 2, 1);
        Sample(2.5f);
        Check(entered == 3, "Tile size or mirrored axes were stale");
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
