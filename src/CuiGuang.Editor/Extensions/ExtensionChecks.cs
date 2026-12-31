using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CuiGuang.Core;
using CuiGuang.Runtime;

namespace CuiGuang.Editor;

partial class Studio
{
    async Task CheckExtensions(string dir)
    {
        void Require(bool ok,string test)
        {
            if (!ok) throw new InvalidOperationException(test + "\n" + string.Join("\n",logs.TakeLast(5)));
        }
        void Capture(FrameworkElement target,string path)
        {
            target.UpdateLayout();
            var b = new RenderTargetBitmap((int)target.ActualWidth,(int)target.ActualHeight,96,96,PixelFormats.Pbgra32);
            b.Render(target);
            WritePng(b,Path.Combine(dir,path+".png"));
        }
        async Task WaitFor(Func<bool> condition,string label)
        {
            for (int i=0; i<180 && !condition(); i++) await Task.Delay(50);
            Require(condition(),label);
        }
        Width=1510; Height=910;
        CheckWorldTools();
        CheckCreativeTools();
        ReplaceScene(GameDemo.Create(),null);
        await ShowAudit((window,list)=>
        {
            Require(list.Items.Count>=6,"find pickup references");
            Capture(window,"audit");
        });
        LoadAdventure();
        Require(selected.Get<CuiGuang.Gameplay.AdventureComponent>()!=null,"Keeper not selected");
        SceneFile.Save(scene,Path.Combine(dir,"Keeper.cgs"));
        await Task.Delay(500);
        Capture(this,"extensions");
        BeginTape(null);
        Require(playing && recording!=null,"recording");
        var first = scene.Objects.Single(o=>o.Name=="巡夜人");
        var started=first.Position;
        paused=true;
        for (int i=0;i<50;i++)
        {
            CuiGuang.Input.Sample(i switch { 0=>["E"], 2=>["Y"], 4=>["K"], >5=>["D"], _=>[] });
            recording!.Capture(1f/60,[]);
            session!.Step(1f/60);
        }
        var expected=first.Position;
        Require(started!=expected,"movement while recording");
        TogglePlay();
        var replayPath=Path.Combine(dir,"Keeper.cgr");
        lastTape!.Save(replayPath);
        ReplaceScene(SceneFile.Load(Path.Combine(dir,"Keeper.cgs")),null);
        BeginTape(InputTape.Load(replayPath));
        for (int i=0;i<50;i++) Advance(.03f);
        Require(scene.Objects.Single(o=>o.Name=="巡夜人").Position==expected,"replay mismatch");
        Advance(0);
        Require(!playing,"playback restoration");
        TogglePlay();
        if (!renderer.IsSoftware)
        {
            ToggleDirect();
            await WaitFor(()=>directView?.Count>=6,"GPU presentation");
            int previous=directView!.Count;
            Width=1370;
            await WaitFor(()=>directView?.Count>=previous+6,"resized GPU presentation");
            Capture(gameScreen,"direct");
            ToggleDirect();
        }
        await WaitFor(()=>gameBitmap!=null && gameImage.Source==gameBitmap,"compatible presentation");
        await Task.Delay(250);
        Capture(gameScreen,"Keeper");
        TogglePlay();
        if (args.Contains("--package"))
        {
            var destination=WriteGame(dir,scene.Clone(),await FindPlayer(),null,null);
            File.WriteAllText(Path.Combine(dir,"keeper-game.txt"),destination);
        }
        LoadValley();
        SceneFile.Save(scene,Path.Combine(dir,"PineValley.cgs"));
        await WorldArchive.BakeAsync(scene,Path.Combine(dir,"PineValley.cgw"),16);
        TogglePlay();
        await Task.Delay(550);
        Capture(gameScreen,"valley");
        TogglePlay();
        var testScript=Path.Combine(dir,"ExtensionSample.cs");
        File.WriteAllText(testScript,"""
            using CuiGuang.Runtime;
            public class ExtensionSample : Behaviour
            {
                void Start() {
                    var world = new EntityWorld();
                    var id = world.Create();
                    world.Set(id, transform.position);
                    Debug.Log(world.Count);
                }
            }
            """);
        var sample = Path.Combine(AppContext.BaseDirectory,"examples","Multiplayer","LanAvatar.cs");
        var compiled=GameCompiler.Compile(File.Exists(sample) ? [testScript,sample] : [testScript]);
        Require(compiled.Issues.Length==0,string.Join("\n",compiled.Issues.Select(e=>e.Message)));
        File.WriteAllText(Path.Combine(dir,"extensions.txt"),
            $"{renderer.DeviceName}\nWorld, timeline, graph, HUD, keeper, replay and script checks passed.\n"+
            (renderer.IsSoftware ? "WARP readback" : "D3DImage presentation, resize, readback fallback"));
    }
}
