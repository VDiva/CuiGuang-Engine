using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CuiGuang.Core;
using CuiGuang.PlayKit.Effects;
using Microsoft.Win32;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

// The two small app hosts share the production editors without constructing Studio,
// opening a project, loading extension scripts, or starting the scene renderer.
public static class ArtApplication
{
    public static int Run(bool effects,string[] args)
    {
        try
        {
            var app=new Application { ShutdownMode=ShutdownMode.OnMainWindowClose };
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
                {Source=new Uri("/CuiGuang.Editor;component/Styles.xaml",UriKind.Relative)});
            return app.Run(new ArtWindow(effects,args));
        }
        catch(Exception ex)
        {
            if(args.Contains("--check"))File.WriteAllText("check-error.log",ex.ToString());
            else MessageBox.Show(ex.GetBaseException().Message,"淬光",MessageBoxButton.OK,MessageBoxImage.Error);
            return 1;
        }
    }
}

sealed partial class ArtWindow : Window
{
    readonly bool fx,checking;
    readonly string folder,brand,accent,ext;
    readonly Border stage=new();
    readonly StackPanel tabs=Row();
    readonly TextBlock detail=Text("",Soft,11.5);
    readonly DispatcherTimer pulse=new() { Interval=TimeSpan.FromMilliseconds(800) };
    readonly List<Sheet> pages=[];
    Sheet? selected;
    void TestLocation(Window window)
    {
        if(!checking)return;
        window.WindowStartupLocation=WindowStartupLocation.Manual;
        window.Left=-16000;window.Top=-16000;
        window.ShowActivated=false;window.ShowInTaskbar=false;
    }
    string RecentFile=>Path.Combine(folder,"recent.json");
    string Filter=>fx?"粒子特效|*.cgfx":"材质与实例|*.cgmat;*.cgmi";
    sealed class Sheet(string title,string? path,string extension,EditorPage page)
    {
        public string Title=title;
        public string? Path=path;
        public string Extension=extension;
        public EditorPage Page=page;
        public Window? Floating;
        public string? Recovery;
        public TextBlock Label=Text(title);
        public DateTime Stamp=path==null?default:File.GetLastWriteTimeUtc(path);
        public DateTime NextBackup=DateTime.UtcNow.AddSeconds(20);
        public bool Unsaved=path==null,Conflict;
        public bool Dirty=>Unsaved || Page.Dirty();
    }
    internal ArtWindow(bool effects,string[] args)
    {
        fx=effects; checking=args.Contains("--check");
        brand=fx?"淬光  VFX":"淬光  Material";
        accent=fx?"#FFB060":"#65DACA";
        ext=fx?".cgfx":".cgmat";
        folder=Path.Combine(checking?Path.GetFullPath("test-state"):
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CuiGuang",fx?"VFX":"Material");
        Directory.CreateDirectory(folder);
        Title=brand; Width=1460;Height=900;MinWidth=830;MinHeight=570;
        WindowStartupLocation=WindowStartupLocation.CenterScreen;
        TestLocation(this);
        UseLayoutRounding=true; FontFamily=new FontFamily("Microsoft YaHei UI");
        Foreground=B(Fg); Background=B(Dark);
        Button Cmd(string name,string tip,Action a)=>Btn(name,tip,()=>Guard(a));
        var bar=Row(Btn(Text(brand,accent,15,true),"起始页",()=>Select(null)),Line(),
            Cmd("新建","Ctrl+N",()=>New(0)),Cmd("打开","Ctrl+O",Pick),
            Cmd("保存","Ctrl+S",()=>SaveActive(false)),Cmd("另存为","Ctrl+Shift+S",()=>SaveActive(true)),Line(),
            Cmd("撤销","Ctrl+Z",()=>selected?.Page.Undo?.Invoke()),Cmd("重做","Ctrl+Y",()=>selected?.Page.Redo?.Invoke()));
        var right=Row(Cmd("命令  Ctrl+P","搜索命令、配置快捷键或工作区",Commands),
            Cmd("历史","历史记录与版本跳转",HistoryPanel),
            Cmd("素材库","共享素材、标签、收藏和打包",Library),
            Cmd("浮动","移到独立窗口，关闭窗口停靠回来",()=>{if(selected!=null) Float(selected);}),
            Cmd("关闭","Ctrl+W",()=>{if(selected!=null) CloseSheet(selected);}));
        var strip=new ScrollViewer { Content=tabs,VerticalScrollBarVisibility=ScrollBarVisibility.Disabled,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Hidden,Focusable=false };
        strip.PreviewMouseWheel+=(_,e)=>{strip.ScrollToHorizontalOffset(strip.HorizontalOffset-e.Delta);e.Handled=true;};
        var root=new DockPanel();
        void Add(UIElement what,Dock side){DockPanel.SetDock(what,side);root.Children.Add(what);}
        Add(Box(Docked(bar,right,new Border()).Margin(9),"#191C20",43),Dock.Top);
        Add(Box(strip,"#1E2024",34),Dock.Top);
        Add(Box(detail.Margin(12),"#191C20",26),Dock.Bottom);
        root.Children.Add(stage); Content=root;
        RestoreDesktop();
        AllowDrop=true;
        DragOver+=(_,e)=>{if(Files(e).Any()){e.Effects=DragDropEffects.Copy;e.Handled=true;}};
        Drop+=(_,e)=>{foreach(var path in Files(e)) Guard(()=>Open(path));};
        PreviewKeyDown+=Keys;
        Closing+=(_,e)=>{
            foreach(var sheet in pages.ToArray())
                if(!Confirm(sheet)){e.Cancel=true;return;}
            pulse.Stop();
            StopTools();
            foreach(var sheet in pages.ToArray()) Remove(sheet);
        };
        pulse.Tick+=(_,_)=>Tick();
        bool initialized=false;
        Loaded+=async (_,_)=>{
            if(initialized)return;
            initialized=true;
            if(checking)
            {
                try {await Verify(args); Application.Current.Shutdown(0);}
                catch(Exception e){File.WriteAllText("check-error.log",e.ToString());Application.Current.Shutdown(1);}
                return;
            }
            Select(null);
            foreach(var path in args.Where(a=>!a.StartsWith("--",StringComparison.Ordinal)))Guard(()=>Open(path));
            pulse.Start();
        };
    }

    IEnumerable<string> Files(DragEventArgs e)=>(e.Data.GetData(DataFormats.FileDrop) as string[]??[]).Where(Supports);
    bool Supports(string path)
    {
        var suffix=Path.GetExtension(path).ToLowerInvariant();
        return suffix==ext || !fx && suffix==".cgmi";
    }
    void Guard(Action a)
    {
        try{a();}
        catch(Exception e)
        {
            if(checking)throw;
            MessageBox.Show(this,e.GetBaseException().Message,brand,MessageBoxButton.OK,MessageBoxImage.Warning);
        }
    }

    void Keys(object sender,KeyEventArgs e)
    {
        if(e.OriginalSource is TextBox && e.Key is Key.Z or Key.Y or Key.A or Key.C or Key.V or Key.X)return;
        var command=Actions().FirstOrDefault(item=>Gesture(item).Matches(this,e));
        if(command!=null){e.Handled=true;Guard(command.Run);}
    }

    static EditorPage EffectPage(EffectsPanel panel)=>new(panel,()=>panel.IsDirty,panel.SaveAsset,null,panel.Undo,panel.Redo);
    void New(int index)
    {
        var title=(fx?FxPresets.Names[index]:GraphPanel.MaterialTemplates().ElementAt(index).Title)+"  ·  "+(pages.Count+1);
        EditorPage page;
        if(fx)page=EffectPage(EffectsPanel.FromPreset(index));
        else
        {
            var graph=GraphPanel.MaterialTemplates().ElementAt(index).Graph;
            var asset=new MaterialAsset(System.Numerics.Vector4.One,graph.Metallic,graph.Roughness,new(){[0]=graph.BuildSlot(null)})
                {Graphs=new(){[0]=graph}};
            page=new GraphPanel(asset,title).Page();
        }
        Add(new Sheet(title,null,ext,page));
    }

    void Pick()
    {
        var dialog=new OpenFileDialog{Filter=Filter,Multiselect=true};
        if(dialog.ShowDialog(this)==true)foreach(var file in dialog.FileNames)Open(file);
    }

    EditorPage LoadPage(string path,string? projectSource=null)
    {
        if(!Supports(path))throw new InvalidDataException("请选择 "+ext+" 文件。");
        if(fx)return EffectPage(new EffectsPanel(path));
        if(Path.GetExtension(path).Equals(".cgmi",StringComparison.OrdinalIgnoreCase))
        {
            var instance=MaterialInstanceAsset.Load(path);
            ProjectDatabase? db=null;
            if(instance.ParentId!="")
                for(var parent=Directory.GetParent(projectSource??path);parent!=null;parent=parent.Parent)
                    if(parent.Name.Equals("Assets",StringComparison.OrdinalIgnoreCase) && parent.Parent?.GetFiles("*.cgproject").FirstOrDefault() is {} project)
                    {db=ProjectDatabase.Open(project.FullName);break;}
            return new InstancePanel(instance,db).Page();
        }
        return new GraphPanel(MaterialAsset.Load(path),Path.GetFileName(path)).Page();
    }

    void Open(string path,bool recover=false)
    {
        path=Path.GetFullPath(path);
        if(pages.Find(d=>string.Equals(d.Path,path,StringComparison.OrdinalIgnoreCase)||d.Recovery==path) is {} found)
        {Select(found);return;}
        string? original=recover && File.Exists(path+".source")?File.ReadAllText(path+".source"):null;
        var sheet=new Sheet(Path.GetFileName(path),recover?null:path,Path.GetExtension(path).ToLowerInvariant(),LoadPage(path,original));
        if(recover){sheet.Recovery=path;sheet.Title="恢复 · "+sheet.Title;}
        else Remember(path);
        Add(sheet);
    }

    void Add(Sheet sheet){pages.Add(sheet);Select(sheet);}
    void Select(Sheet? sheet)
    {
        selected=sheet;
        stage.Child=null;
        if(sheet==null)stage.Child=StartPage();
        else if(sheet.Floating!=null)
        {
            stage.Child=Box(Btn("停靠  ·  "+sheet.Title,"返回标签",()=>sheet.Floating?.Close()).Margin(30,40),Dark);
            if(!checking)sheet.Floating.Activate();
        }
        else stage.Child=sheet.Page.Content;
        Title=sheet==null?brand:sheet.Title+"    —    "+brand;
        tabs.Children.Clear();
        var start=Btn("主页","模板、最近打开和自动恢复",()=>Select(null));
        Highlight(start,sheet==null);tabs.Children.Add(start);
        foreach(var d in pages)
        {
            var btn=Btn(d.Label,d.Path??d.Title,()=>Select(d));
            Highlight(btn,d==sheet);
            var row=Row(btn,Btn("×","关闭标签",()=>Guard(()=>CloseSheet(d)),25));
            row.MouseDown+=(_,e)=>{if(e.ChangedButton==MouseButton.Middle)Guard(()=>CloseSheet(d));};
            btn.MouseDoubleClick+=(_,_)=>Guard(()=>Float(d));
            tabs.Children.Add(row);
            if(d==sheet)row.Dispatcher.BeginInvoke(new Action(()=>row.BringIntoView()),DispatcherPriority.Loaded);
        }
        UpdateLabels();
    }

    void Float(Sheet sheet)
    {
        if(sheet.Floating!=null){sheet.Floating.Activate();return;}
        if(stage.Child==sheet.Page.Content)stage.Child=null;
        var win=new Window{Title=sheet.Title+"    —    "+brand,Owner=this,Width=1220,Height=760,MinWidth=650,MinHeight=450,
            Background=Background,Foreground=Foreground,FontFamily=FontFamily,UseLayoutRounding=true,Content=sheet.Page.Content};
        win.PreviewKeyDown+=(s,e)=>{
            if(!Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && e.Key!=Key.F11)return;
            if(selected!=sheet)Select(sheet);
            Keys(s,e);
        };
        sheet.Floating=win;
        sheet.Page.Content.LayoutTransform=new ScaleTransform(prefs.Zoom,prefs.Zoom);
        win.Closed+=(_,_)=>{win.Content=null;sheet.Page.Content.ClearValue(FrameworkElement.LayoutTransformProperty);sheet.Floating=null;if(pages.Contains(sheet))Select(sheet);};
        TestLocation(win);
        win.Show();
        Select(sheet);
    }

    void UpdateLabels()
    {
        foreach(var d in pages)d.Label.Text=(d.Conflict?"⚠  ":"")+(d.Floating!=null?"↗  ":"")+d.Title+(d.Dirty?"  *":"");
        detail.Text=selected==null?"Ctrl+N 新建     Ctrl+O 打开     可直接拖入资源文件":
            selected.Conflict?"源文件已变更，当前修改受到保护。请另存为副本。":
            (selected.Path??"尚未保存")+(selected.Recovery==null?"":"     ·     已保留恢复副本");
    }

    void SaveActive(bool copy){if(selected!=null)Save(selected,copy);}
    bool Save(Sheet sheet,bool copy)
    {
        string? path=sheet.Path;
        if(path!=null && File.GetLastWriteTimeUtc(path)!=sheet.Stamp)sheet.Conflict=true;
        if(copy || path==null || sheet.Conflict)
        {
            var picker=new SaveFileDialog{Filter="资源文件|*"+sheet.Extension,DefaultExt=sheet.Extension,
                FileName=Path.GetFileNameWithoutExtension(sheet.Title).Replace("·","-"),AddExtension=true,OverwritePrompt=true};
            if(picker.ShowDialog(sheet.Floating??this)!=true)return false;
            path=picker.FileName;
        }
        Commit(sheet,path);
        return true;
    }

    void Commit(Sheet sheet,string path)
    {
        if(!Path.GetExtension(path).Equals(sheet.Extension,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请保留文件扩展名 "+sheet.Extension);
        if(pages.Exists(d=>d!=sheet && string.Equals(d.Path,path,StringComparison.OrdinalIgnoreCase)))
            throw new IOException("文件已在另一个标签打开。");
        if(sheet.Conflict && string.Equals(sheet.Path,path,StringComparison.OrdinalIgnoreCase))throw new IOException("文件已被外部修改，请使用一个新文件名。");
        sheet.Page.Save(path);
        sheet.Stamp=File.GetLastWriteTimeUtc(path);
        sheet.Path=path;sheet.Title=Path.GetFileName(path);
        sheet.Conflict=sheet.Unsaved=false;
        ClearRecovery(sheet);Remember(path);Select(sheet);
    }

    bool Confirm(Sheet sheet)
    {
        if(!sheet.Dirty || checking)return true;
        var answer=MessageBox.Show(sheet.Floating??this,"是否保存「"+sheet.Title+"」的更改？",brand,MessageBoxButton.YesNoCancel);
        if(answer==MessageBoxResult.No)return true;
        if(answer!=MessageBoxResult.Yes)return false;
        try{return Save(sheet,false);}
        catch(Exception e){MessageBox.Show(this,e.Message,brand);return false;}
    }

    void CloseSheet(Sheet sheet){if(Confirm(sheet))Remove(sheet);}
    void Remove(Sheet sheet)
    {
        pages.Remove(sheet);sheet.Floating?.Close();sheet.Page.Dispose();ClearRecovery(sheet);
        if(selected==sheet)Select(pages.LastOrDefault());else Select(selected);
    }

    void ClearRecovery(Sheet d)
    {
        if(d.Recovery==null)return;
        try{File.Delete(d.Recovery);File.Delete(d.Recovery+".source");d.Recovery=null;}catch(IOException){}catch(UnauthorizedAccessException){}
    }
    void Backup(Sheet d)
    {
        d.NextBackup=DateTime.UtcNow.AddSeconds(30);
        if(!d.Dirty){ClearRecovery(d);return;}
        var path=d.Recovery??Path.Combine(folder,"draft-"+Guid.NewGuid().ToString("N")+d.Extension);
        if(d.Page.Content is EffectsPanel effect)effect.SaveRecovery(path);
        else ((CreativePanel)d.Page.Content).SaveDraft(path);
        d.Recovery=path;
        if(d.Path!=null && d.Extension==".cgmi")File.WriteAllText(path+".source",d.Path);
    }
    void Tick()
    {
        foreach(var d in pages)
        {
            try
            {
                if(DateTime.UtcNow>=d.NextBackup)Backup(d);
                if(d.Path==null || d.Conflict)continue;
                var stamp=File.GetLastWriteTimeUtc(d.Path);
                if(stamp==d.Stamp)continue;
                if(d.Dirty || !File.Exists(d.Path)){d.Conflict=true;continue;}
                var next=LoadPage(d.Path);
                var old=d.Page;d.Page=next;d.Stamp=stamp;
                if(d.Floating!=null)d.Floating.Content=next.Content;
                else if(selected==d)stage.Child=next.Content;
                old.Dispose();
            }
            catch(Exception ex){UpdateLabels();detail.Text="保留当前编辑内容 · "+ex.GetBaseException().Message;return;}
        }
        UpdateLabels();
    }
}
