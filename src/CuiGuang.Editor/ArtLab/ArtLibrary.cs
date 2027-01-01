using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Diagnostics;
using CuiGuang.Core;
using Microsoft.Win32;
using CuiGuang.PlayKit.Effects;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

sealed partial class ArtWindow
{
    Window? library;
    void Library()
    {
        if(library!=null){library.Activate();return;}
        var w=library=Dialog("淬光 · 共享素材库",990,640);
        w.Owner=this;
        var all=Entries();
        var root=new DockPanel{Margin=new Thickness(18)};
        var search=Entry("","输入名称、类型、文件夹或标签，空格分隔");
        var filter=new ComboBox{ItemsSource=new[]{"全部类型","★ 收藏","材质","材质实例","粒子特效","纹理与遮罩","节点函数","曲线"},SelectedIndex=0,MinWidth=115};
        var results=new ListBox{Background=B("#181B20"),Foreground=B(Fg),SelectionMode=SelectionMode.Extended,BorderThickness=new Thickness(0)};
        var preview=new Border{Height=224,Background=B("#111419"),CornerRadius=new CornerRadius(5)};
        var note=Text("",Soft,12);
        note.TextWrapping=TextWrapping.Wrap;
        var properties=new StackPanel{Width=307,Margin=new Thickness(16,0,0,0)};
        var title=Text("请选择素材",Fg,16,true);
        title.TextTrimming=TextTrimming.CharacterEllipsis;
        var tags=Entry("","填写标签，例如  火焰 战斗");
        var count=Text("",Soft,12);
        var flag=Btn("☆ 收藏","标记或取消收藏",()=>{});
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(60)};
        FxView? player=null;
        timer.Tick+=(_,_)=>{
            if(player==null||!w.IsVisible)return;
            try{player.Seconds=(player.Seconds+.06f)%Math.Max(.01f,player.Graph.Duration);player.RefreshParticles();player.InvalidateVisual();}
            catch(Exception e){timer.Stop();note.Text=e.Message;}
        };
        EntryInfo? Current()=>(results.SelectedItem as ListBoxItem)?.Tag as EntryInfo;
        IEnumerable<EntryInfo> Chosen()=>results.SelectedItems.Cast<ListBoxItem>().Select(i=>(EntryInfo)i.Tag);
        int loading=0;
        async void Show()
        {
            int version=++loading;
            timer.Stop();player=null;preview.Child=null;note.Text=tags.Text="";
            if(Current() is not {} item){title.Text="请选择素材";return;}
            string file=item.File;
            tags.Text=item.Tags;title.Text=Path.GetFileName(file);
            flag.Content=item.Star?"★ 已收藏":"☆ 收藏";
            note.Text=file;
            try
            {
                var info=new FileInfo(file);
                if(!info.Exists){note.Text+="\n原文件已移动或删除";return;}
                note.Text+=$"\n{item.Kind}   {info.Length/1024f:0.#} KiB";
                // The user can keep searching while the selected asset is decoded.
                // A late result must not replace a later selection or restart playback after close.
                await Task.Delay(75);
                if(version!=loading||library!=w)return;
                IEnumerable<string>? links=null;
                if(item.Kind=="粒子特效")
                {
                    var graph=await Task.Run(()=>FxGraph.Load(file));
                    if(version!=loading||library!=w)return;
                    links=graph.Layers.SelectMany(l=>new[]{l.Draw.MaterialPath,l.Draw.TexturePath})
                        .Where(path=>!string.IsNullOrWhiteSpace(path)).Select(p=>Path.GetFullPath(p,Path.GetDirectoryName(file)!));
                    player=new FxView{Graph=graph,GridVisible=false,Seconds=.25f};
                    player.RefreshParticles();preview.Child=player;timer.Start();
                    note.Text+=$"   {graph.Layers.Count} 个图层   {graph.Duration:0.##} 秒";
                }
                else if(item.Kind=="材质")
                {
                    var mat=await Task.Run(()=>MaterialAsset.Load(file));
                    if(version!=loading||library!=w)return;
                    var ball=new MaterialPreview(214);
                    ball.Show(mat,mat.Slots.GetValueOrDefault(0)??mat.Slots.Values.FirstOrDefault());
                    preview.Child=ball;
                    note.Text+=$"   {mat.Graphs.Count} 张节点图";
                }
                else if(item.Kind=="纹理与遮罩")
                {
                    using var stream=File.OpenRead(file);
                    var bitmap=new BitmapImage();bitmap.BeginInit();bitmap.StreamSource=stream;
                    bitmap.DecodePixelWidth=340;bitmap.CacheOption=BitmapCacheOption.OnLoad;bitmap.EndInit();bitmap.Freeze();
                    preview.Child=new Image{Source=bitmap,Stretch=Stretch.Uniform};
                }
                else if(item.Kind is "节点函数" or "曲线")
                {
                    using var input=File.OpenText(file);
                    char[] buffer=new char[580];int n=input.ReadBlock(buffer);
                    var example=Text(new string(buffer,0,n),accent);
                    example.TextWrapping=TextWrapping.Wrap;
                    preview.Child=Scroll(example.Margin(10));
                }
                foreach(var link in (links??Dependencies(file,all)).Distinct(StringComparer.OrdinalIgnoreCase))
                    note.Text+="\n"+(File.Exists(link)?"已关联  ":"缺失  ")+Path.GetFileName(link);
            }
            catch(Exception ex){if(version==loading&&library==w)note.Text+="\n"+ex.GetBaseException().Message;}
        }
        void Fill(string? focus=null)
        {
            results.Items.Clear();
            string[] query=search.Text.Trim().Split(' ',StringSplitOptions.RemoveEmptyEntries);
            foreach(var item in all)
            {
                if(filter.SelectedIndex==1&&!item.Star || filter.SelectedIndex>1 && item.Kind!=(string)filter.SelectedItem)continue;
                if(query.Any(q=>!(item.Kind+" "+item.File+" "+item.Tags).Contains(q,StringComparison.OrdinalIgnoreCase)))continue;
                var name=Text((item.Star?"★  ":"")+Path.GetFileName(item.File),File.Exists(item.File)?Fg:"#E49C86",13,true);
                var group=new StackPanel();
                group.Children.Add(name);group.Children.Add(Text(item.Tags+"   ·   "+Path.GetFileName(Path.GetDirectoryName(item.File)),Soft,11));
                var row=new ListBoxItem{Tag=item,Content=Docked(null,Text(item.Kind,accent),group).Margin(9,5),
                    HorizontalContentAlignment=HorizontalAlignment.Stretch,ToolTip=item.File};
                results.Items.Add(row);
                if(focus!=null&&item.File.Equals(focus,StringComparison.OrdinalIgnoreCase))results.SelectedItem=row;
            }
            if(results.Items.Count>0&&results.SelectedItem==null)results.SelectedIndex=0;
            count.Text=$"{results.Items.Count} 项    Ctrl 或 Shift 多选    可拖入工作区";
        }
        void UpdateItem(bool star)
        {
            if(Current() is not {} item)return;
            Store(item with {Tags=tags.Text.Trim(),Star=star?!item.Star:item.Star});
            all=Entries();Fill(item.File);
        }
        flag.Click+=(_,_)=>Guard(()=>UpdateItem(true));
        async Task Index(string[] paths)
        {
            count.Text="正在收集素材…";
            try
            {
                int added=await Task.Run(()=>{
                    int added=0;
                    var options=new EnumerationOptions{RecurseSubdirectories=true,IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint|FileAttributes.Hidden|FileAttributes.System};
                    foreach(string path in paths)
                    {
                        if(Directory.Exists(path)&&File.Exists(Path.Combine(path,"Library.json")))
                        {
                            var manifest=Path.Combine(path,"Library.json");
                            if(new FileInfo(manifest).Length>4*1024*1024)throw new InvalidDataException("素材清单过大。");
                            foreach(var item in JsonSerializer.Deserialize<EntryInfo[]>(File.ReadAllText(manifest))??[])
                            {
                                if(item?.File==null||Path.GetFileName(item.File)!=item.File||!CanIndex(item.File))continue;
                                string local=Path.Combine(path,"Assets",item.File);
                                if(File.Exists(local)&&!File.Exists(RecordFile(local))){Store(item with {File=local});added++;}
                            }
                        }
                        var list=Directory.Exists(path)?Directory.EnumerateFiles(path,"*",options):[path];
                        foreach(string file in list.Where(CanIndex))
                        {
                            if(!File.Exists(RecordFile(file))){Store(new(Path.GetFullPath(file)));added++;}
                        }
                    }
                    return added;
                });
                all=Entries();Fill();count.Text+=$"    新增 {added} 项";
            }catch(Exception ex){note.Text=ex.Message;}
        }
        void PickMany()
        {
            var pick=new OpenFileDialog{Multiselect=true,Filter="美术资源|"+string.Join(";",LibraryTypes.Select(s=>"*"+s))};
            if(pick.ShowDialog(w)==true)_=Index(pick.FileNames);
        }
        void Folder()
        {
            var pick=new OpenFolderDialog{Title="批量收集素材和子目录"};
            if(pick.ShowDialog(w)==true)_=Index([pick.FolderName]);
        }
        void Use()
        {
            if(Current() is not {} item)return;
            if(Supports(item.File)){Open(item.File);Activate();return;}
            if(selected?.Page.Content is EffectsPanel effect && item.Kind is "材质" or "纹理与遮罩")
            {effect.UseLibraryAsset(item.File);Activate();return;}
            if(selected?.Page.Content is EffectsPanel editor && item.Kind=="曲线")
            {editor.ImportCurve(item.File);Activate();return;}
            if(item.Kind is "材质" or "材质实例" or "粒子特效")
            {
                string app=Path.Combine(AppContext.BaseDirectory,fx?"CuiGuang.Material.exe":"CuiGuang.VFX.exe");
                if(!File.Exists(app))throw new FileNotFoundException("请从完整发行目录运行另一款编辑器。");
                Process.Start(new ProcessStartInfo(app){UseShellExecute=false,ArgumentList={item.File}});
                return;
            }
            if(item.Kind=="纹理与遮罩" && selected?.Page.Content is GraphPanel mat)
            {mat.UseLibraryTexture(item.File);Activate();return;}
            if(item.Kind=="节点函数" && selected?.Page.Content is GraphPanel canvas)
            {canvas.UseLibraryFunction(item.File);Activate();return;}
            note.Text="请先在对应编辑器打开一个文档。";
        }
        async void Bundle()
        {
            var files=Chosen().ToList();var libraryItems=all;
            var save=new SaveFileDialog{Title="导出所选素材和依赖",Filter="淬光资源包|*.zip",FileName="ArtCollection.zip"};
            if(files.Count==0||save.ShowDialog(w)!=true)return;
            var path=save.FileName;count.Text="正在检查和打包…";
            try{await Task.Run(()=>ExportCollection(path,files,libraryItems));count.Text="已打包 "+Path.GetFileName(path);}
            catch(Exception ex){note.Text=ex.GetBaseException().Message;count.Text="打包未完成";}
        }
        var bar=Docked(filter,Row(Btn("添加文件","批量添加，不移动原文件",PickMany),Btn("添加目录","包含子文件夹",Folder),
            Btn("刷新","刷新最近和共享资源",()=>Guard(()=>{all=Entries();Fill();})),Btn("打包…","导出所选素材与依赖",Bundle)),search);
        DockPanel.SetDock(bar,Dock.Top);root.Children.Add(bar.Margin(0,0,0,15));
        DockPanel.SetDock(count,Dock.Bottom);root.Children.Add(count.Margin(0,12,0,0));
        properties.Children.Add(preview);properties.Children.Add(title.Margin(0,12,0,8));
        properties.Children.Add(tags);properties.Children.Add(Row(flag,Btn("保存标签","空格分隔",()=>Guard(()=>UpdateItem(false))),
            Btn("打开 / 应用","双击列表中的资源也可使用",()=>Guard(Use))).Margin(0,7));
        properties.Children.Add(note);
        var side=Scroll(properties);DockPanel.SetDock(side,Dock.Right);root.Children.Add(side);root.Children.Add(results);
        search.TextChanged+=(_,_)=>Fill();filter.SelectionChanged+=(_,_)=>Fill();
        results.SelectionChanged+=(_,_)=>Show();
        results.MouseDoubleClick+=(_,_)=>Guard(Use);
        Point point=default;
        results.PreviewMouseLeftButtonDown+=(_,e)=>point=e.GetPosition(results);
        results.MouseMove+=(_,e)=>{
            if(e.LeftButton!=MouseButtonState.Pressed||(e.GetPosition(results)-point).Length<8)return;
            var files=Chosen().Select(x=>x.File).Where(File.Exists).ToArray();
            if(files.Length>0)DragDrop.DoDragDrop(results,new DataObject(DataFormats.FileDrop,files),DragDropEffects.Copy);
        };
        w.AllowDrop=true;w.Drop+=(_,e)=>{if(e.Data.GetData(DataFormats.FileDrop) is string[] paths)_=Index(paths);};
        w.Closed+=(_,_)=>{timer.Stop();library=null;};
        w.Content=Box(root,Dark);w.Show();Fill();search.Focus();
    }
}
