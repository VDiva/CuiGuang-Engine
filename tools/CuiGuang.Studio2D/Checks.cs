using System.IO;
using System.Windows;

namespace CuiGuang.Studio2D;

public partial class Studio2DPanel
{
    public static void SelfTest(string tempDir)
    {
        Directory.CreateDirectory(tempDir);
        static void Check(bool ok,string label)
        {
            if(!ok) throw new InvalidOperationException("Studio2D · "+label);
        }

        string name=Path.Combine(tempDir,"星灯-"+Guid.NewGuid().ToString("N")[..8]);
        var stage=Stage.Demo();
        var game=new Simulation();
        game.Reset(stage);
        game.Tick(stage,.05,0,false);
        Check(game.Ground && game.Total==7,"出生点和收集目标");
        game.Tick(stage,.05,1,true);
        Check(game.Y<220 && !game.Ground && game.X>72,"横向移动和跳跃");
        for(int i=0;i<24;i++) game.Tick(stage,.05,0,false);
        Check(game.Ground && game.Y==224,"落地碰撞");
        var flight=new Simulation();
        flight.Reset(stage);
        int[] takeoff=[75,157,306,399,485,617,742];
        int step=0;
        for(int i=0;i<1500 && !flight.Cleared;i++)
        {
            bool launch=flight.Ground && step<takeoff.Length && flight.X>=takeoff[step];
            if(launch) step++;
            flight.Tick(stage,Simulation.Step,1,launch);
        }
        Check(flight.Cleared && flight.Deaths==0,"示例可收齐七颗星晶并通关");
        stage.Put(5,13,Tile.Rock);
        for(int i=0;i<12;i++) game.Tick(stage,.05,1,false);
        Check(game.X==75,"侧面不可穿透");
        game.X=8*16+8;
        game.Y=10*16;
        game.Tick(stage,.02,0,false);
        Check(game.Collected.Count==1,"拾取");
        game.Y=Stage.H+40;
        game.Tick(stage,.02,0,false);
        Check(game.Deaths==1 && game.Collected.Count==0,"越界重置");
        Check(stage.Neighbours(5,14)==15,"地形拼接");
        stage.Put(5,13,Tile.Sky);
        Check(stage.Neighbours(5,14)==14,"移除邻居自动更新");
        Check(!Raster.Blocked(stage,64,216,112,216),"空旷光照");
        stage.Put(5,13,Tile.Rock);
        Check(Raster.Blocked(stage,64,216,112,216),"瓦片遮光");
        Check(stage.Locate(.20).index==1 && stage.Locate(.52).index==0,"帧动画循环");
        var f=stage.Frames;
        var rig=Raster.Bones(8,16,f[0].Angles,f[2].Angles,0,false);
        var next=Raster.Bones(8,16,f[0].Angles,f[2].Angles,1,false);
        Check(rig[3]!=next[3] && rig[0]==next[0],"子骨骼跟随");
        stage.Save(name+".cg2d");
        var copy=Stage.Read(name+".cg2d");
        Check(stage.Tiles.SequenceEqual(copy.Tiles) && copy.Frames[2].Angles.SequenceEqual(stage.Frames[2].Angles)
            && copy.Library[3].Pixels.SequenceEqual(stage.Library[3].Pixels),"嵌入图像和工程读取");
        var atlas=Atlas.Pack(copy.Library);
        foreach(var a in atlas.Regions)
        {
            var source=copy.Library[a.Id];
            for(int y=0;y<a.Height;y++)
                Check(atlas.Pixels.AsSpan((a.Y+y)*atlas.Width+a.X,a.Width).SequenceEqual(
                    source.Pixels.AsSpan(y*source.Width,source.Width)),"精灵打包还原");
            foreach(var b in atlas.Regions)
                if(a.Id!=b.Id) Check(a.X+a.Width<b.X || b.X+b.Width<a.X || a.Y+a.Height<b.Y || b.Y+b.Height<a.Y,"图集间距");
        }
        atlas.Export(name+".png",stage.Frames);
        Check(File.Exists(name+".json") && Picture.Load("测试",File.ReadAllBytes(name+".png")).Width==atlas.Width,"PNG + JSON 导出");
        var raster=new Raster();
        raster.Resize(340,260);
        raster.Draw(stage,game,170,144,0,0,0,false,false);
        var image=raster.Pixels.ToArray();
        stage.Lighting=false;
        raster.Draw(stage,game,170,144,0,0,0,false,false);
        Check(!image.SequenceEqual(raster.Pixels),"光照渲染");
        stage.Lighting=true;
        raster.Draw(stage,game,270,144,0,0,0,false,false);
        Check(raster.OriginX==100 && !image.AsSpan(0,340*120).SequenceEqual(raster.Pixels.AsSpan(0,340*120)),"相机与远景");
        var editor=new Studio2DPanel();
        editor.Measure(new Size(1020,650));
        editor.Arrange(new Rect(0,0,1020,650));
        editor.UpdateLayout();
        editor.Push(); editor.stage.Put(0,0,Tile.Moss);
        editor.History(editor.history,editor.future);
        Check(editor.stage.At(0,0)==Tile.Sky,"撤销");
        editor.History(editor.future,editor.history);
        Check(editor.stage.At(0,0)==Tile.Moss,"重做");
        editor.tabs.SelectedIndex=1;
        editor.Tick(.02);
        Check(editor.portrait.W>0,"帧动画工作区");
        editor.sequence.SelectedIndex=2;
        editor.angle.Value=23;
        editor.duration.Value=180;
        Check(editor.stage.Frames[2].Angles[1]==23 && editor.stage.Frames[2].Millis==180,"动画帧编辑");
        editor.Play(true);
        editor.Tick(.02);
        editor.Play(false);
        Check(editor.commands.IsEnabled && editor.tabs.IsEnabled,"停止试玩");
    }
}
