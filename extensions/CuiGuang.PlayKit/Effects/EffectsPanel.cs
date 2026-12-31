using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using CurvePath = System.Windows.Shapes.Path;

namespace CuiGuang.PlayKit.Effects;

public sealed class EffectsPanel : UserControl
{
    static readonly Brush Back=Ink(20,22,26), Pane=Ink(36,39,45), Edge=Ink(57,62,71),
        Mint=Ink(105,189,252), White=Ink(229,233,239), Dim=Ink(165,175,190), Active=Ink(41,79,113);
    static readonly Brush[] Accents=[Ink(241,181,92),Ink(106,185,249),Ink(134,213,164),Ink(196,151,245)];
    static readonly string[] Stages=["发射器","运动","生命周期","渲染"];
    static readonly string[] Shapes=["点","球面","圆锥","立方体","网格表面"];
    static readonly string[] Paths=["固定","环绕","挥砍"];
    static readonly string[] Styles=["辉光","烟雾","速度拖尾","连续飘带","地面贴花","冲击波","晶体溶解","星芒"];
    readonly FxView view=new();
    readonly ComboBox presets=new(){ MinWidth=126 };
    readonly Canvas nodes=new(){ Height=190,MinWidth=496, Background=Back, VerticalAlignment=VerticalAlignment.Top };
    readonly Canvas tracks=new(){ MinWidth=300, Background=Back, ClipToBounds=true, Cursor=Cursors.Cross, VerticalAlignment=VerticalAlignment.Top };
    readonly Line playhead=new(){Stroke=White, StrokeThickness=1.5, IsHitTestVisible=false};
    readonly StackPanel stack=new(){ Margin=new Thickness(4) };
    readonly ScrollViewer overview=new(){ VerticalScrollBarVisibility=ScrollBarVisibility.Auto, Background=Pane };
    readonly List<TextBlock> layerLabels=[];
    readonly StackPanel properties=new(){ Margin=new Thickness(12,9,12,16) };
    readonly ScrollViewer inspector=new(){ VerticalScrollBarVisibility=ScrollBarVisibility.Auto, Background=Pane };
    readonly TextBlock status=Label("",Dim), counter=Label("",Dim);
    readonly Slider timeline=new(){ Minimum=0 };
    readonly Dictionary<int,FxGraph> drafts=[];
    readonly Stopwatch time=new();
    readonly DispatcherTimer timer=new(){ Interval=TimeSpan.FromMilliseconds(1000.0/45) };
    readonly Button play,showStack,graphTab,tracksTab;
    readonly ScrollViewer flow=new(){Background=Back, HorizontalScrollBarVisibility=ScrollBarVisibility.Auto, VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    readonly bool assetMode;
    byte[] saved=[];
    bool? dirty;
    FxGraph graph=null!;
    int row, column, solo=-1;
    float speed=1;
    bool playing=true, repeat=true, updating, compact, showOverview;
    double pitch;

    static Brush Ink(byte r, byte g, byte b)
    {
        var brush=new SolidColorBrush(Color.FromRgb(r,g,b)); brush.Freeze(); return brush;
    }
    static TextBlock Label(string text,Brush? color=null,double size=12)=>new()
    {
        Text=text, Foreground=color??White,FontSize=size,VerticalAlignment=VerticalAlignment.Center,
        Margin=new Thickness(2,3,2,3), TextTrimming=TextTrimming.CharacterEllipsis
    };
    static Button Act(string text,Action go,bool accent=false)
    {
        var b=new Button { Content=text,Padding=new Thickness(9,4,9,4),Margin=new Thickness(2,2,2,2),
            Foreground=White,Background=accent?Active:Edge,BorderThickness=new Thickness(0),Cursor=Cursors.Hand };
        b.Click+=(_,_)=>go();
        return b;
    }
    static ComboBox Choices(IEnumerable<string> labels,int index, Action<int> select)
    {
        var box=new ComboBox { ItemsSource=labels, SelectedIndex=index,
            Padding=new Thickness(6,4,4,4), Margin=new Thickness(2,2,2,2) };
        box.SelectionChanged+=(_,_)=>{if (box.SelectedIndex>=0) select(box.SelectedIndex);};
        return box;
    }
    static void Put(Panel parent,UIElement item,int col=0,int row=0)
    {
        Grid.SetColumn(item,col); Grid.SetRow(item,row); parent.Children.Add(item);
    }
    static void DockItem(DockPanel bar,UIElement item,Dock dock=Dock.Left)
    {
        DockPanel.SetDock(item,dock); bar.Children.Add(item);
    }
    static GridSplitter Split(GridResizeDirection direction)=>new()
    {
        ResizeDirection=direction, ResizeBehavior=GridResizeBehavior.PreviousAndNext, Background=Back,
        HorizontalAlignment=HorizontalAlignment.Stretch,VerticalAlignment=VerticalAlignment.Stretch,
        Cursor=direction==GridResizeDirection.Columns?Cursors.SizeWE:Cursors.SizeNS,
        ToolTip="拖动调整面板大小"
    };
    static TextBlock Head(string text)
    {
        var head=Label(text,White); head.FontWeight=FontWeights.SemiBold;
        head.Margin=new Thickness(6,7,6,7); return head;
    }
    public EffectsPanel() : this((FxGraph?)null) { }
    public EffectsPanel(string path) : this(FxGraph.Load(path)) { }
    EffectsPanel(FxGraph? asset)
    {
        assetMode=asset!=null;
        // Keep the same controls in the standalone preview and an embedded editor tab.
        Resources=(ResourceDictionary)XamlReader.Parse(ControlStyles);
        FontSize=12;
        Background=Back; Foreground=White;
        FontFamily=new FontFamily("Microsoft YaHei UI");
        var root=new DockPanel{Margin=new Thickness(4),ClipToBounds=true};
        var tools=new WrapPanel {Margin=new Thickness(0,0,0,4), Background=Pane};
        DockItem(root,tools,Dock.Top);
        DockItem(root,status,Dock.Bottom);
        var work=new Grid();
        DockItem(root,work);
        var left=new ColumnDefinition{Width=new GridLength(1.85,GridUnitType.Star),MinWidth=168,MaxWidth=320};
        work.ColumnDefinitions.Add(left);
        var gutter=new ColumnDefinition{Width=new GridLength(5)};
        work.ColumnDefinitions.Add(gutter);
        work.ColumnDefinitions.Add(new(){Width=new GridLength(6,GridUnitType.Star),MinWidth=300});
        work.ColumnDefinitions.Add(new(){Width=new GridLength(5)});
        work.ColumnDefinitions.Add(new(){Width=new GridLength(2.55,GridUnitType.Star),MinWidth=195,MaxWidth=420});
        var grid=new Grid();
        grid.RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star),MinHeight=92});
        grid.RowDefinitions.Add(new(){Height=new GridLength(5)});
        grid.RowDefinitions.Add(new(){Height=new GridLength(.75,GridUnitType.Star),MinHeight=132});
        overview.Content=stack; inspector.Content=properties;
        Put(work,overview); Put(work,Split(GridResizeDirection.Columns),1);
        Put(work,grid,2); Put(work,Split(GridResizeDirection.Columns),3); Put(work,inspector,4);
        Put(grid,Split(GridResizeDirection.Rows),0,1);
        Put(tools,Head("粒子特效"));
        showStack=Act("系统概览",()=>ShowOverview(!showOverview));
        showStack.Visibility=Visibility.Collapsed; showStack.MinWidth=66; Put(tools,showStack);
        var lastWidth=left.Width;
        work.SizeChanged+=(_,e)=>{
            bool narrow=e.NewSize.Width<800;
            if(narrow==compact)return;
            if(narrow)lastWidth=left.Width;
            compact=narrow;
            left.MinWidth=narrow?0:168;
            left.Width=narrow?new GridLength(0):lastWidth;
            gutter.Width=new GridLength(narrow?0:5);
            Grid.SetColumn(overview,narrow?4:0);
            showStack.Visibility=narrow?Visibility.Visible:Visibility.Collapsed;
            ShowOverview(false);
        };
        foreach(string name in FxPresets.Names) presets.Items.Add(name);
        if(assetMode) presets.Items.Add("替换为预设…");
        presets.Margin=new Thickness(2); presets.Padding=new Thickness(6,4,4,4); Put(tools,presets);
        presets.SelectionChanged+=(_,_)=>{
            int i=presets.SelectedIndex;
            if(i<0) return;
            if(assetMode)
            {
                if(i<FxPresets.Names.Count)
                {
                    SetGraph(FxPresets.Create(i));
                    presets.SelectedIndex=FxPresets.Names.Count;
                }
                return;
            }
            if(!drafts.TryGetValue(i,out var value)) drafts.Add(i,value=FxPresets.Create(i));
            SetGraph(value);
        };
        Put(tools,Act("＋ 发射器",()=>Guard(()=>{
            graph.Add("粒子 "+(graph.Layers.Count+1),FxStyle.Glow);
            solo=-1; row=graph.Layers.Count-1; column=0; Refresh(); Reveal();
        }),true));
        Put(tools,Act("移除",()=>Guard(()=>{ graph.Remove(row); solo=-1; row=Math.Min(row,graph.Layers.Count-1); Refresh(); })));
        if(!assetMode)
        {
            Put(tools,Act("打开",()=>Guard(()=>{
                var open=new OpenFileDialog{ Filter="淬光特效|*.cgfx|JSON|*.json" };
                if(open.ShowDialog()==true) OpenGraph(open.FileName);
            })));
            Put(tools,Act("另存为",()=>Guard(()=>{
                var save=new SaveFileDialog{Filter="淬光特效|*.cgfx",DefaultExt=".cgfx",FileName="效果.cgfx"};
                if(save.ShowDialog()==true) { SaveGraph(save.FileName); status.Text="已保存  ·  "+System.IO.Path.GetFileName(save.FileName); }
            })));
        }
        Put(tools,Act("网格",()=>{view.GridVisible=!view.GridVisible; view.InvalidateVisual();}));
        Put(tools,Act("全局",()=>Choose(row,-1)));
        Put(grid,view);
        counter.Margin=new Thickness(11,7,0,0); counter.VerticalAlignment=VerticalAlignment.Top; counter.IsHitTestVisible=false;
        Put(grid,counter);
        var hint=Label("拖动旋转视角    ·    滚轮缩放    ·    双击复位",Dim,11);
        hint.Margin=new Thickness(11,0,0,9); hint.VerticalAlignment=VerticalAlignment.Bottom; hint.IsHitTestVisible=false;
        Put(grid,hint);
        var lower=new DockPanel{Background=Pane};
        Put(grid,lower,0,2);
        var transport=new DockPanel{Margin=new Thickness(2)};
        DockItem(lower,transport,Dock.Top);
        play=Act("暂停",()=>{ playing=!playing; if(playing && view.Seconds>=graph.Duration) Seek(0); State(); },true);
        DockItem(transport,play);
        DockItem(transport,Act("重播",()=>{Seek(0); playing=true;State();}));
        DockItem(transport,Choices(["循环","单次"],0,i=>repeat=i==0),Dock.Right);
        DockItem(transport,Choices(["¼ 倍","½ 倍","1 倍","2 倍"],2,i=>speed=(float)Math.Pow(2,i-2)),Dock.Right);
        timeline.Margin=new Thickness(8,0,8,0); timeline.VerticalAlignment=VerticalAlignment.Center;
        timeline.IsMoveToPointEnabled=true;
        timeline.ValueChanged+=(_,_)=>{ if(!updating){playing=false;State();Seek((float)timeline.Value);} };
        DockItem(transport,timeline);
        var tabs=new DockPanel{LastChildFill=false};
        graphTab=Act("节点图",()=>SetTimeline(false),true);
        tracksTab=Act("时间轴",()=>SetTimeline(true));
        DockItem(tabs,graphTab); DockItem(tabs,tracksTab);
        DockItem(tabs,Act("下一帧",()=>Step(1)),Dock.Right);
        DockItem(tabs,Act("上一帧",()=>Step(-1)),Dock.Right);
        DockItem(lower,tabs,Dock.Top);
        flow.Content=nodes; DockItem(lower,flow);
        nodes.SizeChanged+=(_,_)=>DrawGraph();
        tracks.SizeChanged+=(_,_)=>DrawTracks();
        tracks.MouseLeftButtonDown+=(_,e)=>{
            var point=e.GetPosition(tracks);
            int lane=(int)Math.Floor((point.Y-24)/32);
            if((uint)lane<graph.Layers.Count)Choose(lane,0);
            if(point.X<TrackStart)return;
            tracks.CaptureMouse(); Scrub(point.X); e.Handled=true;
        };
        tracks.MouseMove+=(_,e)=>{if(tracks.IsMouseCaptured)Scrub(e.GetPosition(tracks).X);};
        tracks.MouseLeftButtonUp+=(_,_)=>tracks.ReleaseMouseCapture();
        Content=root;
        if(asset==null) presets.SelectedIndex=0;
        else
        {
            presets.SelectedIndex=FxPresets.Names.Count;
            SetGraph(asset);
        }
        saved=graph.Snapshot(); dirty=false;
        timer.Tick+=(_,_)=>{
            float dt=(float)time.Elapsed.TotalSeconds; time.Restart();
            float next=view.Seconds+Math.Min(.12f,dt)*speed;
            if(next>=graph.Duration)
            {
                if(repeat) next%=graph.Duration;
                else {next=graph.Duration; playing=false;State();}
            }
            Seek(next);
        };
        Loaded+=(_,_)=>State();
        IsVisibleChanged+=(_,_)=>State();
        Unloaded+=(_,_)=>{timer.Stop();time.Stop();};
    }

    // Only graph edits invalidate the cached comparison. Scrubbing, zooming and playback are view state.
    public bool IsDirty => dirty ??= !saved.AsSpan().SequenceEqual(graph.Snapshot());
    public static void CreateAsset(string path)=>FxPresets.Create(0).WriteFile(path,false);
    public void SaveAsset(string path)
    {
        saved=graph.WriteFile(path,true);
        dirty=false;
    }
    public void OpenGraph(string path)
    {
        var data=FxGraph.Load(path);
        int custom=FxPresets.Names.Count;
        if(!assetMode)
        {
            drafts[custom]=data;
            if(presets.Items.Count==custom) presets.Items.Add("我的效果");
        }
        presets.SelectedIndex=custom; SetGraph(data);
        saved=graph.Snapshot(); dirty=false;
        status.Text="已载入  ·  "+System.IO.Path.GetFileName(path);
    }
    public void SaveGraph(string path)=>SaveAsset(path);
    public void ShowPreset(int index)
    {
        if((uint)index>=FxPresets.Names.Count) throw new ArgumentOutOfRangeException(nameof(index));
        presets.SelectedIndex=index;
    }
    void SetGraph(FxGraph data)
    {
        graph=view.Graph=data; row=0; column=0; solo=-1;
        Seek(Math.Min(.74f,data.Duration*.3f)); Refresh();
    }
    void State()
    {
        play.Content=playing?"暂停":"播放";
        if(IsLoaded && IsVisible && playing){time.Restart();timer.Start();}
        else {timer.Stop(); time.Stop();}
    }
    void Seek(float seconds)
    {
        view.Seconds=Math.Clamp(seconds,0,graph.Duration);
        updating=true;
        timeline.Maximum=graph.Duration;
        timeline.Value=view.Seconds;
        updating=false;
        Preview();
    }
    void Preview()
    {
        if(view.Graph!=graph)
        {
            view.Graph.Duration=graph.Duration;
            view.Graph.Seed=graph.Seed;
        }
        var scope=solo<0?"预览":$"独显  {graph.Layers[solo].Name}";
        counter.Text=$"{scope}     {view.Seconds:0.00} / {graph.Duration:0.00} s     ·     {view.RefreshParticles()} 粒子";
        if(flow.Content==tracks) MovePlayhead();
    }
    void Edited(){dirty=null;DrawTracks();Preview();}
    void Guard(Action action)
    {
        try{action();}
        catch(Exception ex){status.Text="操作未完成  ·  "+ex.GetBaseException().Message;}
    }
    void Refresh(bool edited=true)
    {
        if(edited)dirty=null;
        ShowOverview(false);
        // Solo is a preview mask. Keep original input indices, including links across rows.
        view.Graph=solo<0 ? graph : new FxGraph
        {
            Layers=graph.Layers.Select((layer,i)=>i==solo?layer:new FxLayer
            {
                Emit=layer.Emit, Move=layer.Move, Life=layer.Life, Draw=new FxOutput{Enabled=false}
            }).ToList()
        };
        DrawStack(); DrawGraph(); DrawTracks(); Inspect(); inspector.ScrollToTop(); Preview(); Hint();
    }
    void ShowOverview(bool open)
    {
        showOverview=compact && open;
        overview.Visibility=!compact || open ? Visibility.Visible:Visibility.Collapsed;
        inspector.Visibility=showOverview?Visibility.Collapsed:Visibility.Visible;
        showStack.Content=showOverview?"参数":"系统概览";
    }
    void Choose(int layer,int stage)
    {
        row=layer; column=stage;
        Refresh(false);
    }
    void Reveal()
    {
        if(flow.Content==nodes)
            nodes.BringIntoView(new Rect(Math.Max(0,column)*pitch,row*52,pitch,52));
        else tracks.BringIntoView(new Rect(0,24+row*32,90,32));
    }
    void ToggleOutput(int index)
    {
        var draw=graph.Layers[index].Draw;
        draw.Enabled=!draw.Enabled;
        if(index==solo)solo=-1;
        bool keepOpen=showOverview;
        Refresh();
        ShowOverview(keepOpen);
    }
    void DrawStack()
    {
        stack.Children.Clear(); layerLabels.Clear();
        Put(stack,Head($"系统概览     {graph.Layers.Count} / {FxGraph.MaxLayers}"));
        Put(stack,Act("系统参数",()=>Choose(row,-1),column==-1));
        for(int i=0;i<graph.Layers.Count;i++)
        {
            int index=i;
            var item=graph.Layers[i];
            var line=new DockPanel();
            var enabled=Act(item.Draw.Enabled?"开":"关",()=>ToggleOutput(index));
            enabled.ToolTip="启用或关闭此渲染输出，随资产保存";
            enabled.Padding=new Thickness(6,4,6,4);
            enabled.Foreground=item.Draw.Enabled?Accents[2]:Dim;
            DockItem(line,enabled,Dock.Right);
            var isolate=Act("独",()=>{
                bool keepOpen=showOverview;
                solo=solo==index?-1:index;
                Refresh(false); ShowOverview(keepOpen);
            },solo==index);
            isolate.IsEnabled=item.Draw.Enabled;
            isolate.Padding=enabled.Padding;
            isolate.ToolTip="仅预览此输出，再次点击恢复全部。不会改动资产。";
            DockItem(line,isolate,Dock.Right);
            var select=Act("",()=>{Choose(index,0); Reveal();},row==index && column>=0);
            select.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            select.Padding=new Thickness(5,0,4,0);
            var label=Label(item.Name,item.Draw.Enabled && (solo<0 || solo==i)?White:Dim);
            label.ToolTip=item.Name;
            layerLabels.Add(label);
            var summary=new StackPanel();
            var details=Label($"{Shapes[(int)item.Emit.Shape]}  ·  {Styles[(int)item.Draw.Style]}",Dim,10);
            details.Margin=new Thickness(2,0,2,3);
            label.Margin=new Thickness(2,3,2,0);
            Put(summary,label); Put(summary,details);
            select.Content=summary;
            DockItem(line,select);
            Put(stack,line);
        }
        Put(stack,Head($"模块栈     {row+1:00}"));
        for(int c=0;c<4;c++)
        {
            int stage=c;
            var module=Act(Stages[c],()=>{Choose(row,stage); Reveal();},column==c);
            module.HorizontalContentAlignment=HorizontalAlignment.Left;
            module.BorderThickness=new Thickness(3,0,0,0); module.BorderBrush=Accents[c];
            if(c>0 && graph.Layers[row].Source(c)!=row)
                module.ToolTip="输入来自  "+graph.Layers[graph.Layers[row].Source(c)].Name;
            Put(stack,module);
        }
    }
    void Step(int direction)
    {
        playing=false; State(); Seek(view.Seconds+direction/30f);
    }
    void Hint()=>status.Text=flow.Content==tracks
        ? "拖动定位    ·    选择轨道编辑发射参数    ·    浅色段表示粒子寿命    ·    每帧 1/30 秒"
        : "点击模块编辑参数    ·    拖动右侧圆点连接下一列节点    ·    独显只影响预览";
    void SetTimeline(bool active)
    {
        flow.Content=active?tracks:nodes;
        tracksTab.Background=active?Active:Edge;
        graphTab.Background=active?Edge:Active;
        if(active)DrawTracks(); else DrawGraph();
        flow.ScrollToHome(); Hint();
    }
    const double TrackStart=86;
    double TrackWidth=>Math.Max(tracks.MinWidth,tracks.ActualWidth)-TrackStart-18;
    void Scrub(double x)
    {
        playing=false; State(); Seek((float)((x-TrackStart)/TrackWidth*graph.Duration));
    }
    void MovePlayhead()=>playhead.X1=playhead.X2=TrackStart+view.Seconds/graph.Duration*TrackWidth;
    void DrawTracks()
    {
        if(flow.Content!=tracks)return;
        tracks.Children.Clear();
        tracks.Height=24+graph.Layers.Count*32;
        void Place(UIElement el,double x,double y)
        {
            Canvas.SetLeft(el,x); Canvas.SetTop(el,y); tracks.Children.Add(el);
        }
        int ticks=Math.Clamp((int)(TrackWidth/65),2,10);
        for(int i=0;i<=ticks;i++)
        {
            double x=TrackStart+i*TrackWidth/ticks;
            Place(Label($"{graph.Duration*i/ticks:0.##}",Dim,10),x-9,1);
            Place(new Line{Y2=tracks.Height-22,Stroke=Edge},x,22);
        }
        for(int i=0;i<graph.Layers.Count;i++)
        {
            var layer=graph.Layers[i];
            double y=24+i*32;
            var label=Label(layer.Name,row==i?Mint:White);
            label.MaxWidth=TrackStart-10; label.ToolTip=layer.Name; Place(label,5,y+3);
            var emission=layer.Emit;
            if(emission.Delay>graph.Duration || emission.Burst==0 && emission.Rate==0)continue;
            double x=TrackStart+TrackWidth*emission.Delay/graph.Duration;
            double span=emission.Rate>0?Math.Min(emission.Duration,graph.Duration-emission.Delay):0;
            var accent=Accents[i%Accents.Length];
            double total=Math.Min(span+emission.Lifetime,graph.Duration-emission.Delay);
            Place(new Border{Background=accent,Opacity=.2,Height=18,Width=total*TrackWidth/graph.Duration},x,y+6);
            var band=new Border
            {
                Background=accent,Height=18,
                Width=Math.Max(3,span*TrackWidth/graph.Duration),
                Opacity=row==i?.95:.55,CornerRadius=new CornerRadius(3),
                ToolTip=$"{layer.Name}    延迟 {emission.Delay:0.##} s    发射 {span:0.##} s    爆发 {emission.Burst}"
            };
            Place(band,x,y+6);
        }
        playhead.Y2=tracks.Height; MovePlayhead(); tracks.Children.Add(playhead);
    }

    Point Socket(int i,int c,bool output)=>new((c+(output?1:0))*pitch+(output?-15:15),i*52+26);
    static PathGeometry Link(Point a,Point b)
    {
        double reach=Math.Max(15,Math.Abs(b.X-a.X)*.65);
        var segment=new BezierSegment(new(a.X+reach,a.Y),new(b.X-reach,b.Y),b,true);
        return new PathGeometry([new PathFigure(a,[segment],false)]);
    }
    void DrawGraph()
    {
        if(flow.Content!=nodes)return;
        nodes.Children.Clear();
        pitch=Math.Max(nodes.MinWidth,nodes.ActualWidth)/4;
        nodes.Height=Math.Max(108,graph.Layers.Count*52+3);
        void Place(UIElement el,double x,double y)
        {
            Canvas.SetLeft(el,x); Canvas.SetTop(el,y); nodes.Children.Add(el);
        }
        for(int i=0;i<graph.Layers.Count;i++)
        for(int c=1;c<=3;c++)
        {
            int from=graph.Layers[i].Source(c);
            var line=new CurvePath{ Data=Link(Socket(from,c-1,true),Socket(i,c,false)),Stroke=from==i?Dim:Mint,StrokeThickness=1.7 };
            nodes.Children.Add(line);
        }
        for(int i=0;i<graph.Layers.Count;i++)
        for(int c=0;c<4;c++)
        {
            int r=i,col=c;
            var layer=graph.Layers[i]; bool chosen=row==i && column==c;
            var caption=c switch {0=>layer.Name,1=>$"重力 {layer.Move.Gravity:0.0}",2=>$"{layer.Life.Start}",_=>layer.Draw.Enabled?Styles[(int)layer.Draw.Style]:"已关闭"};
            var text=new StackPanel{Margin=new Thickness(7,0,6,0),VerticalAlignment=VerticalAlignment.Center};
            var name=Label(Stages[c],Accents[c],10); name.Margin=new Thickness(0); text.Children.Add(name);
            var val=Label(caption,White,12); val.Margin=new Thickness(0);text.Children.Add(val);
            var card=new Border { Width=pitch-30,Height=43,Background=chosen?Active:Pane,
                BorderBrush=chosen?Mint:Edge, BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(5),Child=text,Cursor=Cursors.Hand };
            card.MouseLeftButtonDown+=(_,e)=>{Choose(r,col);e.Handled=true;};
            var pos=Socket(r,col,false); Place(card,pos.X,pos.Y-21.5);
            if(c>0) Place(new Ellipse{Fill=Dim,Width=7,Height=7,IsHitTestVisible=false},pos.X-3.5,pos.Y-3.5);
            if(c==3) continue;
            var socket=Socket(r,col,true);
            var jack=new Ellipse{Width=12,Height=12,Stroke=Back,StrokeThickness=2,Fill=Mint,Cursor=Cursors.Cross};
            Place(jack,socket.X-6,socket.Y-6);
            var cable=new CurvePath{Stroke=Mint,StrokeThickness=2.4,IsHitTestVisible=false};
            jack.MouseLeftButtonDown+=(_,e)=>{
                nodes.Children.Add(cable); jack.CaptureMouse(); e.Handled=true;
                status.Text="释放到下一列中的任一节点。";
            };
            jack.MouseMove+=(_,e)=>{if(jack.IsMouseCaptured)cable.Data=Link(socket,e.GetPosition(nodes));};
            jack.LostMouseCapture+=(_,_)=>nodes.Children.Remove(cable);
            jack.MouseLeftButtonUp+=(_,e)=>{
                if(!jack.IsMouseCaptured)return;
                var p=e.GetPosition(nodes); jack.ReleaseMouseCapture();
                int dest=(int)Math.Floor(p.Y/52);
                if((uint)dest<graph.Layers.Count && Math.Abs(p.X-(col+1.5)*pitch)<=pitch*.5)
                {
                    graph.Connect(dest,col+1,r); row=dest; column=col+1; Refresh();
                }
                else status.Text="已取消连线。";
            };
        }
    }

    void Inspect()
    {
        properties.Children.Clear();
        void Add(UIElement el)=>properties.Children.Add(el);
        void Heading(string title)
        {
            var head=Label(title,Mint,15); head.FontWeight=FontWeights.Bold; head.Margin=new Thickness(2,2,2,8); Add(head);
        }
        void Select(string title,string[] names,int index, Action<int> assign)
        {
            Add(Label(title,Dim));
            Add(Choices(names,index,i=>{assign(i);Refresh();}));
        }
        void Number(string caption,float current,double min,double max,Action<float> assign,bool integer=false)
        {
            var readout=Label("",White); readout.HorizontalAlignment=HorizontalAlignment.Right;
            var bar=new DockPanel { Margin=new Thickness(0,4,0,0) };
            DockItem(bar,readout,Dock.Right); DockItem(bar,Label(caption,Dim)); Add(bar);
            readout.Text=current.ToString(integer?"0":"0.00");
            var s=new Slider{Minimum=min,Maximum=max,Value=current,TickFrequency=integer?1:.01,
                IsSnapToTickEnabled=true,IsMoveToPointEnabled=true, Margin=new Thickness(0,1,0,2)};
            s.ValueChanged+=(_,_)=>{
                assign((float)s.Value);readout.Text=s.Value.ToString(integer?"0":"0.00");
                if(caption=="重力") DrawGraph();
                Edited();
            };
            Add(s);
        }
        if(column==-1)
        {
            Heading("全局参数");
            Number("循环时长（秒）",graph.Duration,.25,30,n=>{graph.Duration=n; Seek(view.Seconds);});
            Number("随机种子",graph.Seed,0,9999,n=>graph.Seed=(int)n,true);
            Add(Act(assetMode?"还原已保存版本":"重置当前预设",()=>{
                if(assetMode){SetGraph(FxGraph.Restore(saved));return;}
                int i=presets.SelectedIndex;
                if((uint)i>=FxPresets.Names.Count) {status.Text="当前是自定义文件，请重新打开原文件。";return;}
                SetGraph(drafts[i]=FxPresets.Create(i));
            }));
            return;
        }
        var item=graph.Layers[row];
        Heading($"{row+1:00}   {Stages[column]}");
        if(column>0)
            Select("输入 · "+Stages[column-1], graph.Layers.Select((l,i)=>$"{i+1:00}   {l.Name}").ToArray(),item.Source(column),
                i=>graph.Connect(row,column,i));
        if(column==0)
        {
            var e=item.Emit;
            var title=new TextBox{Text=item.Name, MaxLength=40, Padding=new Thickness(5)};
            title.TextChanged+=(_,_)=>{
                if(string.IsNullOrWhiteSpace(title.Text))return;
                item.Name=title.Text;
                layerLabels[row].ToolTip=layerLabels[row].Text=item.Name;
                dirty=null; DrawGraph(); DrawTracks();
            };
            title.LostKeyboardFocus+=(_,_)=>title.Text=item.Name;
            Add(title);
            Select("发射形状",Shapes,(int)e.Shape,i=>{
                e.Shape=(FxShape)i;
                if(e.Shape==FxShape.Mesh) e.Triangles??=[-1,0,-1,1,0,-1,0,1,0,0,1,0,1,0,1,-1,0,1];
            });
            if(e.Shape==FxShape.Mesh)
                Add(Act($"导入 OBJ   ·   {e.Triangles!.Length/9} 面",()=>Guard(()=>{
                    var dialog=new OpenFileDialog{Filter="三角网格|*.obj"};
                    if(dialog.ShowDialog()==true){e.Triangles=FxMesh.Import(dialog.FileName);Refresh();}
                })));
            Select("发射轨迹",Paths,(int)e.Path,i=>e.Path=(FxPath)i);
            Number("每秒发射",e.Rate,0,300,n=>e.Rate=n);
            Number("瞬间爆发",e.Burst,0,500,n=>e.Burst=(int)n,true);
            Number("延迟（秒）",e.Delay,0,30,n=>e.Delay=n);
            Number("持续发射（秒）",e.Duration,0,30,n=>e.Duration=n);
            Number("粒子寿命（秒）",e.Lifetime,.05,10,n=>e.Lifetime=n);
            Number("初速度",e.Speed,0,20,n=>e.Speed=n);
            Number("半径 / 网格缩放",e.Radius,0,6,n=>e.Radius=n);
            Number("扩散角（度）",e.Spread,0,180,n=>e.Spread=n);
            Number("位置 X",e.X,-10,10,n=>e.X=n); Number("位置 Y",e.Y,-10,10,n=>e.Y=n); Number("位置 Z",e.Z,-10,10,n=>e.Z=n);
        }
        if(column==1)
        {
            var m=item.Move;
            Number("重力",m.Gravity,-30,30,n=>m.Gravity=n); Number("空气阻力",m.Drag,0,10,n=>m.Drag=n);
            Number("横向风力",m.Wind,-10,10,n=>m.Wind=n); Number("扰动幅度",m.Curl,0,4,n=>m.Curl=n);
        }
        if(column==2)
        {
            var l=item.Life;
            void ColorEntry(string label,string hex,Action<string> assign)
            {
                var bar=new DockPanel {Margin=new Thickness(0,6,0,4)};
                DockItem(bar,Label(label+"  ",Dim));
                var sample=new Border{Width=26,Height=26,Margin=new Thickness(5,0,0,0)};
                DockItem(bar,sample,Dock.Right);
                var field=new TextBox{Text=hex, MaxLength=7, Padding=new Thickness(4)};
                void Change()
                {
                    string s=field.Text;
                    if(s.Length==7 && s[0]=='#' && s.Skip(1).All(Uri.IsHexDigit))
                    {
                        sample.Background=new SolidColorBrush((Color)ColorConverter.ConvertFromString(s));
                        if(s!=(label=="起始色"?l.Start:l.End)){assign(s); DrawGraph();Edited();}
                    }
                    else sample.Background=Brushes.Transparent;
                }
                field.TextChanged+=(_,_)=>Change();
                field.LostKeyboardFocus+=(_,_)=>field.Text=label=="起始色"?l.Start:l.End;
                DockItem(bar,field);Add(bar);Change();
            }
            ColorEntry("起始色",l.Start,c=>l.Start=c); ColorEntry("结束色",l.End,c=>l.End=c);
            Add(Label("大小   0 – 2 倍",Dim)); Add(new FxCurve(l.Size,2,Edited){ Height=88,Cursor=Cursors.SizeNS });
            Add(Label("透明度   0 – 100%",Dim)); Add(new FxCurve(l.Opacity,1,Edited){ Height=88,Cursor=Cursors.SizeNS });
            Add(Label("速度   0 – 2 倍",Dim)); Add(new FxCurve(l.Speed,2,Edited){ Height=88,Cursor=Cursors.SizeNS });
            Add(Label("颜色过渡   起始色 → 结束色",Dim)); Add(new FxCurve(l.ColorMix,1,Edited){ Height=88,Cursor=Cursors.SizeNS });
            Add(Label("在曲线上拖动控制点调整数值。",Dim,11));
        }
        if(column==3)
        {
            var d=item.Draw;
            Select("绘制模式",Styles,(int)d.Style,i=>d.Style=(FxStyle)i);
            Number("尺寸",d.Scale,.01,5,n=>d.Scale=n);
            if(d.Style==FxStyle.Streak) Number("拖尾（秒）",d.Tail,0,1,n=>d.Tail=n);
            Add(Act(d.Enabled?"关闭该输出":"启用该输出",()=>ToggleOutput(row)));
        }
    }
    const string ControlStyles="""
        <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <Style TargetType="Button">
            <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Button">
              <Border x:Name="Surface" CornerRadius="3" Background="{TemplateBinding Background}"
                      Padding="{TemplateBinding Padding}" BorderThickness="{TemplateBinding BorderThickness}"
                      BorderBrush="{TemplateBinding BorderBrush}">
                <ContentPresenter HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}" VerticalAlignment="Center"/>
              </Border>
              <ControlTemplate.Triggers>
                <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Surface" Property="Background" Value="#4C5667"/></Trigger>
                <Trigger Property="IsPressed" Value="True"><Setter TargetName="Surface" Property="Background" Value="#2C6399"/></Trigger>
                <Trigger Property="IsEnabled" Value="False"><Setter TargetName="Surface" Property="Opacity" Value="0.4"/></Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate></Setter.Value></Setter>
          </Style>
          <Style TargetType="TextBox">
            <Setter Property="Background" Value="#191B20"/><Setter Property="Foreground" Value="#E5E9EF"/>
            <Setter Property="BorderBrush" Value="#414750"/><Setter Property="CaretBrush" Value="White"/>
          </Style>
          <Style TargetType="ComboBoxItem">
            <Setter Property="Foreground" Value="#E5E9EF"/>
            <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ComboBoxItem">
              <Border x:Name="Item" Background="Transparent" Padding="7,5"><ContentPresenter/></Border>
              <ControlTemplate.Triggers>
                <Trigger Property="IsSelected" Value="True"><Setter TargetName="Item" Property="Background" Value="#294F71"/></Trigger>
                <Trigger Property="IsHighlighted" Value="True"><Setter TargetName="Item" Property="Background" Value="#49505D"/></Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate></Setter.Value></Setter>
          </Style>
          <Style TargetType="ComboBox">
            <Setter Property="Foreground" Value="#E5E9EF"/>
            <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ComboBox">
              <Grid>
                <ToggleButton Focusable="False" ClickMode="Press"
                    IsChecked="{Binding IsDropDownOpen,RelativeSource={RelativeSource TemplatedParent},Mode=TwoWay}">
                  <ToggleButton.Template><ControlTemplate TargetType="ToggleButton">
                    <Border Background="#191B20" CornerRadius="3" BorderBrush="#414750" BorderThickness="1">
                      <Path Data="M0 0 L4 4 L8 0" Stroke="#CBD3DE" HorizontalAlignment="Right" VerticalAlignment="Center" Margin="0,0,6,0"/>
                    </Border>
                  </ControlTemplate></ToggleButton.Template>
                </ToggleButton>
                <ContentPresenter IsHitTestVisible="False" Content="{TemplateBinding SelectionBoxItem}"
                        VerticalAlignment="Center" Margin="7,4,21,4"/>
                <Popup x:Name="PART_Popup" Placement="Bottom" AllowsTransparency="True" Focusable="False"
                       IsOpen="{TemplateBinding IsDropDownOpen}">
                  <Border Background="#24272D" BorderBrush="#414750" BorderThickness="1"
                          MinWidth="{Binding ActualWidth,RelativeSource={RelativeSource TemplatedParent}}">
                    <ScrollViewer MaxHeight="320" VerticalScrollBarVisibility="Auto"><ItemsPresenter/></ScrollViewer>
                  </Border>
                </Popup>
              </Grid>
            </ControlTemplate></Setter.Value></Setter>
          </Style>
          <Style TargetType="Slider">
            <Setter Property="Height" Value="18"/>
            <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Slider">
              <Grid Background="Transparent">
                <Border Height="3" Background="#49505D"/>
                <Track x:Name="PART_Track">
                  <Track.DecreaseRepeatButton><RepeatButton Command="Slider.DecreaseLarge">
                    <RepeatButton.Template><ControlTemplate TargetType="RepeatButton"><Border Background="#69BDFC" Height="3"/></ControlTemplate></RepeatButton.Template>
                  </RepeatButton></Track.DecreaseRepeatButton>
                  <Track.Thumb><Thumb Width="9" Height="13">
                    <Thumb.Template><ControlTemplate TargetType="Thumb"><Border Background="#E5E9EF" CornerRadius="2"/></ControlTemplate></Thumb.Template>
                  </Thumb></Track.Thumb>
                  <Track.IncreaseRepeatButton><RepeatButton Command="Slider.IncreaseLarge">
                    <RepeatButton.Template><ControlTemplate TargetType="RepeatButton"><Border Background="Transparent"/></ControlTemplate></RepeatButton.Template>
                  </RepeatButton></Track.IncreaseRepeatButton>
                </Track>
              </Grid>
            </ControlTemplate></Setter.Value></Setter>
          </Style>
          <Style TargetType="ScrollViewer"/>
          <Style TargetType="ScrollBar">
            <Setter Property="Width" Value="9"/>
            <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ScrollBar">
              <Grid Background="#191B20"><Track x:Name="PART_Track" IsDirectionReversed="True">
                <Track.Thumb><Thumb>
                  <Thumb.Template><ControlTemplate TargetType="Thumb"><Border Background="#525A68" Margin="1" CornerRadius="3"/></ControlTemplate></Thumb.Template>
                </Thumb></Track.Thumb>
              </Track></Grid>
              <ControlTemplate.Triggers>
                <Trigger Property="Orientation" Value="Horizontal"><Setter TargetName="PART_Track" Property="IsDirectionReversed" Value="False"/></Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate></Setter.Value></Setter>
            <Style.Triggers><Trigger Property="Orientation" Value="Horizontal">
              <Setter Property="Height" Value="9"/><Setter Property="Width" Value="Auto"/>
            </Trigger></Style.Triggers>
          </Style>
        </ResourceDictionary>
        """;
}
