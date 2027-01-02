using CuiGuang.Core;
using CuiGuang.Rendering;
using CuiGuang.PlayKit.Effects;
using System.IO;
using System.Diagnostics;
using System.Numerics;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using V=System.Numerics.Vector3;
using static System.MathF;

static partial class Ocean
{
    static Scene scene=null!;
    static GameObject Add(string name,V p)
    {
        var o=new GameObject(name){Position=p};
        scene.AddObject(o);
        return o;
    }
    static void Make(string root,string path, RenderPipelineAsset pipeline)
    {
        scene=World.CreateEditorScene(true);
        scene.Name="浅海 · 潮汐";
        scene.Shadows=true;scene.SunIntensity=2.33f;
        var camera=World.FindMainCamera(scene)!;
        camera.Name="浅海镜头";
        new FlyCamera{Position=new(0,3.6f,7.9f),Pitch=-.429f,FieldOfView=55*PI/180,FarPlane=840}.Align(camera);
        var sun=World.FindPrimaryLight(scene)!;
        sun.Name="日光";sun.Rotation=new(49,72,0);
        sun.Add(new EnvironmentComponent{SkyBrightness=1.08f,Ambient=.19f,SunRadiance=new(1,.973f,.94f),FogDensity=.012f,
            Bloom=.22f,Vignette=.08f,AmbientOcclusion=.41f,Reflections=.32f,Cascades=true});
        sun.Add(new SkyAtmosphereComponent{OpenHorizon=true,Haze=.74f,CloudDensity=0,SunShafts=0,AerialPerspective=.18f});
        sun.Add(new PostProcessVolumeComponent{Profile=new(){TemporalAA=true,TemporalHistory=.77f,Sharpen=.36f,Exposure=-.22f,
            Bloom=.23f,BloomThreshold=1.16f,Vignette=.52f,Saturation=1.04f,Contrast=1.06f,FilmGrain=0,
            Reflections=0,AmbientOcclusion=.4f,FogDensity=.008f}});
        var water=World.Primitive("水流");
        water.Name="潮海";water.Position=new(0,0,-188);water.Scale=new(710,1,454);
        water.Tint=new(.12f,.41f,.57f,1);
        water.MaterialSlots[0]=new MaterialSlot{Tint=water.Tint,AlphaMode=MaterialAlphaMode.Blend,
            Surface=new SurfaceSettings{Model=SurfaceModel.Water,Reflection=.97f},DoubleSided=true};
        water.Add(new WaterFlowComponent{Speed=.13f,Depth=18,WaveHeight=.16f,WaveLength=3.55f,WaveDirection=14,
            Ripples=1,Foam=.51f,Breaking=.41f,Interaction=0,Clarity=6.1f,Caustics=.61f,FluidChannel=6});
        scene.AddObject(water);
        Add("交互海域",new(1,0,0)).Add(new FluidFieldComponent{Channel=6,Size=18,Thickness=2.4f,Resolution=256,UpdateRate=60,
            Readback=true,Display=FluidDisplay.Hidden,PressureIterations=8,VelocityDecay=.63f,Current=new(-.095f,0,.11f),
            Drive=.71f,Vorticity=6.4f,DensityDecay=.66f,FoamDecay=1.62f});
        var ball=Add("朱红浮标",new(-1.44f,.1f,-1.41f));
        ball.Meshes.Add(BuoyShell(80,42));ball.Scale=new(.69f);
        ball.MaterialSlots[0]=new MaterialSlot{Roughness=.244f,Metallic=.06f,Emission=.073f};
        ball.Add(new FluidEmitterComponent{Radius=.665f,Brush=FluidBrush.Disc,Motion=1.23f,Channel=6,Force=46});
        Add("浮标 · 尾流",new(-2,0,-1.2f)).Add(new FluidEmitterComponent{
            Channel=6,Radius=.95f,Motion=.15f,Swirl=-1.83f,Velocity=new(-1,0,.2f),Density=2.5f,Force=14});
        Add("潜水员 · 涉水",new(0,0,1.62f)).Add(new FluidEmitterComponent{Channel=6,Radius=.43f,Motion=1.1f,
            Swirl=1.45f,Density=.74f,Force=12,Velocity=V.Zero});
        var graph=new FxGraph{Duration=30};
        var spray=graph.Add("飞溅",FxStyle.Glow);
        spray.Emit.Shape=FxShape.Ring;spray.Emit.Radius=.65f;spray.Emit.Speed=1.47f;spray.Emit.Rate=300;
        spray.Emit.Lifetime=.29f;spray.Emit.Spread=34;spray.Emit.Duration=30;
        spray.Move.Gravity=-9.81f;spray.Move.Curl=.27f;spray.Move.WindInfluence=0;
        spray.Life.Start="#D0ECF3";spray.Life.End="#B9DCE3";spray.Life.Size=[.3f,.62f,.46f,.23f,0];
        spray.Life.Opacity=[.24f,.69f,.46f,.17f,0];spray.Draw.Blend=FxBlend.Alpha;spray.Draw.Scale=.018f;spray.Draw.Tail=0;
        Add("浪花",ball.Position).Add(new ParticlesComponent{Graph=graph,Loop=true});
        Reef();Diver();Beads();
        new DiverRig(scene).Pose(.75f,.54f);
        var folder=Directory.CreateDirectory(Path.Combine(root,"Assets","Scripts")).FullName;
        foreach(var name in new[]{"Tide","SandBank","DiverRig","Shoal"})
        {
            using var source=typeof(Ocean).Assembly.GetManifestResourceStream("Scripts."+name+".cs")
                ?? throw new FileNotFoundException(name+".cs");
            using var script=File.Create(Path.Combine(folder,name+".cs"));
            source.CopyTo(script);
        }
        File.WriteAllText(Path.Combine(root,"Tidal.cgproject"),"{\"Version\":1,\"Name\":\"Tidal\",\"Template\":\"3d\"}");
        SceneFile.SaveBinary(scene,path);
        new ProjectSettings{ProductName="浅海 · 潮汐",RenderHeight=1080,RenderPipeline=pipeline,Width=1920,Height=1080,
            FrameRate=60,Shadows=true,StartScene="Assets/Scenes/Main.cgs"}.Save(root);
    }
    [STAThread]
    static void Main(string[] args)
    {
        if(args.Length<1)throw new ArgumentException("Sea <project folder> [capture name] [--only|--load|--small|--movie|--bench]");
        var root=Path.GetFullPath(args[0]);var dest=Directory.GetParent(root)!.FullName;
        var path=Path.Combine(root,"Assets","Scenes","Main.cgs");Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var pipe=new RenderPipelineAsset{WaterReflections=true,Weather=true,ContactShadows=false,
            Filtering=MaterialFiltering.Anisotropic4,PerformanceMode=RenderPerformance.High60};
        if(!args.Contains("--load"))Make(root,path,pipe);
        if(args.Contains("--only"))return;
        scene=SceneFile.Load(path);pipe=ProjectSettings.Load(root).RenderPipeline;
        var main=World.FindMainCamera(scene)!;var sun=World.FindPrimaryLight(scene)!;
        var sea=scene.Objects.Single(o=>o.Name=="潮海").Get<WaterFlowComponent>()!;
        if(args.Contains("--plain"))sea.Clarity=0;
        if(args.Contains("--nofocus"))sea.Caustics=0;
        if(args.Contains("--noflow"))sea.FluidChannel=-1;
        if(args.Contains("--nofoam"))sea.Foam=0;
        if(args.Contains("--noreflection"))
        {
            var slot=scene.Objects.Single(o=>o.Name=="潮海").MaterialSlots[0];
            slot.Surface=slot.Surface! with { Reflection=0 };
        }
        if(args.Contains("--nomirror"))pipe=pipe with{WaterReflections=false};
        scene.Start();
        var move=new Tide();move.OnLoad(scene);
        var lens=new FlyCamera();
        var particles=new SceneParticles();
        using var gpu=new Renderer{EnableGpuProfiling=true};
        int width=args.Contains("--small")?1280:1920,height=width*9/16;
        void Snap(string label,byte[] pixels)
        {
            var enc=new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width,height,96,96,PixelFormats.Bgr32,null,pixels,width*4)));
            using var file=File.Create(Path.Combine(dest,label+".png"));enc.Save(file);
        }
        bool movie=args.Contains("--movie");
        bool wakeView=args.Contains("--wake");
        using var video=movie?Process.Start(new ProcessStartInfo{
            FileName=Environment.GetEnvironmentVariable("CUI_FFMPEG")??"ffmpeg",UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,
            ArgumentList={"-y","-v","error","-f","rawvideo","-pixel_format","bgra","-video_size",$"{width}x{height}","-framerate","30",
                "-i","pipe:0","-an","-c:v","libx264","-threads","4","-preset","veryfast","-crf","15","-pix_fmt","yuv420p","-movflags","+faststart",Path.Combine(dest,wakeView?"Wake.mp4":"Tidal.mp4")}}):null;
        using var bench=args.Contains("--bench")?new SeaBench(gpu,width,height):null;
        int warm=bench!=null?120:movie?45:90, end=bench!=null?SeaBench.Count+SeaBench.Delay:movie?240:1;
        if(wakeView&&bench==null)
        {
            if(movie)end=110;
            else warm=126;
        }
        for(int i=1-warm;i<end;i++)
        {
            float dt=bench!=null?1f/60:1f/30;
            // Rehearse a short walk through the buoy shoal with the actual player controls.
            float elapsed=i*dt;
            var keys=new List<string>();
            if(movie||bench!=null)
            {
                if(elapsed is >=2.35f and <4.45f)keys.Add("D");
                if(elapsed is >=2.35f and <3.05f or >=4.45f and <5.42f)keys.Add("W");
                if(elapsed is >=3.4f and <4.1f)keys.Add("Right");
                if(elapsed is >=4.5f and <5.2f)keys.Add("Up");
                if(elapsed is >=5.15f and <5.85f)keys.Add("Left");
                if(elapsed is >=5.42f and <7.34f)keys.Add("A");
                if(elapsed is >=6.1f and <6.8f)keys.Add("Down");
                if(elapsed>=7.34f)keys.Add("W");
            }
            CuiGuang.Input.Sample(keys);
            move.OnFrame(dt);scene.Update(dt);particles.Step(scene,dt);
            lens.Match(main,width,height);
            if(wakeView)
            {
                lens.Position=new(0,3.32f,7.9f);
                lens.Look(0,-.404f);
                lens.FieldOfView=36*PI/180;
            }
            if(args.Contains("--side"))
            {
                lens.Position=new(-4.6f,2.23f,4.75f);
                lens.Look(.78f,-.34f);
            }
            var frame=new RenderFrame(width,height,lens.View,lens.Projection(width/(float)height),lens.Position,World.Sun(sun),
                scene.SunIntensity,move.Clock,true,args.Contains("--wire"),false,null){Pipeline=pipe,AssetRoot=root,CameraOverride=main};
            if(bench!=null){bench.Submit(scene,frame,particles,i);continue;}
            var px=gpu.RenderParticles(scene,frame,particles);
            if(i==0 || (movie && i==(wakeView?81:45)))
                Snap(i==0&&args.Length>1&&!args[1].StartsWith("--")?args[1]:wakeView?"Wake":"Tidal",px);
            if(i>=0&&movie)video!.StandardInput.BaseStream.Write(px);
        }
        if(video!=null){video.StandardInput.Close();video.WaitForExit();if(video.ExitCode!=0)throw new Exception("movie");}
        Console.WriteLine($"{gpu.DeviceName} {gpu.InternalWidth}x{gpu.InternalHeight} {gpu.DrawCalls} calls {gpu.TriangleCount} triangles {gpu.ActiveFluidFields} field {gpu.FluidEmitterCount} sources {gpu.LastSubmittedParticles} spray | sun {World.Sun(sun)} | {gpu.LastGpuTiming?.Total:f2} ms");
    }
}

