using System.Globalization;
using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using CuiGuang.Core;
using CuiGuang.StudioBridge;
using static CuiGuang.Editor.Kit;
using static CuiGuang.StudioBridge.Rig2DPreview;

namespace CuiGuang.Editor;

internal sealed partial class RigEditor
{
    sealed class Board : FrameworkElement
    {
        readonly RigEditor editor;
        Matrix3x2 view;
        Matrix3x2[] pose = [];
        State? before;
        bool pan, changed, creating, stroke;
        Point? hover;
        Point start;
        Vector2 origin, pivot, initial;
        float angle;
        Matrix3x2 inverse;

        internal Board(RigEditor editor)
        {
            this.editor = editor;
            ClipToBounds = Focusable = true;
            SizeChanged += (_, _) => Fit();
            LostMouseCapture += (_, _) => Finish();
            MouseLeave += (_, _) => { hover = null; InvalidateVisual(); };
        }

        internal void Fit()
        {
            if (ActualWidth < 1 || ActualHeight < 1) return;
            var rig = editor.rig;
            view = Rig2DPreview.Fit(rig, rig.Pose(editor.setup ? null : editor.CurrentClip, editor.time), RenderSize);
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (ActualWidth < 1 || ActualHeight < 1 || view.M11 <= 0) return;
            dc.DrawRectangle(B("#181F29"), null, new(RenderSize));
            double grid = 32 * view.M11;
            while (grid < 24) grid *= 2;
            while (grid > 60) grid /= 2;
            var pen = new Pen(B("#232D39"), 1);
            for (double x = view.M31 % grid; x < ActualWidth; x += grid) dc.DrawLine(pen, new(x, 0), new(x, ActualHeight));
            for (double y = view.M32 % grid; y < ActualHeight; y += grid) dc.DrawLine(pen, new(0, y), new(ActualWidth, y));
            dc.DrawLine(new(B("#30454B"), 1), new(view.M31, 0), new(view.M31, ActualHeight));
            dc.DrawLine(new(B("#61504D"), 1), new(0, view.M32), new(ActualWidth, view.M32));
            var e = editor;
            pose = e.rig.Pose(e.setup ? null : e.CurrentClip, e.time);
            e.preview.Draw(dc, e.rig, pose, view, e.overlay, e.bone, e.slot);
            if (e.overlay)
                foreach (var ik in e.rig.Ik)
                {
                    int index = e.rig.BoneIndex(ik.Target);
                    Point p = Joint(index, 0);
                    var tint = B("#FF83AD");
                    var tip = Joint(e.rig.BoneIndex(ik.Bones[^1]), 1);
                    dc.DrawLine(new(tint, 1) { DashStyle = DashStyles.Dash }, tip, p);
                    dc.DrawGeometry(B("#D92F2035"), new(tint, e.bone == index ? 2.5 : 1.5),
                        Polygon(new(p.X - 9, p.Y), new(p.X, p.Y - 9), new(p.X + 9, p.Y), new(p.X, p.Y + 9)));
                    dc.DrawEllipse(tint, null, p, 2, 2);
                }
            if (e.brushing)
            {
                var mesh = e.rig.Slots[e.slot].Mesh!;
                var points = mesh.Deform(e.rig, pose);
                var penEdge = new Pen(B("#D91A2232"), 1);
                for (int i = 0; i < points.Length; i++)
                {
                    float w = mesh.Vertices[i].Weights.Find(w => w.Bone == e.Bone.Name)?.Weight ?? 0;
                    var p = At(view, points[i].X, points[i].Y);
                    dc.DrawEllipse(palette[(int)MathF.Round(w * 100)], penEdge, p, 3.5, 3.5);
                }
                if (hover is { } center)
                {
                    double size = e.radius * view.M11;
                    dc.DrawEllipse(B("#115BE9C7"), new(B("#DDFAFFFE"), 1.3), center, size, size);
                }
            }
            if (e.preview.Missing > 0) e.Error("粉色标记的 PNG 无法加载，请在附件中重新选择项目内的图片。");
            string label = e.setup ? "绑定姿势" : $"{e.CurrentClip.Name}    /    {e.time:0.000} s";
            var caption = new FormattedText(label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface("Microsoft YaHei UI"), 12, B(Ink), VisualTreeHelper.GetDpi(this).PixelsPerDip)
                { MaxTextWidth = Math.Max(10, ActualWidth - 26), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
            dc.DrawText(caption, new(13, 10));
        }

        static Vector2 XY(Point p) => new((float)p.X, (float)p.Y);

        static readonly Brush[] palette = Enumerable.Range(0, 101).Select(i =>
        {
            var a = new Vector3(81, 156, 255);
            var b = new Vector3(102, 220, 194);
            var c = new Vector3(255, 211, 88);
            var color = i < 50 ? Vector3.Lerp(a, b, i / 50f) : Vector3.Lerp(b, c, i / 50f - 1);
            var brush = new SolidColorBrush(Color.FromRgb((byte)color.X, (byte)color.Y, (byte)color.Z));
            brush.Freeze();
            return (Brush)brush;
        }).ToArray();

        static bool HitMesh(RigMesh2D mesh, Vector2[] points, Vector2 p)
        {
            static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;
            var ids = mesh.Triangles;
            for (int j = 0; j < ids.Length; j += 3)
            {
                var a = points[ids[j]] - p;
                var b = points[ids[j + 1]] - p;
                var c = points[ids[j + 2]] - p;
                float x = Cross(a, b), y = Cross(b, c), z = Cross(c, a);
                if (Math.Abs(x + y + z) > 1e-9f &&
                    (x >= 0 && y >= 0 && z >= 0 || x <= 0 && y <= 0 && z <= 0)) return true;
            }
            return false;
        }
        internal (int Bone, int Slot) Pick(Point p)
        {
            var e = editor;
            int found = -1;
            double best = 10;
            if (e.overlay && !e.layers)
            {
                foreach (var ik in e.rig.Ik)
                {
                    int target = e.rig.BoneIndex(ik.Target);
                    if ((p - Joint(target, 0)).Length <= 11) return (target, -1);
                }
                for (int i = 0; i < pose.Length; i++)
                {
                    var m = pose[i] * view;
                    var a = At(m);
                    var v = At(m, e.rig.Bones[i].Length) - a;
                    double t = Math.Clamp(System.Windows.Vector.Multiply(p - a, v) / Math.Max(.00001, v.LengthSquared), 0, 1);
                    double d = (p - (a + t * v)).Length;
                    if (d < best) { best = d; found = i; }
                }
                if (found != -1) return (found, -1);
            }
            for (int i = e.rig.Slots.Count - 1; i >= 0; --i)
            {
                var s = e.rig.Slots[i];
                if (s.Mesh is { } mesh)
                {
                    if (Matrix3x2.Invert(view, out var world) &&
                        HitMesh(mesh, mesh.Deform(e.rig, pose), Vector2.Transform(XY(p), world)))
                        return (e.rig.BoneIndex(s.Bone), e.layers ? i : -1);
                    continue;
                }
                if (!Matrix3x2.Invert(s.World(e.rig, pose) * view, out var inv)) continue;
                var local = Vector2.Transform(XY(p), inv);
                if (Math.Abs(local.X) > .5f || Math.Abs(local.Y) > .5f) continue;
                if (s.Shape == "ellipse" && local.LengthSquared() > .25f ||
                    s.Shape == "triangle" && Math.Abs(local.X) > (.5f - local.Y) / 2) continue;
                return (e.rig.BoneIndex(s.Bone), e.layers ? i : -1);
            }
            return (-1, -1);
        }

        internal Point Joint(int index, float along) => At(pose[index] * view, editor.rig.Bones[index].Length * along);

        protected override void OnMouseWheel(MouseWheelEventArgs args)
        {
            args.Handled = true;
            if (IsMouseCaptured || view.M11 <= 0) return;
            float zoom = args.Delta > 0 ? 1.15f : 1 / 1.15f;
            if (view.M11 * zoom is > 100 or < .00001f) return;
            view *= Matrix3x2.CreateScale(zoom, XY(args.GetPosition(this)));
            InvalidateVisual();
        }

        protected override void OnMouseDown(MouseButtonEventArgs args)
        {
            if (IsMouseCaptured || args.ChangedButton is not (MouseButton.Left or MouseButton.Middle)) return;
            Focus();
            args.Handled = true;
            start = args.GetPosition(this);
            if (args.ChangedButton == MouseButton.Middle)
            {
                pan = true;
                origin = view.Translation;
                CaptureMouse();
                return;
            }
            Begin(start);
            if (before != null) CaptureMouse();
        }

        internal void Begin(Point point)
        {
            var e = editor;
            start = point;
            pose = e.rig.Pose(e.setup ? null : e.CurrentClip, e.time);
            if (e.brushing)
            {
                if (!Matrix3x2.Invert(view, out inverse)) return;
                before = e.Current;
                stroke = true;
                changed = false;
                initial = Vector2.Transform(XY(start), inverse);
                Dab(initial);
                return;
            }
            if (e.drawing)
            {
                if (e.rig.Bones.Count >= 128) { e.Error("最多可创建 128 根骨骼。"); return; }
                if (!Matrix3x2.Invert(pose[e.bone] * view, out inverse)) return;
                initial = (Joint(e.bone, 1) - start).Length <= 12
                    ? new(e.Bone.Length, 0) : Vector2.Transform(XY(start), inverse);
                before = e.Current;
                creating = true;
                changed = false;
                return;
            }
            var (index, slot) = Pick(start);
            if (index < 0) return;
            e.SelectPart(index, slot);
            if (slot >= 0 && e.rig.Slots[slot].Mesh != null) { e.Error("网格由骨骼驱动。请切换到骨骼或点击「刷权重」。"); return; }
            var b = e.Bone;
            int parent = slot >= 0 ? index : e.rig.BoneIndex(b.Parent);
            var basis = parent < 0 ? Matrix3x2.Identity : pose[parent];
            if (!Matrix3x2.Invert(basis * view, out inverse)) return;
            var delta = e.CurrentClip.Sample(b.Name, e.time);
            if (slot >= 0)
            {
                var part = e.rig.Slots[slot];
                origin = pivot = new(part.X, part.Y);
                angle = part.Rotation;
            }
            else
            {
                origin = e.setup ? new(b.X, b.Y) : new(delta.X, delta.Y);
                pivot = e.setup ? origin : new Vector2(b.X, b.Y) + origin;
                angle = e.setup ? b.Rotation : delta.Rotation;
            }
            initial = Vector2.Transform(XY(start), inverse);
            before = e.Current;
            changed = false;
        }

        protected override void OnMouseMove(MouseEventArgs args)
        {
            var p = args.GetPosition(this);
            if (editor.brushing) { hover = p; InvalidateVisual(); }
            if (!IsMouseCaptured) return;
            if (pan)
            {
                view.Translation = origin + (XY(p) - XY(start));
                InvalidateVisual();
            }
            else Drag(p);
        }

        internal void Drag(Point point)
        {
            if (before == null || !stroke && !changed && (point - start).Length < 3) return;
            var e = editor;
            var current = Vector2.Transform(XY(point), inverse);
            if (stroke)
            {
                float spacing = Math.Max(.1f, e.radius * .25f);
                int dabs = Math.Min(12, (int)(Vector2.Distance(current, initial) / spacing));
                if (dabs <= 0) return;
                for (int i = 1; i <= dabs && stroke; i++) Dab(Vector2.Lerp(initial, current, (float)i / dabs));
                initial = current;
                return;
            }
            if (creating)
            {
                if (!changed)
                {
                    var child = new RigBone2D
                    {
                        Name = Unique("bone", e.rig.Bones.Select(bone => bone.Name)), Parent = e.Bone.Name,
                        X = initial.X, Y = initial.Y
                    };
                    e.bone = e.rig.Bones.Count;
                    e.rig.Bones.Add(child);
                    changed = true;
                }
                var v = current - initial;
                e.Bone.Length = Math.Max(1, v.Length());
                e.Bone.Rotation = float.RadiansToDegrees(MathF.Atan2(v.Y, v.X));
                e.Paint();
                return;
            }
            var a = initial - pivot;
            var b = current - pivot;
            float rotation = angle + float.RadiansToDegrees(MathF.Atan2(a.X * b.Y - a.Y * b.X, Vector2.Dot(a, b)));
            var offset = origin + (current - initial);
            if (e.slot >= 0)
            {
                var part = e.rig.Slots[e.slot];
                if (e.move) (part.X, part.Y) = (offset.X, offset.Y);
                else part.Rotation = rotation;
            }
            else if (e.setup)
            {
                e.PlaceJoint(() =>
                {
                    if (e.move || e.IsTarget(e.Bone.Name)) (e.Bone.X, e.Bone.Y) = (offset.X, offset.Y);
                    else e.Bone.Rotation = rotation;
                });
            }
            else
            {
                var key = e.EnsureKey();
                if (e.move || e.IsTarget(e.Bone.Name)) (key.X, key.Y) = (offset.X, offset.Y);
                else key.Rotation = rotation;
            }
            changed = true;
            e.Paint();
        }

        void Dab(Vector2 center)
        {
            var e = editor;
            float factor = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -e.strength : e.strength;
            try
            {
                changed |= e.rig.PaintWeights(e.rig.Slots[e.slot], e.Bone.Name, center.X, center.Y, e.radius, factor) > 0;
                InvalidateVisual();
            }
            catch (InvalidDataException error)
            {
                var state = before!;
                changed = false;
                Finish();
                e.Restore(state);
                e.Error(error.Message);
            }
        }

        protected override void OnMouseUp(MouseButtonEventArgs args)
        {
            if (args.ChangedButton == (pan ? MouseButton.Middle : MouseButton.Left)) Finish();
        }

        internal void Finish()
        {
            var original = before;
            pan = creating = stroke = false;
            before = null;
            if (IsMouseCaptured) ReleaseMouseCapture();
            if (original == null || !changed) return;
            try { editor.Commit(original); }
            catch (InvalidDataException error) { editor.Restore(original); editor.Error(error.Message); }
        }
    }
}
