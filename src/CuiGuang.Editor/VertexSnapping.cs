using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CuiGuang.Core;

namespace CuiGuang.Editor;

partial class Studio
{
    readonly record struct SnapPoint(Point Pixel, Vector3 World, float Depth);
    VertexIndex? sourceVertices;
    GameObject[]? indexedSelection;

    // Build a sparse screen-space grid only during V snapping. The nearest
    // vertex in each two-pixel cell wins regardless of mesh submission order.
    sealed class VertexIndex
    {
        readonly Dictionary<(int x, int y), SnapPoint> points = [];
        public readonly Matrix4x4 ViewProjection;
        public readonly double Width, Height;

        public VertexIndex(IEnumerable<GameObject> objects, Matrix4x4 vp, double w, double h, Vector3 displacement = default)
        {
            ViewProjection = vp; Width = w; Height = h;
            foreach (var obj in objects)
            {
                if (!obj.ActiveInHierarchy) continue;
                var world = obj.World;
                world.Translation -= displacement;
                var mvp = world * vp;
                foreach (var mesh in obj.Meshes)
                    foreach (ref readonly var v in mesh.Vertices.AsSpan())
                    {
                        var q = Vector4.Transform(new Vector4(v.Position, 1), mvp);
                        if (!(q.W > 0 && q.Z >= 0 && q.Z <= q.W && MathF.Abs(q.X) <= q.W && MathF.Abs(q.Y) <= q.W)) continue;
                        var pixel = new Point((1 + q.X / q.W) * w * .5, (1 - q.Y / q.W) * h * .5);
                        var cell = ((int)pixel.X / 2, (int)pixel.Y / 2);
                        float depth = q.Z / q.W;
                        if (!points.TryGetValue(cell, out var old) || depth < old.Depth)
                            points[cell] = new SnapPoint(pixel, Vector3.Transform(v.Position, world), depth);
                    }
            }
        }

        public SnapPoint? Nearest(Point at)
        {
            const int radius = 18;
            double min = radius * radius;
            SnapPoint? nearest = null;
            int cx = (int)at.X / 2, cy = (int)at.Y / 2;
            for (int y = cy - radius / 2; y <= cy + radius / 2; y++)
                for (int x = cx - radius / 2; x <= cx + radius / 2; x++)
                {
                    if (!points.TryGetValue((x, y), out var v)) continue;
                    double d = (v.Pixel - at).LengthSquared;
                    if (d >= min) continue;
                    min = d; nearest = v;
                }
            return nearest;
        }
    }

    void MarkVertex(SnapPoint? snap)
    {
        if (snap == null) { vertexMarker.Visibility = Visibility.Collapsed; return; }
        Canvas.SetLeft(vertexMarker, snap.Value.Pixel.X - 5.5);
        Canvas.SetTop(vertexMarker, snap.Value.Pixel.Y - 5.5);
        vertexMarker.Visibility = Visibility.Visible;
    }

    SnapPoint? FindSourceVertex(Point pointer)
    {
        var geometry = SelectedGeometry();
        double w = screen.ActualWidth, h = screen.ActualHeight;
        var vp = EditorProjection();
        if (indexedSelection != geometry || sourceVertices == null || sourceVertices.ViewProjection != vp ||
            sourceVertices.Width != w || sourceVertices.Height != h)
        {
            sourceVertices = new VertexIndex(geometry, vp, w, h);
            indexedSelection = geometry;
        }
        return sourceVertices.Nearest(pointer);
    }

    void VertexHover()
    {
        if (mouseAction == "edit") return;
        if (tool == 2 && mouseAction == "" && screen.IsMouseOver && Keyboard.IsKeyDown(Key.V)
            && !Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && Keyboard.FocusedElement is not TextBox)
        {
            MarkVertex(FindSourceVertex(Mouse.GetPosition(screen)));
        }
        else if (sourceVertices != null)
        {
            sourceVertices = null;
            indexedSelection = null;
            MarkVertex(null);
        }
    }

    Vector3? SnapToVertex(HandleDrag drag)
    {
        if (drag.Targets == null)
        {
            var vp = EditorProjection();
            double w = screen.ActualWidth, h = screen.ActualHeight;
            var excluded = SelectedGeometry().ToHashSet();
            drag.Vertex ??= new VertexIndex(excluded, vp, w, h, drag.Translation).Nearest(drag.Pointer)?.World ?? drag.Pivot;
            drag.Targets = new VertexIndex(scene.Objects.Where(obj => !excluded.Contains(obj)), vp, w, h);
        }
        var at = drag.Targets.Nearest(drag.Pointer + drag.Offset);
        MarkVertex(at);
        return at?.World - drag.Vertex;
    }
}
