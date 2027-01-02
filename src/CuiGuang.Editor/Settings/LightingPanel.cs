using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using CuiGuang.Core;
using CuiGuang.Runtime;
using Microsoft.Win32;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

internal sealed partial class StudioSettingsWindow
{
    FrameworkElement LightingPanel()
    {
        if(currentScene == null) return Note("请停止游戏，并从项目设置打开光照烘焙。");
        var panel=new StackPanel();
        var options=new StackPanel();
        panel.Children.Add(options);
        var quality=new ComboBox { ItemsSource=new[]{"预览 · 16 像素 / 面","标准 · 32 像素 / 面","精细 · 64 像素 / 面"}, SelectedIndex=1 };
        var bounces=new ComboBox
        {
            ItemsSource=new[]{"1 次 · 兼容已有烘焙","2 次 · 室内推荐","3 次","4 次"},
            SelectedIndex=0,
            ToolTip="多次反弹可表现附近墙面和地面的反射色。反弹次数越多，烘焙耗时越长。"
        };
        var count=new ComboBox { ItemsSource=new[]{"关闭","1 × 1","2 × 2","3 × 3","4 × 4"}, SelectedIndex=2 };
        var names=new[]{"自动网格"}.Concat(currentScene.Objects.Select((o,i)=>$"{i+1}    {o.Name}")).ToArray();
        var anchor=new ComboBox { ItemsSource=names,SelectedIndex=0,MaxDropDownHeight=190 };
        count.IsEnabled=true;
        anchor.SelectionChanged+=(_,_)=>count.IsEnabled=anchor.SelectedIndex==0;
        var duration=Input(120);
        var shadows=Toggle(true,"烘焙平行光阴影");
        var strict=Toggle(false,"仅包含带静态碰撞体的对象");
        void Line(string label, FrameworkElement control)
        {
            var text=Text(label,Soft);
            text.Width=98;
            AutomationProperties.SetName(control,label);
            options.Children.Add(Docked(text,null,control).Margin(0,0,0,9));
        }
        Line("烘焙质量",quality);
        Line("漫反射反弹",bounces);
        Line("探针位置",anchor);
        Line("探针网格",count);
        Line("最长秒数",duration);
        options.Children.Add(shadows.Margin(0,4,0,6));
        options.Children.Add(strict.Margin(0,4,0,6));
        var status=Note($"当前场景已烘焙 {currentScene.Objects.Count(o=>o.Get<BakedSurfaceComponent>()!=null)} 个物体。");
        var progress=new ProgressBar {Height=4,Maximum=100,Visibility=Visibility.Collapsed};
        CancellationTokenSource? running=null;
        Scene? ready=null;
        var stop=Command("取消烘焙",()=>running?.Cancel(),width:86);
        var apply=Command("应用结果",()=>{},true,84);
        apply.Click+=(_,_)=>Queue(ready!);
        apply.IsEnabled=false;
        void Queue(Scene snapshot)
        {
            PendingLighting=snapshot;
            apply.IsEnabled=false;
            status.Text="点击设置窗口底部的「保存」后写回当前场景。可用 Ctrl+Z 撤销。";
        }
        async void Run()
        {
            if (building) return;
            if (!int.TryParse(duration.Text,out int seconds) || seconds is <1 or >3600)
            { status.Text="时间上限需在 1 到 3600 秒之间。"; return; }
            var settings=new BakeSettings((BakeQuality)quality.SelectedIndex,shadows.IsChecked==true,
                count.SelectedIndex,seconds,strict.IsChecked==true,anchor.SelectedIndex-1)
                { DiffuseBounces=bounces.SelectedIndex+1, AssetRoot=root, Incremental=true };
            try
            {
                building=true;
                options.IsEnabled=actions.IsEnabled=apply.IsEnabled=false;
                running=new();
                stop.Visibility=progress.Visibility=Visibility.Visible;
                progress.Value=0;
                status.Text=$"正在计算可见性与间接光，最多反弹 {settings.DiffuseBounces} 次…";
                var copy=currentScene.Clone();
                var info=new Progress<int>(p=>progress.Value=Math.Max(p,progress.Value));
                var stats=await Task.Run(()=>LightBaker.Bake(copy,settings,running.Token,info));
                ready=copy;
                apply.IsEnabled=true;
                var extra=settings.DiffuseBounces>1 ? $"  额外追踪 {stats.SecondaryRays:N0} 条光线。" : "";
                if (stats.ReusedReceivers+stats.ReusedProbes>0)
                    extra+=$"  复用了 {stats.ReusedReceivers} 张光照贴图和 {stats.ReusedProbes} 个探针。";
                status.Text=$"{stats.Receivers} 个物体    {stats.Probes} 个探针    {stats.Bytes/1048576d:F2} MiB    {stats.Seconds:F2} 秒。{extra}点击应用结果写回。";
            }
            catch (OperationCanceledException) { status.Text="已取消或达到时间上限，场景未改变。"; }
            catch (Exception e) { status.Text=e.GetBaseException().Message; }
            finally
            {
                running?.Dispose();
                running=null;
                stop.Visibility=progress.Visibility=Visibility.Collapsed;
                options.IsEnabled=actions.IsEnabled=true;
                building=false;
            }
        }
        options.Children.Add(Row(Command("开始烘焙",Run,true).Margin(0,0,8),Command("清除烘焙",()=>
        {
            var copy=currentScene.Clone();
            LightBaker.Clear(copy);
            Queue(copy);
        })));
        stop.Visibility=Visibility.Collapsed;
        panel.Children.Add(progress.Margin(0,8,0,4));
        panel.Children.Add(status.Margin(0,8,0,6));
        panel.Children.Add(Row(apply,stop.Margin(8,0,0)));
        return panel;
    }

    void ShowReport(ReleaseReview report)
    {
        var text=new TextBox { Text=report.Report(),IsReadOnly=true,AcceptsReturn=true,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,
            Padding=new(12),FontSize=13,VerticalContentAlignment=VerticalAlignment.Top };
        var dialog=new Window {Title=$"发布检查  ·  {report.Platform}",Owner=this,Width=Math.Min(820,ActualWidth),
            Height=Math.Min(670,SystemParameters.WorkArea.Height*.9),Background=B(Bg),
            WindowStartupLocation=WindowStartupLocation.CenterOwner};
        var save=Command("保存报告",()=>
        {
            var picker=new SaveFileDialog { FileName=$"发布检查-{report.Platform}.txt", Filter="文本文件|*.txt" };
            try { if(picker.ShowDialog(dialog)==true) File.WriteAllText(picker.FileName,text.Text); }
            catch(Exception e) { MessageBox.Show(dialog,e.Message,"保存失败"); }
        });
        dialog.Content=Below(Docked(null,save,Text($"资源清单    {report.Files.Length} 个文件    {report.Diagnostics.Length} 条提示",Fg,14,true))
            .Margin(0,0,0,10),text).Margin(16,16);
        dialog.ShowDialog();
    }
}
