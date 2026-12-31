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
        // Scrubbing a parameter is session-local. Only the authored samples and
        // parameter names are part of the resource and its undo history.
        readonly Dictionary<string, float> probes = [];
        readonly Dictionary<string, TextBox> trialFields = [];
        Action? drawWeights;

        void SetProbe(string name, float value)
        {
            probes[name] = value;
            drawWeights?.Invoke();
            if (model == null) return;
            model.Animator.SetFloat(name, value);
            model.Animator.Update(model.Actor, 0);
            UpdateFrame();
        }

        bool ValidSamples(BlendTree1D blend) => !string.IsNullOrWhiteSpace(blend.Parameter) &&
            blend.Nodes.Length > 1 && blend.Nodes.All(n => float.IsFinite(n.Threshold) && n.Clip >= 0 &&
                (form.clips.Length == 0 || n.Clip < form.clips.Length)) &&
            blend.Nodes.DistinctBy(n => n.Threshold).Count() == blend.Nodes.Length;

        void ApplyPreviewBlends()
        {
            drawWeights?.Invoke();
            if (model == null) return;
            var animator = model.Animator;
            animator.ClearActions();
            animator.Tracks = State.Tracks?.Copy();
            if (animator.Tracks?.Dynamics is {} dynamics)
            {
                try { dynamics.Validate(animator); }
                catch (System.IO.InvalidDataException) { animator.Tracks.Dynamics=null; }
            }
            animator.Tracks?.Pins.RemoveAll(pin => !float.IsFinite(pin.Weight) ||
                !float.IsFinite(pin.Target.Position().LengthSquared()) || !float.IsFinite(pin.Pole.Position().LengthSquared()));
            ApplyPreviewLayers(animator);
            animator.StateBlends2D = State.StateBlends2D.Where(b => ValidSpace(b.Value))
                .ToDictionary(b => b.Key, b => b.Value);
            foreach (var space in animator.StateBlends2D.Values)
            {
                animator.SetFloat(space.ParameterX, probes.GetValueOrDefault(space.ParameterX));
                animator.SetFloat(space.ParameterY, probes.GetValueOrDefault(space.ParameterY));
            }
            animator.StateBlends = State.StateBlends.Where(b => ValidSamples(b.Value))
                .ToDictionary(b => b.Key, b => b.Value);
            foreach (var tree in animator.StateBlends.Values)
                animator.SetFloat(tree.Parameter, probes.GetValueOrDefault(tree.Parameter));
            SeekTo(animator.NormalizedTime);
        }

        int NextSample(IEnumerable<int> existing)
        {
            var used = existing.ToHashSet();
            if (form.clips.Length > 0)
                return Enumerable.Range(0, form.clips.Length).FirstOrDefault(i => !used.Contains(i));
            int candidate = 0;
            while (used.Contains(candidate)) candidate++;
            return candidate;
        }

        void EditBlend(int id)
        {
            if (State.StateBlends2D.TryGetValue(id, out var space)) { EditSpace(id, space); return; }
            if (!State.StateBlends.TryGetValue(id, out var blend))
            {
                var add = Btn(Caption("plus", "一维", Blue), "按速度在多个片段之间混合", () => form.Change(() =>
                    State.StateBlends[id] = new BlendTree1D { Parameter = "Speed",
                        Nodes = [new(id, 0), new(NextSample([id]), 1)] }));
                add.IsEnabled = form.clips.Length != 1;
                var two = Btn(Caption("plus", "二维", Blue), "按两个参数混合多个片段", () => form.Change(() =>
                {
                    int next = NextSample([id]);
                    State.StateBlends2D[id] = new() { Nodes = [new(id, 0, 0), new(next, -1, 1), new(NextSample([id, next]), 1, 1)] };
                }));
                two.IsEnabled = add.IsEnabled;
                Group("混合空间", Row(add, two));
                if (!add.IsEnabled) Note("请换用至少有两个动画片段的预览模型。");
                return;
            }

            Group("一维混合空间", Row(Btn("转二维", "保留原有样本，以原参数作为纵轴", () => form.Change(() =>
            {
                var nodes = blend.Nodes.Select(n => new BlendTree2DNode(n.Clip, 0, n.Threshold)).ToList();
                if (nodes.Count == 2) nodes.Add(new(NextSample(nodes.Select(n => n.Clip)), 1, nodes[^1].Y));
                State.StateBlends2D[id] = new() { ParameterX = blend.Parameter == "Direction" ? "X" : "Direction",
                    ParameterY = blend.Parameter, Nodes = nodes.ToArray(), SynchronizePhase = blend.SynchronizePhase };
                State.StateBlends.Remove(id);
            })), Tool("plus", "添加混合样本", () => form.Change(() =>
            {
                var nodes = blend.Nodes;
                float next = nodes.Where(n => float.IsFinite(n.Threshold)).Select(n => n.Threshold).DefaultIfEmpty(0).Max() + 1;
                blend.Nodes = [.. nodes, new(NextSample(nodes.Select(n => n.Clip)), next)];
            })), Tool("trash", "移除混合空间，恢复单片段播放", () => form.Change(() => State.StateBlends.Remove(id)))));
            Field("驱动参数", form.Input(blend.Parameter, x => blend.Parameter = x));
            Field("采样时钟", Choose(blend.SynchronizePhase, new[] { true, false },
                b => b ? "同步相位" : "按秒采样", b => blend.SynchronizePhase = b));

            var axis = new Canvas { Height = 46, ClipToBounds = true, Background = B("#171717"), Cursor = Cursors.SizeWE,
                ToolTip = "拖动预览参数，查看片段权重和当前姿态" };
            var status = Text("", Blue, 12);
            details.Children.Add(status.Margin(11, 5));
            details.Children.Add(axis.Margin(10, 0, 10, 4));
            details.Children.Add(Docked(null, Text("阈值       权重", Soft, 11).Margin(0, 0, 30),
                Text("动画片段", Soft, 11)).Margin(11, 3));
            var weights = new TextBlock[blend.Nodes.Length];
            for (int index = 0; index < blend.Nodes.Length; index++)
            {
                int i = index;
                var sample = blend.Nodes[i];
                void Clip(int value) => blend.Nodes[i] = blend.Nodes[i] with { Clip = value };
                FrameworkElement clip = form.clips.Length == 0 ? form.Integer(sample.Clip, Clip, double.NaN)
                    : Choose(sample.Clip, Enumerable.Range(0, form.clips.Length), ClipText, Clip);
                var threshold = form.Number(sample.Threshold, v => blend.Nodes[i] = blend.Nodes[i] with { Threshold = v }, 53);
                var remove = Tool("trash", "移除样本", () => form.Change(() =>
                    blend.Nodes = blend.Nodes.Where((_, k) => k != i).ToArray()), 26);
                remove.IsEnabled = blend.Nodes.Length > 2;
                weights[i] = Text("", Blue, 11);
                weights[i].Width = 34;
                details.Children.Add(Docked(null, Row(threshold.Margin(4), weights[i], remove), clip).Margin(9, 2));
            }
            double min = 0, range = 1;
            void DrawWeights()
            {
                if (weights.Length != blend.Nodes.Length) return;
                axis.Children.Clear();
                foreach (var label in weights) label.Text = "—";
                if (!ValidSamples(blend))
                {
                    status.Text = "请检查参数名、片段编号及重复或无效阈值";
                    return;
                }
                float value = probes.GetValueOrDefault(blend.Parameter);
                status.Text = $"预览    {blend.Parameter}  =  {value:0.###}";
                min = blend.Nodes.Min(n => n.Threshold);
                range = blend.Nodes.Max(n => n.Threshold) - min;
                double width = Math.Max(1, axis.ActualWidth - 24);
                double At(float x) => 12 + width * Math.Clamp((x - min) / range, 0, 1);
                var ordered = blend.Nodes.OrderBy(n => n.Threshold).ToArray();
                var a = ordered.LastOrDefault(n => n.Threshold <= value) ?? ordered[0];
                var b = ordered.FirstOrDefault(n => n.Threshold >= value) ?? ordered[^1];
                blend.Evaluate(value, out _, out _, out float w);
                axis.Children.Add(new Line { X1 = 12, X2 = width + 12, Y1 = 15, Y2 = 15, Stroke = B("#555555"), StrokeThickness = 3 });
                axis.Children.Add(new Line { X1 = At(a.Threshold), X2 = At(b.Threshold), Y1 = 15, Y2 = 15, Stroke = B("#2F80D7"), StrokeThickness = 3 });
                double percentB = Math.Round(w * 100d, 1);
                for (int i = 0; i < blend.Nodes.Length; i++)
                {
                    var n = blend.Nodes[i];
                    double weight = n == a ? 100 - percentB : n == b ? percentB : 0;
                    weights[i].Text = $"{weight:0.#}%";
                    weights[i].Foreground = B(weight > 0 ? Green : Muted);
                    double x = At(n.Threshold);
                    var dot = new Ellipse { Width = 10, Height = 10, Fill = B(weight > 0 ? Green : Soft),
                        ToolTip = $"{ClipText(n.Clip)}   ·   {n.Threshold:0.###}" };
                    Canvas.SetLeft(dot, x - 5);
                    Canvas.SetTop(dot, 10);
                    axis.Children.Add(dot);
                    if (n == ordered[0] || n == ordered[^1] || width / ordered.Length > 48)
                    {
                        var label = Text($"{n.Threshold:0.##}", Soft, 10.5);
                        label.Measure(new Size(double.PositiveInfinity, 16));
                        Canvas.SetLeft(label, Math.Clamp(x - label.DesiredSize.Width / 2, 2, Math.Max(2, width + 22 - label.DesiredSize.Width)));
                        Canvas.SetTop(label, 26);
                        axis.Children.Add(label);
                    }
                }
                double cursor = At(value);
                axis.Children.Add(new Line { X1 = cursor, X2 = cursor, Y1 = 3, Y2 = 26, Stroke = B(Gold), StrokeThickness = 2.5 });
            }
            void Scrub(MouseEventArgs e)
            {
                if (!ValidSamples(blend)) return;
                double t = Math.Clamp((e.GetPosition(axis).X - 12) / Math.Max(1, axis.ActualWidth - 24), 0, 1);
                float value = (float)(min + range * t);
                if (playing != null && trialFields.TryGetValue(blend.Parameter, out var field)) field.Text = value.ToString("G6", Inv);
                else SetProbe(blend.Parameter, value);
            }
            axis.MouseLeftButtonDown += (_, e) => { axis.CaptureMouse(); Scrub(e); };
            axis.MouseMove += (_, e) => { if (axis.IsMouseCaptured) Scrub(e); };
            axis.MouseLeftButtonUp += (_, _) => axis.ReleaseMouseCapture();
            axis.SizeChanged += (_, _) => DrawWeights();
            drawWeights = DrawWeights;
            DrawWeights();
            Note("拖动横轴预览。阈值可按任意顺序填写，播放时插值相邻样本。");
        }
    }
}
