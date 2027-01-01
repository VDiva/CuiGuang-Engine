using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

internal sealed class RigTimeline : FrameworkElement
{
    const double Ruler = 24, Names = 152, Start = Names + 18;
    const string Label = "#AFBDCD", KeyColor = "#66DCC2", Playhead = "#FF8E64";
    readonly Action<int, float> seek;
    readonly Action<int, float, float> moveKey;
    readonly Typeface face = new("Microsoft YaHei UI");
    readonly Dictionary<(string, string, double), FormattedText> labels = [];
    Rig2D rig = null!;
    RigClip2D clip = null!;
    int first, selected = -1, dragBone = -1, visibleRows;
    float time;
    float? dragKey;
    double pressX;
    bool moving;

    public RigTimeline(Action<int, float> seek, Action<int, float, float> moveKey)
    {
        this.seek = seek;
        this.moveKey = moveKey;
        ClipToBounds = Focusable = true;
    }

    int Rows => Math.Max(1, (int)((ActualHeight - Ruler) / 21));
    double RowHeight => Math.Max(1, (ActualHeight - Ruler) / Rows);
    double Span => Math.Max(1, ActualWidth - Start - 27);
    double X(double seconds) => Start + Span * seconds / clip.Duration;
    float Seconds(double x) => (float)(Math.Clamp((x - Start) / Span, 0, 1) * clip.Duration);

    public void Update(Rig2D rig, RigClip2D clip, int selectedBone, float time)
    {
        bool reveal = this.rig != rig || this.clip != clip || selected != selectedBone;
        if (IsMouseCaptured && (this.rig != rig || this.clip != clip)) ReleaseMouseCapture();
        this.rig = rig;
        this.clip = clip;
        selected = selectedBone;
        this.time = time;
        // Keep the user's scroll position during playback.
        if (reveal) RevealSelection();
        else first = Math.Min(first, Math.Max(0, rig.Bones.Count - Rows));
        InvalidateVisual();
    }

    void RevealSelection()
    {
        if (rig == null || ActualHeight <= Ruler) return;
        if (selected < first) first = selected;
        if (selected >= first + Rows) first = selected - Rows + 1;
        first = Math.Clamp(first, 0, Math.Max(0, rig.Bones.Count - Rows));
    }

    FormattedText Caption(string text, string color = Label, double width = 80)
    {
        var key = (text, color, width);
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (labels.TryGetValue(key, out var saved) && saved.PixelsPerDip == dpi) return saved;
        if (labels.Count >= 256) labels.Clear();
        return labels[key] = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            face, width > 100 ? 12 : 11, B(color), dpi)
        {
            MaxTextWidth = width, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis
        };
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(B("#191E27"), null, new Rect(RenderSize));
        if (rig == null || ActualWidth <= Start + 27 || ActualHeight <= Ruler) return;
        if (visibleRows != Rows) { visibleRows = Rows; RevealSelection(); }
        double h = RowHeight;
        int end = Math.Min(first + Rows, rig.Bones.Count);
        dc.DrawRectangle(B("#1E2530"), null, new Rect(0, 0, Names, ActualHeight));
        if (selected >= first && selected < end)
        {
            double y = Ruler + (selected - first) * h;
            dc.DrawRectangle(B("#2B3646"), null, new Rect(0, y, ActualWidth, h));
            dc.DrawRectangle(B(SelectedGold), null, new Rect(0, y, 3, h));
        }
        dc.DrawRectangle(B("#222936"), null, new Rect(0, 0, ActualWidth, Ruler));
        var grid = new Pen(B("#343D4C"), 1);
        dc.DrawLine(grid, new(Names + .5, 0), new(Names + .5, ActualHeight));
        dc.DrawText(Caption("骨骼轨道"), new(13, 4));
        var range = Caption($"{first + 1}–{end} / {rig.Bones.Count}", "#8596AD");
        dc.DrawText(range, new(Names - range.Width - 9, 4));

        // Pick whole, half or fifth units of the appropriate decade for the time scale.
        double spacing = clip.Duration * 62 / Span;
        double unit = Math.Pow(10, Math.Floor(Math.Log10(spacing)));
        double step = unit * ((spacing / unit) switch { <= 1 => 1, <= 2 => 2, <= 5 => 5, _ => 10 });
        double right = X(clip.Duration);
        void Tick(double seconds)
        {
            double x = Math.Floor(X(seconds)) + .5;
            dc.DrawLine(grid, new(x, Ruler - 5), new(x, ActualHeight));
            var label = Caption(seconds.ToString("0.###", CultureInfo.InvariantCulture) + "s");
            dc.DrawText(label, new(x - label.Width / 2, 2));
        }
        for (int i = 0; i * step / 5 < clip.Duration; ++i)
        {
            double seconds = i * step / 5;
            double x = X(seconds);
            if (i % 5 == 0 && right - x >= 49) Tick(seconds);
            else dc.DrawLine(grid, new(x, Ruler - 4), new(x, Ruler));
        }
        Tick(clip.Duration);
        dc.DrawLine(grid, new(0, Ruler + .5), new(ActualWidth, Ruler + .5));

        var keys = new StreamGeometry { FillRule = FillRule.Nonzero };
        var active = new StreamGeometry { FillRule = FillRule.Nonzero };
        using (var normal = keys.Open())
        using (var current = active.Open())
        {
            for (int i = first; i < end; ++i)
            {
                double y = Ruler + (i - first + .5) * h;
                string name = rig.Bones[i].Name;
                var label = Caption(name, i == selected ? SelectedGold : Label, Names - 28);
                dc.DrawText(label, new(13, y - label.Height / 2));
                double bottom = Math.Floor(y + h / 2) + .5;
                dc.DrawLine(grid, new(0, bottom), new(ActualWidth, bottom));
                foreach (var key in clip.Keys)
                {
                    if (key.Bone != name) continue;
                    bool dragged = dragBone == i && dragKey == key.Time;
                    bool highlight = dragged || (i == selected && key.Time == time);
                    double x = X(dragged && moving ? time : key.Time);
                    double r = highlight ? 6 : 4.7;
                    var path = highlight ? current : normal;
                    path.BeginFigure(new(x, y - r), true, true);
                    path.LineTo(new(x + r, y), true, false);
                    path.LineTo(new(x, y + r), true, false);
                    path.LineTo(new(x - r, y), true, false);
                }
            }
        }
        double head = X(time);
        dc.DrawLine(new Pen(B(Playhead), 1.5), new(head, Ruler), new(head, ActualHeight));
        var caret = new StreamGeometry();
        using (var path = caret.Open())
        {
            path.BeginFigure(new(head - 5, Ruler - 6), true, true);
            path.LineTo(new(head + 5, Ruler - 6), true, false);
            path.LineTo(new(head, Ruler + 1), true, false);
        }
        dc.DrawGeometry(B(Playhead), null, caret);
        var outline = new Pen(B("#17202D"), 1);
        dc.DrawGeometry(B(KeyColor), outline, keys);
        dc.DrawGeometry(B(SelectedGold), outline, active);
        if (rig.Bones.Count > Rows)
        {
            double perRow = (ActualHeight - Ruler) / rig.Bones.Count;
            double thumb = Math.Max(12, perRow * Rows);
            double top = Ruler + (ActualHeight - Ruler - thumb) * first / (rig.Bones.Count - Rows);
            dc.DrawRoundedRectangle(B("#53627A"), null, new(ActualWidth - 7, top, 4, thumb), 2, 2);
        }
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (rig == null || IsMouseCaptured) return;
        first = Math.Clamp(first - Math.Sign(e.Delta) * 2, 0, Math.Max(0, rig.Bones.Count - Rows));
        InvalidateVisual();
        e.Handled = true;
    }

    int Row(Point p) => p.Y < Ruler ? -1 : first + (int)((p.Y - Ruler) / RowHeight);

    float? HitKey(int bone, double x)
    {
        if (bone < 0 || bone >= rig.Bones.Count) return null;
        float? hit = null;
        double best = 7;
        foreach (var key in clip.Keys)
        {
            if (key.Bone != rig.Bones[bone].Name) continue;
            double distance = Math.Abs(X(key.Time) - x);
            if (distance > best) continue;
            hit = key.Time;
            best = distance;
        }
        return hit;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (rig == null) return;
        Focus();
        var p = e.GetPosition(this);
        int row = Row(p);
        e.Handled = true;
        if (p.X < Names)
        {
            if (row >= 0 && row < rig.Bones.Count) seek(row, time);
            return;
        }
        dragBone = row >= 0 && row < rig.Bones.Count ? row : Math.Max(0, selected);
        pressX = p.X;
        dragKey = HitKey(row, p.X);
        bool captured = CaptureMouse();
        seek(dragBone, dragKey ?? Seconds(p.X));
        if (!captured) { dragBone = -1; dragKey = null; }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (rig == null) return;
        var p = e.GetPosition(this);
        if (!IsMouseCaptured)
        {
            Cursor = p.X < Names ? Cursors.Hand : HitKey(Row(p), p.X).HasValue ? Cursors.SizeWE : Cursors.Cross;
            return;
        }
        if (dragKey is float origin)
        {
            if (!moving && Math.Abs(p.X - pressX) < SystemParameters.MinimumHorizontalDragDistance) return;
            moving = true;
            seek(dragBone, Seconds(X(origin) + p.X - pressX));
        }
        else seek(dragBone, Seconds(p.X));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!IsMouseCaptured) return;
        e.Handled = true;
        int bone = dragBone;
        double delta = e.GetPosition(this).X - pressX;
        float? from = moving || Math.Abs(delta) >= SystemParameters.MinimumHorizontalDragDistance ? dragKey : null;
        ReleaseMouseCapture();
        if (from is float original)
        {
            float target = Seconds(X(original) + delta);
            if (original != target) moveKey(bone, original, target);
        }
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        dragBone = -1;
        dragKey = null;
        moving = false;
        InvalidateVisual();
    }
}
