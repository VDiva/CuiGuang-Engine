using System.Numerics;
using System.Text.Json;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge;

// All samples are relative to mouse-down. A selected parent owns its entire
// subtree, so picking both the parent and child never applies a delta twice.
internal sealed class LevelTransform
{
    sealed record Pose(GameObject Node, Vector3 World, Quaternion Orientation,
        Vector3 Position, Vector3 Rotation, Vector3 Scale);
    readonly Pose[] poses;
    readonly Vector3 pivot;
    readonly bool center;
    readonly Quaternion basis;
    public Vector3 Handle { get; private set; }

    public LevelTransform(GameObject[] selection, GameObject active, Vector3 origin, bool center, bool local)
    {
        poses = LevelSelection.Roots(selection)
            .Where(o => o.Get<RectTransformComponent>() == null || UiLayout.IsWorldRoot(o))
            .Select(o => new Pose(o, o.WorldPosition, o.WorldRotation, o.Position, o.Rotation, o.Scale)).ToArray();
        if (poses.Length == 0 || poses.Any(p => p.Node.Parent != null && !Matrix4x4.Invert(p.Node.Parent.World, out _)))
            throw new InvalidOperationException("请选择可变换的场景对象。");
        pivot = Handle = origin;
        this.center = center;
        basis = local ? active.WorldRotation : Quaternion.Identity;
    }

    public bool Changed => poses.Any(p => p.Node.Position != p.Position || p.Node.Rotation != p.Rotation || p.Node.Scale != p.Scale);

    public void Reset()
    {
        foreach (var p in poses)
            (p.Node.Position, p.Node.Rotation, p.Node.Scale) = (p.Position, p.Rotation, p.Scale);
        Handle = pivot;
    }

    public void AlignVertex(Vector3? offset)
    {
        Reset();
        if (offset is not { } delta || delta == Vector3.Zero) return;
        foreach (var p in poses) p.Node.WorldPosition = p.World + delta;
        Handle += delta;
    }

    public void Apply(FlyCamera camera, int height, string tool, int axis, float x, float y, float step)
    {
        if (axis is < -1 or > 2 || !float.IsFinite(x + y + step) || height <= 0) throw new InvalidDataException("无效的变换。");
        Reset();
        float Snap(float v) => step > 0 ? MathF.Round(v / step, MidpointRounding.AwayFromZero) * step : v;
        var direction = Vector3.Transform(axis switch { 1 => Vector3.UnitY, 2 => Vector3.UnitZ, _ => Vector3.UnitX }, basis);
        if (tool == "move")
        {
            float depth = MathF.Max(camera.NearPlane, Vector3.Dot(pivot - camera.Position, camera.Forward));
            float unit = (camera.Orthographic ? camera.OrthoHeight : 2 * depth * MathF.Tan(camera.FieldOfView / 2)) / height;
            var delta = (camera.Right * x + camera.Up * y) * unit;
            if (axis >= 0)
            {
                float distance = Vector3.Dot(pivot, direction);
                float sine = Vector3.Cross(direction,camera.Forward).Length();
                delta = direction * (Snap(distance + x * unit / MathF.Max(.12f, sine)) - distance);
            }
            else if (step > 0)
                delta = AssetPlacement.Snap(pivot + delta, camera.Forward, step) - pivot;
            foreach (var p in poses) p.Node.WorldPosition = p.World + delta;
            Handle += delta;
        }
        else if (tool == "rotate" && axis >= 0)
        {
            float angle = Snap(x * .5f);
            if (angle == 0) return;
            var change = Quaternion.CreateFromAxisAngle(direction, angle * (MathF.PI / 180));
            foreach (var p in poses)
            {
                p.Node.WorldRotation = change * p.Orientation;
                if (center) p.Node.WorldPosition = pivot + Vector3.Transform(p.World - pivot, change);
            }
        }
        else if (tool == "scale")
        {
            float factor = Math.Clamp(1 + Snap((x + y) * .01f), .001f, 1000);
            if (factor == 1) return;
            foreach (var p in poses)
            {
                var gain = axis < 0 ? new Vector3(factor) : Vector3.One;
                if (axis >= 0) gain[axis] = factor;
                p.Node.Scale = p.Scale * gain;
                var arm = p.World - pivot;
                if (center) p.Node.WorldPosition = p.World + (factor - 1) *
                    (axis < 0 ? arm : direction * Vector3.Dot(arm,direction));
            }
        }
    }
}

internal sealed partial class StudioDocument
{
    TransformState? dragBefore;
    public void BeginTransform() => dragBefore = CaptureTransforms([Selected]);

    public void BeginTransform(GameObject[] targets)
    {
        if (targets.Length == 1 && targets[0] == Object)
        {
            BeginTransform();
            return;
        }
        var pending = targets.ToHashSet();
        var ids = new int[pending.Count];
        for (int i = 0, found = 0; i < Scene.Objects.Count && found < ids.Length; i++)
            if (pending.Remove(Scene.Objects[i])) ids[found++] = i;
        if (pending.Count != 0) throw new InvalidOperationException("所选变换已改变。");
        dragBefore = CaptureTransforms(ids);
    }

    public int[] EndTransform(bool changed)
    {
        var before = dragBefore;
        dragBefore = null;
        if (!changed || before == null) return [];
        Commit(before);
        return Array.ConvertAll(before.Values, value => value.Index);
    }
}

static partial class Program
{
    sealed partial class Viewport
    {
        LevelTransform? transforming;
        VertexSnap? vertexSnap;
        Vector3? cachedCenter;
        Vector3 HandleCenter()
        {
            if (transforming != null) return transforming.Handle;
            if (handlesDirty || cachedCenter == null) cachedCenter = LevelSelection.Bounds(doc.Scene, Selection).Center;
            return cachedCenter.Value;
        }

        void FinishTransform(bool cancel)
        {
            if (transforming == null) return;
            if (cancel) transforming.Reset();
            vertexSnap = null;
            bool changed = transforming.Changed;
            transforming = null;
            var ids = doc.EndTransform(changed);
            handlesDirty = dirty = viewDirty = true;
            if (ids.Length == 0) return;
            var updates = ids.Select(id =>
            {
                var o = doc.Scene.Objects[id];
                return new { id, values = new[] { o.Position.X,o.Position.Y,o.Position.Z,
                    o.Rotation.X,o.Rotation.Y,o.Rotation.Z,o.Scale.X,o.Scale.Y,o.Scale.Z } };
            });
            Reply(new {kind="moved", updates, canUndo=doc.CanUndo,canRedo=doc.CanRedo,dirty=doc.Dirty});
        }

        void TransformDrag(JsonElement data)
        {
            if (data.TryGetProperty("end", out var end))
            {
                FinishTransform(end.GetString() == "cancel");
                return;
            }
            if (data.GetProperty("first").GetBoolean())
            {
                FinishTransform(false);
                var targets = Selection.Where(o => !hidden.Contains(o)).ToArray();
                if (targets.Length == 0 || hidden.Contains(doc.Object)) return;
                var drag = new LevelTransform(targets, doc.Object,
                    centerPivot ? HandleCenter() : doc.Object.WorldPosition, centerPivot, localAxes);
                if (data.TryGetProperty("vertex", out var flag) && flag.GetBoolean())
                {
                    if (width <= 0 || height <= 0 || tool != "move") return;
                    var start = new Vector2(data.GetProperty("sx").GetSingle(), data.GetProperty("sy").GetSingle());
                    var snap = new VertexSnap(VisibleScene, targets, camera.View * camera.Projection((float)width/height),
                        width, height, viewportDpi, start);
                    if (!snap.Source.HasValue)
                    {
                        Reply(new {kind="log", message="吸附未开始，请按住 V 从选中网格的可见顶点拖动。"});
                        return;
                    }
                    vertexSnap = snap;
                }
                doc.BeginTransform(targets);
                transforming = drag;
            }
            if (transforming == null) return;
            try
            {
                if (vertexSnap != null)
                {
                    var snapTarget = new Vector2(data.GetProperty("tx").GetSingle(), data.GetProperty("ty").GetSingle());
                    transforming.AlignVertex(vertexSnap.Offset(snapTarget));
                }
                else transforming.Apply(camera, height, tool, data.GetProperty("axis").GetInt32(),
                    data.GetProperty("dx").GetSingle(), data.GetProperty("dy").GetSingle(),
                    data.GetProperty("step").GetSingle());
                handlesDirty = viewDirty = true;
                pivot = null;
            }
            catch { FinishTransform(true); throw; }
        }
    }
}
