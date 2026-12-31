using System.Numerics;
using CuiGuang.Core;
using CuiGuang.Rendering;

internal static class WaterChecks
{
    public static void Run()
    {
        using var gpu = new Renderer(forceSoftware: true);
        const int size = 128;
        var eye = new Vector3(0, 6, 0);
        var frame = new RenderFrame(size, size, Matrix4x4.CreateLookAt(eye, Vector3.Zero, -Vector3.UnitZ),
            Matrix4x4.CreateOrthographic(4,4,.1f,20), eye, new(0,.8f,-.6f), 1, 0, false, false, false, null);
        var later = frame with { Time = .5f };

        // In this top-down frame 1 m/s moves a pattern by 16 pixels in half a
        // second. Verify the actual displacement, not just two different images.
        void CheckMotion(Scene scene, int dx, int dy)
        {
            var a = gpu.Render(scene, frame).ToArray();
            var b = gpu.Render(scene, later);
            int moved = 0, fixedPoint = 0;
            for (int y = 24; y < size-24; ++y)
            for (int x = 24; x < size-24; ++x)
            {
                int i = (y*size + x)*4 + 1;
                fixedPoint += Math.Abs(a[i] - b[i]);
                moved += Math.Abs(a[i] - b[i + (dy*size + dx)*4]);
            }
            if (fixedPoint < 6400 || moved > fixedPoint / 3)
                throw new InvalidOperationException($"Water displacement ({dx},{dy}) error {moved}, stationary error {fixedPoint}.");
        }

        var scene = World.Create(true);
        var plane = SceneObjectFactory.Create(scene, "water");
        plane.Scale = new(6,1,9);
        plane.Tint = plane.Tint with { W = 1 };
        var flow = plane.Get<WaterFlowComponent>()!;
        flow.Speed = 1;
        CheckMotion(scene, 0, 16);
        plane.Rotation = new(0,90,0);
        flow.Speed = -1;
        CheckMotion(scene, -16, 0);

        var snapshot = new RenderSnapshot();
        snapshot.Capture(scene);
        flow.Speed = 0;
        CheckMotion(snapshot.Scene, -16, 0);
        if (!gpu.Render(scene, frame).ToArray().SequenceEqual(gpu.Render(scene, later)))
            throw new InvalidOperationException("Zero-speed water drifted.");

        var copy = plane.Clone();
        scene.Objects.Add(copy);
        gpu.Render(scene, frame);
        if (gpu.InstancedObjects != 2) throw new InvalidOperationException("Matching currents did not batch.");
        copy.Get<WaterFlowComponent>()!.Speed = 1;
        gpu.Render(scene, frame);
        if (gpu.InstancedObjects != 0) throw new InvalidOperationException("Different currents batched together.");

        var river = WorldBuilder.CreateScene(new WorldPlan
        {
            IncludeTerrain = false,
            Lines = [new(LineKind.River, [new(-4,0), new(4,0)], 5, 1)]
        });
        var ribbon = river.Objects.Single(o => o.Get<WaterFlowComponent>() != null);
        ribbon.MaterialSlots[0] = new() { Tiling = new(3,-4), Offset = new(.1f,.7f) };
        CheckMotion(river, 16, 0);
        Console.WriteLine("PASS  WARP water displacement, reverse, snapshot, zero speed, instancing and river UVs");
        CheckOptics(gpu, frame);
        CheckSwell(gpu, frame);
        CheckCoastalWaves(gpu, frame);
        CheckInteractions(gpu, frame);
        CheckRockSpray(gpu);
        CheckDistantShore(gpu);
        CheckWeather(gpu);
        using var hardware = new Renderer();
        if (!hardware.IsSoftware)
        {
            CheckOptics(hardware, frame);
            CheckSwell(hardware, frame);
            CheckCoastalWaves(hardware, frame);
            CheckInteractions(hardware, frame);
            CheckRockSpray(hardware);
            CheckDistantShore(hardware);
            CheckWeather(hardware);
        }
    }

    // Count pixels whose green channel brightened, allowing for rounding and MSAA.
    private static int Brighter(byte[] before, byte[] after, int threshold)
    {
        int count = 0;
        for (int i = 1; i < before.Length; i += 4)
            if (after[i] - before[i] >= threshold) count++;
        return count;
    }

    private static void CheckSwell(Renderer gpu, RenderFrame overhead)
    {
        var scene = World.Create(true);
        var water = SceneObjectFactory.Create(scene, "water");
        water.Scale = new(18, 1, 18);
        water.Tint = water.Tint with { W = 1 };
        var flow = water.Get<WaterFlowComponent>()!;
        flow.Speed = flow.Ripples = flow.Foam = 0;
        var frame = overhead with { Projection = Matrix4x4.CreateOrthographic(12,12,.1f,20), Time = .35f };
        byte[] Draw() => gpu.Render(scene, frame).ToArray();
        var flat = Draw();
        int flatCount = gpu.VisibleTriangleCount;
        flow.WaveHeight = .7f;
        flow.WaveLength = 10;
        flow.WaveDirection = -35;
        flow.Breaking = 0;
        var swell = Draw();
        if (gpu.VisibleTriangleCount <= flatCount + 100 || water.Meshes[0].VertexCount != 4 ||
            Brighter(flat, swell, 4) + Brighter(swell, flat, 4) < 1000)
            throw new InvalidOperationException("Missing displaced ocean grid or mutated source quad.");
        flow.Breaking = 1;
        if (!swell.SequenceEqual(Draw()))
            throw new InvalidOperationException("Breaking changed the frame with foam disabled.");
        flow.Foam = 1;
        var caps = Draw();
        flow.Breaking = 0;
        if (Brighter(Draw(), caps, 10) < 50)
            throw new InvalidOperationException("No whitecaps on steep waves.");
        flow.Foam = 0;
        flow.WaveHeight = -1;
        if (!flat.SequenceEqual(Draw()) || gpu.VisibleTriangleCount != flatCount)
            throw new InvalidOperationException("Disabling swell did not restore flat water.");

        // A thin red plate at the mean level is exposed at the trough and
        // submerged at the crest. A normal-only effect cannot pass this test.
        var plate = SceneObjectFactory.Create(scene, "cube");
        plate.Tint = new(1, .02f, .02f, 1);
        plate.Scale = new(.6f, .02f, .6f);
        flow.WaveHeight = .7f;
        int center = (overhead.Width * (overhead.Height/2) + overhead.Width/2)*4 + 2;
        foreach (float level in new[] { -.8f, .6f })
        {
            plate.Position = water.Position = new(0,level,0);
            int trough = gpu.Render(scene, overhead with { Time = 1 })[center];
            int crest = gpu.Render(scene, overhead with { Time = 1.7f })[center];
            if (trough < crest + 20)
                throw new InvalidOperationException($"Ocean depth at Y={level}: trough {trough}, crest {crest}.");
        }
        Console.WriteLine($"PASS  {gpu.DeviceName} ocean grid, breaking, foam controls and crest depth");
    }

    private static void CheckCoastalWaves(Renderer gpu, RenderFrame overhead)
    {
        var scene = World.Create(true);
        var water = SceneObjectFactory.Create(scene, "water");
        water.Position = Vector3.Zero;
        water.Scale = new(18,1,18);
        water.Tint = water.Tint with { W = 1 };
        var flow = water.Get<WaterFlowComponent>()!;
        flow.Speed = flow.Ripples = flow.Foam = flow.Breaking = 0;
        flow.WaveHeight = .7f;
        flow.WaveLength = 10;
        flow.WaveDirection = 0;
        flow.Interaction = 1;

        // The crest at the origin is independent of heading. At this phase
        // it covers a plate 25 cm above mean level only in unsheltered water.
        var plate = SceneObjectFactory.Create(scene, "cube");
        plate.Tint = new(1,.02f,.02f,1);
        plate.Position = new(0,.25f,0);
        plate.Scale = new(.6f,.02f,.6f);
        int Red() => gpu.Render(scene, overhead with { Time = 1.95f })
            [4*(overhead.Width*(overhead.Height/2)+overhead.Width/2)+2];

        int deep = Red();
        var shelf = SceneObjectFactory.Create(scene, "cube");
        shelf.Components.Remove(shelf.Get<ColliderComponent>()!);
        shelf.Scale = new(6,2,4);
        shelf.Position = new(0,-1.06f,0); // 6 cm below the still surface.
        int shallow = Red();
        shelf.Position = new(0,-1.06f,-3); // A submerged shelf casts no wave shadow.
        int beyond = Red();
        shelf.Position = new(0,0,-3); // Raise it into a breakwater 1 m upwave.
        int lee = Red();
        flow.WaveDirection = 180;
        int exposed = Red();
        if (Math.Min(shallow,lee) < Math.Max(deep,Math.Max(beyond,exposed)) + 20)
            throw new InvalidOperationException($"Coastal crest marker red: deep={deep}, shallow={shallow}, beyond={beyond}, lee={lee}, exposed={exposed}.");
        Console.WriteLine($"PASS  {gpu.DeviceName} shoal attenuation and directional breakwater shelter");
    }

    private static void CheckInteractions(Renderer gpu, RenderFrame overhead)
    {
        // Same camera, time and geometry on both passes. Exclude a square
        // wider than the pier so its silhouette alone cannot pass the check.
        void Pier(Scene channel, WaterFlowComponent current, bool meshOnly = false)
        {
            var pier = SceneObjectFactory.Create(channel, "cube");
            pier.Position = Vector3.Zero;
            var shape = pier.Get<ColliderComponent>()!;
            if (meshOnly) pier.Components.Remove(shape);
            else shape.Static = true;
            current.Interaction = 0;
            var reference = gpu.Render(channel, overhead with { Time = .25f }).ToArray();
            current.Interaction = 1;
            gpu.Render(channel, overhead);
            var blocked = gpu.Render(channel, overhead with { Time = .25f });
            int changed = 0;
            for (int y = 0; y < overhead.Height; y++)
            for (int x = 0; x < overhead.Width; x++)
            {
                if (Math.Abs(x-overhead.Width/2) < 20 && Math.Abs(y-overhead.Height/2) < 20) continue;
                int i = 4*(y*overhead.Width+x)+1;
                if (Math.Abs(reference[i] - blocked[i]) >= 4) changed++;
            }
            if (changed < 40)
                throw new InvalidOperationException($"No current deflection outside pier (river={current.FollowRiver}, meshOnly={meshOnly}, {changed} pixels).");
            channel.RemoveTree(pier);
        }

        var river = WorldBuilder.CreateScene(new WorldPlan
        {
            IncludeTerrain = false,
            Lines = [new(LineKind.River, [new(-4,0), new(4,0)], 5, 2)]
        });
        Pier(river, river.Objects.Select(o => o.Get<WaterFlowComponent>()).Single(c => c != null)!);
        var scene = World.Create(true);
        var water = SceneObjectFactory.Create(scene, "water");
        water.Position = Vector3.Zero;
        water.Scale = new(12,1,12);
        var flow = water.Get<WaterFlowComponent>()!;
        flow.Foam = 1;
        flow.Speed = 2;
        Pier(scene, flow);
        Pier(scene, flow, meshOnly: true);

        flow.Speed = flow.WaveHeight = 0;
        var frame = overhead with { Projection = Matrix4x4.CreateOrthographic(8,8,.1f,20) };
        byte[] Draw(float time) => gpu.Render(scene, frame with { Time = time }).ToArray();
        var calm = Draw(0);

        // Compare the same last position with and without interaction, then
        // remove the sphere so neither reflections nor refraction can mimic a wake.
        byte[] Cross(float y = 0, bool trigger = false, bool enabled = true)
        {
            Draw(0);
            var ball = SceneObjectFactory.Create(scene, "sphere");
            var collider = ball.Get<ColliderComponent>()!;
            collider.Trigger = trigger;
            collider.Enabled = enabled;
            for (int i = 0; i < 4; i++)
            {
                ball.Position = new(-.8f+.4f*i, y, 0);
                Draw(.1f*(i+1));
            }
            ball.Position = new(.8f,y,0);
            var moving = Draw(.5f);
            scene.RemoveTree(ball);
            return moving;
        }
        flow.Interaction = 0;
        var reference = Cross();
        flow.Interaction = 1;
        if (Brighter(reference, Cross(), 5) < 40)
            throw new InvalidOperationException("Sphere crossing still water did not disturb the surface.");
        Draw(.6f);
        // Pan far enough to move the grid twice while the wake remains
        // in the overlapping region. Camera motion mustn't clear it.
        var pan = new Vector3(5, 0, -5);
        gpu.Render(scene, frame with
        {
            CameraPosition = frame.CameraPosition + pan,
            View = Matrix4x4.CreateLookAt(frame.CameraPosition + pan, pan, -Vector3.UnitZ),
            Time = .8f
        });
        Draw(.95f);
        Draw(1.3f);
        if (Brighter(calm, Draw(1.6f), 3) < 15)
            throw new InvalidOperationException("Wake was lost within one second of removing the sphere.");
        if (!calm.SequenceEqual(Draw(0)))
            throw new InvalidOperationException("Rewinding time retained an old wake.");
        foreach (var (y, trigger, enabled) in new[] { (0f,true,true), (0f,false,false), (1f,false,true), (-1f,false,true) })
        {
            Cross(y, trigger, enabled);
            if (!calm.SequenceEqual(Draw(.65f)))
                throw new InvalidOperationException($"Unexpected wake at Y={y}, trigger={trigger}, enabled={enabled}.");
        }
        // Test the dedicated render thread's snapshot path. Neither a layer
        // edit nor moving the live collider after Capture may change this frame.
        var post = SceneObjectFactory.Create(scene, "cube");
        post.Layer = 2;
        post.Position = Vector3.Zero;
        post.Get<ColliderComponent>()!.Static = true;
        flow.Speed = 2;
        var snapshot = new RenderSnapshot();
        using var play = new PlaySession(scene);
        play.Start();
        play.Physics.SetLayerCollision(water.Layer, post.Layer, false);
        snapshot.Capture(scene);
        play.Physics.SetLayerCollision(water.Layer, post.Layer, true);
        var noContact = gpu.Render(snapshot.Scene, frame).ToArray();
        snapshot.Capture(scene);
        post.Position = new(0, 4, 0);
        if (Brighter(noContact, gpu.Render(snapshot.Scene, frame), 3) < 10)
            throw new InvalidOperationException("Snapshot lost a water collider or layer mask.");
        Console.WriteLine($"PASS  {gpu.DeviceName} river and plane obstacles, still-water wakes, camera pan, rewind, snapshot and contact filters");
    }

    private static void CheckRockSpray(Renderer gpu)
    {
        var scene = World.Create(true);
        var water = SceneObjectFactory.Create(scene, "water");
        water.Position = Vector3.Zero;
        water.Scale = new(12,1,12);
        var flow = water.Get<WaterFlowComponent>()!;
        flow.Speed = 0;
        flow.WaveHeight = .6f;
        flow.WaveLength = 7.5f;
        flow.WaveDirection = 180; // -Z, into the front face at Z=0
        flow.Breaking = flow.Foam = flow.Interaction = 1;
        var rock = SceneObjectFactory.Create(scene, "cube");
        rock.Scale = new(3.2f,3,1.5f);
        rock.Position = new(0,.6f,-.75f);
        rock.Tint = new(.09f,.08f,.08f,1);
        rock.Get<ColliderComponent>()!.Static = true;
        var eye = new Vector3(0,1.2f,5);
        var frame = new RenderFrame(240,144,Matrix4x4.CreateLookAt(eye,eye-Vector3.UnitZ,Vector3.UnitY),
            Matrix4x4.CreateOrthographic(4,2.4f,.05f,30),eye,new(0,.8f,.6f),1,0,false,false,false,null);
        int Droplets(float seconds)
        {
            var pixels = gpu.Render(scene, frame with { Time = seconds });
            // Level orthographic view, 60 px/m. This patch of dark rock spans
            // Y=1.05..1.9 m, well above both the crest and contact displacement.
            int count = 0;
            for (int y = 30; y < 81; y++)
            for (int x = 36; x < 204; x++)
            {
                int i = (y*frame.Width+x)*4;
                if (pixels[i] > 110 && pixels[i+1] > 110 && pixels[i+2] > 100) count++;
            }
            return count;
        }

        // The incoming front rises at ~1.3 s and crests at ~1.65 s. Allow
        // flight time, then replay the brightest instant with each input muted.
        int quiet = Droplets(.95f);
        float[] times = [1.35f,1.6f,1.85f,2.1f];
        var peak = times.Select(t => (Time:t, Count:Droplets(t))).MaxBy(p => p.Count);
        int Replay()
        {
            // Rewind, then advance through the same physics substeps. A
            // single draw on a reset frame never contains airborne particles.
            Droplets(.95f);
            foreach (float t in times)
                if (t < peak.Time) Droplets(t);
            return Droplets(peak.Time);
        }
        flow.Breaking = 0;
        int noBreaking = Replay();
        flow.Breaking = 1; flow.Foam = 0;
        int noFoam = Replay();
        flow.Foam = 1; flow.Interaction = 0;
        int noContact = Replay();
        flow.Interaction = 1; flow.WaveDirection = 0;
        int lee = Replay();
        flow.WaveDirection = 180;
        rock.Position += 1.8f*Vector3.UnitY; // Keep the backdrop but clear the water.
        int dry = Replay();
        if (peak.Count < 6 + 2*new[] { quiet, noBreaking, noFoam, noContact, dry, lee }.Max())
            throw new InvalidOperationException($"Rock spray peak={peak}, quiet={quiet}, breaking off={noBreaking}, foam off={noFoam}, contact off={noContact}, dry={dry}, lee={lee}.");
        Console.WriteLine($"PASS  {gpu.DeviceName} rock impact spray above crest ({peak.Count} pixels at {peak.Time}s)");
    }

    private static void CheckDistantShore(Renderer gpu)
    {
        var scene = World.Create(true);
        var water = SceneObjectFactory.Create(scene, "water");
        water.Position = Vector3.Zero;
        water.Scale = new(120,1,120);
        var flow = water.Get<WaterFlowComponent>()!;
        flow.Speed = 0;
        flow.WaveHeight = .6f;
        flow.WaveLength = 7.5f;
        flow.WaveDirection = 180;
        flow.Foam = 1;

        // Two disjoint silhouettes at 5 and 49 metres in the same view.
        // The distant seawall is ordinary scenery with no collision shape.
        var rock = SceneObjectFactory.Create(scene, "cube");
        rock.Scale = new(4,3,1.5f);
        rock.Position = new(3,.6f,-.75f);
        rock.Tint = new(.09f,.08f,.08f,1);
        rock.Get<ColliderComponent>()!.Static = true;
        var wall = rock.Clone();
        wall.Position = new(-3,.6f,-44.75f);
        wall.Components.Remove(wall.Get<ColliderComponent>()!);
        scene.Objects.Add(wall);
        var eye = new Vector3(0,1.5f,5);
        var frame = new RenderFrame(288,72,Matrix4x4.CreateLookAt(eye,eye-Vector3.UnitZ,Vector3.UnitY),
            Matrix4x4.CreateOrthographic(12,3,.05f,80),eye,new(0,.8f,.6f),1,0,false,false,false,null);
        (int Near, int Far) Spray(float breaking, float interaction)
        {
            flow.Breaking = breaking;
            flow.Interaction = interaction;
            gpu.Render(scene, frame with { Time = .8f });
            gpu.Render(scene, frame with { Time = 1.2f });
            var pixels = gpu.Render(scene, frame with { Time = 1.6f });
            // 24 px/m. Sample only the dark faces at Y=1.08..1.92 m.
            int Count(int center)
            {
                int bright = 0;
                for (int y = 26; y < 46; y++)
                for (int x = center-36; x < center+36; x++)
                    if (pixels[4*(frame.Width*y+x)+1] > 110) bright++;
                return bright;
            }
            return (Count(216),Count(72));
        }
        var on = Spray(1,1);
        var unbroken = Spray(0,1);
        var disabled = Spray(1,0);
        if (on.Near < 8 || on.Far < 8 || unbroken != (0,0) || disabled != (0,0))
            throw new InvalidOperationException($"Near rock / distant seawall spray: on={on}, breaking off={unbroken}, interaction off={disabled}.");

        // The main swell now travels parallel to the wall. A low shelf
        // covers its foot, just as the beach does beside the stone path.
        // The secondary waves can run over it and reach the raised wall.
        var shelf = SceneObjectFactory.Create(scene, "cube");
        shelf.Position = new(-3,-.15f,-43);
        shelf.Scale = new(7,.46f,4); // top 8 cm above still water
        wall.Position = new(-3,1.57f,-44.75f);
        flow.WaveDirection = 90;
        int along = Spray(1,1).Far;
        wall.Position += .6f*Vector3.UnitY;
        int clear = Spray(1,1).Far;
        if (along < clear + 8)
            throw new InvalidOperationException($"Glancing wave at shelf: {along} pixels on wall, {clear} above reach.");
        Console.WriteLine($"PASS  {gpu.DeviceName} near, distant and glancing shore spray ({on.Near}, {on.Far}, {along} pixels)");
    }

    private static void CheckWeather(Renderer gpu)
    {
        var scene = World.Create(true);
        var ground = SceneObjectFactory.Create(scene, "cube");
        ground.Position = new(0, -.5f, -20);
        ground.Scale = new(100, 1, 60);
        ground.Tint = new(.16f,.13f,.1f,1);
        var eye = new Vector3(0,2,5);
        var frame = new RenderFrame(224,126, Matrix4x4.CreateLookAt(eye, eye-Vector3.UnitZ, Vector3.UnitY),
            Matrix4x4.CreatePerspectiveFieldOfView(1, 224f/126, .05f, 100), eye, new(0,.8f,.6f),
            1, 2.14f, false, false, false, null);
        byte[] Draw(float time = 2.14f) => gpu.Render(scene, frame with { Time = time }).ToArray();
        var clear = Draw();
        int dryCalls = gpu.DrawCalls;
        var climate = SceneObjectFactory.Create(scene, "empty").Add(ClimateComponent.CreateWeather());
        climate.Weather = SkyWeather.Thunderstorm;
        climate.Density = 0;
        if (!clear.SequenceEqual(Draw()) || dryCalls != gpu.DrawCalls)
            throw new InvalidOperationException("Zero-density storm changed the frame.");
        climate.Density = 1;
        climate.Weather = SkyWeather.Fog;
        var fog = Draw();
        if (gpu.DrawCalls != dryCalls || Brighter(clear, fog, 8) < 500)
            throw new InvalidOperationException("Missing fog, or fog drew precipitation.");
        climate.Weather = SkyWeather.Rain;
        var rain = Draw();
        if (gpu.DrawCalls <= dryCalls || Brighter(rain, fog, 8) < 500 || Brighter(rain, Draw(2), 5) < 15)
            throw new InvalidOperationException("Missing or stationary rain.");
        climate.Weather = SkyWeather.Snow;
        var snow = Draw();
        if (gpu.DrawCalls <= dryCalls || Brighter(rain, snow, 25) < 1000 || Brighter(snow, Draw(2), 5) < 15)
            throw new InvalidOperationException("Missing snow cover or stationary snow.");
        climate.Weather = SkyWeather.Thunderstorm;
        var storm = Draw(2);
        if (Brighter(storm, rain, 10) < 500 || Brighter(storm, Draw(), 10) < 500)
            throw new InvalidOperationException("Missing storm darkening or lightning pulse at 2.14s.");
        climate.Enabled = false;
        if (!clear.SequenceEqual(Draw()))
            throw new InvalidOperationException("Disabling weather failed to restore the original scene.");
        Console.WriteLine($"PASS  {gpu.DeviceName} standalone fog, rain, snow, storm, lightning and reset");
    }

    private static void CheckOptics(Renderer gpu, RenderFrame overhead)
    {
        var scene = World.Create(true);
        var water = SceneObjectFactory.Create(scene, "water");
        water.Position = Vector3.Zero;
        water.Scale = new(10, 1, 10);
        water.Tint = water.Tint with { W = 1 };
        var flow = water.Get<WaterFlowComponent>()!;
        flow.Speed = flow.Ripples = flow.Foam = 0;
        var marker = SceneObjectFactory.Create(scene, "cube");
        marker.Tint = new(1, .03f, .03f, 1);
        marker.Scale = new(.65f);
        var eye = new Vector3(0, 2.6f, 6);
        var frame = new RenderFrame(321, 181, Matrix4x4.CreateLookAt(eye, Vector3.Zero, Vector3.UnitY),
            Matrix4x4.CreatePerspectiveFieldOfView(.95f, 321f/181, .05f, 100), eye, new(0,.8f,.6f),
            1, 0, false, false, false, null);

        // Sample the final BGRA frame at the projected position of the virtual
        // image, well clear of the marker itself. Exercise odd and even sizes.
        int Red(RenderFrame camera, Vector3 point)
        {
            var clip = Vector4.Transform(new Vector4(point, 1), camera.View * camera.Projection);
            int x = (int)(camera.Width * (.5f + .5f*clip.X/clip.W));
            int y = (int)(camera.Height * (.5f - .5f*clip.Y/clip.W));
            return gpu.Render(scene, camera)[4*(camera.Width*y + x) + 2];
        }
        foreach (float level in new[] { 0, .5f })
        {
            water.Position = new(0, level, 0);
            marker.Position = Vector3.UnitY;
            var reflected = new Vector3(0, 2*level-1, 0);
            int withMarker = Red(frame, reflected);
            marker.Position = new(100, 1, 0);
            int withoutMarker = Red(frame, reflected);
            if (withMarker < withoutMarker + 25)
                throw new InvalidOperationException($"Missing water reflection at Y={level}: {withMarker} vs {withoutMarker}.");
            frame = frame with { Width = 384, Height = 216 };
        }

        // Full surface alpha rules out ordinary alpha blending with the bed.
        water.Position = Vector3.Zero;
        marker.Position = new(0, -.4f, 0);
        int shallow = Red(overhead, Vector3.Zero);
        marker.Position = new(0, -2.4f, 0);
        int deep = Red(overhead, Vector3.Zero);
        if (shallow < deep + 40)
            throw new InvalidOperationException($"Water absorption lost: shallow {shallow}, deep {deep}.");
        Console.WriteLine($"PASS  {gpu.DeviceName} {gpu.Samples}x water reflection, resize and depth attenuation");
    }
}
