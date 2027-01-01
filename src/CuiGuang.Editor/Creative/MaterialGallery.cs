using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

sealed partial class GraphPanel
{
    void PinnedFields()
    {
        var pins = graph.Nodes.Where(n => n.Pinned && n.Kind is SurfaceNodeKind.Color or SurfaceNodeKind.Scalar).ToList();
        if (pins.Count == 0) return;
        var panel = Group("★ 收藏参数");
        foreach (var n in pins)
        {
            string name = n.Parameter ?? $"{Info(n.Kind).Name} #{n.Id}";
            var field = n.Kind == SurfaceNodeKind.Color
                ? ColorEntry($"#{n.Rgb:X6}", false, text => SetColor(n,text), text => PreviewColor(n,text))
                : LiveNumber(n.Value, v => n.Value = v, 0, 16, control: n.Control);
            field.ToolTip = name;
            Property(panel, name, field, Btn("×", "取消收藏", () => { n.Pinned = false; Update(); }, 23));
        }
    }

    static SurfaceGraph Pattern(SurfaceNodeKind kind, uint start, uint end, float frequency,
        float metal, float rough, float emission = 0, SurfaceAnimation? animation = null)
    {
        var result = new SurfaceGraph
        {
            Nodes =
            [
                new() { Id = 1, Rgb = start, Position = new(16, 24), Parameter = "主色", Pinned = true },
                new() { Id = 2, Rgb = end, Position = new(16, 188), Parameter = "辅色", Pinned = true },
                new() { Id = 3, Kind = kind, A = 1, B = 2, Position = new(272, 60), Frequency = frequency },
                new() { Id = 4, Kind = SurfaceNodeKind.Scalar, Value = rough, Parameter = "表面粗糙度", Control = new(0,1,.01f,"表面"), Position = new(272, 222) }
            ],
            Output = 3, Metallic = metal, RoughnessInput = 4, Emission = emission, Animation = animation
        };
        if (emission > 0)
        {
            result.Nodes.Add(new SurfaceNode { Id = 5, Kind = SurfaceNodeKind.Scalar, Value = emission,
                Position = new(272, 372), Parameter = "发光强度", Pinned = true });
            result.EmissionInput = 5;
        }
        return result;
    }

    internal static IEnumerable<(string Title, string Description, SurfaceGraph Graph)> MaterialTemplates()
    {
        yield return ("铜绿斑驳", "金属度遮罩", Patina());
        yield return ("釉面砖", "砖缝与粗糙度", GlazedBricks());
        yield return ("拉丝银", "冷色金属", Pattern(SurfaceNodeKind.Noise, 0x818895, 0xCED8DB, 59, .93f, .23f));
        yield return ("暖金", "高反射金属", Pattern(SurfaceNodeKind.Clouds, 0xB77525, 0xFFE290, 5, 1, .18f));
        yield return ("玄武岩", "岩石颗粒", Pattern(SurfaceNodeKind.Clouds, 0x262435, 0x78766B, 13, 0, .92f));
        yield return ("暖肤", "皮肤底色", Pattern(SurfaceNodeKind.Noise, 0xBC7969, 0xF8C7A8, 14, 0, .64f));
        var glass = Pattern(SurfaceNodeKind.Gradient, 0x6397C6, 0xB9EDE6, 1, 0, .09f, 0, new(Vector2.Zero, Fresnel: 2.6f));
        glass.Nodes.Add(new SurfaceNode { Id = 5, Kind = SurfaceNodeKind.Scalar, Value = .32f,
            Position = new(272, 372), Parameter = "透明度", Pinned = true, Control = new(0,1,.01f,"表面") });
        glass.AlphaInput = 5;
        glass.AlphaMode = MaterialAlphaMode.Blend;
        yield return ("海蓝玻璃", "半透明 · 菲涅尔", glass);
        yield return ("双色漫画", "卡通网点", Pattern(SurfaceNodeKind.Dots, 0x160F35, 0xFF6264, 11, 0, .94f));
        yield return ("霓虹流线", "滚动 · 呼吸发光", Pattern(SurfaceNodeKind.Stripe, 0x09112C, 0x22CFCF,
            8, .18f, .36f, 2.7f, new(new(.14f, .03f), .05f, .6f, PulseHz: .7f)));
        var halo = Pattern(SurfaceNodeKind.Rings, 0x020526, 0x587FFF,
            3, .08f, .25f, .95f, new(Vector2.Zero, PulseHz: 1.3f) { Particles = new(.65f, 1.8f, .2f) });
        halo.Nodes.AddRange([
            new() { Id = 6, Kind = SurfaceNodeKind.Scalar, Value = 2, Position = new(16, 447), Parameter = "遮罩增益" },
            new() { Id = 7, Kind = SurfaceNodeKind.Scalar, Value = 0, Position = new(16, 606) },
            new() { Id = 8, Kind = SurfaceNodeKind.Radial, Frequency = 1, A = 6, B = 7, Position = new(271, 530) }
        ]);
        halo.AlphaInput = 8;
        halo.AlphaMode = MaterialAlphaMode.Blend;
        yield return ("星环", "粒子 · 径向渐隐", halo);
        yield return ("潮汐波面", "时间 · 世界坐标 · 顶点偏移", new SurfaceGraph
        {
            Nodes =
            [
                new() { Id = 1, Position = new(12, 35), Rgb = 0x075076, Parameter = "深水", Pinned = true },
                new() { Id = 2, Position = new(12, 225), Rgb = 0x7FEEE0, Parameter = "浪尖", Pinned = true },
                new() { Id = 3, Position = new(251, 140), Kind = SurfaceNodeKind.Function,
                    FunctionName = "波形", A = 1, B = 2 },
                new() { Id = 4, Position = new(251, 305), Kind = SurfaceNodeKind.Custom,
                    Expression = "float3(0,0.08*sin(world.x*4+time*2+world.z*2),0)" },
                new() { Id = 5, Position = new(251, -26), Kind = SurfaceNodeKind.Fresnel, Value = 3.5f }
            ],
            Functions = [new("波形", "lerp(a,b,0.5+0.5*sin(world.x*4+time*2+world.z*2))")],
            Output = 3, VertexInput = 4, EmissionMapInput = 5, Emission = .35f, Metallic = .27f, Roughness = .18f
        });
        yield return ("脉冲能量", "菲涅尔 · 时间 · 柔和交界", new SurfaceGraph
        {
            Nodes =
            [
                new() { Id = 1, Position = new(8, 24), Rgb = 0x59C2FD, Parameter = "能量色", Pinned = true },
                new() { Id = 2, Position = new(8, 187), Kind = SurfaceNodeKind.Fresnel, Value = 1.7f },
                new() { Id = 3, Position = new(8, 344), Kind = SurfaceNodeKind.DepthFade },
                new() { Id = 4, Position = new(280, 96), Kind = SurfaceNodeKind.Custom, A = 1, B = 2,
                    Expression = "a*(0.3+b)*(0.75+0.25*cos(time*3))" },
                new() { Id = 5, Position = new(280, 308), Kind = SurfaceNodeKind.Custom, A = 3, B = 2,
                    Expression = "saturate(a*(0.16+b))" }
            ],
            Output = 1, AlphaInput = 5, AlphaMode = MaterialAlphaMode.Blend, EmissionMapInput = 4,
            Emission = 2.5f, Metallic = .2f, Roughness = .4f
        });
        yield return ("星火渐变", "粒子寿命 · 自定义数据", new SurfaceGraph
        {
            Nodes =
            [
                new() { Id=1, Position=new(0,20), Rgb=0x57EDFF, Parameter="初生色", Pinned=true },
                new() { Id=2, Position=new(0,166), Rgb=0xFA4185, Parameter="消散色", Pinned=true },
                new() { Id=3, Position=new(0,310), Kind=SurfaceNodeKind.ParticleAge },
                new() { Id=4, Position=new(252,48), Kind=SurfaceNodeKind.Mix,A=1,B=2,Mask=3 },
                new() { Id=5, Position=new(250,306), Kind=SurfaceNodeKind.ParticleData },
                new() { Id=6, Position=new(505,68), Kind=SurfaceNodeKind.Custom, A=4,B=5,Expression="saturate(a + b)" },
                new() { Id=7, Position=new(499,328), Kind=SurfaceNodeKind.Custom,Expression="saturate(1-length(uv-float3(0.5,0.5,0))*2)" }
            ],
            Output=6,AlphaInput=7,AlphaMode=MaterialAlphaMode.Blend,Emission=.6f
        });
    }

    void OpenMaterialGallery()
    {
        var tiles = new WrapPanel { Margin = new(10) };
        var dialog = new Window
        {
            Title = "材质库", Owner = Window.GetWindow(this), WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 785, Height = 660, MinWidth = 270, MinHeight = 300, Background = B(Pane), Foreground = B(Fg),
            Content = Below(Box(Text("选择模板替换当前材质槽，按 Ctrl+Z 可撤销。", Soft).Margin(16), Bar, 38), Scroll(tiles))
        };
        dialog.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) dialog.Close(); };
        SurfaceGraph? chosen = null;
        foreach (var (title, description, item) in MaterialTemplates())
        {
            var ball = new MaterialPreview(148);
            ball.IsHitTestVisible = false;
            var baked = item.BuildSlot(null, 96);
            ball.Show(new MaterialAsset(Vector4.One, item.Metallic, item.Roughness, new() { [0] = baked }), baked);
            var body = new StackPanel();
            body.Children.Add(ball);
            body.Children.Add(Text(title, Fg, 13, true).Margin(6,0));
            body.Children.Add(Text(description, Soft, 11).Margin(6,3,6,8));
            var tile = Btn(body, description, () => { chosen = item; dialog.Close(); }, 172);
            tile.Height = 208;
            tile.Margin = new(5);
            tiles.Children.Add(tile);
        }
        dialog.ShowDialog();
        if (chosen == null) return;
        ReplaceGraph(chosen);
        FitGraph();
        if (chosen.Animation != null || chosen.UsesShader) OpenEnginePreview();
    }
}
