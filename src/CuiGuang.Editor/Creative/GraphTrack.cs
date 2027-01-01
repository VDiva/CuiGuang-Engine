using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

sealed partial class GraphPanel
{
    void MaterialTimeline(StackPanel panel,SurfaceNode node)
    {
        var track=node.Track??SurfaceTrack.Linear();
        var points=track.Keys.ToArray();
        void Apply(float length,Vector2[] keys)
        {
            var next=new SurfaceTrack(length,keys);
            next.Validate();
            node.Track=next;Update();OpenEnginePreview();
        }
        Property(panel,"周期（秒）",Number(track.Duration,v=>Apply(v,track.Keys),.05f,600));
        var chart=new Canvas{Height=108,Background=B("#14191D"),ClipToBounds=true,
            ToolTip="点击空白插入关键帧，拖动点调时刻和权重，右键删除中间点。"};
        void Paint()
        {
            chart.Children.Clear();
            var line=new Polyline{Stroke=B("#67D8CC"),StrokeThickness=2,IsHitTestVisible=false};
            chart.Children.Add(line);
            foreach(var key in points)
            {
                double x=6+key.X*Math.Max(1,chart.ActualWidth-12), y=6+96*(1-key.Y);
                line.Points.Add(new(x,y));
                At(chart,new Ellipse{Width=10,Height=10,Fill=B("#FFD27C"),IsHitTestVisible=false},x-5,y-5);
            }
        }
        int index=-1;
        Vector2 Local(Point p)=>new(Math.Clamp((float)((p.X-6)/Math.Max(1,chart.ActualWidth-12)),0,1),
            Math.Clamp((float)(1-(p.Y-6)/96),0,1));
        int Hit(Vector2 p)=>Array.FindIndex(points,key=>Math.Abs(key.X-p.X)*chart.ActualWidth<10&&Math.Abs(key.Y-p.Y)<.12f);
        var caption=Text("横轴为时间，纵轴为 B 的权重。",Soft,11);
        chart.SizeChanged+=(_,_)=>Paint();
        chart.MouseLeftButtonDown+=(_,e)=>{
            var p=Local(e.GetPosition(chart));index=Hit(p);
            if(index<0)
            {
                if(points.Length==5||points.Any(k=>Math.Abs(k.X-p.X)<.004f)){caption.Text="最多 5 个点，右键删除中间点。";return;}
                points=points.Append(p).OrderBy(k=>k.X).ToArray();
                index=Array.IndexOf(points,p);Paint();
            }
            chart.CaptureMouse();e.Handled=true;
        };
        chart.MouseMove+=(_,e)=>{
            var p=Local(e.GetPosition(chart));
            if(index>=0&&chart.IsMouseCaptured)
            {
                float gap=index==0||index==points.Length-1?0:(points[index+1].X-points[index-1].X);
                p.X=index==0?0:index==points.Length-1?1:gap<.0021f?points[index].X:
                    Math.Clamp(p.X,points[index-1].X+.001f,points[index+1].X-.001f);
                points[index]=p;Paint();
            }
            caption.Text=$"{p.X*track.Duration:0.###} 秒    B 权重 {p.Y:P0}    {points.Length}/5";
        };
        chart.MouseLeftButtonUp+=(_,e)=>{
            if(index<0)return;
            index=-1;chart.ReleaseMouseCapture();e.Handled=true;Apply(track.Duration,points);
        };
        chart.MouseRightButtonDown+=(_,e)=>{
            int hit=Hit(Local(e.GetPosition(chart)));
            if(hit>0&&hit<points.Length-1)Apply(track.Duration,points.Where((_,i)=>i!=hit).ToArray());
            e.Handled=true;
        };
        var scrub=new Slider{Minimum=0,Maximum=track.Duration,IsMoveToPointEnabled=true,ToolTip="按住拖动检查某一帧，松开继续播放"};
        scrub.ValueChanged+=(_,_)=>{if(scrub.IsMouseCaptureWithin){SeekSurface((float)scrub.Value);caption.Text=$"预览 {scrub.Value:0.###} 秒";}};
        scrub.LostMouseCapture+=(_,_)=>SeekSurface(null);
        panel.Children.Add(chart);panel.Children.Add(caption.Margin(0,5));
        Property(panel,"拖动试播",scrub);
    }
}
