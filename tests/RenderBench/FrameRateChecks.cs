using System.Numerics;
using System.Text.Json;
using CuiGuang.Core;
using CuiGuang.Rendering;

internal static class FrameRateChecks
{
    static void Check(bool condition,string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static void Run()
    {
        var old = JsonSerializer.Deserialize<RenderPipelineAsset>("{}")!;
        Check(old.RenderScale==1 && old.PerformanceMode==RenderPerformance.Quality,"old project defaults");
        var performance = new RenderPipelineAsset(RenderPipelinePreset.HDRP)
            { PerformanceMode=RenderPerformance.Performance, RenderScale=.75f };
        Check(JsonSerializer.Deserialize<RenderPipelineAsset>(JsonSerializer.Serialize(performance))==performance,
            "quality settings roundtrip");
        var high60 = new RenderPipelineAsset(RenderPipelinePreset.HDRP) { PerformanceMode=RenderPerformance.High60 };
        var project = Directory.CreateTempSubdirectory("CuiGuang-FrameModes-");
        try
        {
            new ProjectSettings { RenderPipeline=high60 }.Save(project.FullName);
            var loaded = ProjectSettings.Load(project.FullName).RenderPipeline;
            Check(loaded==high60 && loaded.RenderScale==1, "High60 project settings roundtrip");
        }
        finally { project.Delete(true); }
        foreach (float scale in new[] { float.NaN, .1f, 2 })
        {
            try { (performance with { RenderScale=scale }).Validate(); throw new Exception("Invalid scale accepted"); }
            catch (InvalidDataException) {}
        }
        foreach (bool software in new[] {true,false})
        {
            using var gpu = new Renderer(software);
            if (!software && gpu.IsSoftware) continue;
            var scene = World.Create(true);
            var cube = SceneObjectFactory.Create(scene,"cube");
            cube.Tint = new(.95f,.07f,.08f,1);
            cube.Scale = new(1.5f);
            var cam = World.FindMainCamera(scene)!;
            var eye = new Vector3(0,0,4);
            const int w=157,h=101;
            var view = new RenderFrame(w,h,Matrix4x4.CreateLookAt(eye,Vector3.Zero,Vector3.UnitY),
                Matrix4x4.CreatePerspectiveFieldOfView(.8f,(float)w/h,.1f,50),eye,
                Vector3.UnitZ,1,1,false,false,false,null);
            byte[] Draw(RenderPipelineAsset pipe) => gpu.Render(scene,view with { Pipeline=pipe }).ToArray();
            foreach (var path in new[] {RenderPath.Forward,RenderPath.Deferred})
            {
                var full = new RenderPipelineAsset(RenderPipelinePreset.HDRP) { Path=path };
                var balanced = full with { PerformanceMode=RenderPerformance.Balanced };
                var fast = performance with { Path=path };
                var initial=Draw(full);
                Check(gpu.BloomLevels==5, "quality bloom levels");
                Check(gpu.OcclusionWidth==w && gpu.OcclusionHeight==h, "full-resolution quality occlusion");
                Check(gpu.Samples==gpu.MaxSamples && gpu.InternalWidth==w,"full size");
                var native = Draw(high60 with { Path=path });
                Check(gpu.InternalWidth==w && gpu.InternalHeight==h && gpu.Samples==1 && native.Length==w*h*4,
                    $"{path} High60 must retain native dimensions at 1x");
                Check(initial.SequenceEqual(Draw(full)) && gpu.Samples==gpu.MaxSamples,
                    $"{path} Quality did not restore its original image and MSAA after High60");
                var bytes = gpu.GetResourceStats().TargetBytes;
                var medium=Draw(balanced);
                Check(gpu.BloomLevels==4, "balanced bloom levels");
                Check(gpu.OcclusionWidth==79 && gpu.OcclusionHeight==51, "rounded half-resolution balanced occlusion");
                Check(gpu.Samples==1 && gpu.InternalHeight==h && gpu.PassNames.Contains("WaterReflection"),"balanced path");
                if(gpu.MaxSamples==4) Check(gpu.GetResourceStats().TargetBytes < bytes,"MSAA textures retained");
                Draw(fast with { RenderScale=1 });
                Check(gpu.BloomLevels==3 && medium.SequenceEqual(Draw(balanced)) && gpu.BloomLevels==4,
                    "bloom level switch without resizing");
                var scaled=Draw(fast);
                Check(gpu.OcclusionWidth==59 && gpu.OcclusionHeight==38, "scaled half-resolution performance occlusion");
                int at = (h/2*w+w/2)*4;
                Check(gpu.InternalWidth==118 && gpu.InternalHeight==76 && scaled.Length==w*h*4 &&
                    scaled[at+2]>scaled[at+1]+40 && scaled[at+3]==255 && !gpu.PassNames.Contains("WaterReflection"),
                    "scaled frame dimensions or color");
                Check(!scaled.SequenceEqual(medium),"resolution switch ignored");
                var fx = new SceneParticles();
                fx.Burst(new(0,0,1));
                foreach (bool hdr in new[]{false,true})
                {
                    var image = gpu.RenderParticles(scene,view with { Pipeline=fast with { HdrParticles=hdr } },fx);
                    Check(image.Length==w*h*4 && !image.SequenceEqual(scaled),"scaled particles missing");
                }
                var offline = gpu.RenderStill(scene,view with { Pipeline=fast },4);
                Check(offline.SequenceEqual(gpu.RenderStill(scene,view with { Pipeline=full },4)),"still used performance overrides");
                var alpha=gpu.Render(scene,view with { Pipeline=fast, TransparentBackground=true });
                Check(gpu.InternalWidth==w && alpha[3]==0 && alpha[at+3]==255,"alpha export size");
                var pixelCam=cam.Add(new PixelPerfectCameraComponent());
                Draw(fast);
                Check(gpu.InternalWidth==w,"pixel camera was scaled");
                pixelCam.Enabled=false;
                var queued = view with { Pipeline=fast };
                Check(gpu.TrySubmit(scene,queued),"scaled queue failed");
                int stride=w*4+16;
                byte[] destination=new byte[h*stride];
                var timer=System.Diagnostics.Stopwatch.StartNew();
                while(!gpu.TryReadLatest(destination,stride,out _))
                {
                    Check(timer.ElapsedMilliseconds<10000,"scaled read timeout");
                    Thread.Sleep(1);
                }
                for(int y=0;y<h;y++)
                    Check(destination.AsSpan(y*stride,w*4).SequenceEqual(scaled.AsSpan(y*w*4,w*4)),"readback pitch or output mismatch");
                Array.Clear(destination);
                gpu.RenderInto(scene,queued,destination,stride);
                for(int y=0;y<h;y++)
                    Check(destination.AsSpan(y*stride,w*4).SequenceEqual(scaled.AsSpan(y*w*4,w*4)),"direct scaled capture resolution");
                // A one-pixel resize can map to the same internal size.
                Check(gpu.Render(scene,queued with { Width=w+1 }).Length==(w+1)*h*4,"stale display size");
                Check(initial.SequenceEqual(Draw(full)) && gpu.Samples==gpu.MaxSamples,"restoring quality");
            }
            Console.WriteLine($"PASS frame modes, spatial upscale, HUD dimensions, particles, MSAA restoration, {gpu.DeviceName}");
        }
    }
}
