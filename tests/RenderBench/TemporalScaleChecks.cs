using System.Numerics;
using CuiGuang.Core;
using CuiGuang.Rendering;

internal static class TemporalScaleChecks
{
    static void Check(bool condition,string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static void Run()
    {
        foreach (bool warp in new[]{true,false})
        {
            using var gpu=new Renderer(warp);
            if (!warp && gpu.IsSoftware) continue;
            Exposure(gpu);
            ThinLineChecks.Check(gpu,.85f);
        }
    }

    static void Exposure(Renderer gpu)
    {
        var scene=World.Create(true);
        scene.Objects[1].Add(new EnvironmentComponent{Ambient=0,SkyBrightness=0});
        var volume=scene.Objects[1].Add(new PostProcessVolumeComponent
        {
            Bloom=0,AmbientOcclusion=0,Vignette=0,FogDensity=0,
            AutoExposure=true,MinExposure=-6,MaxExposure=6
        });
        void Panel(float x,float end,float emission)
        {
            Vertex Corner(float x,float y) => new(new(x,y,-1),Vector3.UnitZ,Vector4.One,Vector2.Zero);
            var owner=new GameObject("sample"){ Tint=Vector4.One };
            owner.Meshes.Add(new Mesh([Corner(x,1),Corner(x,-1),Corner(end,-1),Corner(end,1)],
                [0,1,2,0,2,3],new Material("sample",Emission:emission)));
            scene.AddObject(owner);
        }
        Panel(-1,.5f,.04f);
        Panel(.5f,1,3);
        var high=new RenderPipelineAsset(RenderPipelinePreset.HDRP){PerformanceMode=RenderPerformance.High60};
        var view=new RenderFrame(161,95,Matrix4x4.Identity,Matrix4x4.CreateOrthographic(2,2,.1f,10),
            Vector3.Zero,Vector3.UnitZ,0,0,false,false,false,null);
        byte[] Draw(float now,RenderPipelineAsset? settings=null) =>
            gpu.Render(scene,view with {Time=now,Pipeline=settings??high}).ToArray();
        const int dark=4*(45*161+60)+1, bright=4*(45*161+145)+1;
        var mean=Draw(0);
        volume.ExposureHighPercent=65;
        var trimmed=Draw(1);
        Check(trimmed[dark]>mean[dark]+8,"Bright panel was not excluded from percentile metering");
        volume.ExposureHighPercent=100;
        volume.MeterCenterWeight=1;
        var centered=Draw(2);
        Check(centered[dark]>mean[dark],"Central metering lost the foreground");
        volume.MinExposure=volume.MaxExposure=2;
        var lifted=Draw(3);
        volume.MinExposure=volume.MaxExposure=-2;
        volume.AdaptationDownSpeed=20;
        var dim=Draw(3.2f);
        Check(dim[dark]<lifted[dark]-10,"Dimming speed was ignored");
        volume.AutoExposure=false;
        var manual=Draw(4);
        volume.LocalExposure=1;
        var local=Draw(5);
        Check(local[dark]>manual[dark] && local[bright]<manual[bright],
            $"Local exposure did not compress the panel contrast {manual[dark]}->{local[dark]} and {manual[bright]}->{local[bright]}");
        volume.LocalExposure=0;
        Check(Draw(6).SequenceEqual(manual),"Turning off local exposure retained its map");
        var scaled=high with { RenderScale=.85f,TemporalUpscale=true };
        volume.TemporalAA=true;
        Draw(7,scaled);
        Check(gpu.TemporalUpscaleActive && gpu.TemporalHistoryWidth==161,"Output grid mismatch");
        foreach (var fallback in new[]{scaled with {TemporalUpscale=false},scaled with {HdrParticles=false}})
        {
            Draw(8,fallback);
            Check(!gpu.TemporalUpscaleActive && gpu.TemporalHistoryWidth==gpu.InternalWidth,"Spatial fallback mismatch");
        }
        volume.MotionBlur=.5f;
        Draw(9,scaled);
        Check(!gpu.TemporalUpscaleActive,"Shutter path bypassed its native filter");
        volume.MotionBlur=0;
        volume.Reflections=.75f;
        var wet=scaled with {TemporalReflections=true};
        Draw(9.1f,wet);
        Check(gpu.ReflectionHistoryActive,"Missing temporal reflection attachment");
        Draw(9.11f,wet);
        gpu.ResetShotHistory();
        var reset=Draw(9.12f,wet);
        gpu.ResetShotHistory();
        Check(Draw(9.12f,wet).SequenceEqual(reset),"Shot reset retained frame history");
        gpu.BypassEffects=PostEffectBypass.ScreenReflections;
        Draw(9.13f,wet);
        Check(!gpu.ReflectionHistoryActive,"SSR bypass kept reflection history live");
        gpu.BypassEffects=PostEffectBypass.None;
        volume.TemporalAA=false;
        Draw(10,scaled);
        Check(!gpu.TemporalUpscaleActive && gpu.TemporalHistoryWidth==0,"History leaked into a non-temporal view");
        Console.WriteLine($"PASS {gpu.DeviceName} metering mean={mean[dark]} trimmed={trimmed[dark]} centre={centered[dark]} local={manual[dark]}->{local[dark]}, spatial fallback");
    }
}
