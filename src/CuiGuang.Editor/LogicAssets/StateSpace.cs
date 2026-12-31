using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shapes;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

sealed partial class LogicForm
{
    sealed partial class StateView
    {
        bool ValidSpace(BlendTree2D space) => !string.IsNullOrWhiteSpace(space.ParameterX) && !string.IsNullOrWhiteSpace(space.ParameterY)
            && space.ParameterX != space.ParameterY && space.Nodes.Length >= 3 &&
            space.Nodes.All(n => float.IsFinite(n.X) && float.IsFinite(n.Y) && n.Clip >= 0 && (form.clips.Length == 0 || n.Clip < form.clips.Length)) &&
            space.Nodes.DistinctBy(n => (n.X, n.Y)).Count() == space.Nodes.Length;

        FrameworkElement PickClip(int value, Action<int> set) => form.clips.Length == 0
            ? form.Integer(value, set, double.NaN)
            : Choose(value, Enumerable.Range(0, form.clips.Length), ClipText, set);

        void EditSpace(int id, BlendTree2D space)
        {
            Group("二维混合空间", Row(Tool("plus", "在右侧添加样本", () => form.Change(() =>
            {
                var nodes = space.Nodes;
                float next = nodes.Select(n => n.X).Where(float.IsFinite).DefaultIfEmpty(0).Max() + 1;
                space.Nodes = [.. nodes, new(NextSample(nodes.Select(n => n.Clip)), next, 0)];
            })), Tool("trash", "移除二维混合空间", () => form.Change(() => State.StateBlends2D.Remove(id)))));
            Field("横轴 X", form.Input(space.ParameterX, v => space.ParameterX = v));
            Field("纵轴 Y", form.Input(space.ParameterY, v => space.ParameterY = v));
            Field("采样时钟", Choose(space.SynchronizePhase, new[] { true, false },
                x => x ? "同步相位" : "按秒采样", v => space.SynchronizePhase = v));
            var status = Text("", Blue, 12);
            var plane = new Canvas { Height = 165, Background = B("#151719"), ClipToBounds = true, Cursor = Cursors.Cross,
                ToolTip = "拖动十字线，实时预览参数、权重和角色姿态" };
            details.Children.Add(status.Margin(10, 5));
            details.Children.Add(plane.Margin(10, 2));
            details.Children.Add(Docked(null, Text("X             Y          权重", Soft, 11).Margin(0, 0, 31),
                Text("样本片段", Soft, 11)).Margin(10, 3));
            var weights = new float[space.Nodes.Length];
            var labels = new TextBlock[weights.Length];
            for (int index = 0; index < weights.Length; index++)
            {
                int i = index;
                var sample = space.Nodes[i];
                var clip = PickClip(sample.Clip, v => space.Nodes[i] = space.Nodes[i] with { Clip = v });
                var x = form.Number(sample.X, v => space.Nodes[i] = space.Nodes[i] with { X = v }, 41);
                var y = form.Number(sample.Y, v => space.Nodes[i] = space.Nodes[i] with { Y = v }, 41);
                var remove = Tool("trash", "移除样本", () => form.Change(() =>
                    space.Nodes = space.Nodes.Where((_, k) => k != i).ToArray()), 23);
                remove.IsEnabled = weights.Length > 3;
                labels[i] = Text("", Green, 11);
                labels[i].Width = 36;
                details.Children.Add(Docked(null, Row(x.Margin(2), y.Margin(2), labels[i], remove), clip).Margin(9, 2));
            }
            double x0 = 0, y0 = 0, dx = 1, dy = 1, w = 1;
            const double left = 24, bottom = 141, height = 125;

            void DrawSpace()
            {
                if (space.Nodes.Length != weights.Length) return;
                plane.Children.Clear();
                if (!ValidSpace(space))
                {
                    status.Text = "请检查参数名、片段序号或重复坐标";
                    foreach (var label in labels) label.Text = "—";
                    return;
                }
                float px = probes.GetValueOrDefault(space.ParameterX), py = probes.GetValueOrDefault(space.ParameterY);
                status.Text = $"预览    {space.ParameterX} {px:0.##}     {space.ParameterY} {py:0.##}";
                space.Evaluate(px, py, weights);
                x0 = space.Nodes.Min(n => n.X);
                y0 = space.Nodes.Min(n => n.Y);
                dx = space.Nodes.Max(n => n.X) - x0;
                dy = space.Nodes.Max(n => n.Y) - y0;
                if (dx == 0) { x0 -= 1; dx = 2; }
                if (dy == 0) { y0 -= 1; dy = 2; }
                w = Math.Max(1, plane.ActualWidth - left * 2);
                double X(double value) => left + w * Math.Clamp((value - x0) / dx, 0, 1);
                double Y(double value) => bottom - height * Math.Clamp((value - y0) / dy, 0, 1);
                void Place(FrameworkElement element, double x, double y)
                {
                    Canvas.SetLeft(element, x);
                    Canvas.SetTop(element, y);
                    plane.Children.Add(element);
                }
                void LineTo(double x, double y, double u, double v, string color, double thickness = 1) =>
                    plane.Children.Add(new Line { X1 = x, Y1 = y, X2 = u, Y2 = v, Stroke = B(color), StrokeThickness = thickness });
                for (int i = 0; i <= 8; i++)
                {
                    double x = left + i * w / 8, y = bottom - i * height / 8;
                    string color = i % 4 == 0 ? "#44484D" : "#292D31";
                    LineTo(x, bottom - height, x, bottom, color);
                    LineTo(left, y, left + w, y, color);
                }
                Place(Text($"{x0:0.##}", Soft, 10), left - 4, bottom + 5);
                Place(Text($"{dx + x0:0.##}", Soft, 10), left + w - 6, bottom + 5);
                Place(Text($"{y0:0.##}", Soft, 10), 3, bottom - 8);
                Place(Text($"{dy + y0:0.##}", Soft, 10), 3, bottom - height - 7);
                for (int i = 0; i < weights.Length; i++)
                {
                    var n = space.Nodes[i];
                    bool active = weights[i] > 0;
                    double x = X(n.X), y = Y(n.Y);
                    labels[i].Text = $"{weights[i] * 100:0.#}%";
                    labels[i].Foreground = B(active ? Green : Muted);
                    if (active) LineTo(X(px), Y(py), x, y, "#3877A8", 1 + 3 * weights[i]);
                    Place(new Ellipse { Width = 12, Height = 12, Fill = B(active ? Green : Soft),
                        ToolTip = $"{ClipText(n.Clip)}   ({n.X}, {n.Y})   {labels[i].Text}" }, x - 6, y - 6);
                    Place(Text(n.Clip.ToString(Inv), Fg, 10), x + 7, y - 8);
                }
                LineTo(X(px) - 9, Y(py), X(px) + 9, Y(py), Gold, 2);
                LineTo(X(px), Y(py) - 9, X(px), Y(py) + 9, Gold, 2);
            }

            void Scrub(MouseEventArgs e)
            {
                if (!ValidSpace(space)) return;
                var p = e.GetPosition(plane);
                void SetAxis(string name, float value)
                {
                    if (playing != null && trialFields.TryGetValue(name, out var field)) field.Text = value.ToString("G6", Inv);
                    else SetProbe(name, value);
                }
                SetAxis(space.ParameterX, (float)(x0 + dx * Math.Clamp((p.X - left) / w, 0, 1)));
                SetAxis(space.ParameterY, (float)(y0 + dy * Math.Clamp((bottom - p.Y) / height, 0, 1)));
            }
            plane.MouseLeftButtonDown += (_, e) => { plane.CaptureMouse(); Scrub(e); };
            plane.MouseMove += (_, e) => { if (plane.IsMouseCaptured) Scrub(e); };
            plane.MouseLeftButtonUp += (_, _) => plane.ReleaseMouseCapture();
            plane.SizeChanged += (_, _) => DrawSpace();
            drawWeights = DrawSpace;
            DrawSpace();
            Note("拖动十字线预览。X、Y 决定样本位置，同一坐标只能放一个样本。");
        }
    }
}
