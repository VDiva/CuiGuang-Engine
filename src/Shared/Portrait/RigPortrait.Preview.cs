using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CuiGuang.Editor;

internal static partial class RigPortrait
{
    static IEnumerable<(string From, string To)> Links()
    {
        yield return ("head", "neck");
        yield return ("neck", "pelvis");
        foreach (string side in new[] { ".L", ".R" })
        {
            yield return ("neck", "shoulder" + side);
            yield return ("pelvis", "hip" + side);
            yield return ("shoulder" + side, "elbow" + side);
            yield return ("elbow" + side, "wrist" + side);
            yield return ("wrist" + side, "hand" + side);
            yield return ("hip" + side, "knee" + side);
            yield return ("knee" + side, "ankle" + side);
            yield return ("ankle" + side, "foot" + side);
        }
    }

    internal static void Overlay(DrawingContext dc, PortraitAnalysis analysis, Rect frame, string? focus = null, bool labels = false)
    {
        Point Joint(string name)
        {
            var p = analysis.Joints[name];
            return new(frame.X + p[0] * frame.Width / analysis.Width, frame.Y + p[1] * frame.Height / analysis.Height);
        }
        Brush color = new SolidColorBrush(Color.FromRgb(92, 252, 216));
        Brush dark = new SolidColorBrush(Color.FromArgb(227, 10, 25, 42));
        Brush selected = new SolidColorBrush(Color.FromRgb(255, 200, 85));
        foreach (var (a,b) in Links())
        {
            dc.DrawLine(new(dark, 4), Joint(a), Joint(b));
            dc.DrawLine(new(color, 1.65), Joint(a), Joint(b));
        }
        foreach (var name in analysis.Joints.Keys)
        {
            var point = Joint(name);
            bool active = name == focus;
            int r = active ? 7 : 5;
            dc.DrawEllipse(active ? selected : color, new(dark, 2), point, r, r);
            if (!labels && !active) continue;
            var text = new FormattedText(name, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 12, Brushes.White, 1);
            var left = point.X < frame.X + frame.Width/2 ? point.X - text.Width - 15 : point.X + 12;
            left = Math.Clamp(left, 5, Math.Max(5, frame.Right - text.Width - 4));
            dc.DrawRoundedRectangle(dark, null, new(left - 4, point.Y - 10, text.Width + 8, 20), 3, 3);
            dc.DrawText(text, new(left, point.Y - text.Height / 2));
        }
    }

    internal static byte[] Preview(PortraitAnalysis analysis)
    {
        double scale = 960.0 / Math.Max(analysis.Width, analysis.Height);
        int w = Math.Max(1, (int)Math.Round(analysis.Width * scale)), h = Math.Max(1, (int)Math.Round(analysis.Height * scale));
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var rect = new Rect(0, 0, w, h);
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(38, 51, 68)), null, rect);
            dc.DrawImage(Bitmap(analysis.Pixels, analysis.W, analysis.H), rect);
            Overlay(dc, analysis, rect, labels: true);
        }
        var result = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        result.Render(visual);
        using var stream = new MemoryStream();
        WritePng(stream, result);
        return stream.ToArray();
    }
}
