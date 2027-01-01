using System.Numerics;
using CuiGuang.Core;
using CuiGuang.PlayKit.Effects;
using CuiGuang.Rendering;

internal static class ParticleTests
{
    static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    internal static void Run()
    {
        var graph = new FxGraph();
        var layer = graph.Add("trail", FxStyle.Ribbon);
        layer.Emit.Burst = 2;
        layer.Emit.Rate = 0;
        layer.Life.Start = "#010003";
        layer.Life.End = "#03fe07";
        layer.Life.ColorMix = [.5f, .5f, .5f, .5f, .5f];
        var first = new GameObject("first") { Components = { new ParticlesComponent { Graph = graph } } };
        var second = first.Clone();
        second.Position = Vector3.UnitX;
        var legacy = new GameObject("legacy")
        {
            Components = { new ParticlesComponent { Rate = 4, Color = "#80442211" } }
        };
        var scene = new Scene { Objects = { first, legacy, second } };
        var particles = new SceneParticles();
        var items = particles.Items;
        particles.Step(scene, .25f);
        var color = items[0].Color;
        Check(items.Count == 5 && color == "#027F05" && ReferenceEquals(color, items[4].Color) &&
            items[2] is { Layer: -1, Color: "#80442211" }, "Graph RGB reuse and legacy ARGB in emitter order");
        Check(items[0].Tail == null && items[1].Tail == items[0].Position &&
            items[3].Tail == null && items[4].Tail == items[3].Position, "Ribbon tails remain local to each emitter");

        particles.Burst(Vector3.Zero);
        layer.Life.Start = layer.Life.End = "#00ab01";
        particles.Step(scene, .25f);
        Check(items.Count == 46 && items.Count(p => p.Color == "#FFE399") == 40 &&
            items.Count(p => p.Color == "#00AB01") == 2 && ReferenceEquals(items[^1].Color, color),
            "Live edits recolor only the edited graph and preserve existing bursts");
        particles.Reset();
        particles.Step(scene, .25f, second);
        Check(items.Count == 2 && items[0].Age == .25f && items[0].Color == color,
            "Single-emitter preview restarts after reset");
        Console.WriteLine("PASS  Graph particle colors / live edits / mixed emitters / ribbon tails");
        CheckLayerSampling();
        CheckSimulation();
        CheckCollisionCandidates();
        CheckOutput();
    }

    static void CheckCollisionCandidates()
    {
        var graph = new FxGraph();
        var layer = graph.Add("contact",FxStyle.Glow);
        layer.Emit = new FxEmitter { Shape=FxShape.Point, Y=2, Speed=0, Rate=0, Burst=8, Lifetime=2 };
        layer.Move.Curl = layer.Move.Drag = 0;
        layer.Move.Gravity = -10;
        layer.Move.Collision = FxCollision.Stick;
        var scene = new Scene();
        var parent = new GameObject("root") { Position = new(12,0,0), Scale = new(2,1,3), Rotation = new(0,30,0) };
        scene.AddObject(parent);
        for (int i=0; i<64; i++)
        {
            var far = new GameObject("remote") { Position=new(50+i,0,0) };
            far.Add(new ColliderComponent());
            scene.AddObject(far);
        }
        var plate = new GameObject("plate") { Position = new(40,0,0), Layer = 1 };
        plate.Add(new ColliderComponent { Trigger = true });
        var solid = plate.Add(new ColliderComponent { Center = new(-40,0,0), Size = new(1,.5f,1) });
        scene.AddObject(plate);
        scene.Reparent(plate,parent,false);
        var lower = World.Primitive("立方体");
        lower.Position = new(0,-.5f,0);
        scene.AddObject(lower);
        var particles = new SceneParticles();
        void Height(float expected, string label)
        {
            particles.Preview(graph,.8f,scene:scene);
            Check(particles.Items.Count == 8 && particles.Items.All(p => Math.Abs(p.Position.Y-expected)<.005f),
                $"{label}: {particles.Items.FirstOrDefault().Position.Y} vs {expected}");
        }
        Height(0,"Remote compound confused mesh contact");
        parent.Position = Vector3.Zero;
        Height(.25f,"Parent motion with offset compound skipped the upper contact");
        layer.Move.CollisionMask = 1;
        Height(0,"Sticky candidates leaked across masks");
        layer.Move.CollisionMask = -1;
        solid.Enabled = false;
        Height(0,"Disabled solid or trigger stopped a particle");
        solid.Enabled = true;
        solid.Center = Vector3.Zero;
        Height(0,"Stale collider center");
        // Keep the surface between trace endpoints, clear of the near-plane tolerance.
        lower.Position = new(0,.23f,0);
        lower.Add(new ColliderComponent { Center = new(20,0,0) });
        Height(.73f,"Off-center solid hid a nearer visual surface");
        particles.Preview(graph,.8f,scene:scene,owner:lower);
        Check(particles.Items.Count == 8 && particles.Items.All(p => p.Position.Y < 0),"Emitter hit its own geometry");
        Console.WriteLine("PASS  Particle candidates / hierarchy / compound / scene edits / mask / mesh / owner");
    }

    static void CheckLayerSampling()
    {
        var particles = new SceneParticles();
        var stats = new FxStats();
        var world = Matrix4x4.CreateRotationY(.4f) * Matrix4x4.CreateTranslation(3, 0, 2);
        foreach (int preset in new[] { 6, 9, 10 }) // Streaks, plane hits, death-triggered bursts.
        {
            var graph = FxPresets.Create(preset);
            foreach (float time in new[] { .61f, 2.4f, 1.3f, 0, float.NaN })
            {
                var samples = FxSampler.At(graph, time, stats).ToArray();
                particles.Preview(graph, time, world);
                Check(samples.Length == particles.Items.Count &&
                    particles.PreviewStats.Live.SequenceEqual(stats.Live) &&
                    particles.PreviewStats.Requested.SequenceEqual(stats.Requested), "Layer counts after a seek");
                for (int i = 0; i < samples.Length; i++)
                {
                    var p = samples[i];
                    var actual = particles.Items[i];
                    Check(actual.Seed == p.Id && actual.Layer == p.Layer && actual.Age == p.Age &&
                        Vector3.Distance(actual.Position, Vector3.Transform(p.Position(), world)) < 1e-5f,
                        "Layer order, event age and sampled position");
                    if (p.Output.Style == FxStyle.Streak)
                        Check(actual.Tail is { } tail &&
                            Vector3.Distance(tail, Vector3.Transform(p.Position(p.Output.Tail), world)) < 1e-5f,
                            "Trail preserves activation time across seeks");
                }
            }
        }
        Console.WriteLine("PASS  Particle layer sampling / plane hits / death bursts / seek statistics");
    }

    static void CheckSimulation()
    {
        var graph = new FxGraph();
        var row = graph.Add("test", FxStyle.Glow);
        var e = row.Emit = new FxEmitter { Shape=FxShape.Point, Speed=0, Rate=0, Burst=1, Lifetime=2,
            Path=FxPath.Spline, PathPoints=[0,0,0, 1,2,3, 2,0,0], PathSeconds=2 };
        Check(e.AlongPath(1)==new Vector3(1,2,3) && e.AlongPath(4)==new Vector3(2,0,0),
            "Open spline passes through control points and holds at its end");
        e.PathLoop=true;
        Check(e.AlongPath(2)==Vector3.Zero,"Closed spline wraps");
        var m=row.Move;
        m.Curl=m.Drag=m.Gravity=0;
        m.Field=FxField.Grid; m.FieldGrid=[2,1,1]; m.FieldData=[0,0,0, 0,2,0];
        graph.Validate();
        var particles=new SceneParticles();
        particles.Preview(graph,.5f);
        Check(Math.Abs(particles.Items.Single().Position.Y-.5f)<.0001f,"Trilinear vector field motion");
        m.Targets=[1,2,3];m.TargetScale=2;m.GatherTime=.5f;
        particles.Preview(graph,1);
        Check(particles.Items.Single().Position==new Vector3(2,4,6),"Target cloud gather at normalized time");
        m.Targets=null;m.Field=FxField.None;
        e.Burst=4;
        m.Interaction=FxInteraction.Repel;
        particles.Preview(graph,.2f);
        Check(particles.Items.Select(p=>p.Position).Distinct().Count()==4,"Repulsion separates coincident particles");
        m.Interaction=FxInteraction.None;
        particles.Quality=FxQuality.Low;
        particles.Preview(graph,.2f);
        Check(particles.LodCulled==3 && particles.Items.Single().Seed==0,"Stable low-tier LOD thinning");
        particles.Quality=FxQuality.High;
        var anchor=new GameObject("hand"){Position=Vector3.UnitX};
        var target=new GameObject("target"){Position=new(3,4,5)};
        var scene=new Scene{Objects={anchor,target}};
        e.Burst=1;e.Anchor=anchor.Name;
        row.Draw.Style=FxStyle.Beam;row.Draw.BeamTarget=target.Name;
        particles.Preview(graph,.25f,scene:scene);
        Check(particles.Items.Single().Position==anchor.Position && particles.Items.Single().Tail==target.Position,
            "Emitter and beam endpoint follow distinct scene objects");
        e.Anchor="";e.Y=1;m.Gravity=-10;m.Collision=FxCollision.Stick;
        row.Draw.Style=FxStyle.Glow;
        var floor=World.Primitive("立方体");floor.Position=new(0,-.5f,0);
        scene.Objects.Add(floor);
        particles.Preview(graph,.7f,scene:scene);
        Check(Math.Abs(particles.Items.Single().Position.Y)<.005f,"Mesh sweep hits floor");
        scene.Objects.Remove(floor);
        var terrain=new TerrainRendererComponent();
        scene.Objects.Add(new GameObject("terrain"){Components={terrain}});
        m.Collision=FxCollision.Bounce;
        particles.Preview(graph,.7f,scene:scene);
        Check(particles.Items.Single().Position.Y is >.22f and <.38f,"Bounce retains gravity after the first impact");
        m.Bounce=.8f;
        particles.Preview(graph,1.24f,scene:scene);
        Check(particles.Items.Single().Speed.Y>0 && particles.Items.Single().Position.Y>.1f,
            "Second terrain contact reflects the falling particle again");
        m.MaxContacts=1;
        particles.Preview(graph,1.24f,scene:scene);
        Check(particles.Items.Single().Position.Y is >=0 and <.01f,"Contact cap stops a particle at the surface");
        m.MaxContacts=4;m.Collision=FxCollision.Slide;m.Wind=2;
        particles.Preview(graph,.8f,scene:scene);
        Check(particles.Items.Single().Position.Y is >=0 and <.01f && particles.Items.Single().Position.X>.4f,
            "Sliding preserves tangential motion while gravity is projected away");
        m.Wind=0;
        m.Collision=FxCollision.None;m.Gravity=0;
        row.Draw.Style=FxStyle.Decal;row.Draw.ProjectDistance=1.2f;
        particles.Preview(graph,.7f,scene:scene);
        Check(Math.Abs(particles.Items.Single().Position.Y)<.005f,"Project dynamic decal onto terrain");
        m.Collision=FxCollision.Kill;row.Draw.ProjectDistance=0;m.Gravity=-10;
        scene.Objects.Add(new GameObject("wall"){Position=new(0,.5f,0),
            Components={new ColliderComponent{Size=new(1,.1f,1)}}});
        particles.Preview(graph,.35f,scene:scene);
        Check(particles.Items.Count==0,"Scene collider can kill particles");
        e.Lifetime=.5f;
        var child=graph.Add("contact",FxStyle.Spark);
        child.Emit=new FxEmitter{Shape=FxShape.Point,Speed=0,ParentOutput=0,Trigger=FxTrigger.SceneHit,
            Children=3,Lifetime=.7f,Delay=.05f};
        child.Move.Curl=child.Move.Gravity=child.Move.Drag=0;
        particles.Preview(graph,.9f,scene:scene);
        Check(particles.Items.Count==3 && particles.Items.All(p=>p.Layer==1 && Math.Abs(p.Position.Y-.552f)<.01f &&
            Math.Abs(p.Age-.55f)<.01f),"Collision children survive the killed parent and respect delay");
        particles.Preview(graph,.2f,scene:scene);
        Check(particles.Items.All(p=>p.Layer==0),"Seeking before contact removes collision children");
        particles.Preview(graph,.9f,scene:scene);
        Check(particles.Items.Count==3,"Seeking forward reproduces collision children without accumulation");
        graph.Remove(1);
        scene.Objects.Clear();
        scene.Objects.Add(new GameObject("wind"){Components={new WindZoneComponent{Strength=2,Turbulence=0}}});
        scene.Objects.Add(new GameObject("flow"){Components={new WaterFlowComponent{Speed=1.5f}}});
        e.Y=-.25f;m.Gravity=0;m.Collision=FxCollision.None;
        row.Draw.Style=FxStyle.Spark;m.WindInfluence=.5f;m.CurrentInfluence=1;
        particles.Preview(graph,.2f,Matrix4x4.CreateRotationY(.8f),scene);
        Check(Vector3.Distance(particles.Items.Single().Speed,new Vector3(1,0,1.5f))<.0001f,
            "Rotated emitter inherits world wind and submerged flow velocity");
        Console.WriteLine("PASS  Spline / field / gather / interaction / LOD / beam / terrain / mesh / wall");
    }

    static void CheckOutput()
    {
        var graph = new FxGraph();
        var row = graph.Add("atlas", FxStyle.Glow);
        row.Emit = new FxEmitter { Shape = FxShape.Point, Speed = 0, Burst = 1, Rate = 0, Lifetime = 1, Z=.5f };
        row.Move.Gravity = row.Move.Drag = row.Move.Curl = row.Move.Wind = 0;
        row.Life.Start = row.Life.End = "#FFFFFF";
        row.Life.Size = row.Life.Opacity = [1,1,1,1,1];
        row.Draw.Scale = .25f;
        row.Draw.Texture = new FxImage { Width = 2, Height = 1, Bgra = [0,0,255,255,0,255,0,255] };
        row.Draw.Columns = 2;
        var particles = new SceneParticles();
        particles.Preview(graph, .75f);
        Check(particles.Items is [{FrameIndex:1, Output.Style:FxStyle.Glow}],
            "Frame selection follows normalized age, including after a seek");
        var captured = new SceneParticles();
        captured.CaptureFrame(particles);
        row.Draw.Fps = 4;
        particles.Preview(graph, 0);
        Check(particles.Items is [{FrameIndex:0}] && captured.Items is [{FrameIndex:1, Output.Fps:0}],
            "Preview can seek to frame zero without mutating a submitted frame");
        if (!OperatingSystem.IsWindows()) return;
        using var renderer = new Renderer(forceSoftware:true);
        var scene = new Scene();
        var frame = new RenderFrame(128,128,Matrix4x4.Identity,Matrix4x4.Identity,Vector3.Zero,
            Vector3.UnitY,1,0,false,false,false,null);
        int center = (64*128+64)*4;
        var red = renderer.RenderParticles(scene,frame,particles);
        Check(red[center+2]>250 && red[center+1]<4, "Atlas first tile and half-texel clamping");
        var green = renderer.RenderParticles(scene,frame,captured);
        Check(green[center+1]>250 && green[center+2]<4, "Atlas second tile rendered by the same game pass");
        var plain = renderer.Render(scene,frame).ToArray();
        row.Draw.Texture = null;
        row.Draw.Columns = 1;
        foreach (var style in Enum.GetValues<FxStyle>())
        {
            row.Draw.Style = style;
            // Lay the local XZ plane flat against the test camera.
            row.Emit.Z = 0;
            particles.Preview(graph, .15f, Matrix4x4.CreateRotationX(MathF.PI/2)*Matrix4x4.CreateTranslation(0,0,.5f));
            var pixels = renderer.RenderParticles(scene,frame,particles);
            Check(renderer.LastParticleBatches == 1 && renderer.LastSubmittedParticles == 1,
                $"GPU batch for {style}");
            if (style != FxStyle.Distortion)
                Check(!pixels.AsSpan().SequenceEqual(plain), $"Visible geometry for {style}");
            if (style is FxStyle.Decal or FxStyle.Shockwave)
                Check(pixels.AsSpan(center,3).SequenceEqual(plain.AsSpan(center,3)), "Ground rings retain their hollow centers");
        }
        row.Draw.Style = FxStyle.Streak;
        row.Draw.Scale = .22f;
        row.Draw.Tail = .1f;
        row.Emit.Burst = 80;
        row.Emit.Speed = .75f;
        row.Move.Drag = .7f;
        row.Move.Gravity = -.35f;
        row.Move.Wind = .18f;
        row.Move.Curl = .15f;
        row.Life.Speed = [.3f,1.7f,.4f,.85f,1.2f];
        var world = Matrix4x4.CreateRotationY(.4f) * Matrix4x4.CreateTranslation(0,0,.5f);
        particles.Preview(graph,.46f,world);
        var sample = FxSampler.At(graph,.46f).First();
        Check(Vector3.Distance(particles.Items[0].Position, Vector3.Transform(sample.Position(),world)) < 1e-5f &&
            Vector3.Distance(particles.Items[0].Tail!.Value, Vector3.Transform(sample.Position(.1f),world)) < 1e-5f,
            "Dense CPU query and GPU seed use the same world transform, speed curve and trail age");
        var gpu = renderer.RenderParticles(scene,frame,particles).ToArray();
        Check(renderer.LastGpuSimulatedParticles == 80 && renderer.LastGpuEmittedParticles==80 && renderer.LastParticleBatches == 1 &&
            renderer.LastParticleDispatches == 1,
            "A dense simple output uses one GPU motion batch");
        renderer.EnableGpuParticleMotion = false;
        var cpu = renderer.RenderParticles(scene,frame,particles);
        Check(renderer.LastGpuSimulatedParticles == 0 && !gpu.AsSpan().SequenceEqual(plain) &&
            gpu.Zip(cpu,(a,b)=>Math.Abs(a-b)).Average() < .5,
            "Shader motion matches CPU fallback within sub-pixel rasterization variance");
        row.Move.Field=FxField.Grid;
        row.Move.FieldGrid=[2,1,1];
        row.Move.FieldData=[.35f,0,0, -.15f,.15f,.1f];
        row.Move.Targets=[.3f,.35f,.15f, -.4f,-.1f,.1f, .35f,-.55f,.1f];
        particles.Preview(graph,.46f,world);
        var fieldSample=FxSampler.At(graph,.46f).First();
        Check(Vector3.Distance(particles.Items.First().Position,Vector3.Transform(fieldSample.Position(),world))<1e-5f,
            "Warped dense trajectory samples in local space");
        var cpuField=renderer.RenderParticles(scene,frame,particles).ToArray();
        renderer.EnableGpuParticleMotion = true;
        var gpuField=renderer.RenderParticles(scene,frame,particles);
        Check(renderer.LastParticleDispatches==1 && !cpuField.AsSpan().SequenceEqual(gpu) &&
            gpuField.Zip(cpuField,(a,b)=>Math.Abs(a-b)).Average()<.5,"GPU field and target interpolation match CPU");
        row.Move.Field=FxField.None;
        row.Move.Targets=null;
        row.Move.Updates.Add(new FxUpdate {Kind=FxUpdateKind.Vortex,Strength=.5f});
        particles.Preview(graph,.46f,world);
        renderer.RenderParticles(scene,frame,particles);
        Check(renderer.LastGpuSimulatedParticles == 0, "Custom motion stacks use the shared CPU sampler");
        renderer.ParticleQuality=FxQuality.Low;
        row.Draw.LightPower=1;
        particles.Preview(graph,.46f,world);
        renderer.RenderParticles(scene,frame,particles);
        Check(renderer.LastSubmittedParticles==20 && renderer.LastLodCulled==60 &&
            renderer.LastParticleLights==2, "Renderer LOD and particle lights use quality budgets");
        row.Draw.LightPower=0;
        row.Draw.Style=FxStyle.Mesh;row.Draw.Spin=0;
        row.Draw.MeshFaces=[-1,-1,0, 1,-1,0, 0,1,0];
        row.Emit.Burst=1;row.Emit.Speed=0;row.Move.Updates.Clear();
        row.Move.Gravity=row.Move.Curl=row.Move.Wind=0;
        particles.Preview(graph,.25f,world);
        var custom=renderer.RenderParticles(scene,frame,particles);
        Check(!custom.AsSpan(center,3).SequenceEqual(plain.AsSpan(center,3)), "Custom mesh covers center");
        renderer.ParticleOverdraw=true;
        var heat=renderer.RenderParticles(scene,frame,particles);
        Check(heat[center]>heat[center+2] && heat[0]==0 && heat[1]==0 && heat[2]==0,
            "Overdraw counts covered fragments over black");
        row.Draw.MinQuality=FxQuality.High;
        particles.Preview(graph,.25f,world);
        heat=renderer.RenderParticles(scene,frame,particles);
        Check(renderer.LastLodCulled==1 && heat[center]==0 && heat[center+1]==0 && heat[center+2]==0,
            "Overdraw stays black when no particles pass the quality mask");
        renderer.ParticleOverdraw=false;
        renderer.ParticleQuality=FxQuality.High;
        renderer.EnableGpuProfiling=true;
        row.Draw.Style=FxStyle.Glow;
        row.Draw.SortBackToFront=true;
        row.Emit.Burst=0;row.Emit.Rate=175;row.Emit.Lifetime=.6f;
        row.Emit.Shape=FxShape.Box;row.Emit.Path=FxPath.Fixed;row.Emit.Radius=.23f;
        row.Life.Start="#CC2211";row.Life.End="#1144CC";
        row.Life.Opacity=[.5f,.5f,.5f,.5f,.5f];
        particles.Preview(graph,.95f,world);
        int active=particles.Items.Count;
        var direct=FxSampler.At(graph,.95f).ToArray();
        Check(active>=100 && active==direct.Length && particles.Items[0].Seed>0 &&
            particles.Items.Select(p=>p.Age).SequenceEqual(direct.Select(p=>p.Age)),
            "Emission window follows the live ids after expired records are recycled");
        var sorted=renderer.RenderParticles(scene,frame,particles).ToArray();
        Check(renderer.LastGpuEmittedParticles==active && renderer.LastGpuSortedParticles==active &&
            renderer.ParticleGpuBytes>0,"GPU emission and back-to-front sorting share an index pool");
        renderer.ParticleGpuBudgetBytes=0;
        var fallback=renderer.RenderParticles(scene,frame,particles);
        Check(renderer.LastParticleFallbacks==active && renderer.LastGpuSimulatedParticles==0 &&
            !sorted.AsSpan().SequenceEqual(plain) && sorted.Zip(fallback,(a,b)=>Math.Abs(a-b)).Average()<.6,
            "Zero compute budget keeps sorted CPU output visually consistent");
        Console.WriteLine("PASS  GPU emission / lifetime / recycled IDs / sorting / budget fallback");
        renderer.ParticleGpuBudgetBytes=16*1024*1024;
        renderer.ParticleGpuTimeBudgetMs=.000001;
        row.Draw.MinQuality=FxQuality.Low;
        particles.Preview(graph,.95f,world);
        for(int i=0;i<8;i++)renderer.RenderParticles(scene,frame,particles);
        if(renderer.LastGpuTiming!=null)
        {
            Check(renderer.LastParticleGpuMs is >=0 && renderer.EffectiveParticleQuality<FxQuality.High,
                "Asynchronous timestamps drive a bounded quality downgrade");
            Console.WriteLine("PASS  Particle GPU timestamps / automatic quality adjustment");
        }
        renderer.ParticleGpuTimeBudgetMs=0;
        renderer.RenderParticles(scene,frame,particles);
        Check(renderer.EffectiveParticleQuality==FxQuality.High,"Disabling automatic LOD restores requested quality");
        Console.WriteLine("PASS  Particle seek / isolated snapshots / GPU atlas frames and effect geometry");
    }
}
