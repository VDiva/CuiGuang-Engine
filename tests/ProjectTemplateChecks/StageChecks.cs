using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;
using CuiGuang;
using CuiGuang.Core;
using CuiGuang.Rendering;
using CuiGuang.Runtime;
using CuiGuang.Studio2D;
using CuiGuang.StudioBridge;

static class StageChecks
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern nint CreateWindowExW(uint ex, string cls, string name, uint style,
        int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll")] static extern bool DestroyWindow(nint hwnd);

    public static void Run(string temp)
    {
        CheckSkeleton(temp);
        var doc = new StudioDocument();
        doc.CreateProject(Path.Combine(temp,"Stage2D"), "2d");
        string path = Path.Combine(doc.ProjectRoot,"Assets","星灯.cg2d");
        Studio2DPanel.CreateAsset(path);
        if (File.Exists(path+".meta")) throw new Exception("Expected an unindexed external map");
        int index = doc.Scene.Objects.FindIndex(o=>o.Source is not (World.Camera or World.Light));
        doc.Change("stage2d",JsonSerializer.SerializeToElement(new { id=index,path }),new FlyCamera());
        if (!File.Exists(path+".meta")) throw new Exception("External .cg2d did not receive a GUID on attach");
        var db = ProjectDatabase.Open(doc.ProjectRoot);
        if (doc.Scene.Objects[index].Get<Stage2DComponent>()?.Asset != db.At(path)!.Id) throw new Exception("2D link");
        doc.History(false);
        if (doc.Scene.Objects[index].Get<Stage2DComponent>() != null) throw new Exception("undo");
        doc.History(true);
        doc.Save(doc.FilePath,true);
        var map = db.Move(db.At(path)!, db.AssetRoot, "移动.cg2d");
        var scene = SceneFile.Load(doc.FilePath);
        string export = Directory.CreateDirectory(Path.Combine(temp,"StageExport")).FullName;
        RuntimeAssets.ExportGameData(scene,db.Root,export,null);
        File.Delete(map.Path);
        try
        {
            RuntimeAssets.Export(scene,db.Root,Path.Combine(temp,"Missing"));
            throw new Exception("missing map accepted");
        }
        catch (FileNotFoundException) { }
        using var play = new PlaySession(SceneFile.Load(Path.Combine(export,"Game.cgs")));
        play.Start(null,export);
        var stage = play.Scene.Objects[index].Get<Stage2DComponent>()!;
        var initial = stage.PlayerPosition;
        int[] first = stage.Pixels.ToArray();
        for (int i=0;i<20;i++)
        {
            Input.Sample(["D"], default, []);
            play.Step(1f/60);
        }
        if (stage.PlayerPosition.X <= initial.X + 10 || first.AsSpan().SequenceEqual(stage.Pixels))
            throw new Exception("2D input and animation");
        int width = stage.FrameWidth, height = stage.FrameHeight;
        var window = CreateWindowExW(0,"STATIC","2D",0x80000000,0,0,width,height,0,0,0,0);
        if (window == 0) throw new Exception("2D test window");
        try
        {
            using var renderer = new Renderer(forceSoftware:true);
            using var output = new Renderer.WindowOutput(renderer,window,width,height);
            var camera = new FlyCamera();
            var frame = new RenderFrame(width,height,camera.View,camera.Projection((float)width/height),camera.Position,
                Vector3.UnitY,1,0,false,false,false,null);
            byte[]? pixels = null;
            output.CaptureNextFrame = data => pixels = data;
            output.Present(play.Scene,frame,play);
            if (pixels?.Length != width*height*4) throw new Exception("missing DXGI frame");
            int matched=0;
            for(int i=0;i<width*height;i++)
                if ((BitConverter.ToInt32(pixels,i*4)&0xffffff)==(stage.Pixels[i]&0xffffff)) matched++;
            if (matched < width*height*.95) throw new Exception($"2D DXGI pixels {matched}/{width*height}");
        }
        finally { DestroyWindow(window); }
        Console.WriteLine("PASS .cg2d editor attach, undo, save, GUID move, export, fixed step and DXGI pixels");
    }

    static void CheckSkeleton(string temp)
    {
        var doc = new StudioDocument();
        doc.CreateProject(Path.Combine(temp, "Skeleton2D"), "2d");
        var camera = new FlyCamera();
        void Change(string op, object args) => doc.Change(op, JsonSerializer.SerializeToElement(args), camera);
        Change("create", new { shape = "empty", initialName = "星灯" });
        int id = doc.Selected;
        var data = Rig2D.Sample();
        string path = Path.Combine(doc.ProjectRoot, "Assets", "星灯.cgrig2d");
        data.Save(path);
        Change("applyAsset", new { id, path });
        var db = ProjectDatabase.Open(doc.ProjectRoot);
        var file = db.At(path)!;
        Skeleton2DComponent? Current() => doc.Scene.Objects[id].Get<Skeleton2DComponent>();
        if (Current()?.Asset != file.Id || doc.Scene.Objects[id].AssetLinks[".cgrig2d"] != file.Id)
            throw new Exception("Missing skeleton link");
        doc.History(false);
        if (Current() != null) throw new Exception("Skeleton attach undo");
        doc.History(true);
        int index = doc.Scene.Objects[id].Components.IndexOf(Current()!);
        var fields = JsonSerializer.SerializeToElement(doc.McpObject(id)).GetProperty("components")[index].GetProperty("fields");
        var clips = fields.EnumerateArray().Single(f => f.GetProperty("name").GetString() == "Clip").GetProperty("options");
        string action = data.Clips.Last().Name;
        if (!clips.EnumerateArray().Any(value => value.GetString() == action)) throw new Exception("Skeleton clip choices");
        Change("property", new { id, index, name = "Clip", value = action });
        Change("property", new { id, index, name = "Speed", value = "1.5" });
        data.Clips.Add(new() { Name = "新动作" });
        data.Save(path);
        if (!doc.RefreshLinkedAssets([path]).Contains(id) || Current()?.Clip != action || Current()?.Speed != 1.5f)
            throw new Exception("Skeleton refresh lost instance settings");
        doc.Save(doc.FilePath, true);
        var moved = db.Move(file, db.AssetRoot, "星灯改名.cgrig2d");
        var scene = SceneFile.Load(doc.FilePath);
        camera.Match(World.FindMainCamera(scene)!);
        if (!LevelSelection.Box(scene, camera.View * camera.Projection(1), new(1,0,0,1)).Contains(scene.Objects[id]))
            throw new Exception("Marquee missed the reloaded character");
        string export = Directory.CreateDirectory(Path.Combine(temp, "RigExport")).FullName;
        GameFiles.Build(scene, db.Root, export, null);
        data.Slots.Add(new() { Name = "缺失", Bone = data.Bones[0].Name, Shape = "image", Texture = "Assets/missing.png" });
        data.Save(moved.Path);
        try
        {
            RuntimeAssets.Export(scene, db.Root, Path.Combine(temp, "MissingImage"));
            throw new Exception("Missing rig image accepted");
        }
        catch (FileNotFoundException) { }
        using var mount = GameFiles.Mount(export);
        using var game = new PlaySession(SceneFile.Load(Path.Combine(export, "Game.cgs")));
        game.Start(projectRoot:export);
        game.Step(1f / 60);
        var actor = game.Scene.Objects[id].Get<Skeleton2DComponent>()!;
        if (actor.Asset != file.Id || actor.Clip != action || Math.Abs(actor.CurrentTime - .025f) > .001f)
            throw new Exception("Packed skeleton playback");
        actor.Play("新动作");
        actor.Update(game.Scene.Objects[id], 1);
        if (actor.CurrentTime != .5f) throw new Exception("Skeleton loop and speed");
        Console.WriteLine("PASS .cgrig2d attach, undo, clip selector, hot reload, GUID move, archive, image validation and playback");
    }
}
