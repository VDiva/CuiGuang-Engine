using System.Numerics;
using CuiGuang.Core;
using CuiGuang.Rendering;

internal static class SmokeChecks
{
    public static void Run()
    {
        foreach (bool warp in new[]{true,false})
        {
            using var gpu=new Renderer(warp);
            if (!warp && gpu.IsSoftware) continue;
            Check(gpu);
        }
    }

    static void Check(Renderer gpu)
    {
        static void Require(bool cond,string detail)
        {
            if (!cond) throw new InvalidOperationException(detail);
        }
        var scene=World.Create(true);
        var camera=scene.Objects[0];
        camera.Add(new CameraComponent { SolidBackground=true, ClearColor=new(0,0,0,1) });
        scene.Objects[1].Add(new EnvironmentComponent
        {
            Ambient=0, SunRadiance=new(4), GlobalIllumination=0, Cascades=false,
            Bloom=0, Vignette=0, Reflections=0, FogDensity=0, AmbientOcclusion=0
        });
        var volume=new GameObject("Plume");
        var fog=volume.Add(new LocalFogVolumeComponent
        {
            Color=new(.3f), Size=new(4), Density=.45f, Noise=0, LightScattering=0,
            SourcePosition=new(0,-.24f,0), SourceRadius=.105f, EmissionRate=4
        });
        scene.AddObject(volume);
        const int n=96;
        var eye=new Vector3(0,0,7);
        var high=new RenderPipelineAsset(RenderPipelinePreset.HDRP) { PerformanceMode=RenderPerformance.High60 };
        var frame=new RenderFrame(n,n,Matrix4x4.CreateLookAt(eye,Vector3.Zero,Vector3.UnitY),
            Matrix4x4.CreatePerspectiveFieldOfView(.85f,1,.1f,80),eye,Vector3.UnitY,1,0,
            true,false,false,null){ Pipeline=high,CameraOverride=camera };
        byte[] Draw(float t=0)=>gpu.Render(scene,frame with {Time=t}).ToArray();
        static int Center(byte[] img,int c=1)
        {
            int sum=0;
            for(int y=n/2-4;y<n/2+4;y++)
            for(int x=n/2-4;x<n/2+4;x++) sum+=img[(n*y+x)*4+c];
            return sum/64;
        }
        static (double X,double Y,long Mass) Plume(byte[] img)
        {
            double u=0,v=0;
            long mass=0;
            for(int y=0;y<n;y++)
            for(int x=0;x<n;x++)
            {
                int g=img[(n*y+x)*4+1];
                mass+=g;u+=x*g;v+=y*g;
            }
            return (u/Math.Max(1,mass),v/Math.Max(1,mass),mass);
        }
        // On a black background without a receiver the only way for either
        // lamp to affect the centre is through light scattered by the fog.
        var point=new GameObject("Side light"){Position=new(2.8f,0,0)};
        var green=point.Add(new PointLightComponent{Intensity=60,Color=Vector3.UnitY,Range=7});
        scene.AddObject(point);
        var spot=new GameObject("Cone"){Position=new(0,0,2.8f)};
        var red=spot.Add(new SpotLightComponent{Intensity=36,Color=Vector3.UnitX,Range=7,CastShadows=true});
        scene.AddObject(spot);
        var blocker=World.Primitive("立方体");
        blocker.Position=new(1.4f,0,0);
        blocker.Scale=new(.25f,3,3);
        scene.AddObject(blocker);
        var basic=Draw();
        Require(gpu.ActiveFogVolumes==1 && gpu.ActiveSmokeVolumes==0 && gpu.SmokeSteps==0,"Unexpected idle simulation");
        fog.LocalLightScattering=2;
        var lit=Draw();
        Require(Center(lit)>Center(basic)+8 && Center(lit,2)>Center(basic,2)+8,"Missing local lights in fog");
        red.VolumetricScattering=0;
        var disabled=Draw();
        Require(Center(disabled,2)<Center(lit,2)-8 && Math.Abs(Center(disabled)-Center(lit))<=2,
            "Per-light fog scattering switch changed the other lamp");
        red.VolumetricScattering=1;
        red.Cookie=new TextureMap("Opaque black",1,1,[0,0,0,255]);
        Require(Center(Draw(),2)<Center(lit,2)-8,"Fog ignored a black projector cookie");
        red.Cookie=new TextureMap("Split",2,2,[0,0,0,255,255,255,255,255,0,0,0,255,255,255,255,255]);
        red.CookieRotationSpeed=180;
        var projected=Draw();
        Require(!projected.SequenceEqual(Draw(1)),"Fog projector did not rotate");
        red.Cookie=null;
        red.CookieRotationSpeed=0;
        fog.FineLighting=true;
        fog.RaySamples=12;
        fog.Anisotropy=-.32f;
        int backscatter=Center(Draw(),2);
        fog.Anisotropy=.32f;
        int forward=Center(Draw(),2);
        Require(backscatter>forward+5,"Light on the viewer side should give more backscatter");
        // A second fine volume can require a wider atlas without changing
        // the sampling footprint of the original, standard-resolution box.
        fog.Anisotropy=0;
        fog.FineLighting=false;
        fog.RaySamples=0;
        var spare=new GameObject("Off-axis fog"){Position=new(6,0,0)};
        spare.Add(new LocalFogVolumeComponent{FineLighting=true,Size=new(1),LocalLightScattering=1});
        scene.AddObject(spare);
        Require(Math.Abs(Center(Draw())-Center(lit))<=1,"Mixed lighting grid scales sampled a different cell");
        spare.Enabled=false;
        green.CastShadows=true;
        var dark=Draw();
        Require(gpu.LocalShadowFaces==7 && Center(dark)<Center(lit)-8,"Missing point light shadow in fog");
        green.CastVolumetricShadow=false;
        Require(Center(Draw())>Center(dark)+8 && gpu.LocalShadowFaces==7 && gpu.LocalShadowUpdates==0,
            "Volume-only shadow switch rebuilt or discarded surface depth");
        green.CastVolumetricShadow=true;
        blocker.Position+=Vector3.UnitY*4;
        spot.Rotation=new(0,180,0);
        var turned=Draw();
        Require(Center(turned)>Center(dark)+8 && Center(turned,2)<Center(lit,2)-8,"Moving shadow / cone failed");
        spot.Position=point.Position;
        spot.Rotation=new(0,90,0);
        var sideCone=Draw();
        blocker.Position-=Vector3.UnitY*4;
        Require(Center(Draw(),2)<Center(sideCone,2)-8,"Missing spot light shadow in fog");

        green.Enabled=red.Enabled=blocker.Enabled=false;
        fog.SimulateSmoke=true;
        fog.Density=1.4f;
        fog.LocalLightScattering=0;
        fog.LightScattering=1;
        fog.Buoyancy=3;
        fog.SelfShadow=1;
        fog.Turbulence=.32f;
        var copy=(LocalFogVolumeComponent)fog.Clone();
        Require(copy.SimulateSmoke && copy.SourcePosition==fog.SourcePosition && copy.SourceRadius==fog.SourceRadius &&
            copy.SelfShadow==1 && copy.Buoyancy==3 && copy.Turbulence==fog.Turbulence,"Smoke settings lost during cloning");
        var zone=new GameObject("Wind");
        zone.Add(new WindZoneComponent{Strength=1.25f,Turbulence=.1f});
        scene.AddObject(zone);
        var start=Draw();
        Require(gpu.ActiveSmokeVolumes==1 && gpu.SmokeSteps==1,"Simulation did not start");
        Require(Draw().AsSpan().SequenceEqual(start) && gpu.SmokeSteps==0,"Paused simulation advanced");
        byte[] last=start;
        for(int k=1;k<=30;k++) last=Draw(k/30f);
        var a=Plume(start);var b=Plume(last);
        Require(b.X>a.X+2 && b.Y<a.Y-1 && b.Mass>a.Mass,"Missing smoke advection, wind or buoyancy");
        fog.SelfShadow=0;
        Require(Plume(Draw(1)).Mass>b.Mass,"No smoke self attenuation");
        fog.SelfShadow=1;
        Require(Draw().AsSpan().SequenceEqual(start),"Smoke did not reset on rewind");
        var solid=new GameObject("Solid");
        var collider=solid.Add(new ColliderComponent{Size=new(4),Trigger=true});
        scene.AddObject(solid);
        Require(Plume(Draw(.04f)).Mass>0,"Trigger blocked smoke");
        collider.Trigger=false;
        Require(Plume(Draw(.08f)).Mass==0,"Solid did not block smoke");
        collider.Shape=CollisionShape.Sphere;
        collider.Size=new(10);
        Require(Plume(Draw(.12f)).Mass==0,"Sphere did not block smoke");
        // A second, non-colliding emitter must not reuse the previous
        // density or leak into its neighbour through atlas filtering.
        var second=new GameObject("Separate plume");
        copy.Collide=false;
        second.Add(copy);
        scene.AddObject(second);
        Require(Plume(Draw(.16f)).Mass>0 && gpu.ActiveSmokeVolumes==2,"Missing second plume");
        copy.Enabled=false;
        Require(Plume(Draw(.2f)).Mass==0 && gpu.ActiveSmokeVolumes==1,"Neighbouring plume leaked into first grid");
        frame=frame with {Pipeline=high with {Weather=false}};
        Draw(.24f);
        Require(gpu.ActiveFogVolumes==0 && gpu.ActiveSmokeVolumes==0 && gpu.SmokeSteps==0,"Disabled weather advanced smoke");
        Console.WriteLine($"PASS {gpu.DeviceName} local lights, moving shadows, smoke motion, self shadow, collider, pause and rewind. " +
            $"Point {Center(basic)} -> {Center(lit)} -> {Center(dark)}, plume delta {b.X-a.X:F2}, {b.Y-a.Y:F2} px");
    }
}
