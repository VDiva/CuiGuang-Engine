using System.Numerics;
using CuiGuang.Core;
using CuiGuang.Rendering;
using CuiGuang.Runtime;

internal static class LightQualityChecks
{
    static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    public static void AdaptiveShadows()
    {
        using var gpu=new Renderer(forceSoftware:true);
        var scene=World.Create(true);
        var receiver=World.Primitive("立方体");
        receiver.Scale=new(4,4,.5f);
        receiver.Tint=Vector4.One;
        scene.AddObject(receiver);
        var blocker=World.Primitive("立方体");
        blocker.Position=new(.625f,0,1.125f);
        blocker.Scale=new(.4f,.85f,.25f);
        scene.AddObject(blocker);
        var lamp=new GameObject("Adaptive"){Position=new(1.25f,0,2)};
        lamp.Add(new PointLightComponent{Range=3,Intensity=50,CastShadows=true});
        scene.AddObject(lamp);
        var eye=new Vector3(0,0,8);
        var asset=new RenderPipelineAsset{PostProcessing=false,AdaptiveLocalShadows=true};
        const int n=161;
        int Sample(float side,bool adaptive=true)
        {
            var view=new RenderFrame(n,n,Matrix4x4.CreateLookAt(eye,Vector3.Zero,Vector3.UnitY),
                Matrix4x4.CreateOrthographic(side,side,.1f,100),eye,Vector3.UnitY,0,0,true,false,false,null)
                {Pipeline=asset with {AdaptiveLocalShadows=adaptive}};
            return gpu.Render(scene,view)[(n*n/2)*4+2];
        }
        Check(System.Text.Json.JsonSerializer.Deserialize<RenderPipelineAsset>(
            System.Text.Json.JsonSerializer.Serialize(asset))!.AdaptiveLocalShadows,"Adaptive shadow serialization");
        int full=Sample(40,false);
        int reduced=Sample(40);
        Check(gpu.ReducedLocalShadowLights==1 && gpu.ReducedLocalShadowFaces==6 &&
            gpu.ReducedLocalShadowUpdates==6 && Math.Abs(reduced-full)<=3,"Point cube downgrade lost shadow");
        Sample(22);
        Check(gpu.ReducedLocalShadowFaces==6 && gpu.LocalShadowUpdates==0,"Low shadow hysteresis");
        Sample(16);
        Check(gpu.ReducedLocalShadowFaces==0 && gpu.LocalShadowProjectionUpdates==6,"Cube did not switch to 512");
        Sample(22);
        Check(gpu.ReducedLocalShadowFaces==0 && gpu.LocalShadowUpdates==0,"High shadow hysteresis");
        Sample(40);
        blocker.Enabled=false;
        Check(Sample(40)>reduced+8,"Reduced shadow did not cover the receiver");
        blocker.Enabled=true;
        lamp.Components.Clear();
        lamp.Add(new SpotLightComponent{OuterAngle=130,InnerAngle=100,Range=3,Intensity=50,CastShadows=true});
        int spot=Sample(40);
        Check(gpu.ReducedLocalShadowFaces==1 && Math.Abs(spot-Sample(40,false))<=3 &&
            gpu.ReducedLocalShadowFaces==0 && gpu.LocalShadowUpdates==1,"Spot shadow or switch-off mismatch");
        Console.WriteLine($"PASS {gpu.DeviceName} 512/256 shadow cube, spot, hysteresis, cache reuse, centre {full}/{reduced}");
    }

    public static void Run()
    {
        Check(Photometry.Tint(0)==Vector3.One && Photometry.Tint(2200).X>Photometry.Tint(2200).Z &&
            Photometry.Tint(9000).X<Photometry.Tint(9000).Z,"Colour temperature response");
        var point=new PointLightComponent{IntensityUnit=LightIntensityUnit.Lumen,Intensity=400};
        Check(Math.Abs(Photometry.Candela(point)-100/MathF.PI)<.0001f,"Lumen conversion");
        const string ies="IESNA:LM-63-2002\nTILT=NONE\n1 100 1 4 1 1 2 0 0 0\n1 1 6\n0 15 90 180\n0\n0 0 100 100";
        var distribution=IesDistribution.Parse(ies);
        Check(distribution.Gain(1)==0 && distribution.Gain(-1)>.99f,"IES lookup");
        try { IesDistribution.Parse(ies[..^5]); throw new Exception("Truncated IES accepted"); }
        catch(InvalidDataException) { }
        var scene = World.Create(true);
        var sun = World.FindPrimaryLight(scene)!;
        var env = sun.Get<EnvironmentComponent>() ?? new EnvironmentComponent();
        if (!sun.Components.Contains(env)) sun.Add(env);
        var cube = World.Primitive("立方体");
        cube.Tint = Vector4.One;
        cube.Roughness = .35f;
        cube.Metallic = .98f;
        scene.AddObject(cube);
        var probes = new GameObject("Probes") { Position = new(0,0,1.5f) };
        var probe = new ReflectionProbeComponent { Size = new(8), BlendDistance = .5f };
        var volume = new LightProbeVolumeComponent { Grid=2, Size=new(6),VisibilityBias=.1f };
        probes.Add(probe);
        probes.Add(volume);
        scene.AddObject(probes);
        var draft = scene.Clone();
        draft.Objects.Last().Add(new PointLightComponent{BakeMode=LightBakeMode.Movable,IesPath="Assets/missing.ies"});
        var stats = LightBaker.Bake(draft,new(BakeQuality.Preview,ProbeGrid:0));
        Check(stats.Probes==9 && volume.Capture==null, "Baking should stage one reflection and eight SH samples.");
        Check(draft.Objects.Last().Get<LightProbeVolumeComponent>()?.Capture?.Clearance?.Length==16,
            "No signed probe visibility data");
        LightBaker.Apply(scene,draft);
        var incremental=new BakeSettings(BakeQuality.Preview,ProbeGrid:0){Incremental=true};
        var repeated=LightBaker.Bake(draft,incremental);
        Check(repeated.ReusedReceivers==stats.Receivers && repeated.ReusedProbes==stats.Probes,
            "Identical bake did not reuse all transport");
        var prior=cube.Tint;
        cube.Tint=new(.5f,.6f,.7f,1);
        bool invalid=false;
        try { LightBaker.Apply(scene,draft); }
        catch (InvalidOperationException) { invalid=true; }
        Check(invalid,"Stale transport was applied over changed material");
        cube.Tint=prior;
        var far=World.Primitive("立方体");
        far.Position=new(80,0,0);
        draft.AddObject(far);
        var localLamp=new GameObject("Local change"){Position=new(0,0,2)};
        var localSource=new PointLightComponent{Range=4};
        localLamp.Add(localSource);
        draft.AddObject(localLamp);
        LightBaker.Bake(draft,incremental);
        localSource.Intensity*=.5f;
        var partial=LightBaker.Bake(draft,incremental);
        Check(partial.ReusedReceivers==1 && partial.ReusedProbes==0,"Local light edits must retain distant charts only");
        var cached=far.Get<BakedSurfaceComponent>()!.Lightmap!;
        LightBaker.Bake(draft,incremental with { Incremental=false });
        Check(cached.Bgra.SequenceEqual(far.Get<BakedSurfaceComponent>()!.Lightmap!.Bgra),
            "Reused chart disagreed with the full bake");
        Console.WriteLine("PASS  transport fingerprint, stale result rejection and local chart reuse");
        Check(probe.Capture?.Reflection is { Valid:true, Radiance:true } &&
            volume.Capture?.Samples is { Length:8 } s && s[0].Average != s[7].Average,
            "Probe positions did not produce distinct HDR lighting.");
        var snapshot = new RenderSnapshot();
        snapshot.Capture(scene);
        Check(snapshot.Scene.Objects.Last().Get<LightProbeVolumeComponent>()?.Capture?.Samples.Length==8,
            "Render snapshot lost the light volume.");
        var folder = Directory.CreateTempSubdirectory("cg-probes-");
        try
        {
            string path = Path.Combine(folder.FullName,"Lights.cgs");
            SceneFile.Save(scene,path);
            var saved = SceneFile.Load(path).Objects.Last();
            Check(saved.Get<ReflectionProbeComponent>()?.Capture?.Reflection.Valid==true &&
                saved.Get<LightProbeVolumeComponent>()?.Capture?.Samples.Length==8,"Saved scene lost local lighting.");
        }
        finally { folder.Delete(true); }
        var root = Directory.CreateTempSubdirectory("cg-light-assets-");
        try
        {
            string assets=root.CreateSubdirectory("Assets").FullName;
            File.WriteAllText(Path.Combine(assets,"side.ies"),ies);
            byte[] header="#?RADIANCE\nFORMAT=32-bit_rle_rgbe\n\n-Y 1 +X 1\n"u8.ToArray();
            File.WriteAllBytes(Path.Combine(assets,"red.hdr"), [.. header,128,0,0,129]);
            File.WriteAllBytes(Path.Combine(assets,"blue.hdr"), [.. header,0,0,128,129]);
            CheckLighting(scene,cube,probe,volume,env,root.FullName);
        }
        finally { root.Delete(true); }
        LightBaker.Clear(scene);
        Check(probe.Capture==null && volume.Capture==null,"Clear left a stale local capture.");
    }

    static void CheckLighting(Scene scene, GameObject cube, ReflectionProbeComponent probe,
        LightProbeVolumeComponent volume, EnvironmentComponent env, string root)
    {
        cube.Components.RemoveAll(c=>c is BakedSurfaceComponent);
        TextureMap red = new("Red",1,1,[0,0,255,255]), blue = new("Blue",1,1,[255,0,0,255]);
        var lamp = new GameObject("Lamp") { Position = new(0,0,2) };
        scene.AddObject(lamp);
        using var gpu = new Renderer(forceSoftware:true);
        const int size=96, center=4*((size/2)*size+size/2);
        Vector3 eye = new(0,0,4);
        foreach (var path in new[] { RenderPath.Forward, RenderPath.Deferred })
        {
            var frame = new RenderFrame(size,size,Matrix4x4.CreateLookAt(eye,Vector3.Zero,Vector3.UnitY),
                Matrix4x4.CreatePerspectiveFieldOfView(.67f,1,.1f,100),eye,Vector3.UnitY,0,0,true,false,false,null)
                { Pipeline = new RenderPipelineAsset(RenderPipelinePreset.HDRP) { Path=path,PostProcessing=false }, AssetRoot=root };
            Vector3 Sample()
            {
                var image=gpu.Render(scene,frame);
                return new(image[center+2], image[center+1], image[center]);
            }
            lamp.Components.Clear();
            cube.Metallic=.98f;
            probe.Enabled=false;
            volume.Enabled=false;
            env.Panorama=red;
            var sky=Sample();
            Check(sky.X>sky.Z+30,"Missing red prefiltered environment: "+sky);
            probe.Enabled=true;
            probe.PanoramaPath="Assets/blue.hdr";
            var local=Sample();
            Check(local.Z>local.X+30,"Missing blue reflection: "+local);
            probe.Strength=.5f;
            var mixed=Sample();
            Check(mixed.X>local.X && mixed.X<sky.X && mixed.Z>sky.Z && mixed.Z<local.Z,"Reflection blend");
            probe.Strength=1;
            probe.Enabled=false;
            Check(Sample()==sky,"Probe leaked between views.");
            cube.Metallic=0;
            volume.Enabled=true;
            var ambient=Sample();
            Check(ambient.Z>sky.Z+15,"SH lighting did not reach the receiver: "+ambient);
            volume.Enabled=false;
            env.Panorama=null;
            var dark = Sample();
            var rect = new RectLightComponent { Color=Vector3.UnitY, CastShadows=true, Intensity=12 };
            lamp.Add(rect);
            Check(Sample().Y>dark.Y+20 && gpu.LocalShadowFaces==1,"Rectangular emitter or its shadow is missing.");
            Sample();
            Check(gpu.LocalShadowCacheHits==1,"Unchanged local shadow missed cache");
            lamp.Position=new(0,0,2.1f);
            Sample();
            Check(gpu.LocalShadowProjectionUpdates==1,"Lamp motion did not invalidate the projection");
            lamp.Position=new(0,0,2);
            Sample();
            cube.Position=new(.015f,0,0);
            Sample();
            Check(gpu.LocalShadowCasterUpdates==1,"Receiver motion did not invalidate its local shadow");
            cube.Position=default;
            rect.Width=15;
            var wide=Sample();
            rect.Width=2;
            Check(Sample().Y>wide.Y,"Width did not change area illumination.");
            lamp.Components.Clear();
            var spot = new SpotLightComponent { CookiePath="Assets/red.hdr", Color=Vector3.One };
            lamp.Add(spot);
            var warm=Sample();
            spot.CookiePath="";
            spot.Cookie=blue;
            var cool=Sample();
            Check(warm.X>cool.X+20 && cool.Z>warm.Z+20,"Spot projection did not switch textures.");
            spot.Cookie=null;
            var clear=Sample();
            var receiver=cube.Get<MeshRendererComponent>() ?? new MeshRendererComponent();
            if (!cube.Components.Contains(receiver)) cube.Add(receiver);
            receiver.LightingChannels=4;
            Check(Sample()==dark,"Local light escaped its channel");
            spot.LightingChannels=6;
            Check(Sample()==clear,"Matching light channel was not restored");
            receiver.LightingChannels=0;
            Check(Sample()==dark,"Zero receiver mask admitted local light");
            receiver.LightingChannels=spot.LightingChannels=1;
            spot.AffectTranslucent=false;
            Check(Sample()==clear,"Disabling translucent lighting affected a solid surface");
            cube.Tint=new(1,1,1,.8f);
            var translucentOff=Sample();
            spot.AffectTranslucent=true;
            Check(Sample().X>translucentOff.X+10,"Transparent receiver ignored the light switch");
            cube.Tint=Vector4.One;
            spot.Cookie=new("Split",2,2,[0,0,255,255,255,0,0,255,0,0,255,255,255,0,0,255]);
            spot.CookieRotationSpeed=180;
            var still=gpu.Render(scene,frame).ToArray();
            Check(!still.SequenceEqual(gpu.Render(scene,frame with { Time=1 })),"Cookie did not rotate");
            spot.Cookie=null;
            var finish=new LayeredMaterialComponent { ClearCoat=1, CoatRoughness=.25f, CoatMaskTexture=red };
            cube.Add(finish);
            var intact=Sample();
            finish.CoatMaskTexture=blue;
            var worn=Sample();
            finish.CoatMaskTexture=red;
            finish.CoatNormalTexture=new("Bent",1,1,[180,128,245,255]);
            Check(intact.X>worn.X && Sample().X<intact.X,"Coat coverage or independent normal missing");
            cube.Components.Remove(finish);
            Console.WriteLine($"PASS  {path} light channels, translucency, rotating cookies and dual normals");
            spot.IesPath="Assets/side.ies";
            Vector3 filtered=Sample();
            Check(gpu.ActiveIesProfiles==1 && clear.X>filtered.X+15,"IES did not reject the nadir");
            spot.IesPath=""; spot.TemperatureKelvin=2500;
            var amber=Sample();
            Check(amber.X>amber.Z+15,"Temperature did not reach the GPU");
            lamp.Components.Clear();
            var door=new RectLightComponent{Color=Vector3.One,Intensity=25,Width=.25f,Height=.25f};
            lamp.Add(door);
            lamp.Position=new(.95f,0,2);
            var open=Sample();
            door.BarnDoorAngle=2;door.BarnDoorLength=2;
            Check(open.X>Sample().X+15,"Closing barn doors failed to block off-axis light");
            lamp.Position=new(0,0,2);
            lamp.Components.Clear();
            for(int i=0;i<12;i++) lamp.Add(new SpotLightComponent{Intensity=.35f,Range=2.5f,OuterAngle=20,InnerAngle=17});
            gpu.TightLightTiles=false;
            var baseline=gpu.Render(scene,frame).ToArray();
            float before=gpu.AverageTileLights;
            gpu.TightLightTiles=true;
            var tight=gpu.Render(scene,frame);
            Check(tight.SequenceEqual(baseline) && gpu.AverageTileLights<before,"Cone bounds changed pixels or saved no work");
            var oldBox=probe.Capture;
            var oldVolume=volume.Capture;
            probe.PanoramaPath="";
            volume.Enabled=probe.Enabled=true;
            volume.DynamicRaysPerFrame=probe.DynamicRaysPerFrame=128;
            gpu.DynamicProbeRayBudget=64;
            int updates=0;
            for (int i=0;i<20;i++)
            {
                Sample();
                Check(gpu.DynamicProbeRays is >0 and <=64 &&
                    gpu.DynamicProbeShadowRays<=gpu.DynamicProbeRays,"Probe ray budget exceeded");
                updates+=gpu.DynamicProbeUpdates;
            }
            Check(updates>=2 && ReferenceEquals(oldVolume,volume.Capture) && ReferenceEquals(oldBox,probe.Capture),
                "Dynamic probe sweeps failed or replaced authored data");
            volume.DynamicRaysPerFrame=probe.DynamicRaysPerFrame=0;
            volume.Enabled=probe.Enabled=false;
            Console.WriteLine($"PASS  {path} shadow invalidation and {updates} budgeted probe updates");
            Console.WriteLine($"PASS  {path} temperature, IES, barn doors. Average tile lights {before:F2} -> {gpu.AverageTileLights:F2}.");
            Console.WriteLine($"PASS  {path} GGX sky / local probes / volume SH / rectangle and cookie");
        }
    }
}
