using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

sealed partial class GraphPanel
{
    MaterialSlot? profileSurface;
    TextBlock? profileText;
    double previewMilliseconds;

    void ShaderFields(StackPanel panel, SurfaceNode node)
    {
        if(node.Kind==SurfaceNodeKind.KeyTrack)MaterialTimeline(panel,node);
        if (node.Kind is SurfaceNodeKind.UV or SurfaceNodeKind.Panner)
        {
            bool scroll = node.Kind == SurfaceNodeKind.Panner;
            Property(panel, scroll ? "速度 U / 秒" : "缩放 U",
                LiveNumber(node.UVScale.X, v => node.UVScale = new(v, node.UVScale.Y), -16, 16));
            Property(panel, scroll ? "速度 V / 秒" : "缩放 V",
                LiveNumber(node.UVScale.Y, v => node.UVScale = new(node.UVScale.X, v), -16, 16));
            if (!scroll)
            {
                Property(panel, "偏移 U", LiveNumber(node.UVOffset.X, v => node.UVOffset = new(v, node.UVOffset.Y), -4, 4));
                Property(panel, "偏移 V", LiveNumber(node.UVOffset.Y, v => node.UVOffset = new(node.UVOffset.X, v), -4, 4));
            }
        }
        if (node.Kind is SurfaceNodeKind.Custom or SurfaceNodeKind.Function)
        {
            var shared = graph.Functions.FirstOrDefault(f => f.Name == node.FunctionName);
            var expression = shared?.Expression ?? node.Expression ?? "a";
            if (graph.Functions.Count != 0)
            {
                string[] names = ["本节点独立公式", .. graph.Functions.Select(f => f.Name)];
                Property(panel, "函数", Choice(names, shared == null ? 0 : graph.Functions.IndexOf(shared) + 1, i =>
                {
                    node.Kind = i == 0 ? SurfaceNodeKind.Custom : SurfaceNodeKind.Function;
                    node.Expression = i == 0 ? expression : null;
                    node.FunctionName = i == 0 ? null : names[i];
                    Update();
                }));
            }
            void SetFormula(string text)
            {
                if (shared == null) node.Expression = text;
                else
                {
                    int index = graph.Functions.IndexOf(shared);
                    if (index < 0) return;
                    graph.Functions[index] = shared with { Expression = text };
                }
                Update();
            }
            var editor = Entry(expression, SetFormula);
            editor.FontFamily = new FontFamily("Consolas");
            editor.TextWrapping = TextWrapping.Wrap;
            editor.VerticalContentAlignment = VerticalAlignment.Top;
            editor.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            editor.Height = 74;
            editor.MaxLength = 512;
            editor.ToolTip = "输入一个数学表达式。按 Enter 提交。";
            panel.Children.Add(editor.Margin(0, 4));
            var feedback = Text("", Soft, 11);
            feedback.TextWrapping = TextWrapping.Wrap;
            void ValidateExpression()
            {
                try
                {
                    var formula = new SurfaceFormula(editor.Text);
                    feedback.Foreground = B(Pin);
                    feedback.Text = $"{formula.Count} 项" + (formula.Dynamic ? "  ·  实时" : "") +
                        (shared == null ? "" : $"  ·  {graph.Nodes.Count(n => n.FunctionName == shared.Name)} 个调用");
                }
                catch (InvalidDataException ex) { feedback.Foreground = B("#FFA584"); feedback.Text = ex.Message; }
            }
            ValidateExpression();
            editor.TextChanged += (_, _) => ValidateExpression();
            panel.Children.Add(feedback.Margin(0, 2));
            var help = Text("a  b  uv  time  world  normal  view  depth  pi", Soft, 11);
            help.TextWrapping = TextWrapping.Wrap;
            panel.Children.Add(help.Margin(0, 3));
            var menu = Btn("公式示例 ▾", "选择一个表达式替换当前公式", () => { });
            menu.Click += (_, _) => Menu(menu,
                ("呼吸混合", "时间", () => SetFormula("lerp(a,b,0.5+0.5*sin(time*2))")),
                ("世界条纹", "位置", () => SetFormula("lerp(a,b,step(0.5,frac(world.y*3)))")),
                ("边缘光", "视角", () => SetFormula("a*pow(1-saturate(dot(normal,view)),3)")),
                ("顶点波浪", "世界偏移", () => SetFormula("float3(0,sin(time*2+world.x*3)*0.08,0)")),
                ("透明交界", "深度", () => SetFormula("saturate(a*depth)")));
            panel.Children.Add(Row(menu, Btn("语法帮助", "可用变量和函数", () => ViewText("自定义公式", FormulaHelp))));
            var name = Entry(shared?.Name ?? "", text =>
            {
                text = text.Trim();
                if (text == "" || graph.Functions.Any(f => f.Name == text) || shared == null && graph.Functions.Count >= 64)
                {
                    Rebuild(); Error("名称须非空且唯一，每槽最多 64 个函数。"); return;
                }
                if (shared == null)
                {
                    graph.Functions.Add(new(text, expression));
                    node.Kind = SurfaceNodeKind.Function;
                    node.FunctionName = text;
                    node.Expression = null;
                }
                else
                {
                    graph.Functions[graph.Functions.IndexOf(shared)] = shared with { Name = text };
                    foreach (var other in graph.Nodes.Where(n => n.FunctionName == shared.Name)) other.FunctionName = text;
                }
                Update();
            });
            name.MaxLength = 64;
            name.ToolTip = "命名后，其他「材质函数」节点可从列表调用此公式。";
            Property(panel, shared == null ? "存为函数" : "函数名", name);
            FunctionFiles(panel, node, shared, expression);
            if (shared != null)
                panel.Children.Add(Btn("展开为独立公式", "解除所有调用并移除共享函数，保留输出", () =>
                {
                    foreach (var other in graph.Nodes.Where(n => n.FunctionName == shared.Name))
                    {
                        other.Kind = SurfaceNodeKind.Custom;
                        other.Expression = shared.Expression;
                        other.FunctionName = null;
                    }
                    graph.Functions.Remove(shared);
                    Update();
                }));
        }
    }

    const string FormulaHelp = """
自定义公式在材质内求值，可使用下列变量。

a、b             节点输入，未接线时为零
uv               纹理坐标，第三分量为零
time、pi         游戏秒数与圆周率
world            世界位置
normal、view     世界法线和朝向相机的方向
depth            深度淡化系数

支持 + - * / 和括号，除数为零时对应分量为零。
使用 .x .y .z 或 .r .g .b 提取单个分量。
float3(x,y,z) 构造三分量向量。标量会自动广播到三个分量。

一元     sin cos abs frac floor ceil saturate sqrt normalize length
二元     min max dot cross pow step
三元     lerp clamp smoothstep float3

示例
lerp(a,b,0.5 + 0.5*sin(time*2))
float3(uv.x,uv.y,frac(time))

单条表达式，最多 512 字符、64 项、16 层嵌套。
不接受语句、循环、宏、外部引用或直接的 HLSL 代码。
""";

    void ViewText(string title, string sourceText)
    {
        var content = new TextBox
        {
            Text = sourceText, IsReadOnly = true, FontFamily = new FontFamily("Consolas"), FontSize = 14,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(16), VerticalContentAlignment = VerticalAlignment.Top
        };
        var window = new Window
        {
            Owner = Window.GetWindow(this), WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Title = title, Width = 820, Height = 600, Background = B(Pane), Foreground = B(Fg), Content = content
        };
        window.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) window.Close(); };
        window.ShowDialog();
    }

    void ShaderReport()
    {
        var group = Group("实时着色与性能", profileSurface?.Shader != null);
        var controls = Row(Btn("查看 HLSL", "显示当前材质图生成的着色器函数", () =>
        {
            try { ViewText("生成的 HLSL · 材质槽 " + (slot + 1), graph.CompileShader().Hlsl); }
            catch (InvalidDataException e) { CompileError(e); LocateError(); Error(e.Message); }
        }), Btn("实时渲染", "使用引擎预览动态节点及顶点偏移", OpenEnginePreview));
        group.Children.Add(controls);
        group.Children.Add(Toggle("静态图也使用 Shader", graph.LiveShader, enabled =>
        {
            graph.LiveShader = enabled;
            Update();
        }).Margin(0, 3));
        profileText = Text("", Soft, 11.5);
        profileText.TextWrapping = TextWrapping.Wrap;
        group.Children.Add(profileText.Margin(0, 3));
        UpdateProfile();
    }

    void UpdateProfile()
    {
        if (profileText == null) return;
        if (profileSurface == null) { profileText.Text = graphError ?? "尚无可用预览。"; return; }
        var slot = profileSurface;
        var program = slot.Shader;
        var maps = new[] { slot.Albedo, slot.Normal, slot.Orm, slot.EmissionMap }
            .Concat(program?.Textures ?? []).OfType<TextureMap>().Distinct().ToArray();
        long bytes = maps.Sum(map => (long)map.StoredByteCount);
        var budget = program == null ? "烘焙贴图" :
            $"实时着色 · {program.OperationCount} 项运算 · {program.Textures.Length} 张采样图";
        profileText.Text = $"{budget}\n贴图数据 {bytes / 1048576d:0.##} MiB\n上次 CPU 预览提交 {previewMilliseconds:0.0} ms";
        profileText.ToolTip = "运算项按材质图节点与表达式统计。耗时包含 CPU 烘焙和预览提交，不含 GPU 执行。";
    }
}
