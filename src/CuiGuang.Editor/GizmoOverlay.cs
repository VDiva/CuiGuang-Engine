using System.Globalization;
using System.Numerics;
using System.Windows;
using System.Windows.Media;
using static CuiGuang.Editor.Kit;
using Vector = System.Windows.Vector;

namespace CuiGuang.Editor;

partial class Studio
{
    readonly AxisLayer compass = new(7.5);
    readonly AxisLayer manipulator = new(8.5);
    double gizmoDpi;

    // Retain all strokes and glyphs. Panning only changes the layer offset, and
    // rotating only changes endpoints unless the axes cross in depth.
    sealed class AxisLayer : FrameworkElement
    {
        readonly DrawingVisual drawing = new();
        readonly DrawingGroup[] segments = new DrawingGroup[3];
        readonly LineGeometry[] lines = new LineGeometry[3];
        readonly TranslateTransform[] tips = new TranslateTransform[3];
        readonly double radius;
        int drawOrder = -1;

        public AxisLayer(double radius)
        {
            this.radius = radius;
            AddVisualChild(drawing);
        }

        protected override int VisualChildrenCount => 1;
        protected override Visual GetVisualChild(int index) =>
            index == 0 ? drawing : throw new ArgumentOutOfRangeException(nameof(index));

        public void Prepare(Typeface font, double dpi)
        {
            drawOrder = -1;
            for (int i = 0; i < 3; ++i)
            {
                var brush = B(axisColors[i]);
                var pen = new Pen(brush, 2);
                pen.Freeze();
                var label = new FormattedText("XYZ"[i].ToString(), CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight, font, 10, B("#16191F"), dpi);
                segments[i] = new DrawingGroup();
                using var dc = segments[i].Open();
                dc.DrawGeometry(null, pen, lines[i] = new LineGeometry());
                dc.PushTransform(tips[i] = new TranslateTransform());
                dc.DrawEllipse(brush, null, default, radius, radius);
                dc.DrawText(label, new Point(-label.Width / 2, -label.Height / 2));
                dc.Pop();
            }
        }

        public void Place(Point origin, ReadOnlySpan<Vector> directions, ReadOnlySpan<int> order, double length)
        {
            drawing.Offset = (Vector)origin;
            for (int i = 0; i < 3; ++i)
            {
                var delta = directions[i] * length;
                if (lines[i].EndPoint == (Point)delta) continue;
                lines[i].EndPoint = (Point)delta;
                tips[i].X = delta.X;
                tips[i].Y = delta.Y;
            }

            int key = order[0] * 3 + order[1];
            if (key == drawOrder) return;
            drawOrder = key;
            using var dc = drawing.RenderOpen();
            foreach (int i in order) dc.DrawDrawing(segments[i]);
        }
    }

    void UpdateHandles(Matrix4x4 vp, Vector3? displayedPivot = null)
    {
        double w = screen.ActualWidth, h = screen.ActualHeight;
        double dpi = VisualTreeHelper.GetDpi(screen).PixelsPerDip;
        var position = displayedPivot ?? selected.WorldPosition;
        if (overlayWidth == w && overlayHeight == h && vp == lastVp && lastPivot == position && gizmoDpi == dpi) return;
        overlayWidth = w; overlayHeight = h; lastVp = vp; lastPivot = position;
        if (gizmoDpi != dpi)
        {
            if (gizmoDpi == 0)
            {
                overlay.Children.Add(compass);
                overlay.Children.Add(manipulator);
            }
            gizmoDpi = dpi;
            var font = new Typeface(FontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
            compass.Prepare(font, dpi);
            manipulator.Prepare(font, dpi);
        }

        handles.Clear();
        var v = Vector4.Transform(new Vector4(position, 1), vp);
        bool editing = preview == null && tool >= 2 && selected.ActiveInHierarchy && v.W > 0;
        compass.Visibility = Visibility.Visible;
        manipulator.Visibility = editing ? Visibility.Visible : Visibility.Hidden;

        // Use the displayed perspective matrix even when input has already advanced the camera.
        var right = Vector3.Normalize(new Vector3(vp.M11, vp.M21, vp.M31));
        var up = Vector3.Normalize(new Vector3(vp.M12, vp.M22, vp.M32));
        var forward = new Vector3(vp.M14, vp.M24, vp.M34);
        Span<Vector> directions = stackalloc Vector[3];
        Span<int> order = stackalloc int[3];
        for (int i = 0; i < 3; ++i)
        {
            // Oblique term keeps the depth axis reachable in front and top views.
            directions[i] = new Vector(right[i] + forward[i] * .46, -up[i] - forward[i] * .48);
            int j = i;
            while (j > 0 && forward[order[j - 1]] < forward[i])
            {
                order[j] = order[j - 1];
                j--;
            }
            order[j] = i;
        }
        compass.Place(new Point(w - 53, 53), directions, order, 26);
        if (!editing) return;
        var center = new Point((v.X / v.W + 1) * w / 2, (1 - v.Y / v.W) * h / 2);
        manipulator.Place(center, directions, order, 72);
        foreach (int i in order) handles.Add((center, center + directions[i] * 72, i));
    }
}
