using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CurvePath=System.Windows.Shapes.Path;

namespace CuiGuang.PlayKit.Effects;

public sealed partial class EffectsPanel
{
    readonly StackPanel trackTools=new(){Orientation=Orientation.Horizontal};
    static readonly string[] TrackNames=["尺寸倍率","透明度","偏移 X","偏移 Y","偏移 Z","自发光倍率"];
    static string TrackLabel(FxTrackKey key)=>$"{key.Time:0.###} s    {TrackNames[(int)key.Property]}   {key.Value:0.###}";

    void BuildTrackTools()
    {
        var tools=Act("轨道 ▾");
        tools.Click+=(_,_)=>{
            var menu=new ContextMenu{PlacementTarget=tools};
            void Item(string name,Action choose)
            {
                var action=new MenuItem{Header=name};
                action.Click+=(_,_)=>choose();menu.Items.Add(action);
            }
            Item("全选轨道",()=>{laneSelection.UnionWith(Enumerable.Range(0,graph.Layers.Count));DrawTracks();});
            Item("分组或重命名…",()=>EditGroup(false));
            Item("取消分组",()=>EditGroup(true));
            Item("整体平移…",()=>NudgeTracks());
            Item("复制轨道动画",CopyTrackAnimation);
            if(trackClipboard!=null)Item("粘贴动画到播放头",PasteTrackAnimation);
            menu.Items.Add(new Separator());
            Item("＋ 技能阶段…",()=>EditPhase(null));
            if(graph.Phases.Count==0)Item("建立蓄力 → 释放 → 命中 → 消散",CreatePhases);
            foreach(var phase in graph.Phases.OrderBy(p=>p.Start))
                Item($"阶段 · {phase.Label}    {phase.Start:0.##} s",()=>{PauseAt(phase.Start);EditPhase(phase);});
            Item("＋ 镜头冲击…",()=>EditMarker(null,FxCue.Impact));
            Item("移动挂点试演…",MotionDialog);
            Item("导出图集或序列帧…",()=>Guard(ExportDialog));
            menu.Items.Add(new Separator());
            Item("以播放头为循环起点",()=>{
                loopFrom=Math.Min(view.Seconds,graph.Duration-.01f);
                if(loopTo<=loopFrom)loopTo=graph.Duration;DrawTracks();
            });
            Item("以播放头为循环终点",()=>{
                loopTo=Math.Max(.01f,view.Seconds);
                if(loopFrom>=loopTo)loopFrom=0;DrawTracks();
            });
            Item("清除循环区间",()=>{loopTo=loopFrom=0;DrawTracks();});
            Item("适应时间轴",()=>ZoomTracks(0));
            var markerMenu=new MenuItem{Header="事件标记",IsEnabled=graph.Markers.Count>0};
            foreach(var marker in graph.Markers.OrderBy(m=>m.Time))
            {
                var edit=new MenuItem{Header=$"{marker.Time:0.###} s   {marker.Label}"};
                edit.Click+=(_,_)=>{PauseAt(marker.Time);EditMarker(marker);};
                markerMenu.Items.Add(edit);
            }
            menu.Items.Add(markerMenu);
            foreach(int lane in Lanes())
            {
                var layer=graph.Layers[lane];
                if(layer.Keys.Count==0)continue;
                var keyMenu=new MenuItem{Header=layer.Name+" · 关键帧"};
                foreach(var key in layer.Keys.OrderBy(k=>k.Time))
                {
                    var edit=new MenuItem{Header=TrackLabel(key)};
                    edit.Click+=(_,_)=>{PauseAt(key.Time);EditKey(lane,key);};
                    keyMenu.Items.Add(edit);
                }
                menu.Items.Add(keyMenu);
            }
            menu.IsOpen=true;
        };
        foreach(var button in new[]{tools,Act("＋ 关键帧",()=>EditKey(Lanes()[0],null)),
            Act("＋ 事件",()=>EditMarker(null)),Act("缩小",()=>ZoomTracks(.75)),Act("放大时间",()=>ZoomTracks(1.5))})
        {
            button.Padding=new Thickness(5,2,5,2);
            Put(trackTools,button);
        }
        trackTools.ToolTip="按住 Ctrl 多选或滚轮缩放，按住 Shift 选择连续轨道或拖动标尺设置循环区间。";
    }

    // All values are staged outside the graph. Cancel and invalid entries leave the undo stack untouched.
    bool TrackDialog(string title,Action<Action<string,FrameworkElement>> fields,Func<string?> commit,Action? remove=null)
    {
        PauseAt(view.Seconds);
        var body=new StackPanel{Margin=new Thickness(15)};
        var scroll=new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            MaxHeight=Math.Max(240,SystemParameters.WorkArea.Height-80)};
        var window=new Window{Owner=Window.GetWindow(this),Title=title,Content=scroll,Background=Back,Foreground=White,
            ResizeMode=ResizeMode.NoResize,Width=370,SizeToContent=SizeToContent.Height,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false,FontFamily=FontFamily,FontSize=13};
        fields((name,input)=>{
            var bar=new DockPanel{Margin=new Thickness(0,4,0,4)};
            var label=Label(name,Dim);label.Width=105;DockItem(bar,label);DockItem(bar,input);Put(body,bar);
        });
        var tip=Label("",Selected);tip.TextWrapping=TextWrapping.Wrap;Put(body,tip);
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
        if(remove!=null)Put(buttons,Act("删除",()=>{Revise(remove);window.DialogResult=true;}));
        var cancel=Act("取消",()=>window.DialogResult=false);cancel.IsCancel=true;Put(buttons,cancel);
        var ok=Act("应用",()=>{
            string? reason=commit();
            if(reason==null)window.DialogResult=true;else tip.Text=reason;
        },true);
        ok.IsDefault=true;Put(buttons,ok);Put(body,buttons);
        return window.ShowDialog()==true;
    }

    static TextBox TrackNumber(float value)=>new(){Text=value.ToString("0.######",CultureInfo.InvariantCulture),Padding=new Thickness(4)};
    static bool ReadTrack(TextBox box,float min,float max,out float value)=>
        float.TryParse(box.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out value) && value>=min && value<=max;
    void NudgeTracks()
    {
        var lanes=Lanes();var delta=TrackNumber(0);
        TrackDialog($"平移选中的 {lanes.Length} 条轨道",field=>field("秒，可为负数",delta),()=>{
            if(!ReadTrack(delta,-30,30,out var amount))return "请填写 −30 至 30 秒。";
            if(amount!=0)Revise(()=>new LaneMove(graph,lanes).Move(amount));
            return null;
        });
    }
    void EditGroup(bool clear)
    {
        var lanes=Lanes();
        void Apply(string group)=>Revise(()=>{foreach(int i in lanes)graph.Layers[i].Group=group;});
        if(clear){Apply("");return;}
        var title=new TextBox{Text=graph.Layers[lanes[0]].Group,MaxLength=32,Padding=new Thickness(4)};
        TrackDialog($"为 {lanes.Length} 条轨道分组",field=>field("组名",title),()=>{
            if(string.IsNullOrWhiteSpace(title.Text))return "请输入组名。";
            Apply(title.Text.Trim());return null;
        });
    }
    internal static readonly string[] CueLabels=["事件标记","镜头震动","推近回弹","闪白","径向色差","冲击波扭曲","重击组合"];
    void EditMarker(FxMarker? current,FxCue initial=FxCue.Marker)
    {
        if(current==null && graph.Markers.Count>=128){status.Text="最多 128 个事件标记。";return;}
        var time=TrackNumber(current?.Time??view.Seconds);
        var label=new TextBox{Text=current?.Label??CueLabels[(int)initial],MaxLength=64,Padding=new Thickness(4)};
        var length=TrackNumber(current?.Length??.32f);
        var power=TrackNumber(current?.Strength??.45f);
        var cue=Choices(CueLabels,(int)(current?.Cue??initial),i=>{
            if(CueLabels.Contains(label.Text))label.Text=CueLabels[i];
            length.IsEnabled=power.IsEnabled=i>0;
        });
        length.IsEnabled=power.IsEnabled=cue.SelectedIndex>0;
        TrackDialog("标记与镜头   /   游戏渲染预览",field=>{
            field("类型",cue);field("时间 (s)",time);field("事件名称",label);
            field("时长 (s)",length);field("强度 0 – 1",power);
        },()=>{
            if(!ReadTrack(time,0,30,out float seconds))return "时间范围为 0 至 30 秒。";
            if(!ReadTrack(length,.01f,30,out float duration) || !ReadTrack(power,0,1,out float amount))
                return "时长 0.01 至 30 秒，强度 0 至 1。";
            if(string.IsNullOrWhiteSpace(label.Text))return "请输入事件名称。";
            Revise(()=>{
                var marker=current??new FxMarker();
                marker.Time=seconds;marker.Label=label.Text.Trim();
                marker.Cue=(FxCue)cue.SelectedIndex;marker.Length=duration;marker.Strength=amount;
                if(current==null)graph.Markers.Add(marker);
            });
            if(cue.SelectedIndex>0)
            {
                if(gamePreview.Visibility!=Visibility.Visible)ShowGamePreview();
                PauseAt(seconds+duration*.15f);
            }
            return null;
        },current==null?null:()=>graph.Markers.Remove(current));
    }
    void EditKey(int lane,FxTrackKey? key)
    {
        var lanes=key==null?Lanes():[lane];
        var layer=graph.Layers[lane];
        var time=TrackNumber(key?.Time??view.Seconds);
        var value=TrackNumber(key?.Value??layer.At(FxTrackProperty.Scale,view.Seconds));
        var property=Choices(TrackNames,(int)(key?.Property??FxTrackProperty.Scale),i=>{
            value.Text=layer.At((FxTrackProperty)i,view.Seconds).ToString("0.###",CultureInfo.InvariantCulture);
        });
        TrackDialog($"关键帧   /   {(lanes.Length==1?layer.Name:$"{lanes.Length} 条轨道")}",
            field=>{field("动画属性",property);field("时间 (s)",time);field("关键帧值",value);},()=>{
                var prop=(FxTrackProperty)property.SelectedIndex;
                var (min,max)=FxTrackKey.Range(prop);
                if(!ReadTrack(time,0,30,out float seconds))return "时间范围为 0 至 30 秒。";
                if(!ReadTrack(value,min,max,out float v))return $"数值范围为 {min} 至 {max}。";
                var entries=lanes.Select(i=>graph.Layers[i]).ToArray();
                FxTrackKey? Match(FxLayer output)=>output.Keys.FirstOrDefault(k=>k.Property==prop && Math.Abs(k.Time-seconds)<.00001f);
                if(key!=null && Match(layer) is {} other && key!=other)return "此处已有同一属性的关键帧。";
                if(key==null && entries.Any(l=>l.Keys.Count>=256 && Match(l)==null))return "每条轨道最多 256 个关键帧。";
                Revise(()=>{
                    foreach(var output in entries)
                    {
                        var point=key??Match(output);
                        if(point==null)output.Keys.Add(point=new FxTrackKey());
                        point.Time=seconds;point.Property=prop;point.Value=v;
                    }
                });
                return null;
            },key==null?null:()=>layer.Keys.Remove(key));
    }

    void DrawAnnotations(Action<UIElement,double,double> place)
    {
        double X(float time)=>TrackStart+TrackWidth*time/graph.Duration;
        if(LoopingRange)
        {
            place(new Border{Width=X(loopTo)-X(loopFrom),Height=tracks.Height,Background=Mint,Opacity=.09,IsHitTestVisible=false},X(loopFrom),0);
            foreach(float t in new[]{loopFrom,loopTo})place(new Border{Width=2,Height=tracks.Height,Background=Mint,IsHitTestVisible=false},X(t),0);
        }
        foreach(var marker in graph.Markers)
        {
            if(marker.Time>graph.Duration)continue;
            double x=X(marker.Time);
            place(new Border{Width=1,Height=tracks.Height,Background=Selected,Opacity=.62,IsHitTestVisible=false},x,0);
            var flag=new CurvePath{Data=Geometry.Parse("M0,0 H13 L9,5 L13,10 H0 Z"),Fill=Selected,Cursor=Cursors.SizeWE,
                ToolTip=$"{marker.Label}    {marker.Time:0.###} s    双击编辑",Tag=new TrackTarget(0,TrackPart.Marker,Marker:marker)};
            place(flag,x,13);
        }
        for(int i=0;i<graph.Layers.Count;i++)
            foreach(var key in graph.Layers[i].Keys)
            {
                if(key.Time>graph.Duration)continue;
                int index=(int)key.Property;
                var point=new CurvePath{Data=Geometry.Parse("M0,-4 L4,0 L0,4 L-4,0 Z"),Fill=Accents[index%Accents.Length],
                    Stroke=Back,StrokeThickness=1,Cursor=Cursors.SizeWE,Tag=new TrackTarget(i,TrackPart.Key,Key:key),
                    ToolTip=TrackLabel(key)+"    双击编辑"};
                place(point,X(key.Time),LaneTop+32*i+4+index*4.7);
            }
    }
}
