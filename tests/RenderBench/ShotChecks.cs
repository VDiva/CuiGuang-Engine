using CuiGuang.Core;
using CuiGuang.Rendering;
using System.Numerics;
using Vortice.Mathematics;

internal static class ShotChecks
{
    static void Require(bool ok,string reason)
    {
        if(!ok)throw new InvalidOperationException(reason);
    }
    public static void Run()
    {
        var scene=World.Create(true);
        var camera=World.FindMainCamera(scene)!;
        camera.Position=new(0,0,6);
        camera.Rotation=Vector3.Zero;
        var cine=camera.Add(new CineCameraComponent{SensorHeight=24,FocalLength=48,FStop=2,
            FocusDistance=4,FocusTarget="spool",FocusResponse=0});
        var target=new GameObject("spool"){Position=new(3,0,0)};
        scene.AddObject(target);
        var lens=new FlyCamera();lens.Match(camera);
        Require(Math.Abs(lens.FieldOfView-2*MathF.Atan(.25f))<.0001f,"lens FOV");
        Require(Math.Abs(cine.ResolveFocus(scene,lens.View)-6)<.0001f,"off-axis focus");
        var ev=cine.Ev100;
        cine.Iso*=2;
        Require(Math.Abs(cine.Ev100-ev+1)<.0001f,"ISO stop");
        target.Position=new(0,0,9);
        Require(cine.ResolveFocus(scene,lens.View)==4,"behind-camera fallback");
        target.Position=Vector3.Zero;
        var director=camera.Add(new WeatherDirectorComponent{Storm=.65f,GustStrength=.25f,CycleSeconds=4});
        Require(Math.Abs(director.Amount(scene,1)-.9f)<.0001f,"weather crest");
        var snapshot=new RenderSnapshot();snapshot.Capture(scene);
        Require(WeatherDirectorComponent.Find(snapshot.Scene)?.Storm==.65f &&
            World.FindMainCamera(snapshot.Scene)?.Get<CineCameraComponent>()?.FocalLength==48,"camera and weather snapshot");
        Console.WriteLine("PASS gate fit, off-axis focus, missing target, ISO, weather and render copy");
        var probe=new GameObject("flow");
        probe.Add(new AirFlowComponent());
        probe.Add(new WindZoneComponent{Strength=3,AirOnly=true,Turbulence=0});
        probe.Add(new LocalFogVolumeComponent{Size=new(4),Density=.04f,SimulateSmoke=true});
        scene.AddObject(probe);
        var asset=new RenderPipelineAsset(RenderPipelinePreset.HDRP){PerformanceMode=RenderPerformance.High60};
        var frame=new RenderFrame(160,90,lens.View,lens.Projection(16f/9),lens.Position,Vector3.UnitY,1,0,true,false,false,null)
            {CameraOverride=camera};
        using var gpu=new Renderer(){EnableGpuProfiling=true};
        int producers=0,consumers=0;
        void Produce(RenderContext context)
        {
            context.Commands.ClearRenderTargetView(context.Resources.Target!,new Color4(.3f,.5f,.2f,1));
            producers++;
        }
        void Consume(RenderContext context)
        {
            Require(context.Inputs.Length==1 && context.Inputs[0]!=null,"lost transient texture");
            consumers++;
        }
        gpu.Pipeline=new RenderPipeline(asset,graph=>{
            graph.AddTexturePass("unused",RenderStage.Opaque,_=>throw new Exception("dead pass executed"));
            graph.AddTexturePass("first",RenderStage.Opaque,Produce);
            graph.AddPass("consumer",RenderStage.Transparent,Consume,"first");
            graph.AddTexturePass("second",RenderStage.Resolve,Produce);
            graph.AddPass("display",RenderStage.PostProcess,Consume,"second");
        });
        bool air=false,fog=false;
        for(int i=0;i<16;i++)
        {
            gpu.Render(scene,frame with{Time=i/60f});
            if (gpu.LastGpuTiming is not {} timing)continue;
            air|=timing.Air>0;fog|=timing.FogAndSmoke>0;
            Require(timing.Smoke<=timing.FogAndSmoke+.001 && Math.Abs(timing.Total-timing.LegacyTotal-timing.Air)<.001,"double-counted timers");
        }
        Require(air&&fog,"no air or fog timings");
        Require(gpu.TransientTextureSlots==1 && gpu.CulledPasses==1 && consumers==32 && producers==32,"lifetime reuse");
        Require(Math.Abs(gpu.FocusMetres-6)<.001,"resolved focus distance");
        gpu.Render(scene,frame with{Width=192,Height=108,Time=.3f});
        foreach(var mode in Enum.GetValues<SceneViewMode>())
            gpu.Render(scene,frame with{Time=.4f,ViewMode=mode});
        Console.WriteLine($"PASS {gpu.DeviceName} GPU timings, graph culling, texture reuse, resize, view modes");
    }
}
