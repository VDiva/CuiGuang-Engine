using System.Numerics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

partial class Studio
{
    readonly GameSurface sceneUI = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    readonly GameSurface gameUI = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    readonly CanvasOutlines rectOutline = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed };

    sealed class CanvasOutlines : FrameworkElement
    {
        readonly Pen normal = new(B("#90A6BD"), 1), highlight = new(B(Accent), 2);
        readonly List<GameObject> roots = [];
        readonly List<(UiQuad Quad, Pen Pen)> outlines = [];

        public void Draw(Scene scene, GameObject selected, UiView view, bool rebuild)
        {
            if (rebuild)
            {
                roots.Clear();
                foreach (var obj in scene.Objects)
                    if (obj.Get<CanvasComponent>() != null && obj.Parent?.Get<RectTransformComponent>() == null)
                        roots.Add(obj);
            }
            outlines.Clear();
            foreach (var obj in roots)
                if (obj != selected && view.TryProject(obj, out var canvas) && canvas.Visible)
                    outlines.Add((canvas, normal));
            if (view.TryProject(selected, out var quad) && quad.Visible) outlines.Add((quad, highlight));
            Visibility = outlines.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            foreach (var (quad, pen) in outlines)
                for (int i = 0; i < 4; i++)
                    if (quad.TryGetEdge(i, out var left, out var right))
                        dc.DrawLine(pen, new(left.X, left.Y), new(right.X, right.Y));
        }
    }
    bool sceneUIDirty = true, gameUIDirty = true;
    bool EditingCanvas => selected.Get<RectTransformComponent>() != null && !UiLayout.IsWorldRoot(selected);
    sealed record CanvasDrag(RectTransformComponent Rect, Vector2 Start, UiQuad Quad);
    CanvasDrag? canvasDrag;

    Vector2 CanvasSize()
    {
        var surface = gameScreen.IsVisible && gameScreen.ActualWidth > 1 && gameScreen.ActualHeight > 1 ? gameScreen : screen;
        return new((float)Math.Max(1, surface.ActualWidth), (float)Math.Max(1, surface.ActualHeight));
    }

    UiView SceneUiView()
    {
        var layout = CanvasSize();
        float w = (float)Math.Max(screen.ActualWidth, 1), h = (float)Math.Max(screen.ActualHeight, 1);
        return new(scene, w, h, camera.View, camera.Projection(w / h), true, layout.X, layout.Y);
    }

    void FrameNewCanvas(GameObject item)
    {
        if (item.Get<RectTransformComponent>() == null) return;
        var view = SceneUiView();
        if (!view.TryProject(item, out var quad)) return;
        var root = item;
        while (root.Parent?.Get<RectTransformComponent>() != null) root = root.Parent;
        if (root.Get<CanvasComponent>() == null || !view.TryProject(root, out var plane)) return;
        // A stretched screen canvas can intersect the origin even when its centre
        // and the newly created controls are far outside the current view.
        if (!quad.Visible || !plane.Visible || !plane.TryHit(plane.Viewport * .5f, out _)
            || Vector2.Distance(plane.A, plane.B) > plane.Viewport.X * 3)
            view.Frame(camera, plane);
    }

    void DrawCanvasPreview(bool showScene, bool showGame)
    {
        void Draw(GameSurface layer, bool visible, ref bool dirty, UiView? view = null)
        {
            if (!visible)
            {
                if (layer.Visibility == Visibility.Visible)
                {
                    layer.Visibility = Visibility.Collapsed;
                    layer.Dispose();
                    dirty = true;
                }
                return;
            }
            layer.Visibility = Visibility.Visible;
            layer.DrawPreview(scene, dirty, view);
            dirty = false;
        }
        var sceneView = SceneUiView();
        bool rebuild = sceneUIDirty;
        Draw(sceneUI, showScene && preview == null, ref sceneUIDirty, sceneView);
        Draw(gameUI, showGame && !playing, ref gameUIDirty);
        if (sceneUI.Visibility == Visibility.Visible) rectOutline.Draw(scene, selected, sceneView, rebuild);
        else rectOutline.Visibility = Visibility.Collapsed;
    }

    GameObject? PickCanvas(Point point) => !playing && preview == null && sceneUI.IsVisible && !sceneUIDirty
        ? sceneUI.PickPreview(point) : null;

    bool BeginCanvasDrag(Point point)
    {
        if (tool != 2 || pressKeys != ModifierKeys.None || pressCount > 1 ||
            PickCanvas(point) is not { } item || !UiLayout.CanEditAnchors(item) || item.Get<RectTransformComponent>() is not { } rect ||
            !SceneUiView().TryProject(item, out var quad) || !quad.Visible)
            return false;
        if (item != selected || SelectedObjects.Count > 1) Select(item);
        canvasDrag = new(rect, rect.AnchoredPosition, quad);
        mouseAction = "canvas";
        return true;
    }

    void DragCanvas(Point point)
    {
        if (canvasDrag is not { } drag || !moved && !ExceedsDragThreshold(point)) return;
        if (!drag.Quad.TryDrag(new((float)pressPoint.X, (float)pressPoint.Y), new((float)point.X, (float)point.Y), out var offset)) return;
        moved = true;
        drag.Rect.AnchoredPosition = drag.Start + offset;
        numbersDirty = true;
    }

    void EndCanvasDrag(bool commit)
    {
        if (canvasDrag is not { } drag) return;
        canvasDrag = null;
        var final = drag.Rect.AnchoredPosition;
        if (final == drag.Start) return;
        drag.Rect.AnchoredPosition = drag.Start;
        if (!commit) return;
        Remember();
        drag.Rect.AnchoredPosition = final;
        RebuildInspector();
    }
}
