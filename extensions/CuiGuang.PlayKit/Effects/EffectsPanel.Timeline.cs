using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CurvePath = System.Windows.Shapes.Path;

namespace CuiGuang.PlayKit.Effects;

public sealed partial class EffectsPanel
{
    static TextBox Scalar(float current,Action<float> commit)
    {
        var box=new TextBox{MinWidth=38,Margin=new Thickness(2),Padding=new Thickness(3),TextAlignment=TextAlignment.Center};
        string original=current.ToString("0.###",CultureInfo.InvariantCulture);
        void Reset()=>box.Text=original;
        box.GotKeyboardFocus+=(_,_)=>original=box.Text;
        void Accept()
        {
            if(box.Text!=original &&
                float.TryParse(box.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out var value) && float.IsFinite(value))
            {
                original=box.Text;
                commit(value);
                original=box.Text;
            }
            else Reset();
        }
        Reset();
        box.LostKeyboardFocus+=(_,_)=>Accept();
        box.PreviewKeyDown+=(_,e)=>{
            if(e.Key==Key.Enter)Accept();
            else if(e.Key==Key.Escape)Reset();
            else return;
            box.SelectAll();e.Handled=true;
        };
        return box;
    }

    void Revise(Action edit)
    {
        var scroll=inspector.VerticalOffset;
        BeforeEdit(); edit(); Refresh();
        inspector.ScrollToVerticalOffset(scroll);
    }

    ComboBox ParentPicker(FxEmitter emitter)
    {
        int current=emitter.ParentOutput;
        var options=new List<int>{-1};
        for(int i=0;i<graph.Layers.Count;i++)
        {
            emitter.ParentOutput=i;
            if(graph.ValidEvents())options.Add(i);
        }
        emitter.ParentOutput=current;
        return Choices(options.Select(i=>i<0?"独立发射":$"{i+1:00}  {graph.Layers[i].Name}").ToArray(),
            options.IndexOf(current),i=>Revise(()=>emitter.ParentOutput=options[i]));
    }

    void AddBurst(FxEmitter source,float time)
    {
        if(source.Bursts.Count>=32 || source.ParentOutput>=0)return;
        Revise(()=>source.Bursts.Add(new FxBurst{ Time=Math.Clamp(time,0,30) }));
    }

    FrameworkElement BurstList(FxEmitter source)
    {
        var panel=new StackPanel();
        var add=Act("＋ 定时爆发",()=>AddBurst(source,view.Seconds-source.Delay));
        add.IsEnabled=source.Bursts.Count<32;
        add.ToolTip="在播放头位置新增一组粒子。时间从发射器启动时开始计算。";
        Put(panel,add);
        if(source.Bursts.Count>0)Put(panel,Label("相对时间 (s)        数量",Dim,11));
        foreach(var item in source.Bursts.OrderBy(b=>b.Time))
        {
            var line=new DockPanel();
            DockItem(line,Act("移除",()=>Revise(()=>source.Bursts.Remove(item))),Dock.Right);
            var timeBox=Scalar(item.Time,t=>Revise(()=>item.Time=Math.Clamp(t,0,30)));
            timeBox.Width=72;
            DockItem(line,timeBox);
            DockItem(line,Scalar(item.Count,c=>Revise(()=>item.Count=(int)Math.Clamp(Math.Round(c),1,500))));
            Put(panel,line);
        }
        return panel;
    }

    enum TrackPart { Delay, Duration, Burst, Key, Marker, Phase, PhaseEnd }
    sealed record TrackTarget(int Row,TrackPart Part,FxBurst? Burst=null,FxTrackKey? Key=null,FxMarker? Marker=null,FxPhase? Phase=null);
    static float Snap(float time)=>Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)?time:MathF.Round(time*30)/30;

    readonly HashSet<int> laneSelection=[];
    int anchorLane;
    float loopFrom,loopTo;
    double trackZoom=1;
    bool LoopingRange=>repeat && loopTo<=graph.Duration && loopTo-loopFrom>=.009998f;
    float TrackTime(double x)=>Math.Clamp(Snap((float)((x-TrackStart)/TrackWidth*graph.Duration)),0,graph.Duration);
    int[] Lanes()=>laneSelection.Count>0?laneSelection.Order().ToArray():[row];
    void ZoomTracks(double factor,double? cursor=null)
    {
        double x=cursor??flow.ViewportWidth*.5;
        double fraction=(flow.HorizontalOffset+x-TrackStart)/TrackWidth;
        trackZoom=Math.Clamp(trackZoom*factor,1,24);
        double width=Math.Max(300,flow.ViewportWidth)*trackZoom;
        tracks.Width=trackZoom==1?double.NaN:width;
        flow.ScrollToHorizontalOffset(TrackStart+fraction*(width-TrackStart-18)-x);
        DrawTracks();
    }

    // A shared source and its event-driven children are translated only once.
    internal sealed class LaneMove(FxGraph graph,int[] lanes)
    {
        readonly Dictionary<FxEmitter,float> emitters=Sources(graph,lanes).ToDictionary(e=>e,e=>e.Delay);
        readonly Dictionary<FxTrackKey,float> keys=lanes.SelectMany(i=>graph.Layers[i].Keys).Distinct().ToDictionary(k=>k,k=>k.Time);
        static IEnumerable<FxEmitter> Sources(FxGraph graph,int[] lanes)
        {
            var sources=lanes.Select(graph.SourceOf).ToHashSet();
            foreach(int i in sources)
            {
                var e=graph.Layers[i].Emit;
                if(e.ParentOutput<0 || !sources.Contains(graph.SourceOf(e.ParentOutput)))yield return e;
            }
        }
        public float Move(float seconds)
        {
            float lower=-emitters.Values.Min(),upper=30-emitters.Values.Max();
            if(keys.Count>0){lower=Math.Max(lower,-keys.Values.Min());upper=Math.Min(upper,30-keys.Values.Max());}
            float delta=Math.Clamp(seconds,lower,upper);
            foreach(var (emitter,time) in emitters)emitter.Delay=Math.Clamp(time+delta,0,30);
            foreach(var (key,time) in keys)key.Time=Math.Clamp(time+delta,0,30);
            return delta;
        }
    }

    void SelectLane(int lane,bool drag)
    {
        bool ctrl=Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        bool shift=Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        if(shift)
        {
            if(!ctrl)laneSelection.Clear();
            int a=Math.Min(anchorLane,lane),b=Math.Max(anchorLane,lane);
            for(int i=a;i<=b && i<graph.Layers.Count;i++)laneSelection.Add(i);
        }
        else
        {
            anchorLane=lane;
            if(ctrl)
            {
                if(!laneSelection.Add(lane) && laneSelection.Count>1)laneSelection.Remove(lane);
            }
            else if(!drag || !laneSelection.Contains(lane))
            {
                var group=graph.Layers[lane].Group;
                laneSelection.Clear();laneSelection.Add(lane);
                if(group.Length>0)
                    for(int i=0;i<graph.Layers.Count;i++)if(graph.Layers[i].Group==group)laneSelection.Add(i);
            }
        }
    }
    void ConfigureTimeline()
    {
        TrackTarget? target=null;
        LaneMove? movement=null;
        PhaseMove? phaseMove=null;
        double start=0;
        float initial=0;
        bool changed=false,range=false;
        tracks.PreviewMouseWheel+=(_,e)=>{
            if(!Keyboard.Modifiers.HasFlag(ModifierKeys.Control))return;
            ZoomTracks(Math.Pow(1.25,e.Delta/120d),e.GetPosition(flow).X);e.Handled=true;
        };
        flow.SizeChanged+=(_,_)=>{
            if(trackZoom!=1 && flow.Content==tracks)tracks.Width=Math.Max(300,flow.ViewportWidth)*trackZoom;
        };
        tracks.MouseLeftButtonDown+=(_,e)=>{
            var p=e.GetPosition(tracks);
            int lane=(int)Math.Floor((p.Y-LaneTop)/32);
            int source=(uint)lane<graph.Layers.Count?graph.SourceOf(lane):-1;
            target=(e.OriginalSource as FrameworkElement)?.Tag as TrackTarget;
            if(source>=0)
            {
                SelectLane(lane,target!=null);
                bool multi=Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
                Choose(multi && !laneSelection.Contains(lane)?graph.SourceOf(laneSelection.Min()):source,0);
                if(multi)return;
            }
            if(p.X<TrackStart)return;
            playing=false;State();
            if(e.ClickCount==2)
            {
                if(target?.Marker is {} marker){EditMarker(marker);return;}
                if(target?.Phase is {} section){EditPhase(section);return;}
                if(target?.Key is {} key){EditKey(target.Row,key);return;}
                if(source>=0 && target==null)
                {
                    var em=graph.Layers[source].Emit;
                    AddBurst(em,TrackTime(p.X)-em.Delay);
                    e.Handled=true;return;
                }
            }
            start=p.X;changed=false;range=p.Y<24 && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
            if(range)initial=TrackTime(p.X);
            else if(target!=null)
            {
                initial=target.Part switch
                {
                    TrackPart.Duration=>graph.Layers[target.Row].Emit.Duration,TrackPart.Burst=>target.Burst!.Time,
                    TrackPart.Marker=>target.Marker!.Time,TrackPart.Key=>target.Key!.Time,
                    TrackPart.Phase=>target.Phase!.Start,TrackPart.PhaseEnd=>target.Phase!.Start+target.Phase.Length,
                    _=>graph.Layers[target.Row].Emit.Delay
                };
                if(target.Part==TrackPart.Delay)movement=new LaneMove(graph,Lanes());
                if(target.Phase is {} phase)
                {
                    phaseMove=new PhaseMove(graph,phase);laneSelection.Clear();laneSelection.UnionWith(phase.Tracks);
                    PauseAt(phase.Start);DrawTracks();
                }
                if(target.Part is TrackPart.Marker or TrackPart.Key)PauseAt(initial);
            }
            else Scrub(p.X);
            tracks.CaptureMouse();e.Handled=true;
        };
        tracks.MouseMove+=(_,e)=>{
            if(!tracks.IsMouseCaptured)return;
            double x=e.GetPosition(tracks).X;
            if(range)
            {
                float end=TrackTime(x);
                loopFrom=Math.Min(initial,end);loopTo=Math.Max(initial,end);
                DrawTracks();
                status.Text=$"循环区间    {loopFrom:0.###} – {loopTo:0.###} s";
                return;
            }
            if(target==null){Scrub(x);return;}
            if(!changed && Math.Abs(x-start)<2)return;
            var em=graph.Layers[target.Row].Emit;
            float offset=target.Part is TrackPart.Duration or TrackPart.Burst?em.Delay:0;
            float value=Math.Clamp(Snap(offset+initial+(float)((x-start)/TrackWidth*graph.Duration))-offset,0,30);
            if(target.Key!=null && graph.Layers[target.Row].Keys.Any(k=>k!=target.Key &&
                k.Property==target.Key.Property && Math.Abs(k.Time-value)<.0001f))return;
            if(!changed){BeforeEdit();changed=true;}
            if(target.Part==TrackPart.Phase)value=phaseMove!.To(value);
            else if(target.Part==TrackPart.PhaseEnd)
            {
                var phase=target.Phase!;
                phase.Length=Math.Clamp(value-phase.Start,.01f,Math.Max(.01f,30-phase.Start));
                value=phase.Start+phase.Length;
            }
            else if(target.Part==TrackPart.Duration)em.Duration=value;
            else if(target.Part==TrackPart.Burst)target.Burst!.Time=value;
            else if(target.Part==TrackPart.Marker)target.Marker!.Time=value;
            else if(target.Part==TrackPart.Key)target.Key!.Time=value;
            else value=movement!.Move(value-initial)+initial;
            Edited();
            status.Text=$"{target.Phase?.Label??target.Marker?.Label??graph.Layers[target.Row].Name}    {value:0.000} s    ·    按住 Alt 取消帧吸附";
        };
        tracks.MouseLeftButtonUp+=(_,_)=>tracks.ReleaseMouseCapture();
        tracks.LostMouseCapture+=(_,_)=>{
            if(changed){changed=false;Inspect();Hint();}
            if(range){range=false;if(LoopingRange)PauseAt(loopFrom);Hint();}
            target=null;movement=null;phaseMove=null;
        };
    }

    void DrawLane(int index,Action<UIElement,double,double> place)
    {
        var layer=graph.Layers[index];
        int source=graph.SourceOf(index);
        var em=graph.Layers[source].Emit;
        bool child=em.ParentOutput>=0;
        var origin=child?graph.Layers[graph.SourceOf(em.ParentOutput)].Emit:em;
        double delay=origin.Delay+(child?em.Delay+(em.Trigger==FxTrigger.Death?origin.Lifetime:0):0);
        double y=LaneTop+index*32;
        var tint=Accents[source%Accents.Length];
        double X(double s)=>TrackStart+TrackWidth*s/graph.Duration;
        bool selected=laneSelection.Count==0?row==source:laneSelection.Contains(index);
        place(new Border{Width=TrackStart-1,Height=31,Background=selected?Active:Pane,
            BorderBrush=tint,BorderThickness=new Thickness(3,0,0,0)},0,y);
        var label=Label((layer.Draw.Enabled?"":"关 ")+(layer.Group.Length>0?layer.Group+" / ":"")+layer.Name,layer.Draw.Enabled?White:Dim);
        label.MaxWidth=TrackStart-12;label.ToolTip=$"{layer.Name}  ←  {graph.Layers[source].Name}，点击编辑实际发射源";
        place(label,7,y+3);
        double span=origin.Rate>0?origin.Duration:0;
        double last=Math.Max(span,origin.Bursts.Count==0?0:origin.Bursts.Max(b=>b.Time));
        if(delay>graph.Duration || origin.Burst==0 && origin.Rate==0 && origin.Bursts.Count==0)
        {
            place(Label(delay>graph.Duration?"超出循环范围":"未发射",Dim,11),TrackStart+4,y+4);
            return;
        }
        double x=X(delay), width=Math.Max(6,X(delay+span)-x);
        double end=delay+last+em.Lifetime+(child && em.Trigger is FxTrigger.Plane or FxTrigger.SceneHit?origin.Lifetime:0);
        string mode=child?$"{graph.Layers[em.ParentOutput].Name} · {EventName(em.Trigger)} ×{em.Children}":
            $"{em.Rate:0.##} / s   {span:0.##} s";
        string text=(source==index?"":$"← {graph.Layers[source].Name}    ")+mode;
        string info=$"{text}    启动 {delay:0.###} s    尾段至 {end:0.###} s";
        place(new Border{Background=tint,Opacity=.13,Height=24,Width=X(end)-x,IsHitTestVisible=false},x,y+4);
        place(new Border{Background=tint,Height=24,Width=width,Opacity=layer.Draw.Enabled?(selected?.43:.24):.11,
            Tag=new TrackTarget(source,TrackPart.Delay),Cursor=Cursors.SizeWE,ToolTip=info},x,y+4);
        place(new Border{Background=tint,Height=2,Width=width,IsHitTestVisible=false},x,y+4);
        if(!child && origin.Rate>0)
            place(new Border{Background=tint,Height=24,Width=6,Cursor=Cursors.SizeWE,ToolTip="拖动改变持续发射时间",
                Tag=new TrackTarget(source,TrackPart.Duration)},Math.Min(x+width,X(graph.Duration))-3,y+4);
        var caption=Label(text,layer.Draw.Enabled?White:Dim,11);
        caption.MaxWidth=Math.Max(0,X(graph.Duration)-x-14);caption.IsHitTestVisible=false;
        place(caption,x+7,y+5);
        void Diamond(double time,int count,FxBurst? burst)
        {
            place(new CurvePath{Data=Geometry.Parse("M0,-6 L6,0 L0,6 L-6,0 Z"),Fill=tint,
                Tag=new TrackTarget(source,burst==null || child?TrackPart.Delay:TrackPart.Burst,burst),
                Cursor=Cursors.SizeWE,ToolTip=$"{time:0.###} s    爆发 {count} 粒子"},X(time),y+16);
        }
        if(!child || em.Trigger is not (FxTrigger.Plane or FxTrigger.SceneHit))
        {
            if(origin.Burst>0)Diamond(delay,origin.Burst*(child?em.Children:1),null);
            foreach(var burst in origin.Bursts)Diamond(delay+burst.Time,burst.Count*(child?em.Children:1),burst);
        }
        if(end>graph.Duration)
            place(new Border{Width=4,Height=24,Background=Selected,ToolTip=$"循环会截断约 {end-graph.Duration:0.##} 秒尾段"},X(graph.Duration),y+4);
    }
    static string EventName(FxTrigger trigger)=>trigger switch
    {
        FxTrigger.Birth=>"出生",FxTrigger.Death=>"消亡",FxTrigger.SceneHit=>"场景碰撞",_=>"碰撞范围"
    };
}
