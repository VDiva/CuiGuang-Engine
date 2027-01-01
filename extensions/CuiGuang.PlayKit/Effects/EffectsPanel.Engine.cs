using System.Windows;
using System.Windows.Controls;
using CuiGuang.Core;

namespace CuiGuang.PlayKit.Effects;

public sealed partial class EffectsPanel
{
    readonly EnginePreview gamePreview = new(true);
    internal Func<(Scene Scene, GameObject Target)>? ScenePreviewSource
    {
        set => gamePreview.SceneSource = value;
    }

    internal void ShowGamePreview()
    {
        gamePreview.Studio();
        view.Visibility = Visibility.Hidden;
        UpdateEnginePreview();
    }

    partial void InitEnginePreview()
    {
        previewHost.Children.Add(gamePreview);
        void Option(string text, Action run)
        {
            var item = new MenuItem { Header = text };
            item.Click += (_, _) => Guard(() => { run(); UpdateEnginePreview(); });
            previewOptions.Items.Add(item);
        }
        Option("工坊预览与空间编辑", () =>
        {
            gamePreview.Visibility = Visibility.Collapsed;
            view.Visibility = Visibility.Visible;
            view.RefreshParticles();
        });
        Option("游戏渲染 · 独立预览", ShowGamePreview);
        Option("移动挂点试演…",MotionDialog);
        Option("导出图集或 PNG 序列…",ExportDialog);
        var sceneItem = new MenuItem { Header = "游戏渲染 · 选中对象与场景" };
        sceneItem.Click += (_, _) => Guard(() =>
        {
            gamePreview.UseSelection();
            view.Visibility = Visibility.Hidden;
            UpdateEnginePreview();
        });
        previewOptions.Opened += (_, _) => sceneItem.IsEnabled = gamePreview.SceneSource != null;
        previewOptions.Items.Add(sceneItem);
        var diagnostics = new MenuItem { Header = "质量与性能" };
        previewOptions.Items.Add(diagnostics);
        void InspectGame()
        {
            if (gamePreview.Visibility != Visibility.Visible) ShowGamePreview();
            Preview();
        }
        var tiers = new MenuItem {Header="设备质量预览"};
        diagnostics.Items.Add(tiers);
        foreach (var (label,level) in new[] { ("手机 · 低",FxQuality.Low), ("手机 · 中",FxQuality.Medium),
            ("桌面 · 高",FxQuality.High), ("桌面 · 极高",FxQuality.Ultra) })
        {
            var item = new MenuItem{ Header=label, IsCheckable=true, IsChecked=level==FxQuality.High };
            item.Click+=(_,_)=>Guard(()=>{
                foreach(MenuItem option in tiers.Items)option.IsChecked=option==item;
                gamePreview.Quality=level;
                InspectGame();
            });
            tiers.Items.Add(item);
        }
        void Mode(string title, bool initial, Action<bool> set)
        {
            var item = new MenuItem{Header=title,IsCheckable=true,IsChecked=initial};
            item.Click+=(_,_)=>Guard(()=>{set(item.IsChecked);InspectGame();});
            diagnostics.Items.Add(item);
        }
        Mode("过度绘制热力图",false,value=>gamePreview.Overdraw=value);
        Mode("GPU 运动计算",true,value=>gamePreview.Compute=value);
        Mode("显示性能与预算",false,value=>gamePreview.Profile=value);
        var adaptive=new MenuItem{Header="按粒子 GPU 耗时自动调档"};
        diagnostics.Items.Add(adaptive);
        foreach(var ms in new double[]{0,1,2,4,8})
        {
            var target=new MenuItem{Header=ms==0?"关闭":$"{ms} ms",IsCheckable=true,IsChecked=ms==0};
            target.Click+=(_,_)=>Guard(()=>{
                foreach(MenuItem m in adaptive.Items)m.IsChecked=m==target;
                gamePreview.ParticleFrameBudget=ms;InspectGame();
            });
            adaptive.Items.Add(target);
        }
        Option("定格左半画面 / 取消对比", () =>
        {
            if (gamePreview.Visibility != Visibility.Visible)
            {
                ShowGamePreview();
            }
            gamePreview.Compare();
        });
        previewOptions.Items.Add(new Separator());
        TrackSources();
    }

    void MotionDialog()
    {
        var settings=gamePreview.Rig;
        var mode=Choices(["静止","直线","圆周","挥砍弧线","冲刺急停"],(int)settings.Mode,_=>{});
        var distance=TrackNumber(settings.Radius);var speed=TrackNumber(settings.Speed);
        var facing=TrackNumber(settings.Heading);
        var history=Choices(["跟随挂点","出生后脱离"],settings.Historical?1:0,_=>{});
        var rotate=Choices(["固定朝向","沿切线旋转"],settings.Turn?1:0,_=>{});
        TrackDialog("移动挂点   /   独立预览",field=>{
            field("轨迹",mode);field("半径 / 半程",distance);field("速度 (m/s)",speed);
            field("方向 (°)",facing);field("朝向",rotate);field("运动空间",history);
            var help=Label("仅影响独立预览和出片。挥砍与冲刺到终点后停住，拖动播放头可回看。",Dim,11);
            help.TextWrapping=TextWrapping.Wrap;field("说明",help);
        },()=>{
            if(!ReadTrack(distance,.01f,50,out float radius) || !ReadTrack(speed,.01f,100,out float rate) ||
                !ReadTrack(facing,-360,360,out float angle))return "半径 0.01 – 50，速度 0.01 – 100，方向 ±360°。";
            gamePreview.Rig=new((FxRigMode)mode.SelectedIndex,radius,rate,angle,history.SelectedIndex==1,rotate.SelectedIndex==1);
            if(gamePreview.Visibility!=Visibility.Visible || gamePreview.UsesScene)ShowGamePreview();
            PauseAt(0);playing=true;State();return null;
        });
    }

    partial void UpdateEnginePreview()
    {
        if (gamePreview.Visibility != Visibility.Visible || view.Graph == null) return;
        gamePreview.ShowGrid = view.GridVisible;
        gamePreview.PreviewEffect(view.Graph, view.Seconds);
    }
}
