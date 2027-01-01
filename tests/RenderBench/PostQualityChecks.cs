using System.Numerics;
using CuiGuang.Core;
using CuiGuang.Rendering;
using CuiGuang.Runtime;

internal static class PostQualityChecks
{
    static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    public static void Run()
    {
        var temp = Directory.CreateTempSubdirectory("CuiGuang-PostChecks-");
        try
        {
            var root = temp.FullName;
            var assets = temp.CreateSubdirectory("Assets").FullName;
            string path = Path.Combine(assets,"Night.cgvolume");
            var profile = new PostProcessProfile
            {
                Exposure = -2, LutPath = "Assets/Blue.cube", ColorFilter = new(.8f,.9f,1)
            };
            profile.Save(path);
            File.WriteAllText(Path.Combine(assets,"Blue.cube"),"LUT_3D_SIZE 2\n" + string.Concat(Enumerable.Repeat("0 0 1\n",8)));
            Check(PostProcessProfile.Load(path) == profile,"Profile vectors lost on save");
            Check(RuntimeAssets.InspectAssets(root).Any(a=>a.Path=="Assets/Night.cgvolume"),"Missing packaged post profile");

            var scene = World.Create(true);
            var cube = SceneObjectFactory.Create(scene,"cube");
            cube.Tint = new(.62f,.34f,.22f,1);
            var box = new GameObject("Interior") { Position = new(0,0,5) };
            scene.Objects.Add(box);
            var local = new PostProcessVolumeComponent
            {
                IsGlobal = false, Priority = 2, Size = new(2), BlendDistance = 2, ProfilePath = "Assets/Night.cgvolume"
            };
            box.Add(local);
            local.RefreshProfile(root);
            Check(local.Profile == profile && local.ColorLut is { Width:4, Height:2 },"Profile or LUT failed to load");
            Check(local.Influence(box.World,new(0,0,7)) == .5f && local.Influence(box.World,new(0,0,8)) == 0,
                "Incorrect volume boundary");
            var global = new PostProcessVolumeComponent { Priority=1, Bloom=0, AmbientOcclusion=0, Exposure=-1 };
            cube.Add(global);
            string file = Path.Combine(assets,"Interior.cgs");
            SceneFile.Save(scene,file);
            (profile with { Exposure = -3 }).Save(path);
            var loaded = SceneFile.Load(file).Objects.Single(o=>o.Name=="Interior").Get<PostProcessVolumeComponent>()!;
            Check(loaded.Exposure == -3 && loaded.ColorLut != null,"Scene did not re-resolve external look");
            loaded.ProfilePath="../Other.cgvolume";
            try { loaded.RefreshProfile(root); throw new InvalidOperationException("Accepted unsafe asset path"); }
            catch (InvalidDataException) { }
            var snapshot = new RenderSnapshot();
            snapshot.Capture(scene);
            var frozen = snapshot.Scene.Objects.Single(o=>o.Name=="Interior").Get<PostProcessVolumeComponent>();
            Check(frozen?.Exposure == -2 && frozen.ColorLut != null,"Missing profile in snapshot");
            foreach (bool warp in new[] { true, false })
            {
                using var gpu = new Renderer(warp);
                if (!warp && gpu.IsSoftware) continue;
                const int size = 97, center = (size*size/2)*4;
                var eye = new Vector3(0,0,5);
                var frame = new RenderFrame(size,size,Matrix4x4.CreateLookAt(eye,Vector3.Zero,Vector3.UnitY),
                    Matrix4x4.CreatePerspectiveFieldOfView(.67f,1,.1f,100),eye,Vector3.UnitZ,1,0,false,false,false,null);
                local.IsGlobal = false;
                local.ProfilePath="Assets/Night.cgvolume";
                local.RefreshProfile(root);
                global.Exposure = -1;
                global.Bloom = 0;
                byte[] Draw(RenderFrame input) => gpu.Render(scene,input).ToArray();
                var blue = Draw(frame);
                Check(blue[center]>245 && blue[center+2]<5,"LUT not applied to highest-priority volume");
                box.Position = new(0,0,20);
                var dark = Draw(frame);
                Check(dark[center+2]>10 && dark[center]<240,"Outside local should restore global look");
                global.Exposure = 1;
                var light = Draw(frame);
                Check(light[center+2] > dark[center+2],"Exposure blend failed");
                var bypass = frame with {Pipeline=new RenderPipelineAsset { PostProcessing=false }};
                var raw = Draw(bypass);
                box.Position = eye;
                Check(Draw(bypass).SequenceEqual(raw),"Bypass should ignore all volume effects");
                local.LutPath = "";
                local.Exposure = 0;
                local.BloomThreshold = .1f;
                local.Bloom = 0;
                var clear = Draw(frame);
                local.Bloom = 1;
                Check(!Draw(frame).SequenceEqual(clear),"Bloom pyramid failed");
                float scatter = local.BloomScatter;
                local.BloomScatter = 0;
                Check(!Draw(frame).SequenceEqual(clear) && gpu.BloomLevels == 1,"Zero-scatter extraction");
                local.BloomScatter = scatter;
                local.AutoExposure = true;
                local.MinExposure = local.MaxExposure = -3;
                local.Fxaa = true;
                local.Sharpen = .25f;
                local.TemporalAA = true;
                local.Reflections = .8f;
                var metered = Draw(frame);
                Check(metered[center+2] < clear[center+2],"Metering failed to darken the scene");
                var next = Draw(frame with { Time=.016f });
                Check(next[center+2] > 0 && !next.SequenceEqual(metered),"Temporal reprojection failed");
                Check(Draw(frame with { Width=1, Height=1 }).Length==4,"Tiny target failed");
                Check(Draw(bypass).SequenceEqual(raw),"Resizing leaked history into bypass");
                local.Profile = new PostProcessProfile { Bloom=0, AmbientOcclusion=0 };
                var neutral = Draw(frame);
                local.MotionBlur = 1;
                Check(Draw(frame).SequenceEqual(neutral),"Motion blur affected a stationary camera");
                local.FilmGrain = 1;
                var grain = Draw(frame);
                Check(!grain.SequenceEqual(neutral) && Draw(frame).SequenceEqual(grain),
                    "Grain should remain stable when paused");
                local.FilmGrain = 0;
                local.ChromaticAberration = 1;
                Check(!Draw(frame).SequenceEqual(neutral),"Missing edge chromatic aberration");
                local.ChromaticAberration = 0;
                local.ShadowsTint = local.MidtonesTint = local.HighlightsTint = new(.25f,1,1);
                Check(Draw(frame)[center+2] < neutral[center+2]/2,"Tonal tint did not reduce red");
                local.ShadowsTint = local.MidtonesTint = local.HighlightsTint = Vector3.One;
                byte[] stripes = new byte[16*16*4];
                for (int i=0; i<stripes.Length; i+=4)
                {
                    stripes[i] = stripes[i+1] = stripes[i+2] = (byte)(((i/4+i/64)&1)==0 ? 255 : 12);
                    stripes[i+3]=255;
                }
                cube.MaterialSlots[0] = new MaterialSlot { Albedo=new TextureMap("Stripes",16,16,stripes) };
                Draw(frame);
                var shifted = new Vector3(.3f,0,5);
                var pan = frame with
                {
                    CameraPosition=shifted, View=Matrix4x4.CreateLookAt(shifted,shifted-Vector3.UnitZ,Vector3.UnitY),
                    Time=.05f
                };
                var blur = Draw(pan);
                var still = Draw(pan);
                Check(!blur.SequenceEqual(still),"Motion blur failed during a camera pan");
                local.MotionBlur = 0;
                Check(Draw(pan).SequenceEqual(still),"Motion blur was retained after stopping");
                foreach (var mode in new[] { RenderPerformance.Balanced, RenderPerformance.Performance })
                {
                    local.MotionBlur = 1;
                    var pipe = new RenderPipelineAsset { PerformanceMode = mode };
                    Draw(frame with { Pipeline = pipe });
                    var moving = Draw(pan with { Pipeline = pipe });
                    var settled = Draw(pan with { Pipeline = pipe });
                    local.MotionBlur = 0;
                    Check(!moving.SequenceEqual(settled) && settled.SequenceEqual(Draw(pan with { Pipeline = pipe })),
                        $"{mode} motion blur during and after a camera pan");
                }
                cube.MaterialSlots.Remove(0);
                CheckHdrDetail(gpu);
                CheckRigidMotion(gpu,stripes);
                Console.WriteLine($"PASS camera motion blur, film grain, chromatic aberration and tonal ranges, {gpu.DeviceName}");
                Console.WriteLine($"PASS post volumes, LUT, exposure, bloom, AO, FXAA, temporal history, {gpu.DeviceName}");
            }
        }
        finally { temp.Delete(true); }
    }

    static void CheckHdrDetail(Renderer gpu)
    {
        const int size = 96;
        var scene = World.Create(true);
        var cube = SceneObjectFactory.Create(scene,"cube");
        cube.Tint = Vector4.One;
        var texels = new byte[16*16*4];
        for (int i=0;i<texels.Length;i+=4)
        {
            texels[i] = texels[i+1] = texels[i+2] = (byte)((i/4%2)==0 ? 105 : 147);
            texels[i+3] = 255;
        }
        cube.MaterialSlots[0] = new MaterialSlot { Albedo=new TextureMap("Detail",16,16,texels),
            AlphaMode=MaterialAlphaMode.Opaque, Roughness=1, Metallic=0 };
        var look=cube.Add(new PostProcessVolumeComponent { Bloom=0, Vignette=0, AmbientOcclusion=0, FogDensity=0 });
        var eye=new Vector3(0,0,4);
        var frame=new RenderFrame(size,size,Matrix4x4.CreateLookAt(eye,Vector3.Zero,Vector3.UnitY),
            Matrix4x4.CreateOrthographic(1,1,.1f,20),eye,Vector3.UnitZ,1,0,false,false,false,null)
            { Pipeline=new RenderPipelineAsset(RenderPipelinePreset.HDRP) };
        byte[] Draw(float strength)
        {
            look.Sharpen=strength;
            return gpu.Render(scene,frame).ToArray();
        }
        var neutral=Draw(0);
        var detailed=Draw(.45f);
        long Variation(byte[] image)
        {
            long total=0;
            for (int y=8;y<size-8;y++)
            for (int x=8;x<size-8;x++)
            {
                int i=(y*size+x)*4+1;
                total+=Math.Abs(image[i]-image[i+4])+Math.Abs(image[i]-image[i+4*size]);
            }
            return total;
        }
        Check(Variation(detailed)>Variation(neutral),"HDRP sharpening did not restore stripe contrast");
        for (int i=0;i<neutral.Length;i++)
            Check(Math.Abs(detailed[i]-neutral[i]) <= (i%4==3 ? 0 : 10),"HDRP sharpening exceeded its amplitude bound");
        Check(Draw(0).SequenceEqual(neutral),"HDRP sharpening persisted after disabling it");
    }

    static void CheckRigidMotion(Renderer gpu, byte[] stripes)
    {
        foreach (var path in new[] { RenderPath.Forward, RenderPath.Deferred })
        {
            var scene = World.Create(true);
            var cube = SceneObjectFactory.Create(scene,"cube");
            cube.Scale = new(2);
            var texture = new TextureMap("Motion pattern",16,16,stripes);
            cube.MaterialSlots[0] = new MaterialSlot { Albedo=texture, AlphaMode=MaterialAlphaMode.Opaque };
            var look = new PostProcessVolumeComponent
            {
                MotionBlur=1, Bloom=0, AmbientOcclusion=0, FogDensity=0, Vignette=0
            };
            cube.Add(look);
            var eye = new Vector3(0,0,5);
            var frame = new RenderFrame(128,128,Matrix4x4.CreateLookAt(eye,Vector3.Zero,Vector3.UnitY),
                Matrix4x4.CreateOrthographic(4,4,.1f,100),eye,Vector3.UnitZ,1,0,false,false,false,null)
                { Pipeline=new RenderPipelineAsset { Path=path } };
            RenderSnapshot[] buffers = [new(),new()];
            int next=0;
            byte[] Draw()
            {
                var snapshot = buffers[next++%2];
                snapshot.Capture(scene);
                return gpu.Render(snapshot.Scene,frame).ToArray();
            }
            static int Changed(byte[] a, byte[] b)
            {
                int changes=0;
                for (int y=48;y<80;y++)
                    for (int x=48;x<80;x++)
                    {
                        int i=(y*128+x)*4;
                        if (Math.Abs(a[i]-b[i])>3) changes++;
                    }
                return changes;
            }
            Draw();
            Check(gpu.MotionVectorDrawCalls==0,$"{path} new scene inherited object motion");
            cube.Position = new(.25f,0,0);
            var moving = Draw();
            Check(gpu.MotionVectorInstances==1 && gpu.MotionVectorDrawCalls==1,$"{path} lost object identity between snapshots");
            var stopped = Draw();
            Check(Changed(moving,stopped)>64,$"{path} stationary camera lost rigid motion blur");
            Check(gpu.MotionVectorDrawCalls==0,$"{path} velocity pass remained active on still scene");

            var screen = SceneObjectFactory.Create(scene,"cube");
            screen.Position = new(0,0,2);
            screen.Scale = new(3,3,1);
            screen.MaterialSlots[0] = new MaterialSlot { Albedo=texture };
            Draw();
            cube.Position = Vector3.Zero;
            var hidden = Draw();
            Check(Changed(hidden,Draw())==0,$"{path} hidden object blurred its occluder");
            screen.Enabled = false;
            look.MotionBlur = 0;
            look.TemporalAA = true;
            Draw();
            cube.Position = new(.125f,0,0);
            Draw();
            Check(gpu.MotionVectorInstances==1,$"{path} TAA did not request rigid motion");
            frame = frame with { Width=120 };
            cube.Position = Vector3.Zero;
            Draw();
            Check(gpu.MotionVectorDrawCalls==0,$"{path} resize retained object history");
            look.TemporalAA = false;
            cube.Position = new(.25f,0,0);
            Draw();
            Check(gpu.MotionVectorDrawCalls==0,$"{path} disabled effects retained velocity pass");
            Console.WriteLine($"PASS {path} rigid motion, depth rejection, snapshots and reset, {gpu.DeviceName}");
        }
    }
}
