using System.Numerics;
using System.Text.Json;
using CuiGuang.Core;
using CuiGuang.Runtime;
using CuiGuang.Rendering;

internal static class ProductionTests
{
    static void Require(bool value,string message)
    {
        if(!value) throw new InvalidOperationException(message);
    }

    public static void Run(string temp)
    {
        Cache(temp);
        var db=ProjectDatabase.Create(Path.Combine(temp,"Production"));
        Bake(db);
        Packages(db,temp);
        Reports(db);
    }

    static void Cache(string temp)
    {
        var previous=GeometryCache.DirectoryPath;
        try
        {
            GeometryCache.DirectoryPath=Path.Combine(temp,"Clusters");
            var source=World.Primitive("立方体").Meshes.Single();
            Mesh Make() => new(source.Vertices.ToArray(),Enumerable.Range(0,170).SelectMany(i=>source.Indices).ToArray(),source.Material);
            long before=GeometryCache.Hits;
            var initial=GeometryCache.LoadOrBuild(Make());
            var copy=GeometryCache.LoadOrBuild(Make());
            Require(GeometryCache.Hits==before+1 && initial.Indices.SequenceEqual(copy.Indices) &&
                initial.Nodes.SequenceEqual(copy.Nodes),"Disk cluster cache missed or changed geometry");
            string path=Directory.EnumerateFiles(GeometryCache.DirectoryPath,"*.cgc").Single();
            var bytes=File.ReadAllBytes(path);
            bytes[^1]^=1;
            File.WriteAllBytes(path,bytes);
            var repaired=GeometryCache.LoadOrBuild(Make());
            Require(GeometryCache.Hits==before+1 && repaired.Indices.SequenceEqual(initial.Indices),"Cache damage was not rebuilt");
            var changed=Make();
            changed.Vertices[0]=changed.Vertices[0] with {Position=new(15,15,15)};
            GeometryCache.LoadOrBuild(changed);
            Require(Directory.GetFiles(GeometryCache.DirectoryPath,"*.cgc").Length==2,"Edited mesh used stale cache");
        }
        finally { GeometryCache.DirectoryPath=previous; }
        Console.WriteLine("PASS  Geometry cache hit / corrupt data / source edit");
    }

    static void Bake(ProjectDatabase db)
    {
        var scene=World.Create();
        var light=World.FindPrimaryLight(scene)!;
        light.Rotation=new(90,0,0);
        var floor=scene.Objects.Last();
        var box=World.Primitive("立方体");
        box.Position=new(0,1,0);
        box.Scale=new(2,1,2);
        scene.AddObject(box);
        var actor=World.Primitive("立方体");
        actor.Position=new(2,1,1);
        actor.Add(new RotateComponent());
        scene.AddObject(actor);
        var draft=scene.Clone();
        var stats=LightBaker.Bake(draft,new(BakeQuality.Preview));
        Require(stats.Receivers==2 && stats.Probes==4 && floor.Get<BakedSurfaceComponent>()==null,"Bake staging");
        LightBaker.Apply(scene,draft);
        var data=floor.Get<BakedSurfaceComponent>()!.Lightmap!;
        Require(Enumerable.Range(0,data.Width*data.Height).Any(i=>data.Bgra[4*i+3]==0) &&
            actor.Get<BakedSurfaceComponent>()==null,"Baked static shadow or dynamic filtering");
        try { LightBaker.Bake(scene,null,new CancellationToken(true)); throw new Exception("Cancellation ignored"); }
        catch(OperationCanceledException) { }
        Require(ReferenceEquals(data,floor.Get<BakedSurfaceComponent>()?.Lightmap),"Canceled bake modified data");
        string file=Path.Combine(db.Folder("Scenes"),"Main.cgs");
        SceneFile.Save(scene,file);
        var saved=SceneFile.Load(file);
        var snapshot=new RenderSnapshot();
        snapshot.Capture(saved);
        Require(snapshot.Scene.Objects[2].Get<BakedSurfaceComponent>()?.Lightmap?.Bgra.SequenceEqual(data.Bgra)==true &&
            World.FindPrimaryLight(snapshot.Scene)?.Get<BakedProbesComponent>()?.Probes.Length==4,"Baked scene round trip");
        if(OperatingSystem.IsWindows())
        {
            var eye=new Vector3(0,4,7);
            using var gpu=new Renderer(forceSoftware:true);
            var reference=saved.Clone();
            LightBaker.Clear(reference);
            foreach(var path in new[]{RenderPath.Forward,RenderPath.Deferred})
            {
                var frame=new RenderFrame(192,128,Matrix4x4.CreateLookAt(eye,Vector3.Zero,Vector3.UnitY),
                    Matrix4x4.CreatePerspectiveFieldOfView(.8f,1.5f,.1f,80),eye,World.Sun(light),1,0,false,false,false,null)
                    { Pipeline=new RenderPipelineAsset { Path=path } };
                var original=gpu.Render(reference,frame).ToArray();
                var result=gpu.Render(saved,frame).ToArray();
                Require(!result.SequenceEqual(original),"Lighting had no visible effect: "+path);
                Require(gpu.Render(reference,frame).SequenceEqual(original),"Baked resources leaked: "+path);
            }
        }
        Console.WriteLine("PASS  Light atlas / shadows / probes / cancellation / save / GPU forward and deferred");
    }

    static void Packages(ProjectDatabase db,string temp)
    {
        var manager=new ProjectPackages(db.Root);
        string Make(string id,string version,Dictionary<string,string>? deps=null)
        {
            string path=Path.Combine(temp,id+"-"+version);
            Directory.CreateDirectory(Path.Combine(path,"Editor","Template","Assets"));
            File.WriteAllText(Path.Combine(path,"Editor","Template","Assets","Manual.txt"),"sample");
            File.WriteAllText(Path.Combine(path,"Runtime.cs"),"// runtime");
            File.WriteAllText(Path.Combine(path,ProjectPackages.ManifestName),JsonSerializer.Serialize(
                new PackageManifest(id,id,version,deps,Templates:new() {["New"]="Template"})));
            return path;
        }
        static void Deny(Action edit)
        {
            try{ edit(); } catch(InvalidDataException){ return; }
            throw new Exception("Package dependency check failed");
        }
        var dep=Make("test.extra","1.0",new(){["test.base"]="1.1"});
        Deny(()=>manager.Install(dep));
        manager.Install(Make("test.base","1.0"));
        Deny(()=>manager.Install(dep));
        manager.Install(Make("test.base","1.1"));
        manager.Install(dep);
        Require(RuntimeAssets.GameScripts(db.Root).Length==2 && ReleaseReview.Inventory(db.Root).All(f=>!f.Path.Contains("/Editor/")),"Plugin files not isolated");
        Deny(()=>manager.SetEnabled("test.base",false));
        Deny(()=>manager.Uninstall("test.base"));
        manager.SetEnabled("test.extra",false);
        Require(RuntimeAssets.GameScripts(db.Root).Length==1,"Disabled plugin still active");
        manager.SetEnabled("test.extra",true);
        string project=manager.CreateProject("test.base","New",Path.Combine(temp,"Starter"));
        Require(File.ReadAllText(Path.Combine(ProjectDatabase.Open(project).AssetRoot,"Manual.txt"))=="sample","Template not restored");
        manager.Uninstall("test.extra");
        manager.Uninstall("test.base");
        Require(manager.List().Length==0 && !RuntimeAssets.GameScripts(db.Root).Any(),"Uninstalled plugin still active");
        Console.WriteLine("PASS  Package version, dependency checks, activation, template and uninstall");
    }

    static void Reports(ProjectDatabase db)
    {
        string text=Path.Combine(db.AssetRoot,"Optional.txt");
        File.WriteAllText(text,"abc");
        db.Refresh();
        var scene=SceneFile.Load(Path.Combine(db.Folder("Scenes"),"Main.cgs"));
        var before=ReleaseReview.Scan(scene,db.Root,"Web");
        Require(!before.Diagnostics.Any(d=>d.StartsWith("Assets/Scenes/Main.cgs /",StringComparison.OrdinalIgnoreCase)),
            "Duplicate diagnostics for the startup scene");
        Require(before.Unreferenced.Contains("Assets/Optional.txt") && before.Diagnostics.Any(d=>d.Contains("探针")),"Release inventory and platform check");
        ReleaseReview.RecordBuild(db.Root,"Web",before.Files);
        File.WriteAllText(text,"abcdef");
        var after=ReleaseReview.Scan(scene,db.Root,"Web");
        Require(after.Previous!=null && after.Total==before.Total+3 && after.Report().Contains("+3 B"),"Incremental size report");
        Require(ReleaseReview.Scan(scene,db.Root,"Windows").Previous==null,"Platform baselines mixed");
        File.WriteAllText(Path.Combine(db.AssetRoot,"Copy.txt"),"abcdef");
        File.WriteAllText(Path.Combine(db.AssetRoot,"Other.txt"),"abcdeg");
        var duplicate=ReleaseReview.Scan(scene,db.Root,"Windows");
        Require(duplicate.Duplicates.Any(g=>g.Paths.Contains("Assets/Optional.txt") &&
            g.Paths.Contains("Assets/Copy.txt") && !g.Paths.Contains("Assets/Other.txt") && g.ExtraBytes>=6) &&
            duplicate.Report().Contains("重复内容"),"Content duplicates must not be inferred from size alone");
        Console.WriteLine("PASS  Export inventory, platform diagnostics and previous build comparison");
    }
}
