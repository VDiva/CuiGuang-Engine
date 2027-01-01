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

    public static void Run()
    {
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
        var volume = new LightProbeVolumeComponent { Grid=2, Size=new(6) };
        probes.Add(probe);
        probes.Add(volume);
        scene.AddObject(probes);
        var draft = scene.Clone();
        var stats = LightBaker.Bake(draft,new(BakeQuality.Preview,ProbeGrid:0));
        Check(stats.Probes==9 && volume.Capture==null, "Baking should stage one reflection and eight SH samples.");
        LightBaker.Apply(scene,draft);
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
            Console.WriteLine($"PASS  {path} GGX sky / local probes / volume SH / rectangle and cookie");
        }
    }
}
