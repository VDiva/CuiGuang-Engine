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
                capture.Enabled=display.Enabled=true;
                var tv=Draw();
                Check(gpu.LastCaptureUpdates==1 && gpu.CaptureView("Monitor")!=null && !before.SequenceEqual(tv),
                    "Scene capture did not reach receiver");
                CheckCaptureTarget(gpu,"Monitor",64,64);
                var initial=gpu.CaptureView("Monitor");
                Draw();
                Check(gpu.LastCaptureUpdates==0 && initial==gpu.CaptureView("Monitor"),"Capture ignored update interval");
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
            Console.WriteLine($"Scene quality checks passed on {gpu.DeviceName} ({gpu.Samples}x)");
        }
    }
}
