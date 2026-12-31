using System.Numerics;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge;

internal static class ProjectStarter
{
    public static RenderPipelinePreset ParsePipeline(string? name)
    {
        // Numeric values and comma-separated enum combinations are not project options.
        foreach (var preset in Enum.GetValues<RenderPipelinePreset>())
            if (string.Equals(name, preset.ToString(), StringComparison.OrdinalIgnoreCase)) return preset;
        throw new ArgumentException("渲染管线请选择 BuiltIn、URP、HDRP 或 Toon。");
    }

    public static string Create(string folder,string template,RenderPipelinePreset preset = RenderPipelinePreset.BuiltIn)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        template = template.ToLowerInvariant();
        if (template is not ("2d" or "3d")) throw new ArgumentException("请选择 2D 或 3D 模板。");
        var pipeline = RenderPipelineAsset.ForPreset(preset);
        string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        string name = ProjectDatabase.ValidName(Path.GetFileName(path));
        if (name!=Path.GetFileName(path) || name.Split('.')[0].ToUpperInvariant() is "CON" or "AUX" or "NUL" or "PRN" ||
            System.Text.RegularExpressions.Regex.IsMatch(name,@"^(?i:COM|LPT)[0-9¹²³](?:\.|$)"))
            throw new ArgumentException("项目名无效，请避免保留设备名和首尾空格。");
        var directory = new DirectoryInfo(path);
        var parent = directory.Parent ?? throw new IOException("请使用单独的项目文件夹。");
        for (var current=directory; current!=null; current=current.Parent)
            if (current.Exists && current.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("项目目录不能使用符号链接或联接点。");
        bool exists = directory.Exists;
        if (File.Exists(path) || exists && directory.EnumerateFileSystemInfos().Any())
            throw new IOException("请选择空目录，或输入一个新的项目名。");

        // Build off to the side. A competing creator cannot replace any existing
        // entry. The project file is visible only after all assets are in place.
        var staging = parent.CreateSubdirectory(".cg-create-" + Guid.NewGuid().ToString("N"));
        try
        {
            var db = ProjectDatabase.Create(Path.Combine(staging.FullName,name),template);
            if (preset != RenderPipelinePreset.BuiltIn)
                new ProjectSettings { RenderPipeline = pipeline }.Save(db.Root);
            var scene = NewScene(template);
            scene.Name = "Main";
            if (template=="2d") AddSprites(db,scene);
            else
            {
                var floor = World.Primitive("平面");
                floor.Name = "地面";
                floor.Tint = new(.45f,.5f,.55f,1);
                floor.Add(new ColliderComponent { Center=new(0,-.05f,0), Size=new(10,.1f,10), Static=true });
                scene.Objects.Add(floor);
            }
            string main = Path.Combine(db.AssetRoot,"Scenes","Main.cgs");
            SceneFile.Save(scene,main);
            db.Refresh();
            db.RememberScene(main);
            _ = SceneFile.Load(main);
            var manifest = Path.Combine(path,Path.GetFileName(db.ProjectFile));
            if (!exists) Directory.Move(db.Root,path);
            else
            {
                directory.Refresh();
                if (!directory.Exists || directory.Attributes.HasFlag(FileAttributes.ReparsePoint) || directory.EnumerateFileSystemInfos().Any())
                    throw new IOException("项目目录已发生变化，创建已停止。");
                Directory.Move(db.AssetRoot,Path.Combine(path,"Assets"));
                Directory.Move(db.Library,Path.Combine(path,"Library"));
                if (preset != RenderPipelinePreset.BuiltIn)
                    Directory.Move(Path.Combine(db.Root,"ProjectSettings"),Path.Combine(path,"ProjectSettings"));
                File.Move(Path.Combine(db.Root,".gitignore"),Path.Combine(path,".gitignore"));
                File.Move(db.ProjectFile,manifest);
            }
            return manifest;
        }
        finally
        {
            if (staging.Exists && staging.Parent?.FullName == parent.FullName && staging.Name.StartsWith(".cg-create-",StringComparison.Ordinal))
                staging.Delete(true);
        }
    }

    public static Scene NewScene(string template)
    {
        var scene = StudioDocument.Blank();
        bool flat = template=="2d";
        var camera = World.FindMainCamera(scene)!;
        var sun = World.FindPrimaryLight(scene)!;
        camera.Position = flat ? new(0,0,10) : new(0,4,8);
        camera.Rotation = flat ? Vector3.Zero : new(-24,0,0);
        camera.Get<CameraComponent>()!.Orthographic=flat;
        sun.Rotation = flat ? new(0,180,0) : new(52,35,0);
        if (flat)
        {
            scene.Shadows = false;
            sun.Add(new EnvironmentComponent { Bloom=0, FogDensity=0, AmbientOcclusion=0, Vignette=0, SkyBrightness=.35f });
        }
        return scene;
    }

    static void AddSprites(ProjectDatabase db,Scene scene)
    {
        Directory.CreateDirectory(Path.Combine(db.AssetRoot,"Sprites"));
        var square = SceneObjectFactory.Create(scene, "square");
        square.Tint = new(.10f,.71f,.84f,1);
        var circle = SceneObjectFactory.Create(scene, "circle");
        circle.Tint = new(1,.42f,.08f,1);
        foreach(var sprite in new[]{square,circle})
            MaterialAsset.Capture(sprite).Save(Path.Combine(db.AssetRoot,"Materials",sprite.Name+".cgmat"));
        db.Refresh();
        foreach(var sprite in new[]{square,circle})
        {
            sprite.MaterialId=db.At(Path.Combine(db.AssetRoot,"Materials",sprite.Name+".cgmat"))!.Id;
            PrefabAsset.Save(scene,sprite,Path.Combine(db.AssetRoot,"Prefabs",sprite.Name+".prefab"));
        }
        db.Refresh();
        PrefabAsset.Load(db.At(Path.Combine(db.AssetRoot,"Prefabs","Square.prefab"))!).Link(square);
        scene.Objects.Remove(circle);
    }
}
