using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CuiGuang.Core;
using CuiGuang.PlayKit.Effects;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

sealed partial class ArtWindow
{
    string[] Recent()
    {
        try{return JsonSerializer.Deserialize<string[]>(File.ReadAllText(RecentFile))?.Where(File.Exists).Take(16).ToArray()??[];}
        catch(Exception ex) when(ex is IOException or JsonException or UnauthorizedAccessException){return [];}
    }
    void Remember(string path)
    {
        try
        {
            var entries=Recent().Prepend(path).Distinct(StringComparer.OrdinalIgnoreCase).Take(16);
            var tmp=RecentFile+"."+Environment.ProcessId+".tmp";
            File.WriteAllText(tmp,JsonSerializer.Serialize(entries));File.Move(tmp,RecentFile,true);
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){detail.Text=e.Message;}
    }

    Border StartPage()
    {
        var side=new StackPanel{Width=265,Margin=new(19,26,19,18)};
        var content=new StackPanel{Margin=new(32,30,22,32)};
        var grid=new WrapPanel();
        side.Children.Add(Text(fx?"粒子特效":"材质设计",Fg,21,true).Margin(6,6));
        var open=Btn("打开文件…    Ctrl+O",Filter,()=>Guard(Pick));
        open.Background=B(fx?"#894123":"#166661");open.Height=36;
        side.Children.Add(open.Margin(4,15));
        side.Children.Add(Btn("共享素材库    Ctrl+L","跨编辑器收藏、标签、依赖和资源包",()=>Guard(Library)).Margin(4,0));
        void Entries(string title,string[] paths,bool draft)
        {
            if(paths.Length==0)return;
            side.Children.Add(Text(title,draft?SelectedGold:Soft,12,true).Margin(6,14));
            foreach(var file in paths)
            {
                var info=new StackPanel {Width=227};
                var label=Text(draft?"恢复  ·  "+File.GetLastWriteTime(file).ToString("MM-dd HH:mm:ss"):Path.GetFileName(file),Fg,13,true);
                label.TextTrimming=TextTrimming.CharacterEllipsis;info.Children.Add(label);
                var location=Text(draft?"未保存的编辑副本":Path.GetDirectoryName(file)??"",Muted,11);
                location.TextTrimming=TextTrimming.CharacterEllipsis;info.Children.Add(location);
                var item=Btn(info,file,()=>Guard(()=>Open(file,draft)));item.Height=48;
                side.Children.Add(item);
            }
        }
        Entries("恢复未保存的文档",Directory.EnumerateFiles(folder,"draft-*").Where(Supports).Where(p=>!pages.Any(d=>d.Recovery==p))
            .OrderByDescending(File.GetLastWriteTimeUtc).ToArray(),true);
        var files=Recent();Entries("最近打开",files,false);
        if(files.Length==0)side.Children.Add(Text("可以把 "+ext+" 文件拖进来",Muted).Margin(6,5));
        content.Children.Add(Text("从模板开始",Fg,24,true).Margin(6,0));
        content.Children.Add(Text(fx?"选择一个特效开始编辑，或打开已有发射器。":"选择一个材质开始编辑，或打开已有材质和实例。",Soft,13).Margin(7,9,0,24));
        var materials=fx?[]:GraphPanel.MaterialTemplates().ToArray();
        int count=fx?FxPresets.Names.Count:materials.Length;
        for(int i=0;i<count;i++)
        {
            int index=i;
            var block=new StackPanel();
            FrameworkElement preview;
            if(fx)
            {
                var graph=FxPresets.Create(i);
                var view=new FxView{Graph=graph,GridVisible=false,Seconds=Math.Min(1.24f,graph.Duration*.33f),Width=172,Height=136};
                view.RefreshParticles();preview=view;
            }
            else
            {
                var graph=materials[i].Graph;
                var ball=new MaterialPreview(136);
                var baked=graph.BuildSlot(null,96);
                ball.Show(new(System.Numerics.Vector4.One,graph.Metallic,graph.Roughness,new(){[0]=baked}),baked);
                preview=ball;
            }
            preview.IsHitTestVisible=false;
            block.Children.Add(Box(preview,"#15191E",136,4));
            block.Children.Add(Text(fx?FxPresets.Names[i]:materials[i].Title,Fg,14,true).Margin(9,7,0,0));
            block.Children.Add(Text(fx?"特效  /  "+(i+1).ToString("D2"):materials[i].Description,accent,11).Margin(9,3,0,7));
            var tile=Btn(block,"新建可编辑的副本",()=>Guard(()=>New(index)),184);
            tile.Height=202;tile.Margin=new(6);tile.Padding=new(4);tile.Background=B("#24282F");
            grid.Children.Add(tile);
        }
        content.Children.Add(grid);
        return Box(Docked(Box(Scroll(side),"#1B1E23"),null,Scroll(content)),"#15181D");
    }

    async Task Verify(string[] args)
    {
        void Require(bool ok,string label){if(!ok)throw new InvalidOperationException(label);}
        async Task Shot(string name,FrameworkElement? target=null)
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            UpdateLayout();
            var scene=target??(FrameworkElement)Content;
            var bitmap=new RenderTargetBitmap((int)scene.ActualWidth,(int)scene.ActualHeight,96,96,PixelFormats.Pbgra32);
            bitmap.Render(scene);
            var png=new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using var output=File.Create(name+".png");png.Save(output);
        }
        Select(null);await Shot("home");
        New(0);var a=selected!;
        await Shot("edit");
        foreach(var cmd in Actions())_ = Gesture(cmd);
        Zoom(1.1);LayoutSlot("2",true);Zoom(1);LayoutSlot("2",false);
        Require(prefs.Zoom==1.1,"窗口配置未恢复");Zoom(1);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        SaveReference();MonitorPreview(false,true);
        Require(monitor?.IsVisible==true&&comparison?.PixelWidth>0,"独立预览对比不可用");monitor!.Close();
        Commands();
        Require(a.Dirty,"未保存的模板状态错误");
        Backup(a);var recovery=a.Recovery;
        Require(recovery!=null && File.Exists(recovery),"缺少恢复副本");
        using(var recovered=LoadPage(recovery!))Require(!recovered.Dirty(),"恢复文档状态有误");
        string file=Path.Combine(folder,"save"+ext);
        Commit(a,file);
        Require(!a.Dirty&&!File.Exists(recovery),"未清理恢复副本");
        Store(new(file,"新建 测试",true));
        Require(Entries().Any(item=>item.File==file&&item.Star),"素材标记丢失");
        Library();await Task.Delay(450);await Shot("library",(FrameworkElement)library!.Content);library.Close();
        New(1);var b=selected!;Float(b);
        Require(b.Floating?.IsVisible==true,"浮窗没有打开");
        b.Floating!.Close();Require(selected==b && stage.Child==b.Page.Content,"浮窗未停靠");
        Open(file);Require(pages.Count==2 && selected==a,$"重复打开未复用 · {pages.Count} 页，当前 {selected?.Title}，预期 {a.Title} · {string.Join(" / ",pages.Select(p=>p.Title))}");
        var old=a.Page;
        File.SetLastWriteTimeUtc(file,DateTime.UtcNow.AddSeconds(-4));Tick();
        Require(a.Page!=old,"外部更新未载入");
        a.Unsaved=true;File.SetLastWriteTimeUtc(file,DateTime.UtcNow.AddSeconds(-8));Tick();
        Require(a.Conflict,"未保护未保存的编辑");
        if(fx)
        {
            string mat=Path.Combine(folder,"source.cgmat");
            var graph=FxPresets.Create(0);
            MaterialAsset.Create().Save(mat);
            var source=graph.Layers[0].Draw;
            FxMaterialBinding.Bind(source,mat,file);graph.Save(file);
            string bundle=Path.Combine(folder,"test.zip");
            ExportCollection(bundle,[new(file)],Entries());
            var unpack=Path.Combine(folder,"unpacked");
            System.IO.Compression.ZipFile.ExtractToDirectory(bundle,unpack);
            string imported=Path.Combine(unpack,"Assets",Path.GetFileName(file));
            Require(FxGraph.Load(imported).Layers.Count==graph.Layers.Count &&
                Dependencies(imported,[]).All(path=>File.Exists(path)&&path.StartsWith(unpack)),"资源包的相对路径或依赖丢失");
            var panel=new EffectsPanel(file);panel.PollSources(true);
            var green=MaterialAsset.Create();
            green.Slots[0].Tint=new(.03f,1f,.09f,1f);
            green.Slots[0].Emission=3;
            green.Save(mat);
            File.SetLastWriteTimeUtc(mat,DateTime.UtcNow.AddSeconds(-5));panel.PollSources();
            Require(panel.IsDirty && panel.CanUndo,"源材质更新未进入撤销记录");
            panel.Undo();Require(!panel.IsDirty,"源材质更新无法撤销");
        }
        foreach(var path in args.Where(Supports))Open(path);
        await Shot("tabs");
        File.WriteAllText("art-host-check.txt",brand+" · 模板 / 恢复 / 保存 / 浮动停靠 / 重开 / 外部更新与冲突保护通过");
    }
}
