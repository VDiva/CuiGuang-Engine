using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace CuiGuang.PlayKit.Effects;

public sealed partial class EffectsPanel
{
    bool CameraLane=>graph.Markers.Any(m=>m.Cue!=FxCue.Marker);
    int LaneTop=>24+(graph.Phases.Count>0?25:0)+(CameraLane?25:0);
    FxTrackKey[]? trackClipboard;
    ComboBox loopMode=null!;
    void CopyTrackAnimation()
    {
        var keys=graph.Layers[Lanes()[0]].Keys;
        if(keys.Count==0){status.Text="首个选中轨道没有关键帧。";return;}
        float first=keys.Min(k=>k.Time);
        trackClipboard=keys.Select(k=>new FxTrackKey{Time=k.Time-first,Value=k.Value,Property=k.Property}).ToArray();
        status.Text=$"已复制 {keys.Count} 个关键帧。选择目标轨道并将播放头移到粘贴位置。";
    }
    void PasteTrackAnimation()
    {
        if(trackClipboard==null)return;
        var edits=new Dictionary<FxLayer,List<FxTrackKey>>();
        foreach(var lane in Lanes())
        {
            var target=graph.Layers[lane];var keys=target.Keys.ToList();
            foreach(var key in trackClipboard)
            {
                float t=key.Time+view.Seconds;
                if(t>30){status.Text="粘贴会超过 30 秒。";return;}
                keys.RemoveAll(k=>k.Property==key.Property && Math.Abs(k.Time-t)<.00001f);
                keys.Add(new FxTrackKey{Time=t,Property=key.Property,Value=key.Value});
            }
            if(keys.Count>256){status.Text="每轨最多 256 个关键帧。";return;}
            edits[target]=keys;
        }
        Revise(()=>{foreach(var (layer,keys) in edits)layer.Keys=keys;});
    }

    // Take a single snapshot at mouse-down. Parent/child emitters share a clock.
    internal sealed class PhaseMove(FxGraph graph,FxPhase phase)
    {
        readonly LaneMove? lanes=phase.Tracks.Length==0?null:new LaneMove(graph,phase.Tracks);
        readonly float start=phase.Start;
        readonly Dictionary<FxMarker,float> markers=graph.Markers.Where(m=>m.Time>=phase.Start &&
            m.Time<phase.Start+phase.Length).ToDictionary(m=>m,m=>m.Time);
        internal float To(float time)
        {
            float delta=Math.Clamp(time,0,Math.Max(0,30-phase.Length))-start;
            if(lanes!=null)delta=lanes.Move(delta);
            foreach(var (m,t) in markers)m.Time=Math.Clamp(t+delta,0,30);
            return phase.Start=Math.Clamp(start+delta,0,30);
        }
    }
    void CreatePhases()
    {
        string[] names=["蓄力","释放","命中","消散"];
        float[] stops=[0,.3f,.48f,.6f,1];
        Revise(()=>{
            for(int i=0;i<4;i++)
            {
                var p=new FxPhase{Label=names[i],Start=graph.Duration*stops[i],Length=graph.Duration*(stops[i+1]-stops[i])};
                p.Tracks=Enumerable.Range(0,graph.Layers.Count).Where(n=>{
                    var em=graph.Layers[graph.SourceOf(n)].Emit;
                    if(em.ParentOutput>=0)em=graph.Layers[graph.SourceOf(em.ParentOutput)].Emit;
                    return em.Delay>=p.Start && em.Delay<graph.Duration*stops[i+1];
                }).ToArray();
                graph.Phases.Add(p);
            }
        });
    }
    void EditPhase(FxPhase? current)
    {
        if(current==null && graph.Phases.Count>=64){status.Text="最多 64 个阶段。";return;}
        var name=new TextBox{Text=current?.Label??"技能阶段",MaxLength=40,Padding=new(4)};
        float initial=current?.Start??Math.Min(view.Seconds,graph.Duration-.01f);
        var time=TrackNumber(initial);
        var length=TrackNumber(current?.Length??Math.Clamp(graph.Duration-initial,.01f,.5f));
        var bind=Choices(["不关联轨道","关联当前所选轨道","保留已关联轨道"],current==null?1:2,_=>{});
        var info=Label(current==null?"拖动阶段可移动关联轨道与区间内事件。":
            string.Join("、",current.Tracks.Select(i=>graph.Layers[i].Name)),Dim,11);
        info.TextWrapping=TextWrapping.Wrap;
        var loop=new CheckBox{Content="应用后循环此阶段",Foreground=White};
        TrackDialog("编排技能阶段",field=>{
            field("名称",name);field("开始 (s)",time);field("持续 (s)",length);
            field("一起移动",bind);field("关联轨道",info);field("预览",loop);
        },()=>{
            if(string.IsNullOrWhiteSpace(name.Text))return "请输入阶段名称。";
            if(!ReadTrack(time,0,30,out float start) || !ReadTrack(length,.01f,30,out float span) ||
                start+span>30.00001f)return "阶段至少 0.01 秒，结束不能超过 30 秒。";
            if(loop.IsChecked==true && start+span>graph.Duration+.000001f)return "循环区间不能超过特效时长。";
            var section=current??new FxPhase();
            Revise(()=>{
                section.Label=name.Text.Trim();section.Start=start;section.Length=span;
                section.Tracks=bind.SelectedIndex switch{1=>Lanes(),2=>section.Tracks,_=>[]};
                if(current==null)graph.Phases.Add(section);
            });
            PauseAt(start);
            if(loop.IsChecked==true)
            {
                loopMode.SelectedIndex=0;loopFrom=start;loopTo=Math.Min(graph.Duration,start+span);
                playing=true;State();DrawTracks();
            }
            return null;
        },current==null?null:()=>graph.Phases.Remove(current));
    }

    void DrawPhases(Action<UIElement,double,double> place)
    {
        double X(float t)=>TrackStart+TrackWidth*t/graph.Duration;
        double y=24;
        void Bar(float from,float length,string text,Brush color,TrackTarget target)
        {
            if(from>=graph.Duration)return;
            double left=X(from),width=Math.Max(4,X(Math.Min(graph.Duration,from+length))-left);
            string tip=$"{text}    {from:0.###} – {from+length:0.###} s    拖动平移，双击编辑";
            var panel=new Border{Background=color,Height=21,Width=width,Opacity=.43,
                Cursor=Cursors.SizeWE,Tag=target,ToolTip=tip};
            place(panel,left,y+1);
            var label=Label(text,White,11);label.IsHitTestVisible=false;label.MaxWidth=Math.Max(0,width-10);
            place(label,left+3,y+2);
            if(target.Phase!=null)
                place(new Border{Background=color,Height=21,Width=4,Cursor=Cursors.SizeWE,ToolTip="调整阶段长度",
                    Tag=target with {Part=TrackPart.PhaseEnd}},left+width-4,y+1);
        }
        if(graph.Phases.Count>0)
        {
            place(Label("技能阶段",Mint,11),8,y+2);
            int i=0;
            foreach(var p in graph.Phases.OrderBy(p=>p.Start))
                Bar(p.Start,p.Length,p.Label,Accents[i++%Accents.Length],new(0,TrackPart.Phase,Phase:p));
            y+=25;
        }
        if(CameraLane)
        {
            place(Label("镜头事件",Selected,11),8,y+2);
            foreach(var m in graph.Markers.Where(m=>m.Cue!=FxCue.Marker).OrderBy(m=>m.Time))
                Bar(m.Time,m.Length,m.Label,Selected,new(0,TrackPart.Marker,Marker:m));
        }
    }
}
