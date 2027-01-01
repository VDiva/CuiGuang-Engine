using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using CuiGuang.Core;
using CuiGuang.PlayKit;
using CuiGuang.PlayKit.Effects;
using Microsoft.Win32;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

abstract partial class MaterialWorkspace
{
    readonly EnginePreview engine = new(false);
    protected void SeekSurface(float? seconds){OpenEnginePreview();engine.SetSurfaceTime(seconds);}
    bool previewChosen;
    internal Func<(Scene Scene, GameObject Target)>? ScenePreviewSource
    {
        set => engine.SceneSource = value;
    }

    protected virtual int ActiveSlot => 0;
    protected void OpenEnginePreview()
    {
        if (engine.Visibility != Visibility.Visible) engine.Studio(World.Primitive("球体"));
    }

    partial void ShowEnginePreview(MaterialAsset source, MaterialSlot? slot)
    {
        engine.Material(source, slot, ActiveSlot);
        if (!previewChosen && (slot?.Shader != null || slot?.Animation is { } animation &&
            (animation.Scroll != Vector2.Zero || animation.Rotation != 0 || animation.Fresnel != 0 ||
             animation.Dissolve != 0 || animation.PulseHz != 0))) OpenEnginePreview();
        preview.DeferRender = engine.Visibility == Visibility.Visible;
    }

    partial void InitializeEnginePreview(Grid host, StackPanel buttons)
    {
        host.Children.Add(engine);
        void QuickPreview()
        {
            previewChosen = true;
            engine.Visibility = Visibility.Collapsed;
            if (preview.DeferRender) preview.ResumeRender();
        }
        preview.SurfaceChanged += QuickPreview;
        foreach (Button control in buttons.Children.OfType<Button>())
            control.Click += (_, _) => QuickPreview();
        var options = new ContextMenu { Placement = PlacementMode.Bottom };
        void Command(string title, Action action)
        {
            var item = new MenuItem { Header = title };
            item.Click += (_, _) => { try { action(); } catch (Exception ex) { Error(ex.Message); } };
            options.Items.Add(item);
        }
        foreach (var shape in new[] { "球体", "立方体", "四边形", "圆柱体" })
            Command("游戏渲染 · " + shape, () => engine.Studio(World.Primitive(shape)));
        Command("加载自定义模型…", () =>
        {
            var picker = new OpenFileDialog { Filter = "三维模型|*.glb;*.gltf;*.obj;*.fbx" };
            if (picker.ShowDialog(Window.GetWindow(this)) == true)
                engine.Studio(ModelLoader.Load(picker.FileName));
        });
        Command("在选中对象与场景中预览", engine.UseSelection);
        Command("自动环绕 / 停止", () => { OpenEnginePreview(); engine.ToggleSpin(); });
        Command("灯光与 HDRI 全景…", StudioLights);
        Command("UV 展开与接缝…", UVInspector);
        options.Items.Add(new Separator());
        foreach (var (name, i) in new[] { ("柔光", 0), ("日落", 1), ("夜景", 2) })
            Command("环境光 · " + name, () => { OpenEnginePreview(); engine.SetLight(i); });
        options.Items.Add(new Separator());
        Command("定格左半画面 / 取消对比", () => { OpenEnginePreview(); engine.Compare(); });
        Command("实时对比另一材质…", () =>
        {
            var dialog=new OpenFileDialog { Filter="材质|*.cgmat" };
            if(dialog.ShowDialog(Window.GetWindow(this))!=true)return;
            OpenEnginePreview();engine.SetComparison(MaterialAsset.Load(dialog.FileName));
        });
        Command("显示 / 隐藏着色器指令统计", () => { OpenEnginePreview(); engine.ToggleProfile(); });
        Command("材质复杂度热力图 / 关闭", () => { OpenEnginePreview(); engine.ToggleHeat(); });
        Command("导出透明背景 PNG…", () =>
        {
            OpenEnginePreview();
            var dialog=new SaveFileDialog { Filter="PNG|*.png",DefaultExt=".png",FileName="材质预览" };
            if(dialog.ShowDialog(Window.GetWindow(this))==true) engine.SavePng(dialog.FileName);
        });
        Command("放大游戏预览", () =>
        {
            OpenEnginePreview();
            var parent = Window.GetWindow(this);
            var dialog = new Window { Owner = parent, Title = "实时渲染预览   ·   Esc 返回", Width = 920, Height = 700,
                WindowStartupLocation = WindowStartupLocation.CenterOwner };
            dialog.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) dialog.Close(); };
            host.Children.Remove(engine);
            try { dialog.Content = engine; dialog.ShowDialog(); }
            finally { dialog.Content = null; host.Children.Add(engine); }
        });
        Command("返回快速预览", QuickPreview);
        var toggle = Btn("渲染 ▾", "游戏渲染、场景、模型与画面对比", () => options.IsOpen = true);
        toggle.Height = 23;
        options.PlacementTarget = toggle;
        buttons.Children.Add(toggle);
    }
}

sealed partial class GraphPanel
{
    protected override int ActiveSlot => slot;

    partial void AnimationSettings(MaterialSlot? prior)
    {
        var panel = Group("动态表面与粒子联动", graph.Animation != null);
        var current = graph.Animation ?? new SurfaceAnimation(Vector2.Zero);
        void Set(SurfaceAnimation next)
        {
            current = next;
            graph.Animation = next;
            OpenEnginePreview();
        }
        Property(panel, "坐标", Choice(["模型 UV", "世界 XZ"], current.WorldXZ ? 1 : 0, i =>
        {
            Set(current with { WorldXZ = i == 1 }); Update();
        }));
        void Control(string label, float value, float min, float max, Action<float> edit) =>
            Property(panel, label, LiveNumber(value, edit, min, max, uniform:true));
        Control("滚动 U / 秒", current.Scroll.X, -4, 4, v => Set(current with { Scroll = new(v, current.Scroll.Y) }));
        Control("滚动 V / 秒", current.Scroll.Y, -4, 4, v => Set(current with { Scroll = new(current.Scroll.X, v) }));
        Control("旋转 圈/秒", current.Rotation, -2, 2, v => Set(current with { Rotation = v }));
        Control("菲涅尔强度", current.Fresnel, 0, 16, v => Set(current with { Fresnel = v }));
        Control("菲涅尔指数", current.FresnelPower, .1f, 16, v => Set(current with { FresnelPower = v }));
        Control("呼吸 Hz", current.PulseHz, 0, 10, v => Set(current with { PulseHz = v }));
        Control("溶解", current.Dissolve, 0, 1, v => Set(current with { Dissolve = v }));
        var p = current.Particles ?? new ParticleMaterialResponse();
        void SetParticle(ParticleMaterialResponse next)
        {
            p = next;
            graph.Animation = current = current with { Particles = p };
        }
        panel.Children.Add(Text("下列参数在粒子工坊绑定此材质后生效", Muted, 11).Margin(0, 8, 0, 3));
        Control("随年龄淡出", p.Fade, 0, 1, v => SetParticle(p with { Fade = v }));
        Control("速度增亮", p.SpeedGlow, 0, 4, v => SetParticle(p with { SpeedGlow = v }));
        Control("随机色差", p.ColorVariation, 0, 1, v => SetParticle(p with { ColorVariation = v }));
        panel.Children.Add(Btn("重置动态参数", "保留贴图、图案和节点", () => { graph.Animation = null; Update(); }));
    }
}
