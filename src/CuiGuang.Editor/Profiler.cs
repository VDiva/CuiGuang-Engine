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
        metrics = Text(sceneRenderer == null ? "打开视口后开始采集" : "采集中…", Fg,13);
        metrics.LineHeight = 22;
        metrics.TextWrapping = TextWrapping.Wrap;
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
        content.Children.Add(Text("右击分析器标签选「浮动窗口」，再切回视口实时采集 GPU 数据。", Muted, 12));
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
        renderer.EnableGpuProfiling = profiler != null;
        if (secondRenderer != null) secondRenderer.EnableGpuProfiling = profiler != null;
        if (directView != null) directView.EnableGpuProfiling = profiler != null;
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
        var timing = direct != null ? direct.Timing : device.LastGpuTiming;
        var resources = direct != null ? direct.Resources : device.GetResourceStats();
        var rendering = direct != null ? direct.RenderStats : device.RenderStats;
        var renderMetrics = rendering is { } emitted
            ? $"渲染 ECS   实体 {emitted.Entities}   同步变换 {emitted.TransformUpdates}   重算法线矩阵 {emitted.NormalUpdates}   实例绘制 {emitted.InstancedObjects} 个对象\n"
            : "";
        var gpuMetrics = timing is { } gpu
            ? $"最近 GPU 帧 {gpu.Frame}   /   {gpu.Total:F2} ms     阴影 {gpu.Shadows:F2}     不透明 {gpu.Opaque:F2}\n" +
              $"  准备与反射 {gpu.SceneSetupAndReflections:F2}    几何 {gpu.Geometry:F2}    延迟光照 {gpu.DeferredLighting:F2}    天空与扩展 {gpu.SkyAndOpaquePasses:F2}\n" +
              $"透明 {gpu.Transparent:F2}     后期 {gpu.Post:F2}     叠加 {gpu.Overlay:F2}      单位 ms\n"
            : "暂无已完成的 GPU 时间戳\n";
        if (resources is { } r)
        {
            gpuMetrics += $"网格 {r.Meshes}     纹理 {r.Textures}     视口资源估算 {r.EstimatedBytes/1048576d:F1} MiB\n";
            if (r.LocalUsage is { } usage && r.LocalBudget is { } budget)
                gpuMetrics += $"进程本地显存 {usage/1048576d:F1} MiB     预算 {budget/1048576d:F1} MiB\n";
        }
        var scriptMetrics = "";
        if (session != null)
        {
            var ecs = session.Scripts.EcsStats;
            var batch = session.Scripts.BatchStats;
            scriptMetrics =
                $"ECS 脚本实体 {ecs.Entities}（含禁用）   Fixed {ecs.FixedUpdate}   Update {ecs.Update}   Late {ecs.LateUpdate}   运动组件 {ecs.MotionComponents}\n" +
                $"可批处理 {batch.Kernels} 项   上帧计算 {batch.Evaluated} 行（并行 {batch.ParallelRows}）   回退 {batch.Replayed} 行   主线程收尾 {batch.MainThreadCalls} 次\n";
        }
        metrics.ToolTip = "渲染实体包括激活的网格、二维图形、绳索和局部灯光。\n变换和法线矩阵按本帧更新的三维网格对象计数。" +
            (session == null ? "" :
            "\n可批处理项按挂载的脚本回调计数，不含单句运动组件。\n回退表示改用原回调，主线程收尾统计批量计算后调用函数的次数。");
        metrics.Text = $"编辑器 {1000/sorted.Average():F1} FPS      平均 {sorted.Average():F2} ms      P95 {sorted[(int)Math.Ceiling(sorted.Length*.95)-1]:F2} ms\n" +
            (!gameView && screen.IsVisible ? $"场景视口更新    {stats.Text}\n" : "") +
            $"{CuiGuang.Core.NativeEngine.Backend}    ·    {(direct != null ? "独立渲染线程" : "位图回读")}\n" +
            $"对象 {scene.Objects.Count}      可见三角形 {direct?.Triangles ?? device.VisibleTriangleCount:N0}      绘制 {rendering?.DrawCalls ?? direct?.DrawCalls ?? device.DrawCalls} 次\n" +
            renderMetrics + scriptMetrics +
            (direct != null ? $"GPU 直显    ·    独立线程已呈现 {direct.Count} 帧    ·    上方为编辑器帧率\n" :
            $"动态灯 {device.ActiveLightCount}      动画网格 {device.AnimatedMeshCount}\n" +
            $"阴影绘制 {device.ShadowDrawCalls}      阴影贴图更新 {device.ShadowMapUpdates}\n") +
            gpuMetrics +
            $"托管内存 {GC.GetTotalMemory(false)/1048576.0:F1} MiB      进程工作集 {Environment.WorkingSet/1048576.0:F1} MiB";
    }
}
