using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace CuiGuang.PlayKit.Effects;

public sealed partial class EffectsPanel
{
    readonly TextBlock statsText=Label("",White,11);
    readonly Border statsBadge=new(){HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top,
        Padding=new Thickness(6,2,6,2),Margin=new Thickness(6),CornerRadius=new CornerRadius(3),
        Background=new SolidColorBrush(Color.FromArgb(210,18,22,27)),IsHitTestVisible=false};
    bool showStats;
    int peak;
    long lastSample;
    int ticks;
    double fps;
    FxGraph? measured;

    void ConfigurePreview()
    {
        statsBadge.Child=statsText;
        Panel.SetZIndex(statsBadge,50);Put(previewHost,statsBadge);
        EnableDrops(previewHost,()=>graph.Layers[row].Draw);
        view.BeforeMove=()=>BeforeEdit();
        view.Moved=Edited;
        view.MoveEnded=()=>{
            var scroll=inspector.VerticalOffset;Inspect();inspector.ScrollToVerticalOffset(scroll);
        };
        void Toggle(string title,Action<bool> run)
        {
            var option=new MenuItem{Header=title,IsCheckable=true};
            option.Click+=(_,_)=>{run(option.IsChecked);view.InvalidateVisual();};
            previewOptions.Items.Add(option);
        }
        Toggle("显示发射位置操纵轴",active=>view.ShowHandles=active);
        Toggle("显示性能统计",active=>{showStats=active;Preview();});
        var backdrop=new MenuItem{Header="背景"};
        foreach(var (caption,color) in new (string,Brush?)[]{("默认",null),("黑色",Brushes.Black),("中灰",Brushes.Gray),("白色",Brushes.White)})
        {
            var item=new MenuItem{Header=caption};
            item.Click+=(_,_)=>{view.Backdrop=color;view.InvalidateVisual();};
            backdrop.Items.Add(item);
        }
        previewOptions.Items.Add(backdrop);
        var views=new MenuItem{Header="视角"};
        foreach(var (caption,angle,tilt) in new[]{("默认",.31,.44),("正视",0,.02),("侧视",Math.PI/2,.02),("俯视",0,1.53)})
        {
            var item=new MenuItem{Header=caption};
            item.Click+=(_,_)=>view.SetCamera(angle,tilt);views.Items.Add(item);
        }
        previewOptions.Items.Add(views);
    }

    void UpdateStats(string scope)
    {
        long start=Stopwatch.GetTimestamp();
        bool engine=gamePreview.Visibility==Visibility.Visible;
        int live=engine?gamePreview.ParticleCount:view.RefreshParticles();
        double elapsed=engine?gamePreview.SamplingMs:Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        var sampled=engine?gamePreview.SampleStats:view.Stats;
        if(measured!=view.Graph){measured=view.Graph;peak=ticks=0;lastSample=start;}
        if(playing && IsVisible)
        {
            ticks++;
            double seconds=Stopwatch.GetElapsedTime(lastSample,start).TotalSeconds;
            if(seconds>=.5){fps=ticks/seconds;ticks=0;lastSample=start;}
        }
        else {ticks=0;lastSample=start;fps=0;}
        peak=Math.Max(peak,live);
        int dropped=sampled.Dropped;
        string warning=dropped==0?"":$"截断 {dropped}   ·   每输出上限 {FxSampler.PerOutputLimit}";
        counter.Text=$"{scope}{live} 粒子";
        statsBadge.Visibility=showStats || dropped!=0?Visibility.Visible:Visibility.Collapsed;
        if(!showStats && dropped==0)return;
        statsText.Foreground=dropped>0?Selected:White;
        var rows=new List<string>();
        if(dropped>0)rows.Add(warning);
        if(showStats)
        {
            rows.Add($"{scope}存活 {live}   峰值 {peak}   采样 {elapsed:0.00} ms");
            if(playing)rows.Add($"预览更新 {fps:0.0} 帧 / 秒");
            for(int i=0;i<graph.Layers.Count;i++)if(view.Graph.Layers[i].Draw.Enabled)
                rows.Add($"{graph.Layers[i].Name}    {sampled.Live[i]} / {sampled.Requested[i]}   {sampled.Milliseconds[i]:0.000} ms");
        }
        statsText.Text=string.Join("\n",rows);
    }
}
