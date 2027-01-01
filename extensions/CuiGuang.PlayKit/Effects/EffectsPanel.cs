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

public sealed partial class EffectsPanel : UserControl
{
    static readonly Brush Back=Ink(20,20,20), Pane=Ink(36,36,36), Header=Ink(48,48,48), Edge=Ink(64,64,64),
        Mint=Ink(130,190,255), White=Ink(230,230,230), Dim=Ink(184,184,184), Active=Ink(32,78,122),
        Selected=Ink(255,193,90), Blue=Ink(47,128,215);
    static readonly Brush[] Accents=[Ink(241,181,92),Ink(106,185,249),Ink(134,213,164),Ink(196,151,245)];
    static readonly string[] Stages=["发射器","运动","生命周期","渲染"];
    static readonly string[] Shapes=["点","球面","圆锥","立方体","网格表面","圆环","线段"];
    static readonly string[] Paths=["固定","环绕","挥砍","样条曲线"];
    static readonly string[] Styles=["辉光","烟雾","速度拖尾","连续飘带","地面贴花","冲击波","晶体溶解","星芒","闪电","扭曲","网格晶体",
        "光束","体积烟雾","流体","屏幕特效"];
    readonly Grid previewHost=new();
    readonly ContextMenu previewOptions=new();
    partial void InitEnginePreview();
    partial void UpdateEnginePreview();
    string? assetPath;
    readonly FxView view=new();
    readonly ComboBox presets=new(){ MinWidth=110 };
    readonly Canvas nodes=new(){ Width=4*NodePitch };
    readonly Canvas tracks=new(){ MinWidth=300, Background=Back, ClipToBounds=true, Cursor=Cursors.Cross, VerticalAlignment=VerticalAlignment.Top };
    readonly Line playhead=new(){Stroke=White, StrokeThickness=1.3, IsHitTestVisible=false};
    readonly CurvePath marker=new(){Data=Geometry.Parse("M-5,0 H5 V7 L0,12 L-5,7 Z"),Fill=White,IsHitTestVisible=false};
    readonly StackPanel stack=new(){ Orientation=Orientation.Horizontal, Margin=new Thickness(4,8,4,8) };
    readonly ScrollViewer overview=new(){ VerticalScrollBarVisibility=ScrollBarVisibility.Auto, HorizontalScrollBarVisibility=ScrollBarVisibility.Auto };
    readonly List<TextBlock> layerLabels=[];
    readonly StackPanel properties=new(){ Margin=new Thickness(0,0,0,14) };
    readonly ScrollViewer inspector=new(){ VerticalScrollBarVisibility=ScrollBarVisibility.Auto, Background=Pane };
    readonly TextBlock status=Label("",Dim,11), counter=Label("",Dim,11), duration=Label("",White), context=Label("",Dim);
    readonly Slider timeline=new(){ Minimum=0 };
    readonly Dictionary<int,FxGraph> drafts=[];
    readonly Stopwatch time=new();
    readonly DispatcherTimer timer=new(){ Interval=TimeSpan.FromMilliseconds(1000.0/45) };
    readonly Button play,showStack,graphTab,tracksTab,global,add,remove;
    readonly ScrollViewer flow=new(){Background=Back, HorizontalScrollBarVisibility=ScrollBarVisibility.Auto, VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    readonly bool assetMode;
    Draft saved=null!;
    bool? dirty;
    FxGraph graph=null!;
    int row, column, solo=-1;
    float speed=1;
    bool playing=true, repeat=true, updating, compact, showOverview;

    static Brush Ink(byte r, byte g, byte b)
    {
        var brush=new SolidColorBrush(Color.FromRgb(r,g,b)); brush.Freeze(); return brush;
    }
    static TextBlock Label(string text,Brush? color=null,double size=12)=>new()
    {
        Text=text, Foreground=color??White,FontSize=size,VerticalAlignment=VerticalAlignment.Center,
        Margin=new Thickness(2,3,2,3), TextTrimming=TextTrimming.CharacterEllipsis
    };
    static Button Act(string text,Action? go=null,bool accent=false)
    {
        var b=new Button { Content=text,Padding=new Thickness(9,4,9,4),Margin=new Thickness(2,2,2,2),
            Foreground=White,Background=accent?Active:Brushes.Transparent,BorderThickness=new Thickness(0),Cursor=Cursors.Hand };
        if(go!=null)b.Click+=(_,_)=>go();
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
    public EffectsPanel() : this((FxGraph?)null) { }
    public EffectsPanel(string path) : this(FxGraph.Load(path)) { assetPath=System.IO.Path.GetFullPath(path); }
    EffectsPanel(FxGraph? asset)
    {
        assetMode=asset!=null;
        // Keep the same controls in the standalone preview and an embedded editor tab.
        Resources=(ResourceDictionary)XamlReader.Parse(ControlStyles);
        FontSize=12;
        Background=Back; Foreground=White;
        FontFamily=new FontFamily("Microsoft YaHei UI");
        UseLayoutRounding=true;
        undoButton=Act("撤销",Undo);
        redoButton=Act("重做",Redo);
        undoButton.ToolTip="撤销    Ctrl+Z"; redoButton.ToolTip="重做    Ctrl+Y";
        undoButton.Padding=redoButton.Padding=new Thickness(5,3,5,3);
        PreviewMouseLeftButtonDown+=(_,_)=>gesture=null;
        showStack=Act("系统概览",()=>ShowOverview(!showOverview),true);
        play=Act("暂停",()=>{playing=!playing; if(playing && view.Seconds>=graph.Duration) Seek(0); State();},true);
        graphTab=Act("节点图",()=>SetTimeline(false));
        tracksTab=Act("时间轴",()=>SetTimeline(true));
        global=Act("全局",()=>Choose(row,-1));
        global.Padding=new Thickness(5,3,5,3);
        add=Act("＋ 发射器",()=>Guard(()=>{
            BeforeEdit();
            graph.Add("粒子 "+(graph.Layers.Count+1),FxStyle.Glow);
            solo=-1; row=graph.Layers.Count-1; column=0; Refresh(); Reveal();
        }),true);
        remove=Act("移除",()=>Guard(()=>{
            BeforeEdit();
            graph.Remove(row); solo=-1; row=Math.Min(row,graph.Layers.Count-1); Refresh();
        }));
        foreach(string name in FxPresets.Names) presets.Items.Add(name);
        if(assetMode) presets.Items.Add("替换为预设…");
        presets.Margin=new Thickness(2); presets.Padding=new Thickness(6,4,4,4);
        presets.SelectionChanged+=(_,_)=>{
            int i=presets.SelectedIndex;
            if(i<0) return;
            if(assetMode)
            {
                if(i<FxPresets.Names.Count)
                {
                    BeforeEdit();
                    SetGraph(FxPresets.Create(i));
                    presets.SelectedIndex=FxPresets.Names.Count;
                }
                return;
            }
            if(!drafts.TryGetValue(i,out var value)) drafts.Add(i,value=FxPresets.Create(i));
            ClearHistory();
            SetGraph(value);
        };
        Content=BuildWorkspace();
        SetTimeline(true);
        tracks.SizeChanged+=(_,_)=>DrawTracks();
        ConfigureTimeline();
        InitEnginePreview();
        ConfigurePreview();

        if(asset==null) presets.SelectedIndex=0;
        else
        {
            presets.SelectedIndex=FxPresets.Names.Count;
            SetGraph(asset);
        }
        saved=Draft.Capture(graph); dirty=false; ClearHistory();
        timer.Tick+=(_,_)=>{
            float dt=(float)time.Elapsed.TotalSeconds; time.Restart();
            float next=view.Seconds+Math.Min(.12f,dt)*speed;
            if(LoopingRange)
            {
                if(next<loopFrom)next=loopFrom;
                if(next>=loopTo)next=loopFrom+(next-loopFrom)%(loopTo-loopFrom);
            }
            else if(next>=graph.Duration)
            {
                if(repeat) next%=graph.Duration;
                else {next=graph.Duration; playing=false;State();}
            }
            if(graph.Markers.Count>0 && flow.Content==tracks)
            {
                foreach(var item in graph.CrossedMarkers(view.Seconds,next,LoopingRange?loopFrom:0,LoopingRange?loopTo:null))
                    status.Text=$"⚑   {item.Label}    {item.Time:0.###} s";
            }
            Seek(next);
        };
        Loaded+=(_,_)=>State();
        IsVisibleChanged+=(_,_)=>State();
        Unloaded+=(_,_)=>{timer.Stop();time.Stop();};
    }

    // Only graph edits invalidate the cached comparison. Scrubbing, zooming and playback are view state.
    public bool IsDirty => dirty ??= !saved.Matches(Draft.Capture(graph));
    public static void CreateAsset(string path)=>FxPresets.Create(0).WriteFile(path,false);
    public void SaveAsset(string path)
    {
        var full=System.IO.Path.GetFullPath(path);
        var changes=new List<(FxOutput Output,string Material,string Texture)>();
        try
        {
            if(!string.Equals(full,assetPath,StringComparison.OrdinalIgnoreCase))
            {
                var directory=System.IO.Path.GetDirectoryName(full)!;
                foreach(var layer in graph.Layers)
                {
                    var output=layer.Draw;
                    changes.Add((output,output.MaterialPath,output.TexturePath));
                    if(output.MaterialPath.Length!=0)output.MaterialPath=System.IO.Path.GetRelativePath(directory,AssetFile(output.MaterialPath));
                    if(output.TexturePath.Length!=0)output.TexturePath=System.IO.Path.GetRelativePath(directory,AssetFile(output.TexturePath));
                }
            }
            var draft=Draft.Capture(graph);
            graph.WriteFile(path,true);
            saved=draft;
        }
        catch
        {
            foreach(var item in changes)(item.Output.MaterialPath,item.Output.TexturePath)=(item.Material,item.Texture);
            throw;
        }
        assetPath=full;
        gesture=null;
        dirty=false;
    }
    public void OpenGraph(string path)
    {
        var data=FxGraph.Load(path);
        assetPath=System.IO.Path.GetFullPath(path);
        int custom=FxPresets.Names.Count;
        if(!assetMode)
        {
            drafts[custom]=data;
            if(presets.Items.Count==custom) presets.Items.Add("我的效果");
        }
        presets.SelectedIndex=custom; SetGraph(data);
        saved=Draft.Capture(graph); dirty=false; ClearHistory();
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
        laneSelection.Clear();loopFrom=loopTo=0;trackZoom=1;tracks.Width=double.NaN;
        manualView=false;
        graph=view.Graph=data; row=0; column=0; updateIndex=0; solo=-1;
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
    FxUpdate? soloUpdate;
    void Preview()
    {
        if(view.Graph!=graph)
        {
            view.Graph.Duration=graph.Duration;
            view.Graph.Seed=graph.Seed;
            if(soloUpdate!=null)
                for(int i=0;i<graph.Layers.Count;i++)
                {
                    var motion=graph.Layers[i].Move;
                    if(motion.Updates.Contains(soloUpdate))
                        view.Graph.Layers[i].Move=motion.WithUpdate(soloUpdate);
                }
        }
        string scope=solo<0?"":$"独显 {graph.Layers[solo].Name}    ";
        if(soloUpdate!=null) scope+=$"{UpdateName(soloUpdate.Kind)}    ";
        view.SelectedEmitter=column<0?null:graph.Layers[column==0?row:column==1?graph.Layers[row].Move.From:
            column==2?graph.Layers[graph.Layers[row].Life.From].Move.From:graph.SourceOf(row)].Emit;
        UpdateEnginePreview();
        UpdateStats(scope);
        duration.Text=$"{view.Seconds:0.00} / {graph.Duration:0.00} s";
        if(flow.Content==tracks) MovePlayhead();
    }
    void Edited(){dirty=null;updateSummary?.Invoke();DrawTracks();Preview();}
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
        if(soloUpdate!=null && !graph.Layers.Any(l=>l.Move.Updates.Contains(soloUpdate) && soloUpdate.Enabled)) soloUpdate=null;
        view.Graph=solo<0 && soloUpdate==null ? graph : graph.WithLayers(graph.Layers.Select((layer,i)=>new FxLayer
            {
                Name=layer.Name, Keys=layer.Keys, Group=layer.Group,
                Emit=layer.Emit, Move=layer.Move, Life=layer.Life, Draw=solo<0 || i==solo ? layer.Draw : Hidden(layer.Draw)
            }).ToList());
        static FxOutput Hidden(FxOutput source){var copy=source.Copy();copy.Enabled=false;return copy;}
        DrawStack(); ShowSelectedStack(); DrawGraph(); DrawTracks(); Inspect(); inspector.ScrollToTop(); Preview(); Hint();
    }
    void ShowOverview(bool open)
    {
        showOverview=compact && open;
        overviewPane.Visibility=!compact || open ? Visibility.Visible:Visibility.Collapsed;
        detailPane.Visibility=showOverview?Visibility.Collapsed:Visibility.Visible;
        showStack.Content=showOverview?"参数":"系统概览";
        if(showOverview)ShowSelectedStack();
    }
    void Choose(int layer,int stage,int update=0)
    {
        if(!laneSelection.Any(i=>i<graph.Layers.Count && graph.SourceOf(i)==layer))laneSelection.Clear();
        row=layer; column=stage; updateIndex=update;
        Refresh(false);
    }
    void Reveal()
    {
        if(flow.Content==graphView) RevealNode();
        else tracks.BringIntoView(new Rect(0,LaneTop+row*32,90,32));
    }
    void ShowSelectedStack()
    {
        if(overviewPane.Visibility==Visibility.Visible)((FrameworkElement)stack.Children[row]).BringIntoView();
    }
    void ToggleOutput(int index)
    {
        var draw=graph.Layers[index].Draw;
        BeforeEdit();
        draw.Enabled=!draw.Enabled;
        if(index==solo)solo=-1;
        bool keepOpen=showOverview;
        Refresh();
        ShowOverview(keepOpen);
    }
    internal void PauseAt(float seconds)
    {
        playing=false; State(); Seek(seconds);
    }
    void Step(int direction)=>PauseAt(view.Seconds+direction/30f);
    void Hint()=>status.Text=flow.Content==tracks
        ? "Ctrl 多选轨道    ·    Shift 拖标尺设循环    ·    Alt 取消吸附"
        : "拖动右侧圆点连接下一列    ·    Alt + 单击恢复本行输入    ·    滚轮缩放    ·    右键平移";
    void SetTimeline(bool active)
    {
        flow.HorizontalScrollBarVisibility=flow.VerticalScrollBarVisibility=active?ScrollBarVisibility.Auto:ScrollBarVisibility.Disabled;
        flow.Content=active?tracks:graphView;
        graphTools.Visibility=active?Visibility.Collapsed:Visibility.Visible;
        trackTools.Visibility=active?Visibility.Visible:Visibility.Collapsed;
        tracksTab.Background=active?Pane:Brushes.Transparent; tracksTab.BorderBrush=active?Mint:Brushes.Transparent;
        graphTab.Background=active?Brushes.Transparent:Pane; graphTab.BorderBrush=active?Brushes.Transparent:Mint;
        if(graph!=null){if(active)DrawTracks(); else DrawGraph();}
        flow.ScrollToHome(); Hint();
        if(!active)graphView.Focus();
    }
    const double TrackStart=106;
    double TrackWidth=>Math.Max(tracks.MinWidth,tracks.ActualWidth)-TrackStart-18;
    void Scrub(double x)
    {
        PauseAt((float)((x-TrackStart)/TrackWidth*graph.Duration));
    }
    void MovePlayhead()
    {
        playhead.X1=playhead.X2=TrackStart+view.Seconds/graph.Duration*TrackWidth;
        Canvas.SetLeft(marker,playhead.X1);
    }
    void DrawTracks()
    {
        if(flow.Content!=tracks)return;
        tracks.Children.Clear();
        tracks.Height=LaneTop+graph.Layers.Count*32;
        void Place(UIElement el,double x,double y)
        {
            Canvas.SetLeft(el,x); Canvas.SetTop(el,y); tracks.Children.Add(el);
        }
        laneSelection.RemoveWhere(i=>i>=graph.Layers.Count);
        Place(Label(laneSelection.Count>1?$"已选 {laneSelection.Count} 轨":"输出 / 发射源",Dim,11),8,1);
        double step=Math.Pow(10,Math.Floor(Math.Log10(graph.Duration*60/TrackWidth)));
        if(step*TrackWidth/graph.Duration<60)step*=2;
        if(step*TrackWidth/graph.Duration<60)step*=2.5;
        if(step*TrackWidth/graph.Duration<60)step*=2;
        for(int i=0;i*step/5<=graph.Duration;i++)
        {
            double t=i*step/5;
            double x=TrackStart+t*TrackWidth/graph.Duration;
            if(i%5==0)
            {
                Place(Label($"{t:0.###}",Dim,10),x-3,0);
                Place(new Line{Y2=tracks.Height-17,Stroke=Edge},x,17);
            }
            else Place(new Line{Y2=4,Stroke=Edge},x,19);
        }
        DrawPhases(Place);
        for(int i=0;i<graph.Layers.Count;i++)DrawLane(i,Place);
        DrawAnnotations(Place);
        playhead.Y2=tracks.Height; MovePlayhead(); tracks.Children.Add(playhead); tracks.Children.Add(marker);
    }

    static Point Socket(int i,int c,bool output)=>new((c+(output?1:0))*NodePitch+(output?-24:24),(i+.5)*NodeHeight);
    static PathGeometry Link(Point a,Point b)
    {
        double reach=Math.Max(15,Math.Abs(b.X-a.X)*.65);
        var segment=new BezierSegment(new(a.X+reach,a.Y),new(b.X-reach,b.Y),b,true);
        return new PathGeometry([new PathFigure(a,[segment],false)]);
    }
    void DrawGraph()
    {
        if(flow.Content!=graphView)return;
        nodes.Children.Clear();
        nodes.Height=graph.Layers.Count*NodeHeight;
        if(!manualView) FitNodes();
        void Place(UIElement el,double x,double y)
        {
            Canvas.SetLeft(el,x); Canvas.SetTop(el,y); nodes.Children.Add(el);
        }
        for(int i=0;i<graph.Layers.Count;i++)
        for(int c=1;c<=3;c++)
        {
            int from=graph.Layers[i].Source(c);
            bool active=row==i && column==c || from==row && column==c-1;
            var line=new CurvePath{ Data=Link(Socket(from,c-1,true),Socket(i,c,false)),
                Stroke=active?Selected:from==i?Dim:Mint,StrokeThickness=active?2.5:1.7,IsHitTestVisible=false };
            nodes.Children.Add(line);
        }
        for(int i=0;i<graph.Layers.Count;i++)
        for(int c=0;c<4;c++)
        {
            int r=i,col=c;
            var layer=graph.Layers[i]; bool chosen=row==i && column==c;
            var updates=layer.Move.Updates;
            var caption=c switch
            {
                0=>layer.Name,
                1 when updates.Count>0=>UpdateName(updates[0].Kind)+(updates.Count>1?$" +{updates.Count-1}":""),
                1=>$"重力 {layer.Move.Gravity:0.0}",
                2=>layer.Life.Start,
                _=>layer.Draw.Enabled?Styles[(int)layer.Draw.Style]:"已关闭"
            };
            var text=new StackPanel{Margin=new Thickness(12,0,10,0),VerticalAlignment=VerticalAlignment.Center};
            var name=Label($"{i+1:00}   {Stages[c]}",Accents[c],11); name.Margin=new Thickness(0); text.Children.Add(name);
            var val=Label(caption,White,12); val.Margin=new Thickness(0,2,0,0);text.Children.Add(val);
            var content=new DockPanel();
            if(c==1)
            {
                var plus=Act("＋ 节点",accent:true);
                plus.Padding=new Thickness(5,4,5,4);
                plus.Margin=new Thickness(0,0,11,0);
                plus.VerticalAlignment=VerticalAlignment.Center;
                plus.IsEnabled=updates.Count<FxMotion.MaxUpdates;
                plus.ToolTip="添加粒子更新节点";
                plus.Click+=(_,_)=>OpenUpdatePicker(r,plus);
                DockItem(content,plus,Dock.Right);
            }
            DockItem(content,text);
            var card=new Border { Width=NodePitch-48,Height=50,Background=chosen?Active:Pane,
                BorderBrush=chosen?Selected:Edge, BorderThickness=new Thickness(chosen?2:1),CornerRadius=new CornerRadius(5),Child=content,Cursor=Cursors.Hand };
            card.ToolTip=c==0?layer.Name:$"{layer.Name}    输入来自 {graph.Layers[layer.Source(c)].Name}    Alt + 单击恢复本行输入";
            if(c==1 && updates.Count>0)
                card.ToolTip+="\n"+string.Join(" → ",updates.Select(u=>UpdateName(u.Kind)+(u.Enabled?"":"（已停用）")));
            card.MouseLeftButtonDown+=(_,e)=>{
                if(col>0 && Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))ConnectInput(r,col,r);
                else Choose(r,col);
                e.Handled=true;
            };
            var pos=Socket(r,col,false); Place(card,pos.X,pos.Y-25);
            if(c>0) Place(new Ellipse{Fill=Accents[c-1],Width=10,Height=10,IsHitTestVisible=false},pos.X-5,pos.Y-5);
            if(c==3) continue;
            var socket=Socket(r,col,true);
            var jack=new Ellipse{Width=14,Height=14,Stroke=Back,StrokeThickness=2,Fill=Accents[c],Cursor=Cursors.Cross};
            Place(jack,socket.X-7,socket.Y-7);
            var cable=new CurvePath{Stroke=Mint,StrokeThickness=2.4,IsHitTestVisible=false};
            int Destination(Point point)
            {
                int dest=(int)Math.Floor(point.Y/NodeHeight);
                return (uint)dest<graph.Layers.Count && Math.Abs(point.X-(col+1.5)*NodePitch)<=NodePitch*.5 ? dest : -1;
            }
            jack.MouseLeftButtonDown+=(_,e)=>{
                if(!jack.CaptureMouse())return;
                nodes.Children.Add(cable); e.Handled=true;
                status.Text="释放到下一列中的任一节点。";
            };
            jack.MouseMove+=(_,e)=>{
                if(!jack.IsMouseCaptured)return;
                var p=e.GetPosition(nodes);
                int dest=Destination(p);
                cable.Stroke=dest<0?Mint:Selected;
                cable.Data=Link(socket,dest<0?p:Socket(dest,col+1,false));
            };
            jack.LostMouseCapture+=(_,_)=>{ nodes.Children.Remove(cable); Hint(); };
            jack.MouseLeftButtonUp+=(_,e)=>{
                if(!jack.IsMouseCaptured)return;
                var p=e.GetPosition(nodes); jack.ReleaseMouseCapture();
                int dest=Destination(p);
                if(dest>=0 && new Rect(graphView.RenderSize).Contains(e.GetPosition(graphView)))ConnectInput(dest,col+1,r);
                else status.Text="已取消连线。";
            };
        }
    }

    readonly HashSet<string> folded=[];
    void Inspect()
    {
        properties.Children.Clear();
        var section=properties;
        void Add(UIElement el)=>section.Children.Add(el);
        void Heading(string title,string? id=null)
        {
            string key=id??column+title;
            var body=new StackPanel{Margin=new Thickness(10,4,10,7)};
            var toggle=Act("");
            toggle.Click+=(_,_)=>{
                if(!folded.Add(key))folded.Remove(key);
                Show();
            };
            toggle.Background=Back;
            toggle.HorizontalContentAlignment=HorizontalAlignment.Left;
            toggle.Margin=new Thickness(0);
            toggle.Padding=new Thickness(10,6,6,6);
            void Show()
            {
                bool closed=folded.Contains(key);
                body.Visibility=closed?Visibility.Collapsed:Visibility.Visible;
                toggle.Content=(closed?"▸  ":"▾  ")+title;
            }
            Show();
            Put(properties,toggle); Put(properties,body);
            section=body;
        }
        void Field(string caption,FrameworkElement control)
        {
            var bar=new DockPanel{Margin=new Thickness(0,2,0,2),MinHeight=26};
            var label=Label(caption,Dim);
            label.Width=82;
            DockItem(bar,label); DockItem(bar,control);
            Add(bar);
        }
        void Select(string title,string[] names,int index, Action<int> assign)
        {
            Field(title,Choices(names,index,i=>{BeforeEdit();assign(i);Refresh();}));
        }
        void Number(string caption,float current,double min,double max,Action<float> assign,bool integer=false)
        {
            string format=integer?"0":"0.00";
            var readout=Label(current.ToString(format));
            readout.TextAlignment=TextAlignment.Center;
            var value=new Border{Background=Back,Width=56,CornerRadius=new CornerRadius(2),
                Margin=new Thickness(8,1,2,1),Child=readout,Cursor=Cursors.IBeam,ToolTip="点击输入数值"};
            var bar=new DockPanel();
            DockItem(bar,value,Dock.Right);
            var s=new Slider{Minimum=min,Maximum=max,Value=current,TickFrequency=integer?1:.01,
                IsSnapToTickEnabled=true,IsMoveToPointEnabled=true,VerticalAlignment=VerticalAlignment.Center};
            s.ValueChanged+=(_,_)=>{
                BeforeEdit(s.IsMouseCaptureWithin?s:null);
                assign((float)s.Value);readout.Text=s.Value.ToString(format);
                if(caption=="重力") DrawGraph();
                Edited();
            };
            value.MouseLeftButtonDown+=(_,e)=>{
                if(value.Child!=readout)return;
                var edit=new TextBox{Text=readout.Text,TextAlignment=TextAlignment.Center,VerticalContentAlignment=VerticalAlignment.Center};
                bool finished=false;
                void Finish(bool accept)
                {
                    if(finished)return;
                    finished=true;
                    if(accept && double.TryParse(edit.Text,out double n) && double.IsFinite(n))
                        s.Value=Math.Clamp(Math.Round(n,integer?0:2),min,max);
                    value.Child=readout;
                }
                edit.LostKeyboardFocus+=(_,_)=>Finish(true);
                edit.KeyDown+=(_,key)=>{
                    if(key.Key is not (Key.Enter or Key.Escape))return;
                    key.Handled=true; Finish(key.Key==Key.Enter); s.Focus();
                };
                value.Child=edit;
                edit.Focus(); edit.SelectAll();
                e.Handled=true;
            };
            DockItem(bar,s);
            Field(caption,bar);
        }
        context.Text=column<0?"系统参数":$"{Stages[column]}    /    {graph.Layers[row].Name}";
        context.Foreground=column<0?Mint:Accents[column];
        if(column==-1)
        {
            Heading("全局参数");
            Number("循环时长 (s)",graph.Duration,.25,30,n=>{graph.Duration=n; Seek(view.Seconds);});
            Number("随机种子",graph.Seed,0,9999,n=>graph.Seed=(int)n,true);
            Add(Act(assetMode?"还原已保存版本":"重置当前预设",()=>{
                if(assetMode){BeforeEdit();SetGraph(saved.Open());return;}
                int i=presets.SelectedIndex;
                if((uint)i>=FxPresets.Names.Count) {status.Text="当前是自定义文件，请重新打开原文件。";return;}
                BeforeEdit();SetGraph(drafts[i]=FxPresets.Create(i));
            }));
            AddSimulationControls(null,-1,Add,t=>Heading(t),Field,Number);
            return;
        }
        var item=graph.Layers[row];
        Heading(column==0?"发射源":"模块输入");
        if(column>0)
            Field(Stages[column-1],Choices(graph.Layers.Select((l,i)=>$"{i+1:00}   {l.Name}").ToArray(),item.Source(column),
                i=>ConnectInput(row,column,i)));
        if(column==0)
        {
            var e=item.Emit;
            var title=new TextBox{Text=item.Name, MaxLength=40, Padding=new Thickness(5)};
            title.TextChanged+=(_,_)=>{
                if(string.IsNullOrWhiteSpace(title.Text) || title.Text==item.Name)return;
                BeforeEdit(title);
                item.Name=title.Text;
                layerLabels[row].ToolTip=layerLabels[row].Text=item.Name;
                context.Text=$"{Stages[column]}    /    {item.Name}";
                dirty=null; DrawGraph(); DrawTracks(); Preview();
            };
            title.LostKeyboardFocus+=(_,_)=>title.Text=item.Name;
            Field("名称",title);
            Select("发射形状",Shapes,(int)e.Shape,i=>{
                e.Shape=(FxShape)i;
                if(e.Shape==FxShape.Mesh) e.Triangles??=[-1,0,-1,1,0,-1,0,1,0,0,1,0,1,0,1,-1,0,1];
            });
            if(e.Shape==FxShape.Mesh)
                Add(Act($"导入 OBJ   ·   {e.Triangles!.Length/9} 面",()=>Guard(()=>{
                    var dialog=new OpenFileDialog{Filter="三角网格|*.obj"};
                    if(dialog.ShowDialog()==true){var mesh=FxMesh.Import(dialog.FileName);BeforeEdit();e.Triangles=mesh;Refresh();}
                })));
            Select("发射轨迹",Paths,(int)e.Path,i=>e.Path=(FxPath)i);
            Heading("生成");
            Field("事件来源",ParentPicker(e));
            Number("延迟 (s)",e.Delay,0,30,n=>e.Delay=n);
            if(e.ParentOutput>=0)
            {
                Select("触发时机",["父粒子出生","父粒子消亡","首次碰撞平面","场景碰撞"],(int)e.Trigger,i=>e.Trigger=(FxTrigger)i);
                if(e.Trigger==FxTrigger.SceneHit)Add(Label("请在游戏渲染的场景预览中检查碰撞。",Dim,11));
                if(e.Trigger==FxTrigger.Plane)
                {
                    var parent=graph.Layers[e.ParentOutput].Draw;
                    var motion=graph.Layers[graph.Layers[parent.From].Life.From].Move;
                    if(motion.Updates.FirstOrDefault(u=>u.Enabled && u.Kind==FxUpdateKind.PlaneReflect) is {} plane)
                        Add(Label($"使用父粒子反射平面 Y = {plane.Y:0.###}",Dim,11));
                    else Number("平面高度 Y",e.TriggerHeight,-10,10,n=>e.TriggerHeight=n);
                }
                Number("每次生成",e.Children,1,64,n=>e.Children=(int)n,true);
            }
            else
            {
                Number("每秒发射",e.Rate,0,300,n=>e.Rate=n);
                Number("瞬间爆发",e.Burst,0,500,n=>e.Burst=(int)n,true);
                Number("持续发射 (s)",e.Duration,0,30,n=>e.Duration=n);
                Add(BurstList(e));
            }
            Heading("粒子初始状态");
            Number("粒子寿命 (s)",e.Lifetime,.05,10,n=>e.Lifetime=n);
            Number("初速度",e.Speed,0,20,n=>e.Speed=n);
            Number(e.Shape switch {FxShape.Mesh=>"网格缩放",FxShape.Line=>"半长 (X)",_=>"半径"},e.Radius,0,6,n=>e.Radius=n);
            Number("扩散角 (°)",e.Spread,0,180,n=>e.Spread=n);
            Heading("发射位置");
            Number("位置 X",e.X,-10,10,n=>e.X=n); Number("位置 Y",e.Y,-10,10,n=>e.Y=n); Number("位置 Z",e.Z,-10,10,n=>e.Z=n);
        }
        if(column==1)
        {
            var m=item.Move;
            Heading($"粒子更新    {m.Updates.Count} / {FxMotion.MaxUpdates}",UpdateSection);
            Add(UpdateButtons(row));
            if(m.Updates.Count==0)Add(Label("按列表顺序处理运动轨迹",Dim,11));
            else
            {
                updateIndex=Math.Clamp(updateIndex,0,m.Updates.Count-1);
                var update=m.Updates[updateIndex];
                var info=Describe(update.Kind);
                var (min,max)=FxUpdate.StrengthRange(update.Kind);
                Add(Label($"{updateIndex+1:00}   {info.Name}"+(update.Enabled?"":"   已停用"),Mint));
                var tip=Label(info.Tip,Dim,11); tip.TextWrapping=TextWrapping.Wrap; Add(tip);
                Number(info.Strength,update.Strength,min,max,n=>update.Strength=n);
                if(info.X!=null)Number(info.X,update.X,-10,10,n=>update.X=n);
                if(info.Y!=null)Number(info.Y,update.Y,-10,10,n=>update.Y=n);
                if(info.Z!=null)Number(info.Z,update.Z,-10,10,n=>update.Z=n);
                Add(Label("执行顺序",Dim,11));
                for(int i=0;i<m.Updates.Count;i++)Add(UpdateRow(row,i,true));
            }
            Heading("作用力");
            Number("重力",m.Gravity,-30,30,n=>m.Gravity=n); Number("空气阻力",m.Drag,0,10,n=>m.Drag=n);
            Number("横向风力",m.Wind,-10,10,n=>m.Wind=n); Number("扰动幅度",m.Curl,0,4,n=>m.Curl=n);
        }
        if(column==2)
        {
            var l=item.Life;
            Heading("粒子颜色");
            void ColorEntry(string label,string hex,Action<string> assign)
            {
                var bar=new DockPanel {Margin=new Thickness(0,6,0,4)};
                DockItem(bar,Label(label+"  ",Dim));
                var field=new TextBox{Text=hex, MaxLength=7, Padding=new Thickness(4)};
                var sample=new Border{Width=26,Height=26,Margin=new Thickness(5,0,0,0)};
                sample.Cursor=Cursors.Hand;
                sample.ToolTip="单击调色";
                sample.MouseLeftButtonDown+=(_,e)=>
                {
                    e.Handled=true;
                    var initial=label=="起始色"?l.Start:l.End;
                    if(Editor.ColorPicker.Pick(sample,initial,false,s=>{assign(s);Preview();}) is {} chosen)
                        field.Text=chosen;
                };
                DockItem(bar,sample,Dock.Right);
                void Change()
                {
                    string s=field.Text;
                    if(s.Length==7 && s[0]=='#' && s.Skip(1).All(Uri.IsHexDigit))
                    {
                        sample.Background=new SolidColorBrush((Color)ColorConverter.ConvertFromString(s));
                        if(s!=(label=="起始色"?l.Start:l.End)){BeforeEdit(field);assign(s); DrawGraph();Edited();}
                    }
                    else sample.Background=Brushes.Transparent;
                }
                field.TextChanged+=(_,_)=>Change();
                field.LostKeyboardFocus+=(_,_)=>field.Text=label=="起始色"?l.Start:l.End;
                DockItem(bar,field);Add(bar);Change();
            }
            ColorEntry("起始色",l.Start,c=>l.Start=c); ColorEntry("结束色",l.End,c=>l.End=c);
            Add(GradientEditor(l));
            Heading("生命周期曲线");
            Select("插值方式",["线性","平滑贝塞尔","缓入","缓出"],(int)l.Easing,i=>l.Easing=(FxEasing)i);
            Add(Act("打开曲线工作台…",()=>OpenCurveStudio(FxChannel.Size),true));
            Add(CurveEditor("大小   0 – 2 倍",l,FxChannel.Size));
            Add(CurveEditor("透明度   0 – 100%",l,FxChannel.Opacity));
            Add(CurveEditor("速度   0 – 2 倍",l,FxChannel.Speed));
            Add(CurveEditor("颜色过渡",l,FxChannel.ColorMix));
            Add(Label("双击添加，拖动调节时间和值，右键删除。",Dim,11));
        }
        if(column==3)
        {
            var d=item.Draw;
            Heading("渲染输出");
            Select("绘制模式",Styles,(int)d.Style,i=>d.Style=(FxStyle)i);
            Number("尺寸",d.Scale,.01,5,n=>d.Scale=n);
            if(d.Style is FxStyle.Streak or FxStyle.Lightning) Number("拖尾（秒）",d.Tail,0,1,n=>d.Tail=n);
            Add(Act(d.Enabled?"关闭该输出":"启用该输出",()=>ToggleOutput(row)));
            Heading("材质与贴图");
            Add(OutputAssets(d));
            if(d.ParticleGraph!=null)
            {
                Select("着色模式",["实时材质图 · D3D11","烘焙贴图"],d.BakedOnly?1:0,i=>d.BakedOnly=i==1);
                if(!d.BakedOnly)
                {
                    Number("材质时速",d.MaterialTimeScale,-10,10,n=>d.MaterialTimeScale=n);
                    Number("数据 X",d.MaterialX,-10,10,n=>d.MaterialX=n);
                    Number("数据 Y",d.MaterialY,-10,10,n=>d.MaterialY=n);
                    Number("数据 Z",d.MaterialZ,-10,10,n=>d.MaterialZ=n);
                    Add(Label("在游戏渲染里查看，数据接入「自定义数据」节点。",Dim,11));
                }
            }
            Select("混合模式",["透明","叠加发光","正片叠底"],(int)d.Blend,i=>d.Blend=(FxBlend)i);
            Number("自发光",d.Emission,0,16,n=>d.Emission=n);
            Number("柔和度",d.Softness,0,1,n=>d.Softness=n);
            Heading("序列帧");
            Number("列数",d.Columns,1,64,n=>d.Columns=(int)n,true);
            Number("行数",d.Rows,1,64,n=>d.Rows=(int)n,true);
            Number("帧 / 秒",d.Fps,0,120,n=>d.Fps=n);
            Add(Label("0 按寿命播放一遍，其他值循环播放。",Dim,11));
        }
        AddSimulationControls(item,column,Add,t=>Heading(t),Field,Number);
    }
    internal const string ControlStyles="""
        <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <Style TargetType="Button">
            <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Button">
              <Border x:Name="Surface" CornerRadius="3" Background="{TemplateBinding Background}"
                      Padding="{TemplateBinding Padding}" BorderThickness="{TemplateBinding BorderThickness}"
                      BorderBrush="{TemplateBinding BorderBrush}">
                <StackPanel VerticalAlignment="Center">
                  <ContentPresenter HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}"/>
                  <ContentPresenter Content="{TemplateBinding Tag}"/>
                </StackPanel>
              </Border>
              <ControlTemplate.Triggers>
                <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Surface" Property="Background" Value="#444444"/></Trigger>
                <Trigger Property="IsPressed" Value="True"><Setter TargetName="Surface" Property="Background" Value="#2F80D7"/></Trigger>
                <Trigger Property="IsEnabled" Value="False"><Setter TargetName="Surface" Property="Opacity" Value="0.4"/></Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate></Setter.Value></Setter>
          </Style>
          <Style TargetType="TextBox">
            <Setter Property="Background" Value="#141414"/><Setter Property="Foreground" Value="#E6E6E6"/>
            <Setter Property="BorderBrush" Value="#414141"/><Setter Property="CaretBrush" Value="White"/>
          </Style>
          <Style TargetType="ComboBoxItem">
            <Setter Property="Foreground" Value="#E6E6E6"/>
            <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ComboBoxItem">
              <Border x:Name="Item" Background="Transparent" Padding="7,5"><ContentPresenter/></Border>
              <ControlTemplate.Triggers>
                <Trigger Property="IsSelected" Value="True"><Setter TargetName="Item" Property="Background" Value="#204E7A"/></Trigger>
                <Trigger Property="IsHighlighted" Value="True"><Setter TargetName="Item" Property="Background" Value="#494949"/></Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate></Setter.Value></Setter>
          </Style>
          <Style TargetType="ComboBox">
            <Setter Property="Foreground" Value="#E6E6E6"/>
            <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ComboBox">
              <Grid>
                <ToggleButton Focusable="False" ClickMode="Press"
                    IsChecked="{Binding IsDropDownOpen,RelativeSource={RelativeSource TemplatedParent},Mode=TwoWay}">
                  <ToggleButton.Template><ControlTemplate TargetType="ToggleButton">
                    <Border Background="#141414" CornerRadius="3" BorderBrush="#414141" BorderThickness="1">
                      <Path Data="M0 0 L4 4 L8 0" Stroke="#CBCBCB" HorizontalAlignment="Right" VerticalAlignment="Center" Margin="0,0,6,0"/>
                    </Border>
                  </ControlTemplate></ToggleButton.Template>
                </ToggleButton>
                <ContentPresenter IsHitTestVisible="False" ClipToBounds="True" Content="{TemplateBinding SelectionBoxItem}"
                        VerticalAlignment="Center" Margin="7,4,21,4"/>
                <Popup x:Name="PART_Popup" Placement="Bottom" AllowsTransparency="True" Focusable="False"
                       IsOpen="{TemplateBinding IsDropDownOpen}">
                  <Border Background="#242424" BorderBrush="#414141" BorderThickness="1"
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
                <Border Height="3" Background="#494949"/>
                <Track x:Name="PART_Track">
                  <Track.DecreaseRepeatButton><RepeatButton Command="Slider.DecreaseLarge">
                    <RepeatButton.Template><ControlTemplate TargetType="RepeatButton"><Border Background="#2F80D7" Height="3"/></ControlTemplate></RepeatButton.Template>
                  </RepeatButton></Track.DecreaseRepeatButton>
                  <Track.Thumb><Thumb Width="9" Height="13">
                    <Thumb.Template><ControlTemplate TargetType="Thumb"><Border Background="#E6E6E6" CornerRadius="2"/></ControlTemplate></Thumb.Template>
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
              <Grid Background="#141414"><Track x:Name="PART_Track" IsDirectionReversed="True">
                <Track.Thumb><Thumb>
                  <Thumb.Template><ControlTemplate TargetType="Thumb"><Border Background="#5B5B5B" Margin="1" CornerRadius="3"/></ControlTemplate></Thumb.Template>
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
