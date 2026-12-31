using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using CuiGuang.Core;
using Microsoft.Win32;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

partial class Studio
{
    string? SelectBaseline()
    {
        var select = new OpenFolderDialog { Title="选择包含 Assets 文件夹的基线目录" };
        if (select.ShowDialog(this) != true) return null;
        if (Directory.Exists(Path.Combine(select.FolderName,"Assets"))) return select.FolderName;
        Log("基线目录中找不到 Assets 文件夹。");
        return null;
    }

    async void ContentPack(bool incremental)
    {
        if (project == null) { Log("请先打开工程。"); return; }
        var root = project.Root;
        string? baseline = incremental ? SelectBaseline() : null;
        if (incremental && baseline == null) return;
        var save = new SaveFileDialog { Title="保存到新文件", FileName=incremental?"Update.cgpack":"Baseline.cgpack", Filter="Assets 资源包|*.cgpack" };
        if (save.ShowDialog(this)!=true) return;
        var target=save.FileName;
        try
        {
            var result=await Task.Run(()=>CuiGuang.Runtime.ContentRelease.Build(root,baseline,target));
            Log($"资源清单已验证    变更 {result.Changed.Length}    移除 {result.Removed.Length}    {target}");
        }
        catch (Exception e) { Report(e); }
    }

    async void RestoreContent()
    {
        var open = new OpenFileDialog { Filter="Assets 资源包|*.cgpack" };
        if (open.ShowDialog(this)!=true) return;
        string package=open.FileName;
        var folder=new OpenFolderDialog { Title="选择输出的上级目录，合并结果会放入新文件夹" };
        if (folder.ShowDialog(this)!=true) return;
        string target=Path.Combine(folder.FolderName,"Content-"+DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        try
        {
            using var zip=System.IO.Compression.ZipFile.OpenRead(package);
            var entry=zip.GetEntry("release.json") ?? throw new InvalidDataException("请选择资源控制台生成的资源包。");
            if (entry.Length>32*1024*1024) throw new InvalidDataException("资源清单过大。");
            using var data=entry.Open();
            using var json=System.Text.Json.JsonDocument.Parse(data);
            string? baseline=null;
            if (json.RootElement.GetProperty("Before").GetProperty("Files").GetArrayLength()>0)
            {
                baseline=SelectBaseline();
                if (baseline==null) return;
            }
            var result=await Task.Run(()=>CuiGuang.Runtime.ContentRelease.Rebuild(baseline,package,target));
            Log($"已在新目录合并并验证 {result.Files.Length} 个资源    {target}");
        }
        catch(Exception e) { Report(e); }
    }

    void OpenAssetConsole()
    {
        if (documents.Find(d=>d.Extension==".assets-console") is { } old) { ActivatePage(old); return; }
        var panel=new DockPanel { Margin=new Thickness(16,14,16,12) };
        var summary=Text("",Fg,14,true);
        var description=Text("",Soft,11.5);
        var query=new TextBox { Width=190, Height=27, ToolTip="搜索资源路径、类型或 GUID" };
        var info=Text("双击条目在项目中定位，右键复制资源地址。",Soft,11);
        var view=new GridView { AllowsColumnReorder=false };
        var headers=new Style(typeof(GridViewColumnHeader));
        headers.Setters.Add(new Setter(Control.BackgroundProperty,B(Header)));
        headers.Setters.Add(new Setter(Control.ForegroundProperty,B(Soft)));
        headers.Setters.Add(new Setter(Control.BorderBrushProperty,B(Edge)));
        headers.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty,HorizontalAlignment.Left));
        headers.Setters.Add(new Setter(Control.PaddingProperty,new Thickness(6,7,0,7)));
        view.ColumnHeaderContainerStyle=headers;
        foreach(var (name,path,width) in new[]{("资源地址","Path",448),("类型","Type",150),("GUID","Id",285)})
            view.Columns.Add(new GridViewColumn { Header=name, Width=width, DisplayMemberBinding=new Binding(path) });
        var list=new ListView { View=view, Background=B(Dark), Foreground=B(Fg), BorderBrush=B(Edge), BorderThickness=new(1), FontSize=12,
            ItemContainerStyle=(Style)Application.Current.FindResource("AuditItem"), SelectionMode=SelectionMode.Single };
        VirtualizingPanel.SetIsVirtualizing(list,true);
        VirtualizingPanel.SetVirtualizationMode(list,VirtualizationMode.Recycling);
        IReadOnlyList<CuiGuang.Runtime.AssetAddress> assets=[];
        void Filter()
        {
            string needle=query.Text.Trim();
            var shown=assets.Where(x=>needle.Length==0 || (x.Path+" "+x.Type+" "+x.Id).Contains(needle,StringComparison.OrdinalIgnoreCase)).ToArray();
            list.ItemsSource=shown;
            summary.Text=$"{project?.Name ?? "未打开项目"}    /    {shown.Length} 个资源";
        }
        void Refresh()
        {
            assets=ProjectRoot==null ? [] : CuiGuang.Runtime.RuntimeAssets.InspectAssets(ProjectRoot);
            description.Text=ProjectRoot==null
                ? "打开项目以查看资源地址与 GUID。"
                : $"{assets.Count(a=>a.Type=="PrefabAsset")} 预制体      ·      {assets.Count(a=>a.Type=="TableAsset")} 配置表      ·      {NativeEngine.Backend}";
            Filter();
        }
        void Top(FrameworkElement element) { DockPanel.SetDock(element,Dock.Top); panel.Children.Add(element); }
        Top(Row(Caption("cube","Assets",Accent),Line(),summary).Margin(0,0,0,9));
        Top(description.Margin(0,0,0,5));
        var notice=Text("打包和导出游戏会包含 Assets 下所有支持的运行时资源，包括文本和配置文件。请将私密数据移出 Assets。",Accent,11.5);
        notice.TextWrapping=TextWrapping.Wrap;
        Top(notice.Margin(0,0,0,12));
        var commands=new WrapPanel();
        void Command(string label,Action action)
        {
            var b=Btn(label,label,action);
            b.Background=B(Header);
            b.BorderBrush=B(Edge);
            b.BorderThickness=new(1);
            b.Padding=new(10,4,10,4);
            commands.Children.Add(b.Margin(0,0,4,4));
        }
        Command("打开项目",ChooseProject);
        Command("刷新索引",()=>ProjectAction(()=>{ if (project!=null) RefreshProject(); Refresh(); }));
        Command("资源体检与优化",OpenAudit);
        Command("打开配置表",()=>{
            var table=project?.Items.FirstOrDefault(x=>x.Extension==".cgtable");
            if (table!=null) UseResource(table);
            else Log("在项目面板右键新建数据表。");
        });
        Command("编译脚本",()=>_ = CompileScripts());
        Command("生成资源基线",()=>ContentPack(false));
        Command("生成增量包",()=>ContentPack(true));
        Command("合并到新目录",RestoreContent);
        Command("导出游戏",ExportGame);
        Top(commands.Margin(0,0,0,6));
        Top(Row(Caption("search","搜索",Muted),query.Margin(8,0,0,0)).Margin(0,0,0,10));
        DockPanel.SetDock(info,Dock.Bottom);
        panel.Children.Add(info.Margin(0,10,0,0));
        panel.Children.Add(list);
        query.TextChanged+=(_,_)=>Filter();
        list.MouseDoubleClick+=(_,_)=>{
            if(list.SelectedItem is not CuiGuang.Runtime.AssetAddress entry || project==null) return;
            var target=Path.Combine(project.Root, entry.Path);
            if(!File.Exists(target)) { Refresh(); return; }
            ShowPane(Pane.Project);
            BrowseFolder(Path.GetDirectoryName(target)!);
            assetFilter.Text=Path.GetFileName(target);
        };
        list.PreviewMouseRightButtonDown+=(_,e)=>{
            if(ItemsControl.ContainerFromElement(list,e.OriginalSource as DependencyObject) is ListViewItem row) row.IsSelected=true;
        };
        list.MouseRightButtonUp+=(_,_)=>{
            if(list.SelectedItem is CuiGuang.Runtime.AssetAddress entry)
                Menu(list, ("复制路径","",()=>Clipboard.SetText(entry.Path)),("复制 GUID","",()=>Clipboard.SetText(entry.Id)));
        };
        Refresh();
        AddDocument(new Document(".assets-console","资源控制台",
            new EditorPage(panel,()=>false,_=>{},()=>{}),null,null){Writable=false});
    }
}
