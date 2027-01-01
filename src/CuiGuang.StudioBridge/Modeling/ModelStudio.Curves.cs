using System.Globalization;
using System.Windows;
using System.Windows.Media;
using PropertyPath = SharpGLTF.Schema2.PropertyPath;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelStudio
{
    (ModelAction Action, long Version, int Bone, PropertyPath Path, int Axis, double First, double Span, double Width) curveCache;
    StreamGeometry? cachedCurve;

    void DrawTimeline(DrawingContext dc)
    {
        if (timeline.ActualWidth < Gutter + 20 || endFrame < 1) return;
        var size = new Size(timeline.ActualWidth, timeline.Height);
        void Line(double ax, double ay, double bx, double by, string color, double width = 1)
            => dc.DrawLine(new Pen(B(color), width), new(ax, ay), new(bx, by));
        void Label(string s, double x, double y, string color = Soft, double width = 96)
        {
            var label = new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
                11, B(color), VisualTreeHelper.GetDpi(timeline).PixelsPerDip)
                { MaxTextWidth = Math.Max(2, width), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
            dc.DrawText(label, new(x, y));
        }

        if (FullTimeline)
        {
            dc.DrawRectangle(B("#222833"), null, new(0, 0, size.Width, 20));
            dc.DrawRectangle(B("#20252D"), null, new(0, 40, size.Width, 20));
            Label($"时间  ·  {model.Fps} fps", 10, 2);
            Label("事件", 10, 22, "#F6B88A");
            Label("全部关键帧", 10, 42, SelectedGold);
            if (!curves)
            {
                Label("位移   ↗", 10, 64, "#72D8B0");
                Label("旋转   ↗", 10, 86, "#8CC4FF");
                Label("缩放   ↗", 10, 108, "#C7A7FF");
                Label(selectedExpression ?? "表情", 10, 132, "#FF99B0");
                foreach (int y in new[] { 20, 40, 60, 82, 104, 126 }) Line(0, y, size.Width, y, "#343B45");
            }
            else
            {
                Label(CurveLabel + "    ⇄", 10, 64, Blue);
                Label("点击切换分量", 10, 87, Muted);
            }
            Line(Gutter - 8, 0, Gutter - 8, size.Height, "#484F5A");
        }
        dc.PushClip(new RectangleGeometry(new Rect(Gutter - 7, 0, size.Width - Gutter + 7, size.Height)));
        int interval = Math.Max(1, (int)Math.Ceiling(58 / Pixels));
        for (int f = (int)Math.Ceiling(firstVisible / interval) * interval; f <= firstVisible + visibleSpan; f += interval)
        {
            double x = TimeX(f);
            Line(x, 0, x, size.Height, "#333B45");
            string time = f.ToString();
            Label(time, Math.Min(x + 3, size.Width - time.Length * 7 - 2), 2, Muted);
        }
        if (timeGesture == TimeGesture.Select)
            dc.DrawRectangle(B("#384D9CE0"), null, new Rect(new Point(TimeX(timeStart), 20),
                new Point(TimeX(timeStart + timeDelta), size.Height)));

        void Keys(IEnumerable<int> keys, double y, string color, double radius)
        {
            var normal = B(color);
            var chosen = B("#FFF2CD");
            // Even a motion capture clip with thousands of keys only needs
            // one mark per pixel at overview zoom.
            double previous = -2;
            foreach (int f in keys)
            {
                if (f < firstVisible - 1 || f > firstVisible + visibleSpan + 1) continue;
                bool active = frameSelection.Contains(f);
                double x = TimeX(f);
                if (!active && x - previous < 1) continue;
                previous = x;
                if (active && timeGesture == TimeGesture.ShiftFrames && timeDelta != 0)
                {
                    dc.DrawEllipse(normal, null, new(x, y), 2, 2);
                    x = TimeX(f + timeDelta);
                }
                dc.DrawRoundedRectangle(active || f == frame ? chosen : normal, null,
                    new Rect(x - radius, y - radius, 2 * radius, 2 * radius), 1.5, 1.5);
            }
        }
        Keys(CurrentAction.Frames, FullTimeline ? 50 : 32, SelectedGold, 4.6);
        if (FullTimeline)
        {
            double labelEnd = -1;
            foreach (var item in CurrentAction.Events.OrderBy(e => e.Frame))
            {
                int f = timeGesture == TimeGesture.Event && draggedEvent == item ? item.Frame + timeDelta : item.Frame;
                double x = TimeX(f);
                if (x < Gutter - 6 || x > size.Width) continue;
                Line(x, 22, x, 38, "#F6B88A", 2);
                if (x > labelEnd)
                {
                    Label(item.Name, x + 4, 22, "#F6B88A");
                    labelEnd = x + 95;
                }
            }
            if (curves)
            {
                DrawCurve(dc);
                Label(graphMaximum.ToString("0.###"), Gutter + 3, 60, Muted);
                Label(graphMinimum.ToString("0.###"), Gutter + 3, 139, Muted);
                if (timeGesture == TimeGesture.Curve)
                    Label(graphDragValue.ToString("0.####"), TimeX(timeStart) + 6, Math.Clamp(ValueY(graphDragValue) - 15, 64, 138), SelectedGold);
            }
            else
            {
                Keys(CurrentAction.ChannelFrames(CurveBone, PropertyPath.translation), 71, "#72D8B0", 3.2);
                Keys(CurrentAction.ChannelFrames(CurveBone, PropertyPath.rotation), 93, "#8CC4FF", 3.2);
                Keys(CurrentAction.ChannelFrames(CurveBone, PropertyPath.scale), 115, "#C7A7FF", 3.2);
                if (selectedExpression is { } shape && CurrentAction.Expressions.TryGetValue(shape, out var values))
                {
                    var shade = B("#FF99B0");
                    var pen = new Pen(shade, 1);
                    Point? prior = null;
                    foreach (var (f, value) in values)
                    {
                        bool moving = timeGesture == TimeGesture.Expression && timeStart == f;
                        var p = new Point(TimeX(moving ? f + timeDelta : f), 149 - 16 * (moving ? graphDragValue : value));
                        if (prior.HasValue) dc.DrawLine(pen, prior.Value, p);
                        dc.DrawEllipse(shade, null, p, 3, 3);
                        prior = p;
                    }
                }
            }
        }
        double head = TimeX(frame);
        Line(head, 0, head, size.Height, Blue, 1.6);
        dc.DrawRoundedRectangle(B(Blue), null, new Rect(head - 3.5, 0, 7, 7), 2, 2);
        dc.Pop();
    }

    void DrawCurve(DrawingContext dc)
    {
        var cache = (CurrentAction, (long)version, CurveBone, curvePath, curveAxis, firstVisible, visibleSpan, timeline.ActualWidth);
        if (cachedCurve == null || cache != curveCache)
        {
            curveCache = cache;
            int steps = Math.Clamp((int)(timeline.ActualWidth - Gutter), 32, 1024);
            var samples = new float[steps+1];
            for (int i = 0; i <= steps; ++i)
            {
                float t = (float)(firstVisible + i * visibleSpan / steps);
                samples[i] = CurveValue(CurrentAction.Sample(t, model.Bones.Count, CurveBone));
            }
            float bottom = samples.Min(), top = samples.Max();
            float margin = Math.Max(.1f, (top - bottom) * .12f);
            graphMinimum = bottom - margin;
            graphMaximum = top + margin;
            cachedCurve = new StreamGeometry();
            using (var path = cachedCurve.Open())
            {
                path.BeginFigure(new(TimeX(firstVisible), ValueY(samples[0])), false, false);
                for (int i = 1; i <= steps; i++)
                    path.LineTo(new(TimeX(firstVisible + i * visibleSpan / steps), ValueY(samples[i])), true, false);
            }
            cachedCurve.Freeze();
        }
        var color = B(new[] { "#FF8F94", "#8DDF9B", "#9CC7FF", "#E3C0FF" }[curveAxis]);
        dc.DrawGeometry(null, new Pen(color, 1.8), cachedCurve);
        foreach (int key in CurrentAction.ChannelFrames(CurveBone, curvePath))
        {
            if (key < firstVisible || key > firstVisible + visibleSpan) continue;
            float value = timeGesture == TimeGesture.Curve && key == timeStart ? graphDragValue : CurveValue(CurrentAction.At(key));
            dc.DrawEllipse(frameSelection.Contains(key) ? B(SelectedGold) : color, null,
                new(TimeX(key), Math.Clamp(ValueY(value), 62, 152)), 4, 4);
        }
    }
}
