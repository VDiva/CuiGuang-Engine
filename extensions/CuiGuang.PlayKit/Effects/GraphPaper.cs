using System.Windows;
using System.Windows.Media;

namespace CuiGuang.PlayKit;

// Compiled into both the asset editor and the standalone effects tool.
internal static class GraphPaper
{
    public static DrawingBrush Create()
    {
        var drawing = new DrawingGroup();
        static Brush Ink(byte value) => new SolidColorBrush(Color.FromRgb(value, value, value));
        using (var dc = drawing.Open())
        {
            dc.DrawRectangle(Ink(23), null, new Rect(0, 0, 128, 128));
            var major = new Pen(Ink(52), 1);
            var minor = new Pen(Ink(34), 1);
            for (int i = 0; i < 128; i += 16)
            {
                var pen = i == 0 ? major : minor;
                dc.DrawLine(pen, new(i + .5, 0), new(i + .5, 128));
                dc.DrawLine(pen, new(0, i + .5), new(128, i + .5));
            }
        }
        drawing.Freeze();
        return new DrawingBrush(drawing)
        {
            TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, 128, 128)
        };
    }

    public static void Align(DrawingBrush paper, double scale, double x, double y)
    {
        // Merge subdivisions before lines become too dense at overview zoom.
        double step = Math.Max(.001, scale) * 128;
        while (step < 70) step *= 2;
        paper.Viewport = new Rect(x % step, y % step, step, step);
    }
}
