using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using CuiGuang.Core;
using Microsoft.Win32;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

internal sealed partial class StudioSettingsWindow
{
    sealed class ToolLoadContext(string entry) : AssemblyLoadContext(isCollectible:true)
    {
        readonly AssemblyDependencyResolver resolver=new(entry);
        protected override Assembly? Load(AssemblyName name)
        {
            if(name.Name==typeof(IStudioTool).Assembly.GetName().Name) return typeof(IStudioTool).Assembly;
            if(resolver.ResolveAssemblyToPath(name) is not {} path) return null;
            using var stream=File.OpenRead(path);
            return LoadFromStream(stream);
        }
    }

    void RunPackageTool(InstalledPackage item,StudioTool tool)
    {
        string file=ProjectPackages.EditorPath(item.Folder,tool.Assembly);
        if(MessageBox.Show(this,$"将以当前用户权限运行工具「{tool.Title}」。仅运行可信文件。\n\n{file}",
            "运行插件工具",MessageBoxButton.OKCancel,MessageBoxImage.Warning,MessageBoxResult.Cancel)!=MessageBoxResult.OK) return;
        var context=new ToolLoadContext(file);
        try
        {
            using var stream=File.OpenRead(file);
            var type=context.LoadFromStream(stream).GetType(tool.Type,true)!;
            if(!typeof(IStudioTool).IsAssignableFrom(type) || type.IsAbstract)
                throw new InvalidDataException("工具入口必须实现 IStudioTool。");
            ((IStudioTool)Activator.CreateInstance(type)!).Open(root!,new WindowInteropHelper(this).Handle);
        }
        finally { context.Unload(); }
    }

    FrameworkElement PluginPanel()
    {
        var panel=new StackPanel();
        var entries=new StackPanel();
        var status=Note("");
        void Report(string message,bool warning=false)
        {
            status.Text=message;
            status.Foreground=B(warning?Warning:Soft);
        }
        void Try(Action action)
        {
            try { action(); }
            catch(Exception e) { Report(e.GetBaseException().Message,true); }
        }
        void Install()
        {
            var picker=new OpenFolderDialog { Title="选择包含 Editor/cuiguang.plugin.json 的插件文件夹" };
            if(picker.ShowDialog(this)!=true) return;
            string source=picker.FolderName;
            var info=ProjectPackages.Inspect(source);
            if(MessageBox.Show(this,$"安装并启用可信插件「{info.Name}」{info.Version}？更新时保留之前的启用状态。\n\n{source}\n\n运行项目会执行插件代码。",
                "安装或升级插件",MessageBoxButton.OKCancel,MessageBoxImage.Warning,MessageBoxResult.Cancel)!=MessageBoxResult.OK) return;
            new ProjectPackages(root!).Install(source);
            Refresh();
            Report($"已安装 {info.Name}    {info.Version}。请按 F6 刷新编译。");
        }
        void CreateTemplate(ProjectPackages registry,InstalledPackage item,string template)
        {
            var dialog=new SaveFileDialog {Title="选择新建项目的位置及名称",Filter="淬光项目|*.cgproject",
                FileName=template+".cgproject",AddExtension=true};
            if(dialog.ShowDialog(this)!=true) return;
            var target=Path.Combine(Path.GetDirectoryName(dialog.FileName)!,Path.GetFileNameWithoutExtension(dialog.FileName));
            string project=registry.CreateProject(item.Manifest.Id,template,target);
            Report("已创建项目 · "+project);
        }
        void Refresh()
        {
            entries.Children.Clear();
            var registry=new ProjectPackages(root!);
            var list=registry.List();
            foreach(var item in list)
            {
                var info=item.Manifest;
                entries.Children.Add(Rule().Margin(0,10,0,8));
                entries.Children.Add(Text($"{info.Name}    {info.Version}    {(item.Enabled?"已启用":"已禁用")}",Fg,13,true));
                entries.Children.Add(Note(info.Id).Margin(0,3,0,5));
                if(info.Dependencies is {Count:>0})
                    entries.Children.Add(Note("依赖    "+string.Join("、",info.Dependencies.Select(p=>$"{p.Key} ≥ {p.Value}"))).Margin(0,0,0,7));
                var controls=new WrapPanel();
                controls.Children.Add(Command(item.Enabled?"禁用":"启用",()=>Try(()=>
                {
                    registry.SetEnabled(info.Id,!item.Enabled);
                    Refresh();
                }),width:68).Margin(0,0,6,4));
                controls.Children.Add(Command("卸载",()=>Try(()=>
                {
                    if(MessageBox.Show(this,$"将 {info.Name} 移到 Library/RemovedPackages？引用其组件的场景可能需要调整。",
                        "卸载插件",MessageBoxButton.OKCancel,MessageBoxImage.Warning,MessageBoxResult.Cancel)!=MessageBoxResult.OK) return;
                    registry.Uninstall(info.Id);
                    Refresh();
                    Report("已移到 Library/RemovedPackages。");
                }),width:68).Margin(0,0,6,4));
                if(item.Enabled && (info.Tools?.Length>0 || info.Templates?.Count>0))
                {
                    var menu=new ContextMenu();
                    foreach(var tool in info.Tools??[])
                    {
                        var row=new MenuItem{Header=tool.Title};
                        row.Click+=(_,_)=>Try(()=>RunPackageTool(item,tool));
                        menu.Items.Add(row);
                    }
                    if(info.Templates!=null) foreach(var name in info.Templates.Keys)
                    {
                        var row=new MenuItem{Header="从模板新建 · "+name};
                        row.Click+=(_,_)=>Try(()=>CreateTemplate(registry,item,name));
                        menu.Items.Add(row);
                    }
                    var button=Command("工具与模板 ▾",()=>menu.IsOpen=true,width:110);
                    button.ContextMenu=menu;
                    menu.PlacementTarget=button;
                    controls.Children.Add(button);
                }
                entries.Children.Add(controls);
            }
            registry.Validate();
            Report(list.Length==0 ? "暂无插件。选择本地插件文件夹即可安装。" : $"已启用 {list.Count(p=>p.Enabled)} / {list.Length} 个插件，依赖检查通过。");
        }
        panel.Children.Add(Row(Command("安装或升级…",()=>Try(Install),true,110).Margin(0,0,6),Command("检查依赖",()=>Try(Refresh))));
        panel.Children.Add(status.Margin(0,8,0,3));
        panel.Children.Add(entries);
        Try(Refresh);
        return panel;
    }
}
