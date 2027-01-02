using CuiGuang.Core;
using CuiGuang.PlayKit.Effects;
using CuiGuang.Rendering;
using System.Numerics;
using V=System.Numerics.Vector3;

internal static class AirFlowChecks
{
    static void Require(bool test,string label)
    {
        if(!test) throw new InvalidOperationException(label);
    }
    public static void Run()
    {
        foreach(bool warp in new[]{true,false})
        {
            using var renderer=new Renderer(warp);
            if(!warp && renderer.IsSoftware) continue;
            Test(renderer);
        }
    }
    static void Test(Renderer gpu)
    {
        var scene=World.Create(true);
        var volume=new GameObject("air");
        var air=volume.Add(new AirFlowComponent{Size=new(8),Dissipation=3,Drive=16,PressureIterations=7});
        scene.AddObject(volume);
        var inlet=new GameObject("vent"){Position=new(-2,0,0)};
        var zone=inlet.Add(new WindZoneComponent{AirOnly=true,Strength=4,Radius=7,Turbulence=0});
        scene.AddObject(inlet);
        var door=new GameObject("shutter");
        var wall=door.Add(new ColliderComponent{Shape=CollisionShape.Box,Size=new(.065f,9,9)});
        scene.AddObject(door);
        var fog=volume.Add(new LocalFogVolumeComponent{Size=new(6),Density=.15f,SimulateSmoke=true,
            WindInfluence=.8f,EmissionRate=3,Turbulence=0,SourcePosition=new(-.25f,0,0)});
        var eye=new V(0,0,7);
        var frame=new RenderFrame(96,96,Matrix4x4.CreateLookAt(eye,V.Zero,V.UnitY),
            Matrix4x4.CreatePerspectiveFieldOfView(.85f,1,.1f,80),eye,V.UnitY,1,0,true,false,false,null)
            {Pipeline=new(RenderPipelinePreset.HDRP){PerformanceMode=RenderPerformance.High60}};
        var copies=new[]{new RenderSnapshot(),new RenderSnapshot()};
        int index=0;
        void Draw(float t)
        {
            var copy=copies[index++%2];
            copy.Capture(scene);
            gpu.Render(copy.Scene,frame with{Time=t});
        }
        void Steps(int first,int count)
        {
            for(int i=first;i<first+count;i++) Draw(i/30f);
        }
        V Sample(V p)
        {
            Require(air.TryGetVelocity(p,out var v) && float.IsFinite(v.LengthSquared()),"Missing or invalid field");
            Require(WindField.Sample(scene,p,0)==v,"Analytic input counted twice");
            return v;
        }
        Require(!air.HasVelocity && WindField.Sample(scene,V.Zero,0)==V.Zero,"Field available before rendering");
        Steps(0,9);
        Require(!air.TryGetVelocity(new(5,0,0),out _),"Field escaped its bounds");
        float upstream=Sample(inlet.Position).X;
        float blocked=Sample(V.UnitX).Length();
        Console.WriteLine($"{gpu.DeviceName} air upstream {upstream:F4} behind closed panel {blocked:F5}");
        Require(upstream>.4f && blocked<.05f && Sample(V.Zero)==V.Zero,"Thin barrier leaked");
        Require(gpu.ActiveSmokeVolumes==1 && gpu.AirReadbacks>0,"No smoke or asynchronous transfer");
        wall.Size=new(.065f,2,2);
        Steps(9,10);
        float side=Sample(new(-.6f,.87f,0)).Y;
        Require(side>.01f,"No lateral deflection about the edge");
        door.Enabled=false;
        Steps(19,12);
        float through=Sample(V.UnitX).X;
        Require(through>.35f,"Removing the panel did not restore flow");
        int steps=gpu.AirSteps;
        Draw(1);Draw(1);
        Require(gpu.AirSteps==steps,"Paused field advanced");
        zone.Opening=0;
        Steps(31,2);
        float residual=Sample(V.UnitX).Length();
        Steps(33,21);
        float decay=Sample(V.UnitX).Length();
        Require(residual>.03f && decay<.4f*residual,"Closed inlet did not coast to rest");
        Require(!scene.Clone().Objects.Single(o=>o.Name=="air").Get<AirFlowComponent>()!.HasVelocity,
            "Ordinary clone inherited a live field");
        Draw(0);Draw(0);
        Require(Sample(V.UnitX).Length()<1e-5f,"Rewind leaked velocity");
        zone.Opening=1;
        Steps(1,3);
        air.Enabled=false;
        Draw(.2f);
        Require(!air.HasVelocity && WindField.Sample(scene,inlet.Position,0)==V.Zero,"Disabled domain still sampled");
        zone.AirOnly=false;
        Require(WindField.Sample(scene,inlet.Position,0).X>3.9f,"Analytic fallback lost");
        Console.WriteLine($"PASS {gpu.DeviceName} side {side:F3} open {through:F3} shut {residual:F3}->{decay:F3} m/s, {gpu.AirSteps} steps, {gpu.AirReadbacks} readbacks");

        float single=Coupling(gpu,frame,0);
        float coupled=Coupling(gpu,frame,1);
        Require(single-coupled>.005f,"The cloth returned no opposing impulse to the grid");
        Console.WriteLine($"PASS {gpu.DeviceName} cloth response {single:F3}->{coupled:F3} m/s and live particle reversal");
    }

    static float Coupling(Renderer gpu,RenderFrame frame,float feedback)
    {
        var scene=new Scene();
        var volume=new GameObject("air");
        var air=volume.Add(new AirFlowComponent{Size=new(8),FabricFeedback=feedback});
        var inlet=volume.Add(new WindZoneComponent{AirOnly=true,Strength=4,Turbulence=0,Radius=0});
        scene.AddObject(volume);
        var sheet=new GameObject("fabric");
        V[] corners=[new(0,.5f,-.5f),new(0,.5f,.5f),new(0,-.5f,-.5f),new(0,-.5f,.5f)];
        sheet.Meshes.Add(new(corners.Select(p=>new Vertex(p,V.UnitX,Vector4.One,new(p.Z+.5f,.5f-p.Y))).ToArray(),
            [0,1,2,1,3,2],new("gauze")));
        var cloth=sheet.Add(new ClothComponent{Gravity=0,PinTop=false,AerodynamicResponse=1});
        scene.AddObject(sheet);
        var graph=new FxGraph();
        var dust=graph.Add("dust",FxStyle.Glow);
        dust.Emit.Rate=dust.Emit.Speed=dust.Emit.Radius=0;
        dust.Emit.Burst=1;
        dust.Move.Curl=dust.Move.Drag=dust.Move.Gravity=0;
        dust.Move.WindInfluence=1;
        volume.Add(new ParticlesComponent{Graph=graph});
        var particles=new SceneParticles();
        const float dt=1f/30;
        void DrawAndReceive(float t)
        {
            gpu.Render(scene,frame with{Time=t});
            gpu.Render(scene,frame with{Time=t});
        }
        DrawAndReceive(0);
        particles.Step(scene,dt);
        var before=particles.Items.Single();
        Require(before.Position.X>.1f,"Dust did not drift with the inlet");
        scene.Update(dt);
        Require(cloth.SimulationError==null && cloth.GetWorldPoint(0).X>0,"Air did not push the fabric");
        DrawAndReceive(dt);
        Require(air.TryGetVelocity(corners[0],out var wind),"No velocity beside the cloth");

        // Reverse the air without respawning the particle or resetting its travelled distance.
        inlet.Strength=-4;
        DrawAndReceive(0);
        particles.Step(scene,dt);
        var after=particles.Items.Single();
        Require(after.Seed==before.Seed && after.Speed.X<0 && Math.Abs(after.Position.X)<.005f,
            "Reversing wind teleported or failed to turn an existing particle");
        return wind.X;
    }
}
