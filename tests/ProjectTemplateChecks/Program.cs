using System.Diagnostics;
using System.Numerics;
using System.Text;
using System.Text.Json;
using CuiGuang.Core;
using CuiGuang.Rendering;
using CuiGuang.StudioBridge;

static void Check(bool valid,string test)
{
    if (!valid) throw new InvalidDataException(test);
    Console.WriteLine("PASS "+test);
}

// Run the same command that the Hub uses. No viewport is required.
static string Create(bool expected,params string[] args)
{
    var host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ??
        (Path.GetFileNameWithoutExtension(Environment.ProcessPath)=="dotnet" ? Environment.ProcessPath! : "dotnet");
    var start = new ProcessStartInfo(host) {
        RedirectStandardOutput=true, StandardOutputEncoding=Encoding.UTF8, UseShellExecute=false, CreateNoWindow=true };
    start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory,"CuiGuang.StudioBridge.dll"));
    start.ArgumentList.Add("--create-project");
    foreach(var arg in args) start.ArgumentList.Add(arg);
    using var proc=Process.Start(start)!;
    var text=proc.StandardOutput.ReadToEndAsync();
    if(!proc.WaitForExit(30000)) { proc.Kill(); throw new TimeoutException("Project creation timed out."); }
    string line=text.Result.Trim();
    using var message=JsonDocument.Parse(line);
    if (line.Contains('\n') || proc.ExitCode!=(expected?0:1) ||
        message.RootElement.GetProperty("ok").GetBoolean()!=expected)
        throw new InvalidDataException(line);
    string result=message.RootElement.GetProperty(expected?"path":"message").GetString()!;
    if(string.IsNullOrWhiteSpace(result)) throw new InvalidDataException("Missing project result");
    return result;
}

var temp=Directory.CreateTempSubdirectory("CG-Hub-");
try
{
    UpgradeChecks.Run(temp.CreateSubdirectory("Upgrade").FullName);
    var flat=Path.Combine(temp.FullName,"我的项目 2D");
    var spatial=temp.CreateSubdirectory("Stage").FullName;
    string manifest=Create(true,flat,"2d");
    Check(manifest==Path.Combine(flat,"我的项目 2D.cgproject"),"single-line UTF-8 CLI result and Unicode project path");
    var db=ProjectDatabase.Open(manifest);
    var main=db.LastScene()!;
    var scene=SceneFile.Load(main.Path);
    var camera=World.FindMainCamera(scene)!;
    var view=new FlyCamera();
    view.Match(camera);
    Check(db.Template=="2d" && main.Path==Path.Combine(flat,"Assets","Scenes","Main.cgs") && scene.Name=="Main" &&
        !scene.Shadows && view.Orthographic && view.OrthoHeight==10 && view.Projection(2).M44==1 &&
        view.Forward==-Vector3.UnitZ && view.Ray(0,0,2)==view.Ray(1,1,2) &&
        view.RayOrigin(1,1,2)-view.RayOrigin(0,0,2)==new Vector3(20,-10,0),"2D orthographic framing, persistence and parallel picking rays");
    var subject=World.Pick(scene,view.RayOrigin(.5f,.5f,1),view.Forward)!;
    Check(subject.Name=="Square" && db.Find(subject.PrefabId)?.Name=="Square.prefab" &&
        subject.Get<ColliderComponent>()==null && subject.Get<Collider2DComponent>()?.Shape==CollisionShape2D.Box &&
        PrefabAsset.Load(db.Items.Single(x=>x.Name=="Circle.prefab")).Root.Get<Collider2DComponent>()?.Shape==CollisionShape2D.Circle &&
        db.Find(subject.MaterialId)?.Name=="Square.cgmat" && db.Items.Count(x=>x.Extension==".cgmat")==2 &&
        PrefabAsset.Load(db.Items.Single(x=>x.Name=="Circle.prefab")).Root.Meshes[0].Indices.Length==192,
        "2D editable XY meshes, stable prefab IDs and materials");
    var copy=scene.Clone();
    using (var play=new PlaySession(copy))
    {
        play.Start(null,db.Root);
        var lens=World.FindMainCamera(copy)!.Get<CameraComponent>()!;
        Check(lens.Orthographic && lens.OrthographicSize==5,"game camera inherits template projection");
        lens.OrthographicSize=3;
        view.Match(World.FindMainCamera(copy)!);
        Check(view.OrthoHeight==6 && camera.Get<CameraComponent>()!.OrthographicSize==5,"runtime zoom leaves saved camera intact");
    }
    string manifest3D=Create(true,spatial,"3d");
    var db3D=ProjectDatabase.Open(manifest3D);
    Check(ProjectSettings.Load(spatial).UseBepu3D, "3D template defaults to BepuPhysics");
    Check(ProjectSettings.Load(flat).RenderPipeline.Preset==RenderPipelinePreset.BuiltIn &&
        ProjectSettings.Load(spatial).RenderPipeline.Preset==RenderPipelinePreset.BuiltIn &&
        !File.Exists(Path.Combine(flat,"ProjectSettings","Player.json")) &&
        !File.Exists(Path.Combine(spatial,"ProjectSettings","Player.json")),
        "both templates default to the built-in pipeline without creating settings");
    foreach (var (template,preset) in new[] {
        ("3d",RenderPipelinePreset.BuiltIn), ("2d",RenderPipelinePreset.URP),
        ("3d",RenderPipelinePreset.HDRP), ("3d",RenderPipelinePreset.Toon) })
    {
        var root=Path.Combine(temp.FullName,"Preset-"+preset);
        if (preset==RenderPipelinePreset.HDRP) Directory.CreateDirectory(root);
        string project=Create(true,root,template,preset.ToString().ToLowerInvariant());
        var reopened=new StudioDocument();
        reopened.Open(project);
        Check(ProjectDatabase.Open(project).Template==template &&
            reopened.Settings?.RenderPipeline==RenderPipelineAsset.ForPreset(preset),
            $"{template} project persists {preset} pipeline on reopen");
    }
    Check(Directory.Exists(Path.Combine(db.AssetRoot,"Xlsx")) && Directory.Exists(Path.Combine(db3D.AssetRoot,"Xlsx")),
        "2D and 3D templates include Assets/Xlsx");
    WorkbookChecks.Run(temp.FullName);
    StageChecks.Run(temp.FullName);
    var stage=SceneFile.Load(db3D.LastScene()!.Path);
    var perspective=new FlyCamera();
    perspective.Match(World.FindMainCamera(stage)!);
    Check(db3D.Template=="3d" && !perspective.Orthographic && perspective.Projection(1).M44==0 &&
        World.Pick(stage,perspective.Position,perspective.Forward)?.Get<ColliderComponent>() is {Static:true} &&
        World.Sun(World.FindPrimaryLight(stage)!).Y>0,
        "existing empty folder, 3D perspective, lit floor and static collider");
    var saved=File.ReadAllBytes(main.Path);
    Create(false,flat,"3d");
    var blocked=temp.CreateSubdirectory("NotEmpty");
    File.WriteAllText(Path.Combine(blocked.FullName,".keep"),"safe");
    Create(false,blocked.FullName,"2d");
    string unknown=Path.Combine(temp.FullName,"Unknown");
    Create(false,unknown,"unsupported");
    Create(false,unknown);
    Create(false,unknown,"3d","Unknown");
    Create(false,unknown,"3d","1");
    Create(false,unknown,"2d","URP,HDRP");
    Create(false,unknown,"3d","Toon","extra");
    Create(false,Path.Combine(temp.FullName,"NUL"),"3d");
    Check(File.ReadAllBytes(main.Path).SequenceEqual(saved) && blocked.EnumerateFileSystemInfos().Count()==1 &&
        !Directory.Exists(unknown) && !temp.EnumerateFileSystemInfos(".cg-create-*").Any(),
        "nonempty folders, overwrite, invalid template or pipeline, reserved name, no staging leftovers");
    File.WriteAllText(manifest3D,"""{"Version":1,"Name":"Stage"}""");
    Check(ProjectDatabase.Open(manifest3D).Template=="3d","legacy manifests default to 3D");
    if (args is ["--settings", var output]) SettingsChecks.Run(db3D.Root,output);

    if(OperatingSystem.IsWindows())
    {
        using var renderer=new Renderer(forceSoftware:true);
        byte[] Pixels(Scene data,FlyCamera cam,bool grid)
        {
            var sun=World.FindPrimaryLight(data)!;
            var frame=new RenderFrame(320,240,cam.View,cam.Projection(4f/3),cam.Position,
                World.Sun(sun),data.SunIntensity,0,data.Shadows,false,grid,null);
            return renderer.Render(data,frame).ToArray();
        }
        view.Match(camera);
        var clean=Pixels(scene,view,false);
        var grid=Pixels(scene,view,true);
        int changed=0,cross=0;
        for(int y=0;y<240;y++)
        for(int x=0;x<320;x++)
        {
            int p=(y*320+x)*4;
            if(Math.Abs(clean[p]-grid[p])+Math.Abs(clean[p+1]-grid[p+1])+Math.Abs(clean[p+2]-grid[p+2])<10)continue;
            changed++;
            if(x==160 || y==120)cross++;
        }
        Check(changed>500 && cross>200 && changed<320*240/2,"WARP front-view grid covers both XY axes");
        Check(!Pixels(stage,perspective,false).SequenceEqual(clean),"WARP 3D and 2D templates render distinct frames");
    }
}
finally { temp.Delete(true); }
