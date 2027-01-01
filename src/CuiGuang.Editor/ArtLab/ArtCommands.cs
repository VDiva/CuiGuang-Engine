using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CuiGuang.PlayKit;
using CuiGuang.PlayKit.Effects;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

sealed partial class ArtWindow
{
    sealed record Tool(string Name, Key Key, Action Run, ModifierKeys Modifiers=ModifierKeys.Control);
    sealed record Layout(double Width,double Height,double Zoom,bool Maximized,GraphLayout? Graph=null,double[]? Effect=null);
    sealed class Preferences
    {
        public double Zoom {get;set;}=1;
        public Dictionary<string,Layout> Layouts {get;set;}=[];
        public Dictionary<string,string> Keys {get;set;}=[];
    }
    Preferences prefs=new();
    string PreferenceFile=>Path.Combine(folder,"desktop.json");
    readonly KeyGestureConverter gestures=new();
    void RestoreDesktop()
    {
        try {
            if(File.Exists(PreferenceFile) && JsonSerializer.Deserialize<Preferences>(File.ReadAllText(PreferenceFile)) is {Keys:not null,Layouts:not null} data)
                prefs=data;
        }catch(Exception e) when(e is IOException or JsonException or UnauthorizedAccessException){}
        Zoom(prefs.Zoom,false);
        // Change a value without having to hit the slider thumb. Leave unmodified wheel scrolling intact.
        AddHandler(Mouse.PreviewMouseWheelEvent,new MouseWheelEventHandler((_,e)=>{
            if(Keyboard.Modifiers is not (ModifierKeys.Shift or ModifierKeys.Control))return;
            var slider=Ancestor<Slider>(e.OriginalSource as DependencyObject);
            if(slider==null || !slider.IsEnabled)return;
            double step=slider.IsSnapToTickEnabled?slider.TickFrequency:Math.Max(.0001,(slider.Maximum-slider.Minimum)*.001);
            if(Keyboard.Modifiers==ModifierKeys.Shift)step*=10;
            slider.Value=Math.Clamp(slider.Value+step*Math.Sign(e.Delta),slider.Minimum,slider.Maximum);
            e.Handled=true;
        }),true);
    }
    static T? Ancestor<T>(DependencyObject? start) where T:DependencyObject
    {
        for(var obj=start;obj is Visual;obj=VisualTreeHelper.GetParent(obj))if(obj is T value)return value;
        return null;
    }
    void Persist()
    {
        string path=PreferenceFile+"."+Guid.NewGuid().ToString("N")+".tmp";
        File.WriteAllText(path,JsonSerializer.Serialize(prefs));
        File.Move(path,PreferenceFile,true);
    }
    void Zoom(double value,bool save=true)
    {
        prefs.Zoom=Math.Clamp(Math.Round(value,2),.75,1.6);
        ((FrameworkElement)Content).LayoutTransform=new ScaleTransform(prefs.Zoom,prefs.Zoom);
        foreach(var sheet in pages)
            if(sheet.Floating!=null)sheet.Page.Content.LayoutTransform=new ScaleTransform(prefs.Zoom,prefs.Zoom);
        if(save)Persist();
    }
    void LayoutSlot(string name,bool save)
    {
        if(save)
        {
            prefs.Layouts[name]=new(ActualWidth,ActualHeight,prefs.Zoom,WindowState==WindowState.Maximized,
                (selected?.Page.Content as GraphPanel)?.SnapshotWorkspace?.Invoke(),(selected?.Page.Content as EffectsPanel)?.WorkspaceRatios());
            Persist(); detail.Text="已保存布局  "+name;return;
        }
        if(!prefs.Layouts.TryGetValue(name,out var layout))throw new InvalidOperationException("请先保存布局 "+name);
        WindowState=WindowState.Normal;
        Width=Math.Clamp(layout.Width,MinWidth,Math.Max(MinWidth,SystemParameters.VirtualScreenWidth));
        Height=Math.Clamp(layout.Height,MinHeight,Math.Max(MinHeight,SystemParameters.VirtualScreenHeight));
        Zoom(layout.Zoom);
        if(layout.Graph!=null && selected?.Page.Content is GraphPanel graph)graph.LoadWorkspace?.Invoke(layout.Graph);
        if(layout.Effect!=null && selected?.Page.Content is EffectsPanel effect)effect.LoadWorkspace?.Invoke(layout.Effect);
        if(layout.Maximized)WindowState=WindowState.Maximized;
    }
    IEnumerable<Tool> Actions()
    {
        const ModifierKeys shift=ModifierKeys.Control|ModifierKeys.Shift;
        yield return new("命令搜索",Key.P,Commands);
        yield return new("回到主页",Key.Home,()=>Select(null));
        yield return new("新建",Key.N,()=>New(0));
        yield return new("打开文件",Key.O,Pick);
        yield return new("保存",Key.S,()=>SaveActive(false));
        yield return new("另存为",Key.S,()=>SaveActive(true),shift);
        yield return new("关闭当前标签",Key.W,()=>{if(selected!=null)CloseSheet(selected);});
        yield return new("撤销",Key.Z,()=>selected?.Page.Undo?.Invoke());
        yield return new("重做",Key.Y,()=>selected?.Page.Redo?.Invoke());
        yield return new("下个标签",Key.Tab,()=>{if(pages.Count>0)Select(pages[(pages.IndexOf(selected!)+1)%pages.Count]);});
        yield return new("素材库 · 搜索与打包",Key.L,Library);
        yield return new("历史记录",Key.H,HistoryPanel);
        yield return new("浮动或停靠文档",Key.D,()=>{if(selected?.Floating is {} w)w.Close();else if(selected!=null)Float(selected);},shift);
        yield return new("全屏预览  ·  Esc 退出",Key.F11,()=>MonitorPreview(true),ModifierKeys.None);
        yield return new("独立预览窗口  ·  可拖至副屏",Key.F11,()=>MonitorPreview(false));
        yield return new("保存对比图",Key.B,SaveReference,shift);
        yield return new("参考图与当前预览并排对比",Key.B,()=>MonitorPreview(false,true));
        yield return new("放大界面",Key.OemPlus,()=>Zoom(prefs.Zoom+.1));
        yield return new("缩小界面",Key.OemMinus,()=>Zoom(prefs.Zoom-.1));
        yield return new("界面恢复 100%",Key.D0,()=>Zoom(1));
        for(int i=0;i<3;i++)
        {
            string name=(i+1).ToString();
            yield return new("保存窗口布局 "+name,Key.D1+i,()=>LayoutSlot(name,true),shift);
            yield return new("切换窗口布局 "+name,Key.D1+i,()=>LayoutSlot(name,false));
        }
    }
    KeyGesture Gesture(Tool cmd)
    {
        if(prefs.Keys.TryGetValue(cmd.Name,out var chord))
            try{if(gestures.ConvertFromInvariantString(chord) is KeyGesture k)return k;}catch(Exception){}
        return new(cmd.Key,cmd.Modifiers);
    }
    Window Dialog(string title,double width=570,double height=550)
    {
        var window=new Window{Owner=selected?.Floating??this,Title=title,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Width=width,Height=height,MinWidth=390,MinHeight=300,Background=B(Dark),Foreground=B(Fg),FontFamily=FontFamily};
        TestLocation(window);
        return window;
    }
    static TextBox Entry(string value="",string hint="")=>new(){Text=value,ToolTip=hint,FontSize=14,Padding=new Thickness(9,6,9,6),
        Background=B("#15181D"),Foreground=B(Fg),BorderBrush=B("#394451"),CaretBrush=B(Fg)};
    void Commands()
    {
        var w=Dialog("命令与快捷键");
        var pane=new DockPanel{Margin=new Thickness(16)};
        var search=Entry("","输入命令名或快捷键");
        var commands=new ListBox{Background=B(Dark),Foreground=B(Fg),BorderThickness=new Thickness(0)};
        var tip=Text("输入命令名筛选，按 Enter 执行。",Soft);
        void Fill()
        {
            commands.Items.Clear();
            foreach(var action in Actions())
            {
                string combo=Gesture(action).GetDisplayStringForCulture(System.Globalization.CultureInfo.CurrentCulture);
                if(!(action.Name+" "+combo).Contains(search.Text.Trim(),StringComparison.OrdinalIgnoreCase))continue;
                commands.Items.Add(new ListBoxItem{Tag=action,Content=Docked(null,Text(combo,accent,12),Text(action.Name,Fg,13)).Margin(9,7),
                    HorizontalContentAlignment=HorizontalAlignment.Stretch});
            }
            if(commands.Items.Count>0)commands.SelectedIndex=0;
        }
        Tool? Active()=>(commands.SelectedItem as ListBoxItem)?.Tag as Tool;
        void Execute(){if(Active() is {} c){w.Close();Guard(c.Run);}}
        bool listening=false;
        var edit=Btn("更改快捷键","按下新组合键",()=>{listening=true;tip.Text="按下 Ctrl 组合键或功能键，Esc 取消。";});
        var reset=Btn("恢复默认","重置全部快捷键",()=>Guard(()=>{prefs.Keys.Clear();Persist();Fill();listening=false;tip.Text="快捷键已重置";}));
        var footer=Docked(null,Row(edit,reset),tip);
        DockPanel.SetDock(search,Dock.Top);pane.Children.Add(search);
        DockPanel.SetDock(footer,Dock.Bottom);pane.Children.Add(footer);pane.Children.Add(commands);
        commands.MouseDoubleClick+=(_,_)=>Execute();
        search.TextChanged+=(_,_)=>Fill();
        w.PreviewKeyDown+=(_,e)=>{
            if(e.Key==Key.Escape){w.Close();return;}
            if(listening)
            {
                e.Handled=true;
                if(e.Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift)return;
                if(Active() is not {} a)return;
                if(!Keyboard.Modifiers.HasFlag(ModifierKeys.Control)&&e.Key is not (>=Key.F1 and <=Key.F12))return;
                if(Actions().Any(c=>c.Name!=a.Name&&Gesture(c).Matches(w,e))){tip.Text="快捷键已被其他命令占用";return;}
                Guard(()=>{prefs.Keys[a.Name]=gestures.ConvertToInvariantString(new KeyGesture(e.Key,Keyboard.Modifiers))!;Persist();});
                listening=false;Fill();tip.Text="已更新";return;
            }
            if(e.Key==Key.Enter){e.Handled=true;Execute();}
            else if(e.Key is Key.Down or Key.Up && commands.Items.Count>0)
            {
                commands.SelectedIndex=Math.Clamp(commands.SelectedIndex+(e.Key==Key.Down?1:-1),0,commands.Items.Count-1);
                commands.ScrollIntoView(commands.SelectedItem);e.Handled=true;
            }
        };
        w.Content=pane;Fill();w.Loaded+=(_,_)=>search.Focus();
        if(checking){w.Show();w.UpdateLayout();w.Close();}else w.ShowDialog();
    }
    void HistoryPanel()
    {
        if(selected is not {} sheet)return;
        var (past,future)=sheet.Page.Content switch
        {
            EffectsPanel fxp=>fxp.EditHistory(),
            CreativePanel mat=>mat.EditHistory(),
            _=>(Array.Empty<string>(),Array.Empty<string>())
        };
        var w=Dialog("编辑历史 · "+sheet.Title,480,520);
        var panel=new StackPanel{Margin=new Thickness(16)};
        for(int i=future.Length;i>=-past.Length;i--)
        {
            int jump=i;
            var text=i==0?"当前版本":i<0?past[past.Length+i]:future[future.Length-i];
            var desc=i==0?"●":i<0?"撤销 "+(-i):"重做 "+i;
            var action=Btn(Row(Text(desc,accent,12,true).Margin(5,7,25,7),Text(text,Fg,13)),"切换到此版本",()=>{
                w.Close();
                Guard(()=>{for(int j=0;j<Math.Abs(jump);j++)(jump>0?sheet.Page.Redo:sheet.Page.Undo)?.Invoke();UpdateLabels();});
            });
            if(i==0){action.Background=B("#324051");w.Loaded+=(_,_)=>action.BringIntoView();}
            panel.Children.Add(action);
        }
        w.Content=Scroll(panel);w.ShowDialog();
    }

    static FrameworkElement? PreviewSource(DependencyObject root,bool engineOnly)
    {
        if(root is FrameworkElement {IsVisible:true} fe && (fe is EnginePreview || !engineOnly && fe is MaterialPreview or FxView))return fe;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            if(PreviewSource(VisualTreeHelper.GetChild(root,i),engineOnly) is {} preview)return preview;
        return null;
    }
    FrameworkElement LiveView()=>selected==null || (PreviewSource(selected.Page.Content,true)??PreviewSource(selected.Page.Content,false)) is not {} el ?
        throw new InvalidOperationException("请先打开带预览的文档。"):el;
    BitmapSource? comparison;
    void SaveReference()
    {
        var el=LiveView();
        var shot=new RenderTargetBitmap(Math.Max(1,(int)el.ActualWidth),Math.Max(1,(int)el.ActualHeight),96,96,PixelFormats.Pbgra32);
        shot.Render(el);shot.Freeze();comparison=shot;
        detail.Text="已固定参考图，按 Ctrl+B 对比";
    }
    Window? monitor;
    void MonitorPreview(bool full,bool compare=false)
    {
        if(compare&&comparison==null)throw new InvalidOperationException("请先按 Ctrl+Shift+B 保存参考图。");
        var view=LiveView();
        monitor?.Close();
        var w=monitor=Dialog("实时预览 · "+selected!.Title,960,640);
        var content=new Grid{Background=Brushes.Black};
        var mirror=new VisualBrush(view){Stretch=Stretch.Uniform};
        var canvas=new Border{Background=mirror};
        if(compare)
        {
            content.ColumnDefinitions.Add(new());content.ColumnDefinitions.Add(new());
            content.Children.Add(new Image{Source=comparison,Stretch=Stretch.Uniform,Margin=new Thickness(3)});
            Grid.SetColumn(canvas,1);
        }
        content.Children.Add(canvas);w.Content=content;
        if(full){w.WindowStyle=WindowStyle.None;w.WindowState=WindowState.Maximized;}
        w.PreviewKeyDown+=(_,e)=>{if(e.Key is Key.Escape or Key.F11)w.Close();};
        w.Closed+=(_,_)=>{mirror.Visual=null;if(monitor==w)monitor=null;};
        w.Show();
    }
    void StopTools(){monitor?.Close();library?.Close();}
}
