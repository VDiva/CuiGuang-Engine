using System.Globalization;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using System.Numerics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelStudio
{
    Border toolDock=null!,infoDock=null!;
    Grid viewArea=null!;

    readonly List<ModelView> secondary=[];
    bool flipped,maximizedView;
    readonly Dictionary<long,string> historyNames=[];
    readonly Dictionary<string,string> hotkeys=[];
    string typedNumber="";
    sealed record LayoutSettings(double Tools,double Inspector,bool Left,bool Right,bool Reverse,bool Multi,bool Perspective,
        Dictionary<string,string> Hotkeys);
    string LayoutFile=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CuiGuang","ModelLayout.json");
    void SaveLayout()
    {
        var data=new LayoutSettings(toolDock.Width,infoDock.Width,toolDock.IsVisible,infoDock.IsVisible,flipped,
            secondary.Count!=0,view.Perspective,hotkeys);
        Directory.CreateDirectory(Path.GetDirectoryName(LayoutFile)!);
        File.WriteAllText(LayoutFile,JsonSerializer.Serialize(data));
        Tell("已保存个人布局和自定义快捷键。");
    }
    void RestoreLayout()
    {
        if(checking || !File.Exists(LayoutFile))return;
        try
        {
            if(JsonSerializer.Deserialize<LayoutSettings>(File.ReadAllText(LayoutFile)) is not {} layout)return;
            toolDock.Width=Math.Clamp(layout.Tools,184,320);infoDock.Width=Math.Clamp(layout.Inspector,272,430);
            toolDock.Visibility=layout.Left?Visibility.Visible:Visibility.Collapsed;
            infoDock.Visibility=layout.Right?Visibility.Visible:Visibility.Collapsed;
            if(layout.Reverse)FlipPanels();
            if(layout.Multi && secondary.Count==0)FourViews();
            if(layout.Perspective)Projection();
            foreach(var (key,value) in layout.Hotkeys)hotkeys[key]=value;
        }
        catch(Exception e){Tell("加载个人布局失败 · "+e.Message,true);}
    }
    Border SideBar(ScrollViewer contents,bool tools)
    {
        var dock=new DockPanel();
        var pane=new Border{Width=tools?198:288,Background=B(PanelBg),Child=dock};
        var thumb=new Thumb{Width=5,Cursor=Cursors.SizeWE,ToolTip="拖动调整宽度"};
        var track=new FrameworkElementFactory(typeof(Border));track.SetValue(Border.BackgroundProperty,B("#303945"));
        thumb.Template=new ControlTemplate(typeof(Thumb)){VisualTree=track};
        DockPanel.SetDock(thumb,tools?Dock.Right:Dock.Left);
        thumb.DragDelta+=(_,e)=>pane.Width=Math.Clamp(pane.Width+((tools!=flipped)?e.HorizontalChange:-e.HorizontalChange),
            tools?184:272,tools?320:430);
        dock.Children.Add(thumb);
        var title=Text(tools?"工具":"详细信息",Soft,11.5,true);
        var header=new Border{Child=Docked(title,Text("⠿",Soft,14),new Border()).Margin(10,3),
            Background=B("#1C2026"),Cursor=Cursors.SizeAll,ToolTip="拖到窗口另一侧停靠，双击折叠"};
        DockPanel.SetDock(header,Dock.Top);
        header.MouseLeftButtonDown+=(_,e)=>
        {
            if(e.ClickCount>1){Collapse(pane);return;}
            header.CaptureMouse();
        };
        header.MouseLeftButtonUp+=(_,e)=>
        {
            if(!header.IsMouseCaptured)return;
            header.ReleaseMouseCapture();
            double x=e.GetPosition(this).X;
            if((tools!=flipped && x>ActualWidth*.68) || (tools==flipped && x<ActualWidth*.32))FlipPanels();
        };
        dock.Children.Add(header);dock.Children.Add(contents);
        return pane;
    }
    void FlipPanels()
    {
        flipped=!flipped;
        DockPanel.SetDock(toolDock,flipped?Dock.Right:Dock.Left);DockPanel.SetDock(infoDock,flipped?Dock.Left:Dock.Right);
        DockPanel.SetDock(((DockPanel)toolDock.Child).Children[0],flipped?Dock.Left:Dock.Right);
        DockPanel.SetDock(((DockPanel)infoDock.Child).Children[0],flipped?Dock.Right:Dock.Left);
    }
    static void Collapse(UIElement panel)=>panel.Visibility=panel.Visibility==Visibility.Visible?Visibility.Collapsed:Visibility.Visible;
    void FullView()
    {
        maximizedView=!maximizedView;
        foreach(var panel in new FrameworkElement[]{toolDock,infoDock,timelinePanel})
            if(maximizedView){panel.Tag=panel.Visibility;panel.Visibility=Visibility.Collapsed;}
            else panel.Visibility=panel.Tag is Visibility old?old:Visibility.Visible;
        if(!maximizedView)RefreshPanel();
        UpdateLayout();view.Fit();
    }
    void FourViews()
    {
        if(secondary.Count!=0)
        {
            foreach(var v in secondary)v.ReleaseRenderer();
            secondary.Clear();while(viewArea.Children.Count>2)viewArea.Children.RemoveAt(2);
            viewArea.ColumnDefinitions.Clear();viewArea.RowDefinitions.Clear();UpdateLayout();view.Fit();return;
        }
        for(int i=0;i<2;i++){viewArea.ColumnDefinitions.Add(new());viewArea.RowDefinitions.Add(new());}
        foreach(var (name,yaw,pitch,col,row) in new[]{("正视",0f,0f,1,0),("侧视",MathF.PI*.5f,0f,0,1),("顶视",0f,1.569f,1,1)})
        {
            var mini=new ModelView{EngineEnabled=false,Yaw=yaw,Pitch=pitch,Margin=new(1),ToolTip="点击在主视图编辑"};
            mini.Sky.Visibility=Visibility.Collapsed;
            secondary.Add(mini);Grid.SetColumn(mini,col);Grid.SetRow(mini,row);viewArea.Children.Add(mini);
            mini.MouseLeftButtonDown+=(_,_)=>{Look(yaw,pitch);view.Fit();};
            mini.MouseWheel+=(_,e)=>{mini.Span=Math.Clamp(mini.Span*(e.Delta>0?.85f:1.18f),.03f,100000);mini.Camera();};
            var label=Text(name,Blue,12,true).Margin(8);label.VerticalAlignment=VerticalAlignment.Top;label.IsHitTestVisible=false;
            Grid.SetColumn(label,col);Grid.SetRow(label,row);viewArea.Children.Add(label);
        }
        UpdateLayout();Render();view.Fit();
        foreach(var v in secondary)v.Fit();
    }
    void Projection()
    {
        view.Perspective=!view.Perspective;view.Camera();
        Tell(view.Perspective?"透视投影 · 水平视角 46°":"正交投影");
    }
    void Pop(params (string Name,Action Action)[] items)
    {
        var menu=new ContextMenu{Placement=PlacementMode.MousePoint};
        foreach(var pair in items)
        {
            var item=new MenuItem{Header=pair.Name};
            item.Click+=(_,_)=>Guard(pair.Action);menu.Items.Add(item);
        }
        menu.IsOpen=true;
    }
    void SaveView(bool turnaround)
    {
        var dialog=new SaveFileDialog{InitialDirectory=assets,FileName=stem+(turnaround?"-三视图.png":"-渲染.png"),Filter="PNG|*.png",OverwritePrompt=true};
        if(dialog.ShowDialog(this)!=true)return;
        Stop();
        BitmapSource image;
        if(turnaround) image=view.Turnaround();
        else
        {
            view.FlushFrame();
            var bitmap=new RenderTargetBitmap(Math.Max(1,(int)view.ActualWidth),Math.Max(1,(int)view.ActualHeight),96,96,PixelFormats.Pbgra32);
            view.RenderPreview(bitmap);
            image=bitmap;
        }
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(image));
        using var file=File.Create(dialog.FileName);png.Save(file);
        Tell(turnaround?"已导出同一比例的正、侧、背三视图。":"已导出当前视口渲染图。");
    }
    void LayoutMenu()=>Pop(("渲染当前视图为 PNG",()=>SaveView(false)),("导出三视图 PNG",()=>SaveView(true)),
        ("正交 / 透视    5",Projection),("单视图 / 四视图    Ctrl+Alt+Q",FourViews),
        ("专注视口    F11",FullView),("折叠工具栏    T",()=>Collapse(toolDock)),("折叠属性栏    N",()=>Collapse(infoDock)),
        ("交换左右停靠",FlipPanels),("保存当前布局与按键",SaveLayout),("重置布局",()=>
        {
            if(maximizedView)FullView();if(flipped)FlipPanels();if(secondary.Count>0)FourViews();if(view.Perspective)Projection();
            toolDock.Visibility=infoDock.Visibility=Visibility.Visible;toolDock.Width=198;infoDock.Width=288;
            hotkeys.Clear();SaveLayout();
        }));
    void ContextActions()
    {
        if(stage==Stage.Mesh)
        {
            var entries=new List<(string,Action)>{("聚焦选区    F",FocusSelection),("单独显示 / 恢复",Isolate)};
            if(edgeMode)
            {
                entries.Add(("四边面自动配对",()=>Edit(model.PairQuads,"已配对四边面。")));
                entries.Add(("环切",()=>ApplyOperation("cut",.5f)));entries.Add(("倒角",()=>ApplyOperation("bevel",bevelWidth)));
            }
            else if(view.PartMode)entries.Add(("复制部件",Duplicate));
            else if(!pointMode)entries.Add(("挤出",Extrude));
            entries.Add(("搜索命令",()=>CommandSearch(false)));Pop([..entries]);
        }
        else CommandSearch(false);
    }

    IEnumerable<(string Label,Action Act)> Commands()
    {
        foreach(var (name,mode) in new[]{("网格建模",Stage.Mesh),("造型",Stage.Shape),("雕刻",Stage.Sculpt),("材质",Stage.Material),
            ("骨骼绑定",Stage.Rig),("权重绘制",Stage.Weight),("动画时间轴",Stage.Pose),("角色换装",Stage.Wardrobe),("物理",Stage.Physics)})
            yield return (name,()=>SetStage(mode));
        yield return ("UV 编辑",()=>Page(1));yield return ("修改器",()=>Page(2));yield return ("优化与 LOD",()=>Page(3));
        yield return ("表情与口型",()=>Page(4));yield return ("保存模型工程",()=>_=SaveProject());
        yield return ("历史记录",()=>CommandSearch(true));yield return ("四视图",FourViews);yield return ("透视投影",Projection);
        yield return ("局部显示",Isolate);yield return ("复制部件",Duplicate);
        foreach(var root in new[]{actions,inspector})
            foreach(var action in Inspect(root))yield return action;
        static IEnumerable<(string,Action)> Inspect(Panel panel)
        {
            foreach(UIElement child in panel.Children)
            {
                if(child is Button {IsEnabled:true,ToolTip:string label} b && label.Length>0)
                    yield return (label,()=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
                if(child is Panel nested)foreach(var entry in Inspect(nested))yield return entry;
            }
        }
    }
    void CommandSearch(bool history)
    {
        Stop();
        var dialog=new Window{Owner=this,WindowStartupLocation=WindowStartupLocation.CenterOwner,Width=448,Height=486,
            Title=history?"操作历史":"命令搜索",Background=B(PanelBg),Foreground=B(Fg),FontFamily=FontFamily,FontSize=13};
        var search=Field("");var list=new ListBox{Margin=new(2,6,2,4)};
        var panel=new DockPanel{Margin=new(12)};
        DockPanel.SetDock(search,Dock.Top);panel.Children.Add(search);
        var prompt=Note(history?"双击回到所选操作完成后的状态。":"输入关键词，回车执行。选中命令后按 Ctrl+Alt+字母绑定，保存布局可记住按键。");
        DockPanel.SetDock(prompt,Dock.Bottom);panel.Children.Add(prompt);
        panel.Children.Add(list);dialog.Content=panel;
        var all=Commands().DistinctBy(x=>x.Label).ToList();
        if(history)
        {
            all.Clear();
            for(int i=0;i<undo.Count;i++)
            {
                int remaining=i;
                string name=historyNames.GetValueOrDefault(undo[i].Version,"初始状态");
                all.Add(($"{i:D2}   {name}",()=>{while(undo.Count>remaining)History(false);}));
            }
            all.Reverse();
        }
        var results=all;
        void Filter()
        {
            results=all.Where(c=>c.Label.Contains(search.Text,StringComparison.OrdinalIgnoreCase)).ToList();
            list.ItemsSource=results.Select(c=>c.Label+(hotkeys.FirstOrDefault(p=>p.Value==c.Label).Key is {} k?"     Ctrl+Alt+"+k:"")).ToList();
            list.SelectedIndex=results.Count==0?-1:0;
        }
        Action? run=null;
        void Choose(){if(list.SelectedIndex>=0){run=results[list.SelectedIndex].Act;dialog.Close();}}
        search.TextChanged+=(_,_)=>Filter();list.MouseDoubleClick+=(_,_)=>Choose();
        dialog.PreviewKeyDown+=(_,e)=>
        {
            var key=e.Key==Key.System?e.SystemKey:e.Key;
            if(!history && Keyboard.Modifiers==(ModifierKeys.Control|ModifierKeys.Alt) && key is >=Key.A and <=Key.Z && list.SelectedIndex>=0)
            {
                hotkeys[key.ToString()]=results[list.SelectedIndex].Label;Filter();e.Handled=true;
            }
            else if(key==Key.Escape)dialog.Close();
            else if(key==Key.Enter)Choose();
            else if(key is Key.Down or Key.Up && results.Count>0)
            {
                list.SelectedIndex=Math.Clamp(list.SelectedIndex+(key==Key.Down?1:-1),0,results.Count-1);
                list.ScrollIntoView(list.SelectedItem);e.Handled=true;
            }
        };
        dialog.Loaded+=(_,_)=>search.Focus();Filter();dialog.ShowDialog();
        if(run!=null)Guard(run);
    }
    bool WorkspaceShortcut(KeyEventArgs e)
    {
        var key=e.Key==Key.System?e.SystemKey:e.Key;
        if(Keyboard.Modifiers==(ModifierKeys.Control|ModifierKeys.Alt))
        {
            if(hotkeys.TryGetValue(key.ToString(),out var label))
            {
                var command=Commands().FirstOrDefault(c=>c.Label==label);
                if(command.Act!=null)Guard(command.Act);else Tell("该命令在当前工作区不可用。",true);
            }
            else if(key==Key.Q)Guard(FourViews);
            else return false;
            return e.Handled=true;
        }
        if(Keyboard.Modifiers!=ModifierKeys.None)return false;
        Action? run=key switch{
            Key.Space when stage!=Stage.Pose=>()=>CommandSearch(false),Key.F3=>()=>CommandSearch(false),
            Key.F11=>FullView,Key.D5 or Key.NumPad5=>Projection,Key.T=>()=>Collapse(toolDock),
            Key.N=>()=>Collapse(infoDock),Key.OemQuestion or Key.Divide when stage==Stage.Mesh=>Isolate,_=>null};
        if(run==null)return false;
        Guard(run);return e.Handled=true;
    }
    bool TypeTransform(Key key)
    {
        if(key is >=Key.D0 and <=Key.D9)typedNumber+=(char)('0'+(int)key-(int)Key.D0);
        else if(key is >=Key.NumPad0 and <=Key.NumPad9)typedNumber+=(char)('0'+(int)key-(int)Key.NumPad0);
        else if(key is Key.OemMinus or Key.Subtract)typedNumber=typedNumber.StartsWith("-")?typedNumber[1..]:"-"+typedNumber;
        else if(key is Key.OemPeriod or Key.Decimal){if(!typedNumber.Contains('.'))typedNumber+=".";}
        else if(key==Key.Back){if(typedNumber.Length>0)typedNumber=typedNumber[..^1];}
        else return false;
        ApplyTyped();return true;
    }
    void ApplyTyped()
    {
        if(before==null)return;
        model=before.Model.Clone();falloff=null;moved=false;
        if(float.TryParse(typedNumber,NumberStyles.Float,CultureInfo.InvariantCulture,out float x) && float.IsFinite(x))
        {
            var unit=axis switch{1=>Vector3.UnitX,2=>Vector3.UnitY,3=>Vector3.UnitZ,_=>meshTool==TransformMode.Rotate?Vector3.UnitZ:Vector3.UnitX};
            if(meshTool==TransformMode.Move)Translate(unit*x);
            else if(meshTool==TransformMode.Rotate)Transform(unit*x,true);
            else if(x>0)Transform(Vector3.One+(axis==0?Vector3.One:unit)*(x-1),false);
            else {Render();Tell("缩放值须大于 0。",true);return;}
            moved=true;
        }
        Render();Tell("数值变换  "+typedNumber+"   ·   X / Y / Z 限轴   ·   回车确认");
    }
}
