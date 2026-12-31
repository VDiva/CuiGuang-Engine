using System.Numerics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

partial class Studio
{
    readonly Border marquee = new()
    {
        BorderThickness = new Thickness(1), Visibility = Visibility.Collapsed, IsHitTestVisible = false
    };
    readonly Border vertexMarker = new()
    {
        BorderThickness = new Thickness(2), BorderBrush = B("#FFE18B"), Background = B("#53221812"),
        Width = 11, Height = 11, Visibility = Visibility.Collapsed, IsHitTestVisible = false
    };
    Point pressPoint;
    ModifierKeys pressKeys;
    int pressCount;

    // Project a ray parallel to the viewing direction in orthographic mode.
    Vector3 RayOriginAt(Point p) => camera.RayOrigin((float)(p.X / screen.ActualWidth),
        (float)(p.Y / screen.ActualHeight), (float)(screen.ActualWidth / screen.ActualHeight));
    Matrix4x4 EditorProjection() => camera.View * camera.Projection((float)(screen.ActualWidth / screen.ActualHeight));

    static bool Project(Vector3 value, Matrix4x4 vp, double width, double height, out Point point)
    {
        var clip = Vector4.Transform(new Vector4(value, 1), vp);
        point = default;
        if (!(clip.W > 0 && clip.Z >= 0 && clip.Z <= clip.W)) return false;
        point = new Point((1 + clip.X / clip.W) * width * .5, (1 - clip.Y / clip.W) * height * .5);
        return double.IsFinite(point.X + point.Y);
    }

    // Mesh data stays immutable after upload. Transform cached local bounds
    // instead of walking all vertices whenever the selected pivot moves.
    sealed class MeshBounds
    {
        public readonly Vector3 Center, Extents;
        public MeshBounds(Mesh mesh)
        {
            Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
            foreach (ref readonly var v in mesh.Vertices.AsSpan())
            {
                lo = Vector3.Min(lo, v.Position);
                hi = Vector3.Max(hi, v.Position);
            }
            Center = (lo + hi) * .5f; Extents = (hi - lo) * .5f;
        }
    }
    static readonly ConditionalWeakTable<Mesh, MeshBounds> localBounds = new();

    static void IncludeBounds(GameObject obj, ref Vector3 lo, ref Vector3 hi)
    {
        var world = obj.World;
        foreach (var mesh in obj.Meshes)
        {
            if (mesh.Vertices.Length == 0) continue;
            var bounds = localBounds.GetValue(mesh, static m => new MeshBounds(m));
            var c = Vector3.Transform(bounds.Center, world);
            var e = Vector3.Abs(new Vector3(world.M11, world.M12, world.M13)) * bounds.Extents.X
                  + Vector3.Abs(new Vector3(world.M21, world.M22, world.M23)) * bounds.Extents.Y
                  + Vector3.Abs(new Vector3(world.M31, world.M32, world.M33)) * bounds.Extents.Z;
            lo = Vector3.Min(lo, c - e); hi = Vector3.Max(hi, c + e);
        }
    }

    (Vector3 Center, float Radius) SelectionBounds()
    {
        Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
        var view = SceneUiView();
        foreach (var obj in SelectedGeometry())
        {
            if (selection.Contains(obj) && view.TryProject(obj, out var quad))
            {
                lo = Vector3.Min(lo, quad.WorldCenter - quad.WorldSize * .5f);
                hi = Vector3.Max(hi, quad.WorldCenter + quad.WorldSize * .5f);
            }
            else if (obj.Meshes.Count > 0) IncludeBounds(obj, ref lo, ref hi);
            else if (SelectedObjects.Count > 1 && selection.Contains(obj))
            {
                var position = obj.WorldPosition;
                lo = Vector3.Min(lo, position); hi = Vector3.Max(hi, position);
            }
        }
        return lo.X <= hi.X ? ((lo + hi) * .5f, MathF.Max(.1f, Vector3.Distance(lo, hi) * .5f))
                            : (selected.WorldPosition, 1);
    }

    void MarqueePreview(Point point)
    {
        var rect = new Rect(pressPoint, point);
        if (!moved && rect.Width < 4 && rect.Height < 4) return;
        moved = true;
        bool crossing = point.X < pressPoint.X;
        marquee.BorderBrush = B(crossing ? "#90DCC3" : "#83BFFF");
        marquee.Background = B(crossing ? "#298DDFC1" : "#2A669EE0");
        Canvas.SetLeft(marquee, rect.Left);
        Canvas.SetTop(marquee, rect.Top);
        marquee.Width = rect.Width;
        marquee.Height = rect.Height;
        marquee.Visibility = Visibility.Visible;
    }

    GameObject? PickSceneObject(Point point)
    {
        if (PickCanvas(point) is { } item) return item;
        var ray = RayAt(point);
        float depth = Vector3.Dot(camera.Forward, ray);
        return World.TryPick(scene, RayOriginAt(point), ray, out var hit, .045f / depth, camera.FarPlane / depth)
            ? hit.Object : null;
    }

    void CompleteMarquee(Point point)
    {
        marquee.Visibility = Visibility.Collapsed;
        if (!moved)
        {
            if (PickSceneObject(point) is { } obj)
            {
                ChooseObject(obj, pressKeys);
                if (pressCount == 2) FocusObject();
            }
            else if (pressKeys == ModifierKeys.None && SelectedObjects.Count > 1) Select(selected);
            return;
        }
        var hits = ObjectsInBox(new Rect(pressPoint, point), point.X < pressPoint.X);
        if (hits.Count == 0) return;
        if (pressKeys.HasFlag(ModifierKeys.Control))
        {
            var changed = new HashSet<GameObject>(SelectedObjects);
            changed.SymmetricExceptWith(hits);
            SelectSet(changed, hits[^1]);
        }
        else if (pressKeys.HasFlag(ModifierKeys.Shift)) SelectSet(SelectedObjects.Concat(hits), hits[^1]);
        else SelectSet(hits);
    }

    // Drag left-to-right for centres. Right-to-left tests intersecting triangles,
    // including large faces whose vertices all lie outside the selection rectangle.
    List<GameObject> ObjectsInBox(Rect rect, bool crossing)
    {
        List<GameObject> result = [];
        double w = screen.ActualWidth, h = screen.ActualHeight;
        if (w < 1 || h < 1) return result;
        var vp = EditorProjection();
        var limits = new Vector4((float)(2 * rect.Left / w - 1), (float)(2 * rect.Right / w - 1),
            (float)(1 - 2 * rect.Bottom / h), (float)(1 - 2 * rect.Top / h));
        foreach (var obj in scene.Objects)
        {
            if (!obj.ActiveInHierarchy || obj.Meshes.Count == 0) continue;
            Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
            IncludeBounds(obj, ref lo, ref hi);
            if (!crossing && Project((lo + hi) * .5f, vp, w, h, out var at) && rect.Contains(at))
            {
                result.Add(obj);
                continue;
            }
            if (!crossing) continue;
            var transform = obj.World * vp;
            foreach (var mesh in obj.Meshes)
                if (MarqueeSelection.Intersects(mesh, transform, limits)) { result.Add(obj); break; }
        }
        return result;
    }

}
