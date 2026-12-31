using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

partial class Studio
{
    readonly Queue<double> frameTimes = new();
    Document? profiler;
    TextBlock metrics = null!;
    Polyline frameLine = null!;
    double lastFrame, profileTime;
    void OpenProfiler()
    {
        if (profiler != null) { ActivatePage(profiler); return; }
        metrics = Text("采集中…", Fg,13); metrics.LineHeight=26;
        var graph = new Canvas { Width=432, Height=120, Background=B("#191D24"), ClipToBounds=true };
        foreach (double ms in new[]{16.67,33.33,50})
        {
            double y=120-ms*2;
            graph.Children.Add(new Line { X1=0,Y1=y,X2=432,Y2=y,Stroke=B("#404852") });
            var mark = Text(ms.ToString("F1")+" ms",Muted,10); Canvas.SetTop(mark,y-16); Canvas.SetLeft(mark,6); graph.Children.Add(mark);
        }
        frameLine = new Polyline { Stroke=B("#FFAA58"), StrokeThickness=1.65 };
        graph.Children.Add(frameLine);
        var content = new StackPanel().Margin(18);
        content.Children.Add(Text("编辑器刷新间隔    /    最近 144 帧",Soft,13,true).Margin(0,0,0,12));
        content.Children.Add(graph);
        content.Children.Add(metrics.Margin(0,12,0,0));
        content.Children.Add(Btn("清空样本","",()=>frameTimes.Clear()).Margin(0,10,0,0));
        content.HorizontalAlignment = HorizontalAlignment.Center;
        content.VerticalAlignment = VerticalAlignment.Center;
        var surface = Box(content, Dark);
        profiler = new Document(".profiler","性能分析器",
            new EditorPage(surface, () => false, _ => { }, () => profiler = null), null, null) { Writable = false };
        AddDocument(profiler);
    }
    void RecordPerformance(double now)
    {
        if (lastFrame > 0) frameTimes.Enqueue((now-lastFrame)*1000);
        lastFrame = now;
        if (frameTimes.Count>144) frameTimes.Dequeue();
        if (profiler == null || frameTimes.Count < 2 || now-profileTime<.25) return;
        profileTime=now;
        var sorted=frameTimes.Order().ToArray();
        var points=new PointCollection();
        int index=144-sorted.Length;
        foreach (var t in frameTimes) points.Add(new Point(3*index++,Math.Clamp(120-2*t,0,120)));
        frameLine.Points=points;
        var device=gameView && secondRenderer!=null ? secondRenderer : renderer;
        var direct = gameView ? directView : null;
        metrics.Text = $"编辑器 {1000/sorted.Average():F1} FPS      平均 {sorted.Average():F2} ms      P95 {sorted[(int)Math.Ceiling(sorted.Length*.95)-1]:F2} ms\n" +
            (!gameView && screen.IsVisible ? $"场景视口更新    {stats.Text}\n" : "") +
            $"{CuiGuang.Core.NativeEngine.Backend}    ·    {(direct != null ? "独立渲染线程" : "位图回读")}\n" +
            $"对象 {scene.Objects.Count}      可见三角形 {direct?.Triangles ?? device.VisibleTriangleCount:N0}      绘制 {direct?.DrawCalls ?? device.DrawCalls}\n" +
            (direct != null ? $"GPU 直显    ·    独立线程已呈现 {direct.Count} 帧    ·    上方为编辑器帧率\n" :
            $"实例 {device.InstancedObjects}      动态灯 {device.ActiveLightCount}      动画网格 {device.AnimatedMeshCount}\n" +
            $"阴影绘制 {device.ShadowDrawCalls}      阴影贴图更新 {device.ShadowMapUpdates}\n") +
            $"托管内存 {GC.GetTotalMemory(false)/1048576.0:F1} MB      进程工作集 {Environment.WorkingSet/1048576.0:F1} MB";
    }
}
