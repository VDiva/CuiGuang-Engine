using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CuiGuang.Core;
using CuiGuang.Gameplay;
using CuiGuang.Runtime;
using Microsoft.Win32;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

partial class Studio
{
    void ExtensionsMenu(FrameworkElement? anchor) => Menu(anchor,
        ("新建项目资源…","",AddAssetMenu),
        ("世界草图","地形 / 植被 / 样条",OpenWorldTools),
        ("时间轴与运镜","动画曲线",OpenTimeline),
        ("材质节点图","PBR",OpenMaterialGraph),
        ("游戏界面设计","HUD",OpenHudDesigner),
        ("打开松风谷示例","世界搭建",LoadValley),
        ("打开守灯人示例","冒险玩法",LoadAdventure),
        ("项目体检与资源引用","",OpenAudit),
        ("从头录制游戏输入","Esc 结束",()=>StartTape(false)),
        ("保存上次录制…",".cgr",SaveTape),
        ("打开输入回放…",".cgr",()=>StartTape(true)),
        ("生成世界分区包…",".cgw",BakeWorld),
        ("浏览世界分区…",".cgw",BrowseWorld),
        ("打包项目资源…",".cgpack",PackAssets),
        (directView == null ? "启用游戏视口 GPU 直显" : "关闭游戏视口 GPU 直显","实验性",ToggleDirect));

    void LoadValley()
    {
        if (!CanDiscard()) return;
        ReplaceScene(WorldBuilder.CreateValleyDemo(),null);
        Select(scene.Objects.Single(o=>o.Get<WorldKitComponent>()!=null));
        Log("松风谷  ·  点击「扩展 → 世界草图」编辑，Ctrl+P 预览天气与样条动画");
    }

    void LoadAdventure()
    {
        if (!CanDiscard()) return;
        ReplaceScene(AdventureDemo.Create(),null);
        Select(scene.Objects.Single(o=>o.Get<AdventureComponent>()!=null));
        Log("守灯人  ·  Ctrl+P 开始，E 对话，Y 接任务，K 装备，WASD 移动，按住 J 攻击");
    }

    Window ExtensionWindow(string title, UIElement content, double width=1050, double height=640) => new()
    {
        Title="淬光引擎   /   "+title, Owner=this, FontFamily=FontFamily, Background=B(Bg), Foreground=B(Fg),
        Content=content, WindowStartupLocation=WindowStartupLocation.CenterOwner, UseLayoutRounding=true,
        Width=Math.Min(width,SystemParameters.WorkArea.Width*.94),Height=Math.Min(height,SystemParameters.WorkArea.Height*.93),
        MinWidth=800,MinHeight=480
    };

    static ListView AuditList()
    {
        var view = new GridView { AllowsColumnReorder=false };
        foreach (var (label,name,width) in new (string,string,double)[] {
            ("类别","Flag",78),("来源","Document",170),("对象层级","Owner",180),
            ("用途","Kind",82),("目标","Target",218),("检查结果","Detail",262) })
        {
            var header = new GridViewColumnHeader { Content=label, Background=B(Header),Foreground=B(Soft),
                BorderBrush=B(Edge),HorizontalContentAlignment=HorizontalAlignment.Left, Padding=new(6,7,0,7), IsHitTestVisible=false };
            view.Columns.Add(new GridViewColumn { Header=header,Width=width,DisplayMemberBinding=new Binding(name) });
        }
        var list = new ListView { View=view, Background=B(Dark),Foreground=B(Fg),BorderBrush=B(Edge),FontSize=12,
            ItemContainerStyle=(Style)Application.Current.FindResource("AuditItem"),
            SelectionMode=SelectionMode.Single,HorizontalContentAlignment=HorizontalAlignment.Stretch };
        VirtualizingPanel.SetIsVirtualizing(list,true);
        VirtualizingPanel.SetVirtualizationMode(list,VirtualizationMode.Recycling);
        return list;
    }

    void OpenAudit() => _ = ShowAudit(null);

    async Task ShowAudit(Action<FrameworkElement,ListView>? check)
    {
        if (playing) { Log("请先停止运行，再检查项目"); return; }
        if (documents.Find(d => d.Extension == ".audit") is { } previous) ClosePage(previous, false);
        var target = scene;
        var snapshot = scene.Clone();
        var files = project?.Items.ToArray() ?? [];
        var root = ProjectRoot;
        var current = filePath;
        var meta = Text($"正在检查 {files.Length} 个项目条目…",Soft);
        var hint = Text("双击当前场景中的记录可定位对象",Soft,11.5);
        var field = new TextBox { Height=30 };
        var list = AuditList();
        var filterButtons = Row();
        IReadOnlyList<AuditRow> rows = [];
        AuditRow[] shown = [];
        int filterBy=0;
        var reverse=Btn("反查目标","筛选哪些对象引用了选中的资源",()=>
        {
            int i=list.SelectedIndex;
            if ((uint)i>=shown.Length) return;
            var value=shown[i].Target;
            filterBy=0; field.Text=value; Filter();
        });
        reverse.IsEnabled=false;
        var tools = Docked(filterButtons,Row(reverse,Btn("清除","",()=>field.Clear())).Margin(8,0,0),
            Search(field,"搜索资源路径、场景或对象").Margin(12,0,0));
        var head = Below(Docked(Caption("search","项目体检与资源引用",Accent),meta,new Grid()).Margin(0,4,0,16),tools);
        var body = Below(head.Margin(0,0,0,13),list);
        var rootPanel = new DockPanel().Margin(16);
        DockPanel.SetDock(hint,Dock.Bottom); rootPanel.Children.Add(hint.Margin(0,12,0,0)); rootPanel.Children.Add(body);
        var cancel = new CancellationTokenSource();
        var doc = new Document(".audit","项目体检与资源引用",
            new EditorPage(rootPanel, () => false, _ => { }, () => { cancel.Cancel(); cancel.Dispose(); }),null,null) { Writable = false };
        filterButtons.Children.Add(Btn("重新检查", "刷新引用快照", OpenAudit));
        void Filter()
        {
            var query = field.Text.Trim();
            shown = rows.Where(r => filterBy switch {1=>r.Level is Finding.Error or Finding.Warning,
                2=>r.Level==Finding.Duplicate,3=>r.Level==Finding.Link,_=>true})
                .Where(r=>query.Length==0 || $"{r.Owner} {r.Document} {r.Kind} {r.Target} {r.Detail}".Contains(query,StringComparison.OrdinalIgnoreCase)).ToArray();
            list.ItemsSource=shown.Select(r=> new { Flag=r.Level switch {Finding.Error=>"错误",Finding.Warning=>"警告",
                Finding.Duplicate=>"重复",_=>"引用"}, r.Document, r.Owner, r.Kind, r.Target,r.Detail }).ToArray();
            for (int i=1;i<filterButtons.Children.Count;i++) Highlight((Button)filterButtons.Children[i],i-1==filterBy);
            meta.Text=$"{shown.Length} / {rows.Count} 条    ·    {rows.Count(r=>r.Level==Finding.Error)} 错误    ·    {rows.Count(r=>r.Level==Finding.Warning)} 警告";
            hint.Text=shown.Length==0 ? "没有匹配项。打开项目后可同时检查磁盘中的场景、预制体和重复资源。" : "双击定位当前场景对象，或打开对应的资源目录";
        }
        foreach (var name in new[]{"全部","问题","重复文件","资源与对象引用"})
        {
            int id=filterButtons.Children.Count-1;
            filterButtons.Children.Add(Btn(name,"",()=>{ filterBy=id; Filter(); }).Margin(2));
        }
        field.TextChanged += (_,_)=>Filter();
        list.SelectionChanged += (_,_) =>
        {
            reverse.IsEnabled=(uint)list.SelectedIndex<shown.Length;
            if (list.SelectedIndex is int id && (uint)id<shown.Length)
            {
                var r=shown[id]; hint.ToolTip=hint.Text=$"{r.Document}  /  {r.Owner}   →   {r.Target}     {r.Detail}";
            }
        };
        list.MouseDoubleClick += (_,_) =>
        {
            int i=list.SelectedIndex;
            if ((uint)i>=shown.Length || target!=scene || playing) return;
            var r=shown[i];
            if ((uint)r.ObjectIndex<target.Objects.Count)
            {
                ActivatePage(null); Select(target.Objects[r.ObjectIndex]); FocusObject();
            }
            else if (r.AssetPath!=null && project?.At(r.AssetPath)!=null)
            { ShowPane(Pane.Project); BrowseFolder(Path.GetDirectoryName(r.AssetPath)!); }
        };
        AddDocument(doc);
        {
            try
            {
                var token = cancel.Token;
                rows=await Task.Run(()=>ProjectAudit.Scan(snapshot,current,root,files,token)
                    .Concat(ReviewImportCosts(files,root,token)).OrderBy(r=>r.Level).ToList(),token);
                if (!token.IsCancellationRequested)
                {
                    Filter();
                    if (check!=null)
                    {
                        list.SelectedIndex=0;
                        reverse.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        check(rootPanel,list);
                        ClosePage(doc, false);
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                meta.Text="检查失败"; hint.Text=ex.Message;
                if(check!=null) throw;
            }
        }
    }

    const string WorldFilter="淬光世界分区包 (*.cgw)|*.cgw";
    async void BakeWorld()
    {
        if (playing) { Log("请先停止运行"); return; }
        var save=new SaveFileDialog { Filter=WorldFilter,DefaultExt=".cgw", FileName="世界.cgw" };
        if (save.ShowDialog(this)!=true) return;
        try
        {
            await WorldArchive.BakeAsync(scene,save.FileName,16);
            var archive=new WorldArchive(save.FileName);
            Log($"已生成 {archive.Count} 个 16 m 分区  ·  通过「扩展 → 浏览世界分区」查看");
        }
        catch(Exception ex) { Report(ex); }
    }
    async void PackAssets()
    {
        if (project==null) { Log("请先打开项目"); return; }
        var save=new SaveFileDialog { Filter="淬光资源包|*.cgpack",DefaultExt=".cgpack",FileName="Assets.cgpack" };
        if (save.ShowDialog(this)!=true) return;
        try
        {
            var db=project;
            var sources=db.Items.Where(a=>!a.IsFolder && a.Extension is not (".cs" or ".cgpack" or ".dll" or ".exe"))
                .ToDictionary(a=>Path.GetRelativePath(db.Root,a.Path).Replace('\\','/'),a=>a.Path);
            await AssetPack.BuildAsync(save.FileName,sources);
            Log($"已打包 {sources.Count} 个磁盘资源  ·  {save.FileName}");
        }
        catch(Exception ex) { Report(ex); }
    }
    void BrowseWorld()
    {
        var open=new OpenFileDialog { Filter=WorldFilter };
        if (open.ShowDialog(this)!=true) return;
        OpenWorldArchive(open.FileName);
    }

    async void OpenWorldArchive(string path)
    {
        try
        {
            string key = ".cgw/" + path;
            if (documents.Find(d => d.Extension == key) is { } existing) { ActivatePage(existing); return; }
            var currentProject = project;
            var archive = new WorldArchive(path);
            var stream = await archive.OpenAsync();
            if (closingWorkspace || project != currentProject || documents.Any(d => d.Extension == key)) return;
            var cam = new FlyCamera();
            var light = World.FindPrimaryLight(stream.Scene) ?? new GameObject("默认平行光");
            var center = World.FindMainCamera(stream.Scene)!.WorldPosition;
            center.Y=0;
            var label = Text("",Soft);
            var preview = new Image { Stretch=Stretch.Uniform };
            var nav = Row();
            var bar = Docked(nav,null,label.Margin(16,0,0));
            var stop = new CancellationTokenSource();
            var map=new RegionMap(archive.Cells);
            var sidebar=new DockPanel { Width=325,Margin=new Thickness(8) };
            var buttons=new WrapPanel();
            foreach(var (name,op) in new[]{("加载","load"),("卸载","unload"),("仅加载所选","only"),("常驻","pin"),("取消常驻","unpin")})
                buttons.Children.Add(Btn(name,"对地图框选的区域生效",()=>map.Action(op)).Margin(2));
            var commands=Below(Text("分区地图    框选  /  Ctrl 多选",Accent,13,true).Margin(6),buttons);
            DockPanel.SetDock(commands,Dock.Top);
            sidebar.Children.Add(commands);
            sidebar.Children.Add(map);
            var page = new EditorPage(Below(bar.Margin(12,10),Docked(sidebar,null,preview)), () => false, _ => { },
                () => { stop.Cancel(); stop.Dispose(); });
            map.Changed=()=>Move(0,0,true);
            async void Move(int x,int z,bool manual=false)
            {
                sidebar.IsEnabled=nav.IsEnabled=false;
                try
                {
                    var next = center + new Vector3(x,0,z)*archive.Size;
                    var cell=Cell.At(next,archive.Size);
                    var targets=manual ? map.Loaded.ToHashSet() : archive.Cells.Where(c=>Math.Abs((long)c.X-cell.X)<=1 && Math.Abs((long)c.Z-cell.Z)<=1).ToHashSet();
                    targets.UnionWith(map.Pins);
                    if(manual && map.Selection.Count>0 && map.Selection.Any(targets.Contains))
                    {
                        cell=map.Selection.First(targets.Contains);
                        next=new Vector3(cell.X+.5f,0,cell.Z+.5f)*archive.Size;
                    }
                    await stream.MoveManyAsync(targets.Select(c=>new Vector3(c.X+.5f,0,c.Z+.5f)*archive.Size),null,0,stop.Token);
                    if (stop.IsCancellationRequested) return;
                    center=next;
                    map.Set(stream.LoadedCells);
                    label.Text=$"中心  {cell.X}, {cell.Z}     ·     驻留  {stream.LoadedCount} / {archive.Count} 分区     ·     {stream.Scene.Objects.Count} 对象";
                    cam.Look(0,-.85f);
                    cam.Position=new Vector3((cell.X+.5f)*archive.Size,0,(cell.Z+.5f)*archive.Size)-cam.Forward*archive.Size*2.3f;
                    var pixels=renderer.Render(stream.Scene,new(960,540,cam.View,cam.Projection(16f/9),cam.Position,
                        World.Sun(light),stream.Scene.SunIntensity,0,stream.Scene.Shadows,false,false,null));
                    preview.Source=BitmapSource.Create(960,540,96,96,PixelFormats.Bgra32,null,pixels,960*4);
                }
                catch(OperationCanceledException) { }
                catch(Exception ex) { label.Text=ex.Message; }
                finally { sidebar.IsEnabled=nav.IsEnabled=true; }
            }
            foreach(var (name,dx,dz) in new[]{ ("← 西",-1,0),("↑ 北",0,-1),("↓ 南",0,1),("东 →",1,0) })
                nav.Children.Add(Btn(name,"移动一个分区",()=>Move(dx,dz),68).Margin(2));
            AddDocument(new Document(key,"世界分区   /   "+stream.Scene.Name, page, null, null) { Writable = false });
            Move(0,0);
        }
        catch(Exception ex) { Report(ex); }
    }
}
