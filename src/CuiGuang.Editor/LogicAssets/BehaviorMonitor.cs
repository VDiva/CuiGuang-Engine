using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Numerics;
using CuiGuang.Core;
using CuiGuang.Gameplay;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

sealed partial class LogicForm
{
    async void ChooseBehavior(Button anchor)
    {
        var choices=new List<DebugActorPicker.Item>();
        foreach(var actor in PlaySession.Current?.Scene.Objects ?? [])
            if(actor.ActiveInHierarchy && actor.Get<LogicAssetsComponent>()?.Agent!=null)
                choices.Add(new(actor.Name,"当前编辑器",actor.Name==PreferredActor ? 4 : 0,()=>MonitorBehavior(actor,Guid.Empty)));
        if(!string.IsNullOrWhiteSpace(DebugProjectRoot))
        {
            anchor.IsEnabled=false;
            try
            {
                var agents=await AnimationWatch.ReadAsync(DebugProjectRoot,AnimationWatch.BehaviorPicker,CancellationToken.None);
                if (!anchor.IsVisible) return;
                foreach(var actor in agents)
                    choices.Add(new(actor.Name,"Rust 主编辑器",actor.Name==PreferredActor ? 4 : 0,()=>MonitorBehavior(null,actor.Id)));
            }
            catch (Exception) { /* A classic session does not require a running bridge. */ }
            finally { anchor.IsEnabled=true; }
        }
        if (choices.Count==0) hint.Text="请先把行为树应用到对象，在同一项目运行游戏。";
        else if(choices.Count==1) choices[0].Pick();
        else DebugActorPicker.Open(anchor,choices);
    }

    async void MonitorBehavior(GameObject? local,Guid id)
    {
        var map=new Canvas {Width=232,Height=200,ClipToBounds=true,Background=B("#13232C")};
        var title=Text("正在读取行为树…",Green,13);
        var path=Text("",Blue,12);
        var board=Text("",Soft,12);
        path.TextWrapping=board.TextWrapping=TextWrapping.Wrap;
        var right=Below(title.Margin(10,5),Below(path.Margin(10,6),board.Margin(10,5)));
        var close=Tool("close","结束观察",()=>preview.Child=null);
        var content=Docked(map,close,Scroll(right));
        content.Height=200;
        preview.Child=content;
        string Result(NodeResult result) => result switch
        { NodeResult.Running=>"执行中", NodeResult.Failure=>"失败",_=>"成功" };
        try
        {
            while (preview.Child==content && content.IsVisible)
            {
                AnimationWatch.Snapshot? frame=null;
                if(local!=null)
                {
                    if(PlaySession.Current?.Scene.Objects.Contains(local)==true)
                        frame=AnimationWatch.CaptureBehavior(id,local,true);
                }
                else frame=(await AnimationWatch.ReadAsync(DebugProjectRoot!,id,CancellationToken.None)).FirstOrDefault();
                if(preview.Child!=content) break;
                if(frame?.Behavior is not {} ai) { title.Text="对象已移除或场景停止。"; break; }
                title.Text=$"{frame.Name}    {ai.Reason}";
                path.Text="执行记录  "+string.Join("   ",ai.Trace.Select(node=>$"#{node.Id} {OpName(node.Operation)} · {Result(node.Result)}"));
                board.Text="黑板   "+string.Join("    ",frame.Values!.Select(pair=>$"{pair.Key} = {pair.Value:G4}"));
                DrawBehavior(map,ai);
                await Task.Delay(125);
            }
        }
        catch(Exception ex) { title.Text="观察已结束  ·  "+ex.GetBaseException().Message; }
    }

    static void DrawBehavior(Canvas map,AnimationWatch.BehaviorFrame ai)
    {
        map.Children.Clear();
        var pos=ai.Position.Position();
        float length=Math.Max(1,Math.Max(Math.Max(ai.Sight,ai.Reach),ai.Hearing));
        foreach(var p in ai.Path) length=Math.Max(length,Vector3.Distance(pos,p.Position()));
        if(ai.Target is {} target) length=Math.Max(length,Vector3.Distance(pos,target.Position()));
        if(ai.Destination is {} goal) length=Math.Max(length,Vector3.Distance(pos,goal.Position()));
        double k=77/length;
        Point Project(Vector3 v)=>new(116+(v.X-pos.X)*k,88+(v.Z-pos.Z)*k);
        var center=Project(pos);
        void Circle(Point p,double r,string tint,bool fill=false)
        {
            var dot=new Ellipse { Width=r*2,Height=r*2,Stroke=B(tint),Fill=fill?B(tint):null };
            Canvas.SetLeft(dot,p.X-r); Canvas.SetTop(dot,p.Y-r); map.Children.Add(dot);
        }
        var wedge=new Polygon { Stroke=B("#7DD7A6"),Fill=B("#334D9A82") };
        wedge.Points.Add(center);
        var forward=ai.Forward.Position();
        double yaw=Math.Atan2(forward.Z,forward.X);
        for(int i=0;i<=40;i++)
        {
            double a=yaw+(i/40d-.5)*ai.ViewAngle*Math.PI/180d;
            wedge.Points.Add(new(center.X+Math.Cos(a)*k*ai.Sight,center.Y+Math.Sin(a)*k*ai.Sight));
        }
        map.Children.Add(wedge);
        Circle(center,k*ai.Hearing,"#8CB4D0");
        Circle(center,k*ai.Reach,"#FF9E92");
        var route=new Polyline {Stroke=B("#FAB959"),StrokeThickness=2};
        route.Points.Add(center);
        foreach(var point in ai.Path) route.Points.Add(Project(point.Position()));
        map.Children.Add(route);
        Circle(center,3,Fg,true);
        if(ai.Destination is {} end) Circle(Project(end.Position()),5,"#FAB959");
        if(ai.Target is {} focus) Circle(Project(focus.Position()),3,"#FF9E92",true);
        var legend=Text("绿 视野   蓝 听觉   红 攻击/记忆   黄 路径",Soft,10.5);
        Canvas.SetLeft(legend,8); Canvas.SetTop(legend,176); map.Children.Add(legend);
    }
}
