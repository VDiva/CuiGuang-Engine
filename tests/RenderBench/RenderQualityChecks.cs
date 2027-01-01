using System.Numerics;
using System.Text.Json;
using CuiGuang.Core;
using CuiGuang.Rendering;
using Vortice.Direct3D11;
using Vortice.DXGI;

internal static class RenderQualityChecks
{
    static void Check(bool condition,string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    static void CheckCaptureTarget(Renderer gpu,string channel,uint width,uint height)
    {
        var view=gpu.CaptureView(channel) ?? throw new InvalidOperationException($"Missing capture {channel}");
        using var resource=view.Resource;
        using var texture=resource.QueryInterface<ID3D11Texture2D>();
        var d=texture.Description;
        Check(view.Description.Format==Format.B8G8R8A8_UNorm_SRgb && d.Format==Format.B8G8R8A8_Typeless &&
            d.Width==width && d.Height==height && d.CPUAccessFlags==CpuAccessFlags.None &&
            d.BindFlags.HasFlag(BindFlags.RenderTarget|BindFlags.ShaderResource),
            $"{channel} must sample the GPU render target directly as sRGB");
    }

    static void CheckClouds(Renderer gpu)
    {
        const int size=48;
        var scene=World.Create(true);
        var sun=World.FindPrimaryLight(scene)!;
        sun.Add(new EnvironmentComponent{Bloom=0,AmbientOcclusion=0,Vignette=0,FogDensity=0,Cascades=false});
        var sky=sun.Add(new SkyAtmosphereComponent
        {
            Haze=0,SunDisk=0,CloudSpeed=0,CloudHeight=10,CloudThickness=.4f,CloudDensity=1.5f,
            CloudSelfShadow=1,CloudMultiScattering=0,CloudGroundShadow=0,SunShafts=0,AerialPerspective=0,
            CloudSilverLining=0
        });
        var pipeline=new RenderPipelineAsset(RenderPipelinePreset.HDRP);
        RenderFrame View(float height,Vector3 direction)
        {
            var eye=new Vector3(0,height,0);
            var cameraUp=direction.Y==0 ? Vector3.UnitY : Vector3.UnitZ;
            return new RenderFrame(size,size,Matrix4x4.CreateLookAt(eye,eye+direction,cameraUp),
                Matrix4x4.CreatePerspectiveFieldOfView(.8f,1,.05f,60),eye,
                new(.4f,.8f,.3f),1,1,true,false,false,null){Pipeline=pipeline};
        }
        byte[] Draw(RenderFrame frame,float coverage=1)
        {
            sky.CloudCoverage=coverage;
            return gpu.Render(scene,frame).ToArray();
        }
        static int Brightness(byte[] pixels)
        {
            int sum=0;
            for (int i=0;i<pixels.Length;i+=4) sum+=pixels[i]+pixels[i+1]+pixels[i+2];
            return sum;
        }

        // Compare against the same atmosphere without clouds, keeping the sun and camera fixed.
        var up=View(4,Vector3.UnitY);
        var down=View(20,-Vector3.UnitY);
        var clear=Draw(up,0);
        var overcast=Draw(up);
        Check(!clear.SequenceEqual(overcast),"Clouds missing from below");
        Check(!Draw(down,0).SequenceEqual(Draw(down)),"Clouds missing from above");
        foreach (var away in new[]{View(4,-Vector3.UnitY),View(20,Vector3.UnitY)})
            Check(Draw(away,0).SequenceEqual(Draw(away)),"Clouds drawn behind the camera");
        sky.Enabled=false;
        var baseline=Draw(up);
        sky.Enabled=true;
        Check(baseline.SequenceEqual(Draw(up with {Pipeline=pipeline with {Weather=false}})),"Weather switch left clouds");
        foreach (var mode in Enum.GetValues<RenderPerformance>())
        {
            var resized=up with {Width=57,Height=39,Pipeline=pipeline with {PerformanceMode=mode,PostProcessing=false}};
            var cloudy=Draw(resized);
            sky.CloudDensity=0;
            Check(!cloudy.SequenceEqual(Draw(resized)),$"{mode} cloud layer missing after resize");
            sky.CloudDensity=1.5f;
            Check(cloudy.SequenceEqual(Draw(resized)),$"{mode} cloud layer changed after re-enabling");
        }
        var partial=Draw(up,.55f);
        sky.CloudSpeed=8;
        Check(!partial.SequenceEqual(Draw(up,.55f)),"Cloud speed did not move the density field");
        sky.CloudSpeed=0;
        sky.CloudSelfShadow=0;
        Check(Brightness(Draw(up))>Brightness(overcast),"Cloud self-shadow did not attenuate sunlight");
        sky.CloudSelfShadow=1;
        sky.CloudMultiScattering=1;
        Check(Brightness(Draw(up))>Brightness(overcast),"Cloud scattering did not fill shaded regions");

        // Parallel rays span heights 8..16. Only the middle rows cross the 10..14 cloud layer.
        var inside=View(12,-Vector3.UnitZ) with {Projection=Matrix4x4.CreateOrthographic(8,8,.05f,60)};
        var empty=Draw(inside,0);
        var band=Draw(inside);
        bool SameRow(byte[] image,int y) => empty.AsSpan(y*size*4,size*4).SequenceEqual(image.AsSpan(y*size*4,size*4));
        Check(!SameRow(band,size/2) && SameRow(band,0) && SameRow(band,size-1),"Orthographic cloud ray origins");
        sky.CloudThickness=.1f;
        Check(SameRow(Draw(inside),size/2),"Horizontal ray above reduced cloud ceiling");
        sky.CloudThickness=.4f;

        // Fill both downward views with opaque geometry so sky pixels cannot mask a missing surface pass.
        var ground=SceneObjectFactory.Create(scene,"cube");
        ground.Scale=new(40,1,40);
        ground.Tint=new(.65f,.25f,.1f,1);
        foreach (var path in Enum.GetValues<RenderPath>())
        {
            var asset=pipeline with {Path=path};
            var high=down with {Pipeline=asset};
            var low=View(4,-Vector3.UnitY) with {Pipeline=asset};
            sky.CloudGroundShadow=0;
            Check(!Draw(high,0).SequenceEqual(Draw(high)),$"{path} clouds missing in front of terrain");
            ground.Position=new(0,16,0);
            Check(Draw(high,0).SequenceEqual(Draw(high)),$"{path} clouds visible through foreground terrain");
            ground.Position=Vector3.Zero;
            var lit=Draw(low,0);
            Check(lit.SequenceEqual(Draw(low)),$"{path} cloud shadow strength ignored");
            sky.CloudGroundShadow=1;
            Check(Brightness(Draw(low))<Brightness(lit),$"{path} cloud shadow missing on terrain");
            Check(lit.SequenceEqual(Draw(low with {Pipeline=asset with {Weather=false}})),$"{path} stale cloud shadow");
            var noShadows=low with {Shadows=false};
            Check(Draw(noShadows,0).SequenceEqual(Draw(noShadows)),$"{path} disabled shadows still receive clouds");
        }
    }

    static void CheckSkyScattering(Renderer gpu)
    {
        const int size=64;
        var scene=World.Create(true);
        var sun=World.FindPrimaryLight(scene)!;
        sun.Add(new EnvironmentComponent{Bloom=0,AmbientOcclusion=0,Vignette=0,FogDensity=0,Cascades=false});
        var sky=sun.Add(new SkyAtmosphereComponent
        {
            Haze=0,SunDisk=0,CloudHeight=30,CloudThickness=.35f,CloudCoverage=.48f,CloudDensity=1.2f,
            CloudGroundShadow=0,CloudSpeed=0,CloudDetail=0,CloudSilverLining=0,SunShafts=0,AerialPerspective=0
        });
        var eye=new Vector3(0,3,0);
        var light=Vector3.Normalize(new(.3f,.4f,-1));
        var pipeline=new RenderPipelineAsset{PostProcessing=false};
        var frame=new RenderFrame(size,size,Matrix4x4.CreateLookAt(eye,eye+light,Vector3.UnitY),
            Matrix4x4.CreatePerspectiveFieldOfView(.8f,1,.05f,180),eye,light,1,1,true,false,false,null)
            {Pipeline=pipeline};
        byte[] Draw()=>gpu.Render(scene,frame).ToArray();
        var smooth=Draw();
        sky.CloudDetail=1;
        var detailed=Draw();
        Check(!smooth.SequenceEqual(detailed),"Cumulus detail did not change cloud shapes");
        sky.CloudSilverLining=2;
        Check(!detailed.SequenceEqual(Draw()),"Missing backlit cloud edges");
        sky.CloudSilverLining=0;
        Check(detailed.SequenceEqual(Draw()),"Cloud edge lighting remained enabled");

        // A dark wall fills the view below the cloud base. Without ground shadows
        // or fog, changes as the clouds move can only come from light in the air.
        var wall=SceneObjectFactory.Create(scene,"cube");
        wall.Add(new MeshRendererComponent{CastShadows=false});
        wall.Scale=new(140,140,1);
        wall.Tint=new(.06f,.06f,.06f,1);
        frame=frame with {View=Matrix4x4.CreateLookAt(eye,eye-Vector3.UnitZ,Vector3.UnitY)};
        foreach (var path in Enum.GetValues<RenderPath>())
        {
            frame=frame with {Pipeline=pipeline with {Path=path}};
            wall.Position=new(0,3,-50);
            sky.CloudCoverage=.48f;
            sky.CloudSpeed=0;
            var unlit=Draw();
            sky.SunShafts=2;
            var lit=Draw();
            int min=255,max=-255;
            for (int i=1;i<lit.Length;i+=4)
            {
                int gain=lit[i]-unlit[i];
                min=Math.Min(min,gain);
                max=Math.Max(max,gain);
            }
            Check(max>0 && max-min>1,$"{path} missing spatial variation in sun shafts");
            sky.CloudSpeed=13;
            Check(!lit.SequenceEqual(Draw()),$"{path} shafts did not move with the clouds");
            sky.CloudCoverage=0;
            Check(unlit.SequenceEqual(Draw()),$"{path} stale shafts after clearing clouds");
            sky.CloudCoverage=.48f;
            frame=frame with {Pipeline=frame.Pipeline! with {Weather=false}};
            Check(unlit.SequenceEqual(Draw()),$"{path} stale shafts after disabling weather");
            frame=frame with {Pipeline=pipeline with {Path=path}};
            sky.SunShafts=0;
            Check(unlit.SequenceEqual(Draw()),$"{path} stale shafts after disabling scattering");

            // Compare the same material at two distances, independently of cloud cover.
            sky.CloudCoverage=0;
            int AerialChange(float distance)
            {
                wall.Position=new(0,3,-distance);
                var clear=Draw();
                sky.AerialPerspective=2;
                var hazy=Draw();
                sky.AerialPerspective=0;
                int change=0;
                for (int i=0;i<hazy.Length;i++) change+=Math.Abs(hazy[i]-clear[i]);
                return change;
            }
            Check(AerialChange(100)>AerialChange(2),$"{path} aerial perspective did not increase with distance");
        }

        // Shafts keep the sun map bound even with scene shadows off. Local
        // fog must still obey the scene shadow switch when reading the map.
        var mist=new GameObject("Mist"){Position=new(0,3,-6)};
        mist.Add(new LocalFogVolumeComponent{Size=new(12,12,8),LightScattering=1,Noise=0});
        scene.AddObject(mist);
        wall.Enabled=false;
        sky.CloudCoverage=1;
        sky.SunShafts=1;
        frame=frame with {Shadows=false,Pipeline=pipeline with {PostProcessing=true}};
        var noShadow=Draw();
        sky.CloudGroundShadow=1;
        Check(noShadow.SequenceEqual(Draw()),"Cloud shadows remained in fog after disabling scene shadows");
        frame=frame with {Shadows=true};
        var shadow=Draw();
        sky.CloudGroundShadow=0;
        Check(!shadow.SequenceEqual(Draw()),"Cloud shadows missing in local fog");
    }

    public static void Run()
    {
        var pipeline = RenderPipelineAsset.ForPreset(RenderPipelinePreset.HDRP);
        Check(pipeline.Filtering==MaterialFiltering.Anisotropic8 && pipeline.SmoothCutouts &&
            JsonSerializer.Deserialize<RenderPipelineAsset>(JsonSerializer.Serialize(pipeline))==pipeline,
            "High definition quality defaults must survive JSON.");
        Check(new RenderPipelineAsset().Filtering==MaterialFiltering.Trilinear,"Built-in projects keep the legacy filter.");
        foreach(var software in new[]{true,false})
        {
            using var gpu=new Renderer(software);
            if (!software && gpu.IsSoftware) continue;
            var scene=World.Create(true);
            var cube=World.Primitive("立方体");
            cube.Layer=2;
            cube.Tint=new(.21f,.49f,.75f,1);
            cube.MaterialSlots[0]=new MaterialSlot{Metallic=.27f,Roughness=.65f};
            scene.AddObject(cube);
            var aux=new GameObject("Presentation") { Position=new(0,0,1.5f) };
            scene.AddObject(aux);
            var eye=new Vector3(0,0,3);
            var frame=new RenderFrame(128,96,Matrix4x4.CreateLookAt(eye,Vector3.Zero,Vector3.UnitY),
                Matrix4x4.CreatePerspectiveFieldOfView(.9f,4f/3,.05f,60),eye,
                Vector3.Normalize(new(.4f,.7f,.8f)),1,1,true,false,false,null);
            var fog=aux.Add(new LocalFogVolumeComponent{Enabled=false,Size=new(4,4,1),Density=1});
            var sky=aux.Add(new SkyAtmosphereComponent{Enabled=false});
            var flare=aux.Add(new LensFlareComponent{Enabled=false});
            var surface=cube.Add(new LayeredMaterialComponent{Enabled=false,Wetness=.8f});
            var rim=cube.Add(new HighlightComponent{Enabled=false,Intensity=4,RimPower=.3f});
            var capture=aux.Add(new SceneCaptureComponent{Enabled=false,Width=64,Height=64,CullingMask=0});
            var display=cube.Add(new CaptureDisplayComponent{Enabled=false});
            foreach(var path in Enum.GetValues<RenderPath>())
            {
                var view = frame with {Pipeline=pipeline with{Path=path}};
                byte[] Draw()=>gpu.Render(scene,view).ToArray();
                var before=Draw();
                Check(!before.SequenceEqual(gpu.Render(scene,view with {CullingMask=0})), "Layer culling");
                foreach(var component in new Component[]{fog,sky,flare,surface,rim})
                {
                    component.Enabled=true;
                    var changed=Draw();
                    Check(!before.SequenceEqual(changed),$"{path} missing {component.GetType().Name}");
                    component.Enabled=false;
                    Check(before.SequenceEqual(Draw()),$"{path} left state after {component.GetType().Name}");
                }
                foreach(var mode in new[]{SceneViewMode.Roughness, SceneViewMode.Metallic})
                {
                    byte[] data=gpu.Render(scene,view with {ViewMode=mode});
                    int value=data[(48*128+64)*4];
                    int wanted=mode==SceneViewMode.Roughness ? 166 : 69;
                    Check(Math.Abs(value-wanted)<3,$"{path} {mode}: expected {wanted}, got {value}");
                }
                gpu.EnableGpuProfiling = true;
                capture.Enabled=display.Enabled=true;
                var tv=Draw();
                int captureFrame = gpu.FrameNumber;
                Check(gpu.LastCaptureUpdates==1 && gpu.CaptureView("Monitor")!=null && !before.SequenceEqual(tv),
                    "Scene capture did not reach receiver");
                CheckCaptureTarget(gpu,"Monitor",64,64);
                var initial=gpu.CaptureView("Monitor");
                Draw();
                Check(gpu.LastCaptureUpdates==0 && initial==gpu.CaptureView("Monitor"),"Capture ignored update interval");
                if (gpu.TimingFor(captureFrame) is { } timing)
                {
                    Check(timing.Captures >= 0 && timing.Total >= timing.Captures,"Capture GPU interval");
                    Console.WriteLine($"Capture GPU {timing.Captures:F3}ms of {timing.Total:F3}ms on {gpu.DeviceName}");
                }
                gpu.EnableGpuProfiling = false;
                capture.Width=80;
                capture.UpdateInterval=600;
                Draw();
                CheckCaptureTarget(gpu,"Monitor",80,64);
                Check(gpu.LastCaptureUpdates==1 && !ReferenceEquals(initial,gpu.CaptureView("Monitor")),"Stale capture after resize");
                capture.Shadows=true;
                capture.CullingMask=1<<2;
                Draw();
                Check(gpu.LastCaptureUpdates==1,"Capture did not enable its own shadows");
                capture.Shadows=false;
                capture.CullingMask=0;
                Draw();
                Check(gpu.LastCaptureUpdates==1,"Capture kept its previous shadow or layer settings");
                var second=World.Primitive("立方体");
                second.Position=new(4,0,0);
                var other=second.Add(new SceneCaptureComponent{Channel="Other",Width=32,Height=24,CullingMask=0});
                var panel=second.Add(new CaptureDisplayComponent{Channel="Other"});
                scene.AddObject(second);
                Draw();
                CheckCaptureTarget(gpu,"Other",32,24);
                Check(gpu.LastCaptureUpdates==1,"Second channel invalidated the first");
                other.Channel=panel.Channel="Replacement";
                Draw();
                CheckCaptureTarget(gpu,"Replacement",32,24);
                Check(gpu.CaptureView("Other")==null && gpu.LastCaptureUpdates==1,"Capture replacement missed a frame");
                scene.Objects.Remove(second);
                var snapshotA=new RenderSnapshot();
                var snapshotB=new RenderSnapshot();
                snapshotA.Capture(scene);
                snapshotB.Capture(scene);
                gpu.Render(snapshotA.Scene,view);
                gpu.Render(snapshotB.Scene,view);
                Check(gpu.LastCaptureUpdates==0 && gpu.CaptureView("Replacement")==null,"Snapshot invalidated capture history");
                var separate=World.Create(true);
                var separateScreen=World.Primitive("立方体");
                separateScreen.Add(new CaptureDisplayComponent());
                separateScreen.Add(new SceneCaptureComponent{Width=80,Height=64,CullingMask=0,UpdateInterval=600});
                separate.AddObject(separateScreen);
                gpu.Render(separate,view);
                Check(gpu.LastCaptureUpdates==1,"Previous scene leaked its monitor image");
                capture.Width=64;
                capture.UpdateInterval=1;
                capture.CullingMask=1;
                var burst=new SceneParticles();
                burst.Burst(Vector3.Zero);
                foreach (bool hdr in new[]{false,true})
                {
                    var monitorOnly=view with {CullingMask=1<<2,Pipeline=view.Pipeline! with {HdrParticles=hdr}};
                    var background=gpu.Render(scene,monitorOnly).ToArray();
                    var image=gpu.RenderParticles(scene,monitorOnly,burst);
                    Check(gpu.LastSubmittedParticles==0 && !background.SequenceEqual(image),
                        $"{path} missing particles inside capture hdr={hdr}");
                }
                capture.UpdateInterval=3;
                capture.CullingMask=0;
                capture.Enabled=display.Enabled=false;
                Check(before.SequenceEqual(Draw()) && gpu.CaptureView("Monitor")==null,"Capture target retained");
                var slot=cube.MaterialSlots[0];
                surface.Enabled=true;
                surface.Thickness=.5f;
                slot.AlphaMode=MaterialAlphaMode.Blend;
                var glass=Draw();
                surface.Thickness=0;
                Check(!glass.SequenceEqual(Draw()),"Glass lost its background");
                surface.Enabled=false;
                slot.AlphaMode=MaterialAlphaMode.Auto;
                Check(before.SequenceEqual(Draw()),"State after refraction");

                slot.SecondaryUV=Enumerable.Repeat(new Vector2(.125f,.5f),cube.Meshes[0].VertexCount).ToArray();
                slot.UseSecondaryUV=MaterialSlot.SecondaryMaps.Emissive;
                slot.Emission=1;
                slot.EmissionMap=new TextureMap("UV test",4,1,
                    [0,0,255,255, 255,0,0,255, 255,0,0,255, 255,0,0,255]);
                var emissive=view with { ViewMode=SceneViewMode.Emissive };
                int center=(48*128+64)*4;
                var pixels=gpu.Render(scene,emissive);
                Check(pixels[center+2]>240 && pixels[center]<10,$"{path} second UV emission");
                slot.UseSecondaryUV=MaterialSlot.SecondaryMaps.None;
                pixels=gpu.Render(scene,emissive);
                Check(pixels[center]>240 && pixels[center+2]<10,$"{path} first UV emission");
                slot.SecondaryUV=null;
                slot.Emission=-1;
                slot.EmissionMap=null;

                slot.Albedo=new TextureMap("mask",1,1,[255,255,255,128]);
                slot.AlphaMode=MaterialAlphaMode.Mask;
                var smooth=Draw();
                var hard=gpu.Render(scene,view with {Pipeline=view.Pipeline! with {SmoothCutouts=false}});
                Check(smooth.SequenceEqual(hard)==(gpu.Samples==1),$"{path} cutout coverage with {gpu.Samples} samples");
                slot.Albedo=null;
                slot.AlphaMode=MaterialAlphaMode.Auto;
                flare.UseSun=flare.Enabled=true;
                gpu.Render(scene,view with {SunDirection=-Vector3.UnitZ, SunIntensity=0});
                Check(gpu.ActiveLensFlares==0,"Sun flare remains when light is off");
                gpu.Render(scene,view with {SunDirection=-Vector3.UnitZ,
                    Projection=Matrix4x4.CreatePerspectiveFieldOfView(.9f,4f/3,.05f,6)});
                Check(gpu.ActiveLensFlares==1,"Sun flare cut off by near horizon");
                flare.Enabled=flare.UseSun=false;

                var particles=new SceneParticles();
                aux.Layer=3;
                var emitter=aux.Add(new ParticlesComponent{Rate=20,Size=25,Speed=0});
                particles.Step(scene,.1f,aux);
                foreach (bool hdr in new[]{true,false})
                {
                    var effectView=view with {Pipeline=view.Pipeline! with {HdrParticles=hdr}};
                    var lit=gpu.RenderParticles(scene,effectView,particles);
                    Check(gpu.LastSubmittedParticles==2 && !before.SequenceEqual(lit),$"{path} particles hdr={hdr}");
                    var hidden=gpu.RenderParticles(scene,effectView with {CullingMask=1<<2},particles);
                    Check(gpu.LastSubmittedParticles==0 && before.SequenceEqual(hidden),$"{path} particle layer hdr={hdr}");
                }
                aux.Components.Remove(emitter);
                aux.Layer=0;
                Check(before.SequenceEqual(Draw()),"State after particles and emission");
            }
            var snapshot=new RenderSnapshot();
            snapshot.Capture(scene);
            Check(snapshot.Scene.Objects.Last().GetComponent<LocalFogVolumeComponent>() is {Density:1} z && z!=fog,
                "Snapshot should not retain the original component.");
            CheckClouds(gpu);
            CheckSkyScattering(gpu);
            Console.WriteLine($"Scene quality checks passed on {gpu.DeviceName} ({gpu.Samples}x)");
        }
    }
}
