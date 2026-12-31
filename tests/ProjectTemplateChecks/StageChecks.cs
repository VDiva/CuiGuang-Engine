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
}
