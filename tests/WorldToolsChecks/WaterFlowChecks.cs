using System.Numerics;
using CuiGuang;
using CuiGuang.Core;

static class WaterFlowChecks
{
    public static void Run(Action<bool,string> check)
    {
        var scene = World.Create(empty: true);
        var parent = SceneObjectFactory.Create(scene, "empty");
        parent.Position = new(6, 2, 10);
        parent.Rotation = new(0, 90, 0);
        parent.Scale = new(2, 1, .8f);
        var water = SceneObjectFactory.Create(scene, "water", parent);
        var flow = water.Get<WaterFlowComponent>()!;
        flow.Speed = -3.25f;
        flow.Depth = 1.5f;
        flow.Foam = .35f;
        flow.Ripples = .65f;
        flow.Interaction = 1.25f;
        check(water.Meshes.Single().Material.Kind == (int)SurfaceModel.Water &&
            water.Get<ColliderComponent>() == null, "水面预设不阻挡物体");
        Vector3 Point(float x, float y, float z) => Vector3.Transform(new Vector3(x, y, z), water.World);
        var inside = Point(.45f, -1, -.45f);
        check(WaterFlow.TrySample(scene, inside, out var sample) &&
            Vector3.Distance(sample.Velocity, new(-3.25f, 0, 0)) < .0001f &&
            Math.Abs(sample.SurfaceY - water.WorldPosition.Y) < .0001f && sample.Depth == 1.5f,
            "父级旋转和缩放下的反向水流保持世界流速");
        check(!WaterFlow.TrySample(scene, Point(.51f, -.5f, 0), out _) &&
            !WaterFlow.TrySample(scene, Point(0, -.5f, -.51f), out _) &&
            !WaterFlow.TrySample(scene, Point(0, .1f, 0), out _) &&
            !WaterFlow.TrySample(scene, Point(0, -1.6f, 0), out _), "水域边界、水面以上及水底以下");
        using var stream = new MemoryStream();
        SceneFile.WriteText(scene, stream);
        stream.Position = 0;
        var loaded = SceneFile.Read(stream);
        var restored = loaded.Objects.Single(o => o.Get<WaterFlowComponent>() != null);
        check(restored.Get<WaterFlowComponent>() is { Foam: .35f, Ripples: .65f, Interaction: 1.25f, FollowRiver: false } &&
            restored.Meshes.Single().Material.Kind == (int)SurfaceModel.Water &&
            WaterFlow.TrySample(loaded, inside, out var after) && after.Depth == sample.Depth &&
            Vector3.Distance(after.Velocity, sample.Velocity) < .0001f, "CGS 重载水流参数与采样结果");
        var frame = new RenderSnapshot();
        frame.Capture(scene);
        flow.Enabled = false;
        check(frame.Scene.Objects.Any(o => o.Get<WaterFlowComponent>() is { Speed: -3.25f }),
            "渲染快照冻结水流状态");
        check(!WaterFlow.TrySample(scene, inside, out _), "禁用水流组件后停止采样");
        flow.Enabled = true;
        parent.Enabled = false;
        check(!WaterFlow.TrySample(scene, inside, out _), "失活父级下的水域不参与采样");

        River(check);
        Waves(check);
        Deflection(check);
        MeshBanks(check);
        foreach (bool bepu in new[] { false, true })
        {
            Bodies(check, bepu);
            Sphere(check, bepu);
            Drift(check, bepu);
            SwellBuoyancy(check, bepu);
            Pier(check, bepu);
        }
    }

    static void River(Action<bool,string> check)
    {
        var plan = new WorldPlan { IncludeTerrain = false };
        plan.Lines.Add(new(LineKind.River, [new(-10,0), new(-5,0), new(0,0), new(0,5), new(0,10)], 2, 2.5f));
        for (int i = 0; i < plan.Heights.Length; i++)
            plan.Heights[i] = WorldPlan.At(i % WorldPlan.N, i / WorldPlan.N).Y * .1f;
        var scene = WorldBuilder.CreateScene(plan);
        var flow = scene.Objects.Select(o => o.Get<WaterFlowComponent>()).Single(c => c != null)!;
        flow.Depth = 1;
        flow.WaveHeight = .5f;
        check(flow is { FollowRiver: true, Speed: 2.5f } &&
            World.TryPick(scene, new(.1f, 10, 7.1f), -Vector3.UnitY, out var hit) &&
            WaterFlow.TrySample(scene, hit.Position - .005f * Vector3.UnitY, out var downstream) &&
            Math.Abs(downstream.SurfaceY - hit.Position.Y) < .001f && downstream.Velocity.Z > 2.4f &&
            WaterFlow.TrySample(scene, new(-7, 0, 0), out var upstream) && upstream.Velocity.X > 2.4f &&
            !WaterFlow.TrySample(scene, new(-7, 0, 2), out _), "弯道水流跟随河面高度、河岸和节点方向");
        var pier = new GameObject("桥墩") { Position = new(-7,0,0) };
        pier.Add(new ColliderComponent { Shape = CollisionShape.Cylinder, Static = true });
        scene.AddObject(pier);
        check(WaterFlow.TrySample(scene, new(-7.62f,-.2f,.27f), out var diverted) &&
              diverted.Velocity.Z > .4f && diverted.Velocity.X < 2, "桥墩按河道局部流向分流");
        flow.Speed = 0;
        check(WaterFlow.TrySample(scene, new(-7, 0, 0), out var still) && still.Velocity == Vector3.Zero,
            "流速归零仍能采样水体");
    }

    static void Deflection(Action<bool,string> check)
    {
        var scene = new Scene();
        var water = SceneObjectFactory.Create(scene, "water");
        water.Position = Vector3.Zero;
        water.Scale = new(30,1,30);
        var flow = water.Get<WaterFlowComponent>()!;
        flow.Speed = 3;
        var pier = new GameObject("堤柱");
        var col = pier.Add(new ColliderComponent { Static = true });
        scene.AddObject(pier);
        Vector3 Current(float x=0,float z=0) =>
            WaterFlow.TrySample(scene,new(x,-.1f,z),out var s) ? s.Velocity : new(float.NaN);
        var free = new Vector3(0,0,3);
        var right = Current(.36f,-.7f);
        check(Current() == Vector3.Zero && Current(0,-.55f).Z < .5f && Current(0,1).Z < 2 &&
              right.X > 1 && Current(-.36f,-.7f).X < -1 && Current(3,3)==free,
              "迎水面减速、两侧分流、背水面减速且远处恢复");
        flow.Speed = -3;
        check(Vector3.Distance(Current(.36f,.7f),new(right.X,0,-right.Z))<1e-4f, "负流速反转障碍物前后响应");
        flow.Speed = 3;
        flow.Interaction = 0;
        check(Current()==free, "交互强度为零恢复无障碍流速");
        flow.Interaction = 1;
        col.Trigger = true;
        check(Current()==free, "触发器不影响水流");
        col.Trigger = false;
        col.Enabled = false;
        check(Current()==free, "禁用碰撞体立即恢复水流");
        col.Enabled = true;
        pier.Position = new(0,1,0);
        check(Current()==free, "离开水面的物体不分流");
        pier.Position = new(0,0,15.6f);
        check(Current(0,14.95f)==free, "水域边界以外的岸上障碍物不影响水流");
        pier.Position = Vector3.Zero;
        flow.Speed = 0;
        col.Static = false;
        var body = pier.Add(new RigidBodyComponent { Velocity = new(0,0,3) });
        check(Current(.35f,.7f) is { X: > .1f, Z: > 1 }, "运动刚体在静水中排开前方的水流");
        body.Velocity = default;
        flow.Speed = 3;
        col.Size = new(.4f,1,4);
        pier.Rotation = new(0,45,0);
        check(Current(.8f,.8f)==Vector3.Zero && Current(.8f,-.8f).Z>.01f, "旋转长方体按真实朝向阻挡");
        scene.Objects.Remove(pier);
        check(Current()==free, "移除物体不残留水流阻挡");
    }

    static void MeshBanks(Action<bool,string> check)
    {
        var scene = new Scene();
        var water = SceneObjectFactory.Create(scene,"water");
        water.Scale = new(40,1,40);
        water.Position = Vector3.Zero;
        water.Get<WaterFlowComponent>()!.Speed = 2;
        // A single open terrain mesh with banks on both sides, below water
        // between them. Its bounds cover the entire navigable channel.
        var terrain = new GameObject("两岸") { Position = new(1,0,0), Scale = new(2,1,1) };
        terrain.Add(new ColliderComponent { Static=true, Shape=CollisionShape.StaticMesh, Center=new(.5f,0,0) });
        var vertices = new List<Vertex>();
        var indices = new List<int>();
        for(int x=-10;x<=10;x++)
        {
            int i=vertices.Count;
            float y=Math.Abs(x)-3;
            vertices.Add(new(new(x,y,-6),Vector3.UnitY,Vector4.One,default));
            vertices.Add(new(new(x,y, 6),Vector3.UnitY,Vector4.One,default));
            if(i>0) indices.AddRange([i-2,i-1,i,i,i-1,i+1]);
        }
        terrain.Meshes.Add(new(vertices.ToArray(),indices.ToArray(),new("岸坡")));
        scene.AddObject(terrain);
        Vector3 Current(float x,float z) =>
            WaterFlow.TrySample(scene,new(x,-.1f,z),out var s) ? s.Velocity : new(float.NaN);
        var free = new Vector3(0,0,2);
        check(Current(2,0)==free && Current(7.8f,0).Z>2 && Current(8,0)==Vector3.Zero,
            "静态网格按三角形水线阻流，合并岸坡之间的水域保持畅通");
        terrain.Rotation = new(0,90,0);
        check(Current(1,-1)==free && Current(1,-6.9f).Z<1,
            "旋转网格和偏心碰撞体更新水线，迎水面减速");
        terrain.Position = new(1,0,12);
        check(Current(1,-6.9f)==free, "移走岸坡后不残留网格阻挡");
        // Separate meshes under one collider must leave the opening clear too.
        terrain.Meshes.Clear();
        terrain.Position = new(-.5f,0,0);
        terrain.Scale = Vector3.One;
        terrain.Rotation = Vector3.Zero;
        var cube = World.Primitive("立方体").Meshes[0];
        foreach (int x in new[]{ -4,4 })
        {
            var shifted = cube.Vertices.Select(v=>v with { Position = v.Position+Vector3.UnitX*x });
            terrain.Meshes.Add(new(shifted.ToArray(),cube.Indices,cube.Material));
        }
        check(Current(0,0)==free && Current(-4,-.6f).Z<1 && Current(4,-.6f).Z<1,
            "单个静态碰撞体内两座独立桥墩均阻流且保留桥洞");
    }

    static void Pier(Action<bool,string> check, bool bepu)
    {
        var scene = new Scene();
        var water = SceneObjectFactory.Create(scene, "water");
        water.Position = new(6,0,6);
        water.Layer = 1;
        var flow = water.Get<WaterFlowComponent>()!;
        flow.Speed = 3;
        flow.Drag = 100;
        var pier = new GameObject("堤柱") { Position = water.Position, Layer = 2 };
        pier.Add(new ColliderComponent { Static = true });
        scene.AddObject(pier);
        var probe = new Vector3(6.36f,0,5.30f);
        var floater = new GameObject("浮球") { Position = probe };
        floater.Add(new ColliderComponent { Shape = CollisionShape.Sphere, Size = new(.16f) });
        var body = floater.Add(new RigidBodyComponent { Gravity=false, Drag=0 });
        string backend = bepu ? "Bepu" : "轻量物理";
        using var game = new PlaySession(scene);
        game.Start();
        game.Physics.UseBepu3D = bepu;
        WaterFlow.TrySample(scene,probe,out var expected);
        scene.AddObject(floater);
        game.Step(Time.fixedDeltaTime);
        check(body.Velocity.X>.2f && Vector3.Distance(Vector3.Normalize(body.Velocity),
            Vector3.Normalize(expected.Velocity))<.001f, $"{backend} 水流绕柱推动浮球且浮球不会挡住自己");
        game.Physics.SetLayerCollision(water.Layer,pier.Layer,false);
        body.Velocity = default;
        game.Step(Time.fixedDeltaTime);
        check(WaterFlow.TrySample(scene,water.Position,out var unblocked) &&
            unblocked.Velocity.Z>2.9f && Math.Abs(body.Velocity.X)<.001f && body.Velocity.Z>1,
            $"{backend} 关闭碰撞层后水流采样与浮体受力同时恢复");
    }

    static void Waves(Action<bool,string> check)
    {
        var scene = World.Create(empty: true);
        var water = SceneObjectFactory.Create(scene, "water");
        var flow = water.Get<WaterFlowComponent>()!;
        water.Position = Vector3.Zero;
        water.Scale = new(12, 4, 18);
        flow.Speed = 0;
        flow.WaveHeight = .7f;
        flow.WaveLength = 10;
        flow.WaveDirection = 35;
        flow.Breaking = .62f;
        check(WaterFlow.TrySample(scene, -Vector3.UnitY, out var start) &&
            WaterFlow.TrySample(scene, -Vector3.UnitY, 1, out var later) &&
            start.SurfaceY > later.SurfaceY && start.Velocity.Y < 0 && later.Velocity.Y > 0 &&
            Math.Abs(start.SurfaceY) <= flow.WaveHeight && Math.Abs(later.SurfaceY) <= flow.WaveHeight,
            "静水上的海浪有独立相位、垂直速度和世界尺寸");
        var heading = WaterFlow.WaveDirection(water.World, flow.WaveDirection);
        check(WaterFlow.TrySample(scene, new(heading.Y, -1, -heading.X), 0, out var across) &&
            Math.Abs(across.SurfaceY - start.SurfaceY) > .01f,
            "垂直于主浪方向的同相位位置也有横向波形变化");
        check(WaterFlow.TrySample(scene, new(0, .2f, 0), 1.7f, out var crest) &&
            !WaterFlow.TrySample(scene, Vector3.Zero, 1, out _) &&
            !WaterFlow.TrySample(scene, new(0, flow.WaveHeight, 0), 1.7f, out _), "波峰波谷改变水体边界");
        // Follow the same water particle in both directions. Its vertical
        // speed must agree with the sampled surface along its horizontal orbit.
        const float dt = .005f;
        var atSurface = new Vector3(0, crest.SurfaceY, 0);
        check(WaterFlow.TrySample(scene, atSurface, 1.7f, out var particle) &&
            new Vector2(particle.Velocity.X, particle.Velocity.Z).Length() > .1f &&
            particle.Velocity.Length() > crest.Velocity.Length() &&
            WaterFlow.TrySample(scene, -Vector3.UnitY - dt * particle.Velocity, 1.7f - dt, out var before) &&
            WaterFlow.TrySample(scene, -Vector3.UnitY + dt * particle.Velocity, 1.7f + dt, out var after) &&
            Math.Abs((after.SurfaceY - before.SurfaceY) / (2 * dt) - particle.Velocity.Y) < .005f,
            "水面质点的水平轨道、升降速度与实际波形一致，水下运动随深度衰减");
        var probe = new Vector3(2, -1, 1);
        WaterFlow.TrySample(scene, probe, .53f, out var initial);
        water.Rotation = new(0, 90, 0);
        flow.WaveDirection -= 90;
        check(WaterFlow.TrySample(scene, probe, .53f, out var rotated) &&
            Math.Abs(initial.SurfaceY - rotated.SurfaceY) < .0001f, "旋转水面后可独立指定世界浪向");
        using var stream = new MemoryStream();
        SceneFile.WriteText(scene, stream);
        stream.Position = 0;
        var loaded = SceneFile.Read(stream);
        check(loaded.Objects.Select(o=>o.Get<WaterFlowComponent>()).Single(c=>c!=null) is
            { WaveHeight: .7f, WaveLength: 10, WaveDirection: -55, Breaking: .62f } &&
            WaterFlow.TrySample(loaded, probe, .53f, out var copy) &&
            Math.Abs(copy.SurfaceY - rotated.SurfaceY) < .0001f, "保存后恢复海浪设置与相位");
        flow.WaveLength = 0;
        flow.WaveHeight = 10;
        check(flow is { WaveLength: 2, WaveHeight: 3 } && Math.Abs(WaterFlow.WaveAmplitude(flow) - .19f) < .0001f,
            "短波限制最大陡度");
    }

    static void SwellBuoyancy(Action<bool,string> check, bool bepu)
    {
        (float Y, float Speed, float Level) Run(int stepsPerFrame)
        {
            var scene = new Scene();
            var water = SceneObjectFactory.Create(scene, "water");
            water.Position = Vector3.Zero;
            var flow = water.Get<WaterFlowComponent>()!;
            flow.Speed = 0;
            flow.WaveHeight = .7f;
            var box = SceneObjectFactory.Create(scene, "cube");
            box.Position = Vector3.Zero;
            var body = box.Add(new RigidBodyComponent { Drag = 0 });
            using var game = new PlaySession(scene);
            game.Start();
            game.Physics.UseBepu3D = bepu;
            for (int i = 0; i < 60; i += stepsPerFrame) game.Step(Time.fixedDeltaTime * stepsPerFrame);
            WaterFlow.TrySample(scene, -Vector3.UnitY, out var sample);
            return (box.Position.Y, body.Velocity.Y, sample.SurfaceY);
        }
        var single = Run(1);
        var batched = Run(4);
        check(single.Y < -.15f && single.Level < -.2f && Math.Abs(single.Level - batched.Level) < .0001f &&
            Math.Abs(single.Y - batched.Y) < .0001f && Math.Abs(single.Speed - batched.Speed) < .0001f,
            $"{(bepu ? "Bepu" : "轻量物理")} 浮块随浪升降，合并帧仍按各物理子步采样");
    }

    static void Bodies(Action<bool,string> check, bool bepu)
    {
        var scene = new Scene();
        var water = SceneObjectFactory.Create(scene, "water");
        water.Position = Vector3.Zero;
        var flow = water.Get<WaterFlowComponent>()!;
        flow.Speed = 3;
        flow.Depth = 3;
        flow.Buoyancy = 2;
        flow.Drag = 6;
        RigidBodyComponent Body(Vector3 position, bool fixedBody = false, bool trigger = false)
        {
            var obj = new GameObject("浮块") { Position = position };
            obj.Add(new ColliderComponent { Static = fixedBody, Trigger = trigger });
            scene.AddObject(obj);
            return obj.Add(new RigidBodyComponent { Drag = 0 });
        }
        var submerged = Body(new(0, -1, -3));
        submerged.Velocity = Vector3.UnitX;
        var partial = Body(new(0, .25f, -1));
        var anchor = Body(new(0, -1, 1), fixedBody: true);
        var sensor = Body(new(0, -1, 3), trigger: true);
        var outside = Body(new(4, -1, 0));
        using var game = new PlaySession(scene);
        game.Start();
        game.Physics.UseBepu3D = bepu;
        game.Step(Time.fixedDeltaTime);
        string backend = bepu ? "Bepu" : "轻量物理";
        check(submerged.Velocity.X is > 0 and < 1 && submerged.Velocity.Y > 0 &&
            submerged.Velocity.Z > partial.Velocity.Z && partial.Velocity.Z > 0 &&
            partial.Velocity.Y > outside.Velocity.Y, $"{backend} 水阻、浮力和按浸没程度施加的推力");
        check(anchor.Velocity == Vector3.Zero && sensor.Velocity.Z == 0 && outside.Velocity.Z == 0,
            $"{backend} 静态物体、触发器和岸上物体不随水流移动");
        flow.Enabled = false;
        submerged.Velocity = Vector3.Zero;
        game.Step(Time.fixedDeltaTime);
        check(submerged.Velocity.Z == 0 && submerged.Velocity.Y < 0, $"{backend} 运行中关闭水流立即恢复自由落体");
    }

    static void Sphere(Action<bool,string> check, bool bepu)
    {
        var scene = new Scene();
        var water = SceneObjectFactory.Create(scene, "water");
        water.Position = Vector3.Zero;
        var flow = water.Get<WaterFlowComponent>()!;
        flow.Depth = .5f;
        flow.Speed = flow.Drag = 0;
        flow.Buoyancy = 1;
        RigidBodyComponent Ball(float y, float z)
        {
            var obj = new GameObject("浮球") { Position = new(0, y, z) };
            obj.Add(new ColliderComponent { Shape = CollisionShape.Sphere, Size = Vector3.One });
            scene.AddObject(obj);
            return obj.Add(new RigidBodyComponent { Drag = 0 });
        }
        var cap = Ball(.25f, -2);
        var half = Ball(0, 0);
        var band = Ball(-.25f, 2);
        using var game = new PlaySession(scene);
        game.Start();
        game.Physics.UseBepu3D = bepu;
        game.Step(Time.fixedDeltaTime);
        float fraction(RigidBodyComponent b) => 1 - b.Velocity.Y / (game.Physics.Gravity.Y * Time.fixedDeltaTime);
        check(Math.Abs(fraction(cap) - 5f/32) < .001f && Math.Abs(fraction(half) - .5f) < .001f &&
            Math.Abs(fraction(band) - 11f/16) < .001f, $"{(bepu ? "Bepu" : "轻量物理")} 浮球按水面与水底间的排水体积计算浮力");
    }

    static void Drift(Action<bool,string> check, bool bepu)
    {
        var scene = new Scene();
        void Channel(float level, float speed)
        {
            var water = SceneObjectFactory.Create(scene, "water");
            water.Layer = 1;
            water.Position = new(0, level, 0);
            water.Scale = new(4, 1, 50);
            var flow = water.Get<WaterFlowComponent>()!;
            flow.Speed = speed;
            flow.Buoyancy = 2;
            flow.Drag = 6;
        }
        Channel(-.1f, 2);
        Channel(0, -2);
        var box = SceneObjectFactory.Create(scene, "cube");
        box.Position = new(0, -.2f, 0);
        var body = box.Add(new RigidBodyComponent { Drag = 0 });
        using var game = new PlaySession(scene);
        game.Start();
        game.Physics.UseBepu3D = bepu;
        for (int i = 0; i < 360; i++) game.Step(Time.fixedDeltaTime);
        string backend = bepu ? "Bepu" : "轻量物理";
        check(Math.Abs(box.Position.Y) < .02f && Math.Abs(body.Velocity.Y) < .02f &&
            box.Position.Z < -10 && Math.Abs(body.Velocity.Z + 2) < .02f,
            $"{backend} 重叠水域只受最高水面作用，半浸没稳定漂浮并随负流速前进");
        game.Physics.SetLayerCollision(0, 1, false);
        body.Velocity = Vector3.Zero;
        game.Step(Time.fixedDeltaTime);
        check(body.Velocity.Z == 0 && body.Velocity.Y < 0, $"{backend} 忽略水域碰撞层后不再受水流作用");
    }
}
