using System.Globalization;
using System.Numerics;
using System.Windows;
using System.Windows.Media;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;
using Vector = System.Windows.Vector;

namespace CuiGuang.Editor;

partial class Studio
{
    readonly GizmoLayer compass = new(), manipulator = new();
    double gizmoDpi;
    Matrix4x4 lastBasis;
    int hotHandle = -1, hotCompass = -1;
    const double RingRadius = 68, AxisLength = 84;

    // One retained visual per gizmo. A pan or translation updates only its offset.
    // The projected paths double as the hit geometry for rings and plane handles.
    sealed class GizmoLayer : FrameworkElement
    {
        readonly DrawingVisual drawing = new();
        readonly Pen[] strokes = axisColors.Select(c => Stroke(c, 2.25)).ToArray();
        readonly Pen[] muted = axisColors.Select(c => Stroke("#68" + c[1..], 1.75)).ToArray();
        readonly Brush[] planeColors = axisColors.Select(c => B("#60" + c[1..])).ToArray();
        readonly Pen emphasis = Stroke("#FFE17E", 2.8), outline = Stroke("#9821252D", 4.1);
        readonly DrawingGroup[] labels = new DrawingGroup[5];
        readonly Vector[] directions = new Vector[3];
        readonly int[] order = [0, 1, 2];
        readonly Point[][] rings = [new Point[73], new Point[73], new Point[73]];
        readonly Vector3[] lastDir = new Vector3[3];
        int lastMode = -1, highlighted = -1;
        bool previousOrtho;
        public Point Origin => (Point)drawing.Offset;
        public Vector Direction(int i) => directions[i];

        static Pen Stroke(string color, double width)
        {
            var pen = new Pen(B(color), width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            pen.Freeze(); return pen;
        }

        public GizmoLayer() => AddVisualChild(drawing);
        protected override int VisualChildrenCount => 1;
        protected override Visual GetVisualChild(int index) =>
            index == 0 ? drawing : throw new ArgumentOutOfRangeException(nameof(index));

        public void Prepare(Typeface font, double dpi)
        {
            lastMode = -1;
            string[] captions = ["X", "Y", "Z", "透视", "正交"];
            for (int i = 0; i < captions.Length; i++)
            {
                var label = new FormattedText(captions[i], CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight, font, i < 3 ? 10 : 11, B(i < 3 ? "#181B20" : "#F1F2F3"), dpi);
                var group = labels[i] = new DrawingGroup();
                using (var dc = group.Open()) dc.DrawText(label, new Point(-label.Width / 2, -label.Height / 2));
                group.Freeze();
            }
        }

        public void Place(Point origin, ReadOnlySpan<Vector3> projected, int mode, int hot, bool ortho)
        {
            if (Origin != origin) drawing.Offset = (Vector)origin;
            if (mode == lastMode && hot == highlighted && ortho == previousOrtho && projected.SequenceEqual(lastDir)) return;
            projected.CopyTo(lastDir);
            lastMode = mode; highlighted = hot; previousOrtho = ortho;
            for (int i = 0; i < 3; i++)
            {
                var v = projected[i];
                var dir = new Vector(v.X, v.Y);
                // Keep a foreshortened axis reachable head-on. Rings always use
                // the exact projection so rotation and hit testing stay aligned.
                if (mode != 3 && dir.LengthSquared < .065)
                    dir = new Vector(v.Z * .46, -v.Z * .48);
                directions[i] = dir;
                int j = i;
                while (j > 0 && projected[order[j - 1]].Z < v.Z) { order[j] = order[j - 1]; j--; }
                order[j] = i;
            }
            using var dc = drawing.RenderOpen();
            if (mode == 0) DrawCompass(dc, ortho);
            else if (mode == 3) DrawRings(dc);
            else DrawAxes(dc, mode == 4);
        }

        void Label(DrawingContext dc, int i, Point at)
        {
            dc.PushTransform(new TranslateTransform(at.X, at.Y));
            dc.DrawDrawing(labels[i]); dc.Pop();
        }

        void DrawCompass(DrawingContext dc, bool ortho)
        {
            foreach (int i in order)
            {
                var end = (Point)(directions[i] * -30);
                dc.DrawLine(muted[i], default, end);
                dc.DrawEllipse(B("#D8272A31"), highlighted == i + 3 ? emphasis : strokes[i], end, 4, 4);
            }
            foreach (int i in order)
            {
                var end = (Point)(directions[i] * 30);
                dc.DrawLine(outline, default, end);
                dc.DrawLine(strokes[i], default, end);
                dc.DrawEllipse(highlighted == i ? emphasis.Brush : strokes[i].Brush, null, end, 8, 8);
                Label(dc, i, end);
            }
            dc.DrawEllipse(highlighted == 6 ? emphasis.Brush : B("#E1E6EF"), outline, default, 5, 5);
            dc.DrawRoundedRectangle(B("#B421242A"), highlighted == 6 ? emphasis : null, new Rect(-21, 41, 42, 19), 5, 5);
            Label(dc, ortho ? 4 : 3, new(0, 50));
        }

        public int CompassHit(Point point)
        {
            var p = point - Origin;
            if (p.LengthSquared < 55 || (Math.Abs(p.X) <= 22 && Math.Abs(p.Y - 50) <= 11)) return 6;
            double closest = 110;
            int hit = -1;
            for (int i = 0; i < 6; i++)
            {
                double distance = (p - directions[i % 3] * (i < 3 ? 30 : -30)).LengthSquared;
                if (distance < closest) { closest = distance; hit = i; }
            }
            return hit;
        }

        static StreamGeometry PathThrough(ReadOnlySpan<Point> points, bool close)
        {
            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                g.BeginFigure(points[0], close, close);
                foreach (var point in points[1..]) g.LineTo(point, true, true);
            }
            geometry.Freeze();
            return geometry;
        }

        void DrawRings(DrawingContext dc)
        {
            foreach (int i in order)
            {
                int j = (i + 1) % 3, k = (i + 2) % 3;
                var ring = rings[i];
                for (int n = 0; n < ring.Length; n++)
                {
                    double t = Math.Tau * n / (ring.Length - 1);
                    ring[n] = (Point)((directions[j] * Math.Cos(t) + directions[k] * Math.Sin(t)) * RingRadius);
                }
                var path = PathThrough(ring, false);
                dc.DrawGeometry(null, outline, path);
                dc.DrawGeometry(null, highlighted == i ? emphasis : strokes[i], path);
            }
            dc.DrawEllipse(B("#E9EBEF"), null, default, 3, 3);
        }

        void DrawAxes(DrawingContext dc, bool scale)
        {
            if (!scale)
                foreach (int i in order)
                {
                    Vector u = directions[(i + 1) % 3], v = directions[(i + 2) % 3];
                    if (Math.Abs(Vector.CrossProduct(u, v)) < .2) continue;
                    var plane = PathThrough([(Point)(u * 13 + v * 13), (Point)(u * 29 + v * 13),
                        (Point)(u * 29 + v * 29), (Point)(u * 13 + v * 29)], true);
                    dc.DrawGeometry(planeColors[i], highlighted == i + 4 ? emphasis : strokes[i], plane);
                }
            foreach (int i in order)
            {
                var end = (Point)(directions[i] * AxisLength);
                var pen = highlighted == i ? emphasis : strokes[i];
                dc.DrawLine(outline, default, end);
                dc.DrawLine(pen, default, end);
                if (scale) dc.DrawRectangle(pen.Brush, null, new Rect(end.X - 5, end.Y - 5, 10, 10));
                else
                {
                    var dir = directions[i]; dir.Normalize();
                    var side = new Vector(-dir.Y, dir.X) * 5;
                    var tip = PathThrough([end + dir * 3, end - dir * 11 + side, end - dir * 11 - side], true);
                    dc.DrawGeometry(pen.Brush, null, tip);
                }
            }
            var center = highlighted == 3 ? emphasis.Brush : B("#F2F5FA");
            if (scale) dc.DrawRectangle(center, null, new Rect(-6, -6, 12, 12));
            else dc.DrawEllipse(center, null, default, 5, 5);
        }

        public int HandleHit(Point at, int mode)
        {
            if (!IsVisible || mode < 2 || mode != lastMode) return -1;
            var p = at - Origin;
            if (p.LengthSquared > 110 * 110) return -1;
            if (mode != 3 && p.LengthSquared < 54) return 3;
            int hit = -1;
            double nearest = 8 * 8;
            void Segment(Point a, Point b, int i)
            {
                var ab = b - a;
                if (ab.LengthSquared < .00001) return;
                var relative = p - (Vector)a;
                var offset = relative - ab * Math.Clamp(Vector.Multiply(relative, ab) / ab.LengthSquared, 0, 1);
                if (offset.LengthSquared <= nearest) { nearest = offset.LengthSquared; hit = i; }
            }
            foreach (int i in order)
            {
                if (mode == 3)
                {
                    var ring = rings[i];
                    for (int n = 0; n < ring.Length - 1; n++) Segment(ring[n], ring[n + 1], i);
                    continue;
                }
                if (mode == 2)
                {
                    Vector u = directions[(i + 1) % 3], v = directions[(i + 2) % 3];
                    double det = Vector.CrossProduct(u, v);
                    if (Math.Abs(det) >= .2 && Vector.CrossProduct(p, v) / det is >= 13 and <= 29 &&
                        Vector.CrossProduct(u, p) / det is >= 13 and <= 29) return i + 4;
                }
                Segment(default, (Point)(directions[i] * AxisLength), i);
            }
            return hit;
        }
    }

    Vector3 EditPivot() => centerPivot ? SelectionBounds().Center :
        EditingCanvas && SceneUiView().TryProject(selected, out var quad) ? quad.LocalToWorld.Translation : selected.WorldPosition;

    Matrix4x4 HandleOrientation() => EditingCanvas && SceneUiView().TryProject(selected, out var quad)
        ? CanvasOrientation(quad.LocalToWorld) : OrientationOf(selected);

    void UpdateHandles(Matrix4x4 vp, Vector3? displayedPivot = null)
    {
        double w = screen.ActualWidth, h = screen.ActualHeight;
        double dpi = VisualTreeHelper.GetDpi(screen).PixelsPerDip;
        bool anchored = EditingCanvas;
        bool editing = preview == null && tool >= 2 && selected.ActiveInHierarchy &&
            (!anchored || (!playing && UiLayout.CanEditAnchors(selected) && SceneUiView().TryProject(selected, out _)));
        var position = editing && (centerPivot || anchored) ? EditPivot() : displayedPivot ?? selected.WorldPosition;
        if (!anchored && editing && centerPivot && tool == 2 && displayedPivot is { } shown)
            position += shown - selected.WorldPosition;
        var basis = editing && localSpace ? HandleOrientation() : Matrix4x4.Identity;
        if (overlayWidth == w && overlayHeight == h && vp == lastVp && lastPivot == position &&
            gizmoDpi == dpi && basis == lastBasis && editing == (manipulator.Visibility == Visibility.Visible)) return;
        overlayWidth = w; overlayHeight = h; lastVp = vp; lastPivot = position; lastBasis = basis;
        if (gizmoDpi != dpi)
        {
            if (gizmoDpi == 0)
            {
                overlay.Children.Add(manipulator);
                overlay.Children.Add(compass);
            }
            gizmoDpi = dpi;
            var font = new Typeface(FontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
            compass.Prepare(font, dpi);
            manipulator.Prepare(font, dpi);
        }

        // Derive the basis from the frame that actually reached the screen.
        // The last column of an orthographic matrix has no view direction.
        var right = Vector3.Normalize(new Vector3(vp.M11, vp.M21, vp.M31));
        var up = Vector3.Normalize(new Vector3(vp.M12, vp.M22, vp.M32));
        var forward = Vector3.Cross(up, right);
        Vector3 ProjectAxis(Vector3 v) => new(Vector3.Dot(v, right), -Vector3.Dot(v, up), Vector3.Dot(v, forward));
        Span<Vector3> projected = stackalloc Vector3[3];
        for (int i = 0; i < 3; i++) projected[i] = ProjectAxis(axes[i]);
        compass.Place(new Point(w - 54, 48), projected, 0, hotCompass, camera.Orthographic);
        if (!editing || !Project(position, vp, w, h, out var center))
        {
            manipulator.Visibility = Visibility.Hidden;
            return;
        }
        if (localSpace)
            for (int i = 0; i < 3; i++) projected[i] = ProjectAxis(Vector3.TransformNormal(axes[i], basis));
        manipulator.Visibility = Visibility.Visible;
        manipulator.Place(center, projected, tool, mouseAction == "edit" ? axis : hotHandle, false);
    }
}
