using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;
using Vector = System.Windows.Vector;

namespace CuiGuang.Editor;

partial class Studio
{
    bool localSpace, centerPivot = true, snapEnabled;
    float gridStep = .5f, angleStep = 15, scaleStep = .1f;
    Button spaceButton = null!, pivotButton = null!, snapButton = null!;
    HandleDrag? handleDrag;
    Vector3? pressedVertex;

    UIElement BuildTransformControls()
    {
        spaceButton = Btn("全局", "切换全局与局部坐标轴  X", ToggleLocal, 43);
        pivotButton = Btn("中心", "按包围盒中心或各对象轴心变换  Z", TogglePivot, 43);
        snapButton = Btn("吸附", "", () => { snapEnabled = !snapEnabled; RefreshTransformControls(); }, 43);
        snapButton.PreviewMouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            var menu = new List<(string, string, Action)>();
            void Choices(string name, string suffix, float current, float[] values, Action<float> set)
            {
                foreach (float value in values)
                    menu.Add(($"{name}  {value:g}{suffix}", value == current ? "✓" : "",
                        () => { set(value); snapEnabled = true; RefreshTransformControls(); }));
            }
            Choices("移动", " m", gridStep, [.01f, .1f, .5f, 1], v => gridStep = v);
            Choices("旋转", "°", angleStep, [5, 15, 30, 45, 90], v => angleStep = v);
            Choices("缩放", "", scaleStep, [.01f, .1f, .25f, .5f], v => scaleStep = v);
            menu.Add(("将轴心对齐到网格", "", SnapSelectionToGrid));
            Menu(snapButton, menu.ToArray());
        };
        RefreshTransformControls();
        return Row(spaceButton, pivotButton, snapButton);
    }

    void RefreshTransformControls()
    {
        spaceButton.Content = localSpace ? "局部" : "全局";
        pivotButton.Content = centerPivot ? "中心" : "轴心";
        Highlight(snapButton, snapEnabled);
        snapButton.ToolTip = $"移动 {gridStep:g} m   旋转 {angleStep:g}°   缩放 {scaleStep:g}\n右键设置步长，Ctrl 临时吸附，按住 V 拖动顶点";
        overlayWidth = -1;
    }

    void ToggleLocal() { localSpace = !localSpace; RefreshTransformControls(); }
    void TogglePivot() { centerPivot = !centerPivot; RefreshTransformControls(); }

    static float RoundStep(float value, float step) => MathF.Round(value / step, MidpointRounding.AwayFromZero) * step;

    void SnapSelectionToGrid()
    {
        var roots = EditablePoses();
        if (roots.Length == 0) return;
        Remember();
        foreach (var root in roots)
        {
            var p = root.Position;
            root.MoveTo(new(RoundStep(p.X, gridStep), RoundStep(p.Y, gridStep), RoundStep(p.Z, gridStep)));
        }
        SyncNumbers();
    }

    static Matrix4x4 OrientationOf(GameObject? obj)
    {
        var result = Matrix4x4.Identity;
        for (var p = obj; p != null; p = p.Parent)
        {
            var r = p.Rotation * GameObject.Rad;
            result *= Matrix4x4.CreateFromYawPitchRoll(r.Y, r.X, r.Z);
        }
        return result;
    }

    static Vector3 ToEuler(Matrix4x4 rotation)
    {
        var z = new Vector3(rotation.M31, rotation.M32, rotation.M33);
        float cosPitch = MathF.Sqrt(z.X * z.X + z.Z * z.Z);
        float yaw = cosPitch < 1e-6f ? 0 : MathF.Atan2(z.X, z.Z);
        float x = MathF.Cos(yaw), y = MathF.Sin(yaw);
        float roll = MathF.Atan2(y * rotation.M23 - x * rotation.M21, x * rotation.M11 - y * rotation.M13);
        return new Vector3(MathF.Atan2(-z.Y, cosPitch), yaw, roll) / GameObject.Rad;
    }

    readonly record struct LocalPose(Vector3 Position, Vector3 Rotation, Vector3 Scale, Vector2? Anchored)
    {
        public LocalPose(GameObject obj) : this(obj.Position, obj.Rotation, obj.Scale, obj.Get<RectTransformComponent>()?.AnchoredPosition) { }
        public void Restore(GameObject obj)
        {
            (obj.Position, obj.Rotation, obj.Scale) = (Position, Rotation, Scale);
            if (Anchored is {} anchor) obj.Get<RectTransformComponent>()!.AnchoredPosition = anchor;
        }
    }

    readonly record struct DragPose(GameObject Object, LocalPose Local, Vector3 Position, Matrix4x4 Orientation,
        Matrix4x4 ToParent, Matrix4x4? CanvasInverse = null)
    {
        public DragPose(GameObject obj) : this(obj, new LocalPose(obj), obj.WorldPosition, OrientationOf(obj),
            Matrix4x4.Transpose(OrientationOf(obj.Parent))) { }

        public void MoveTo(Vector3 world)
        {
            if (CanvasInverse is not {} inverse) { Object.TrySetWorldPosition(world); return; }
            // X/Y on a RectTransform are offsets from its anchors. Only Z
            // belongs to the object's ordinary local position.
            var delta = Vector3.TransformNormal(world - Position, inverse);
            Object.Get<RectTransformComponent>()!.AnchoredPosition = Local.Anchored!.Value + new Vector2(delta.X, delta.Y);
            Object.Position = Local.Position + Vector3.UnitZ * delta.Z;
        }
    }

    static Matrix4x4 CanvasOrientation(Matrix4x4 world)
    {
        var up = Vector3.TransformNormal(Vector3.UnitY, world);
        var right = Vector3.TransformNormal(Vector3.UnitX, world);
        return Matrix4x4.CreateWorld(Vector3.Zero, Vector3.Cross(up, right), up);
    }

    DragPose[] EditablePoses()
    {
        var view = SceneUiView();
        var poses = new List<DragPose>();
        foreach (var obj in SelectionRoots())
        {
            if (obj.Get<RectTransformComponent>() == null || UiLayout.IsWorldRoot(obj))
                poses.Add(new(obj));
            else if (UiLayout.CanEditAnchors(obj) && view.TryProject(obj, out var quad) &&
                Matrix4x4.Invert(quad.ParentToWorld, out var inverse))
                poses.Add(new(obj, new(obj), quad.LocalToWorld.Translation, CanvasOrientation(quad.LocalToWorld),
                    Matrix4x4.Transpose(CanvasOrientation(quad.ParentToWorld)), inverse));
        }
        return poses.ToArray();
    }

    sealed class HandleDrag
    {
        public readonly DragPose[] Start;
        public readonly Vector3 Pivot;
        public readonly Matrix4x4 Basis;
        public readonly bool Center;
        public readonly float Pixel;
        public readonly Point Origin, Pointer;
        public Vector Offset;
        public float Angle;
        public Vector3 Translation;
        public Vector3? Vertex;
        public VertexIndex? Targets;

        public HandleDrag(Studio studio, Point pointer, Vector3? vertex)
        {
            Start = studio.EditablePoses();
            Pivot = studio.EditPivot();
            Basis = studio.localSpace ? studio.HandleOrientation() : Matrix4x4.Identity;
            Center = studio.centerPivot;
            Pixel = studio.UnitsPerPixel(Pivot);
            Origin = studio.manipulator.Origin;
            Pointer = pointer;
            Vertex = vertex;
        }

        public Vector3 Axis(int i) => Vector3.TransformNormal(axes[i], Basis);

        public void Move(Vector3 delta)
        {
            Translation = delta;
            foreach (ref readonly var item in Start.AsSpan()) item.MoveTo(item.Position + delta);
        }

        public void Rotate(Vector3 normal, float degrees)
        {
            var delta = Matrix4x4.CreateFromAxisAngle(normal, degrees * GameObject.Rad);
            foreach (ref readonly var item in Start.AsSpan())
            {
                item.Object.Rotation = degrees == 0 ? item.Local.Rotation : ToEuler(item.Orientation * delta * item.ToParent);
                if (Center) item.MoveTo(Pivot + Vector3.TransformNormal(item.Position - Pivot, delta));
            }
        }

        public void Scale(int index, float factor)
        {
            bool uniform = index == 3;
            var normal = uniform ? Vector3.Zero : Axis(index);
            foreach (ref readonly var item in Start.AsSpan())
            {
                var gain = new Vector3(factor);
                if (!uniform)
                {
                    // Project along each local basis. A non-aligned world scale
                    // can also produce shear, which a TRS object cannot store.
                    var local = Vector3.TransformNormal(normal, Matrix4x4.Transpose(item.Orientation));
                    gain = Vector3.SquareRoot(Vector3.Max(new Vector3(1e-6f), Vector3.One + local * local * (factor * factor - 1)));
                }
                item.Object.Scale = item.Local.Scale * gain;
                if (!Center) continue;
                var radius = item.Position - Pivot;
                var alongAxis = uniform ? radius : Vector3.Dot(normal, radius) * normal;
                item.MoveTo(item.Position + alongAxis * (factor - 1));
            }
        }
    }

    float UnitsPerPixel(Vector3 at)
    {
        float depth = MathF.Max(.1f, Vector3.Dot(at - camera.Position, camera.Forward));
        float height = camera.Orthographic ? camera.OrthoHeight : 2 * MathF.Tan(FlyCamera.Fov / 2) * depth;
        return height / Math.Max(1, (float)screen.ActualHeight);
    }

    void BeginHandleDrag(int target, Point start, Vector3? vertex = null)
    {
        axis = target;
        along = axis < 3 ? manipulator.Direction(axis) : new Vector(1, -1);
        if (along.LengthSquared < .001) along = new Vector(1, 0);
        along.Normalize();
        pressPoint = start;
        pressedVertex = vertex;
        handleDrag = null;
        moved = false;
        mouseAction = "edit";
        overlayWidth = -1;
    }

    void CancelHandleDrag()
    {
        if (handleDrag != null)
            foreach (var pose in handleDrag.Start) pose.Local.Restore(pose.Object);
        handleDrag = null;
        moved = false; numbersDirty = true;
    }

    void EndHandleDrag()
    {
        pressedVertex = null;
        if (handleDrag is not { } drag) return;
        handleDrag = null;
        if (!moved || playing) return;
        // Preview freely while dragging. Snapshot once, only for a real change.
        // Escape never invalidates the redo stack or marks the scene dirty.
        var final = drag.Start.Select(p => new LocalPose(p.Object)).ToArray();
        bool changed = false;
        for (int i = 0; i < drag.Start.Length; i++)
        {
            var pose = drag.Start[i];
            changed |= pose.Local != final[i];
            pose.Local.Restore(pose.Object);
        }
        try { if (changed) Remember(); }
        finally
        {
            for (int i = 0; i < final.Length; i++) final[i].Restore(drag.Start[i].Object);
        }
    }

    Vector3 Movement(HandleDrag drag, bool snapping)
    {
        var offset = drag.Offset;
        float Snap(float amount) => snapping ? RoundStep(amount, gridStep) : amount;
        if (axis < 3)
        {
            double length = Math.Max(.2, manipulator.Direction(axis).Length);
            return drag.Axis(axis) * Snap((float)(along * offset / length) * drag.Pixel);
        }
        if (axis == 3)
        {
            var delta = (camera.Right * (float)offset.X - camera.Up * (float)offset.Y) * drag.Pixel;
            return new(Snap(delta.X), Snap(delta.Y), Snap(delta.Z));
        }
        int u = (axis - 4 + 1) % 3, v = (axis - 4 + 2) % 3;
        var a = manipulator.Direction(u); var b = manipulator.Direction(v);
        double det = Vector.CrossProduct(a, b);
        if (Math.Abs(det) < .001) return Vector3.Zero;
        return drag.Axis(u) * Snap((float)(Vector.CrossProduct(offset, b) / det) * drag.Pixel)
             + drag.Axis(v) * Snap((float)(Vector.CrossProduct(a, offset) / det) * drag.Pixel);
    }

    float RingDelta(HandleDrag drag, Vector delta)
    {
        // Invert the projected ellipse before measuring its angle. When the
        // ring is viewed edge-on it behaves like a linear rotation handle.
        Vector ProjectDirection(Vector3 v) => new(Vector3.Dot(camera.Right, v), -Vector3.Dot(camera.Up, v));
        var u = ProjectDirection(drag.Axis((axis + 1) % 3));
        var v = ProjectDirection(drag.Axis((axis + 2) % 3));
        if (Math.Abs(Vector.CrossProduct(u, v)) < .13)
            return (float)((u.Length > v.Length ? u : v) * delta) * .8f;
        Vector Circle(Vector p) => new(Vector.CrossProduct(p, v), Vector.CrossProduct(u, p));
        var current = drag.Pointer + drag.Offset - drag.Origin;
        var a = Circle(current - delta); var b = Circle(current);
        return Math.Min(a.LengthSquared, b.LengthSquared) < 1e-4 ? 0 : (float)Vector.AngleBetween(a, b);
    }

    void DragHandle(Vector delta)
    {
        if (delta.LengthSquared < .000001) return;
        // Defer copying transforms until the pointer actually moves.
        if (!moved || handleDrag == null) handleDrag = new HandleDrag(this, pressPoint, pressedVertex);
        var drag = handleDrag;
        drag.Offset += delta;
        moved = true;
        bool snapping = snapEnabled || Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        if (tool == 2)
        {
            var translation = Movement(drag, snapping);
            if (Keyboard.IsKeyDown(Key.V)) translation = SnapToVertex(drag) ?? translation;
            else vertexMarker.Visibility = Visibility.Collapsed;
            drag.Move(translation);
        }
        else if (tool == 3)
        {
            drag.Angle += RingDelta(drag, delta);
            drag.Rotate(drag.Axis(axis), snapping ? RoundStep(drag.Angle, angleStep) : drag.Angle);
        }
        else if (tool == 4)
        {
            float amount = (float)(along * drag.Offset / AxisLength);
            drag.Scale(axis, Math.Clamp(1 + (snapping ? RoundStep(amount, scaleStep) : amount), .001f, 1000));
        }
        numbersDirty = true;
    }
}
