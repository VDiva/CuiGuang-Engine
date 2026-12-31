using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

partial class Studio
{
    readonly GameSurface sceneUI = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    readonly GameSurface gameUI = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    readonly Border rectOutline = new()
    {
        BorderThickness = new(1), BorderBrush = B(Accent), IsHitTestVisible = false, Visibility = Visibility.Collapsed
    };
    bool sceneUIDirty = true, gameUIDirty = true;
    bool EditingCanvas => !playing && preview == null && selected.Get<RectTransformComponent>() != null;
    sealed record CanvasDrag(RectTransformComponent Rect, Vector2 Start, float Scale);
    CanvasDrag? canvasDrag;

    void DrawCanvasPreview(bool showScene, bool showGame)
    {
        void Draw(GameSurface layer, bool visible, ref bool dirty)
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
            layer.DrawPreview(scene, dirty);
            dirty = false;
        }
        Draw(sceneUI, showScene && EditingCanvas, ref sceneUIDirty);
        Draw(gameUI, showGame && !playing, ref gameUIDirty);
        if (sceneUI.Visibility != Visibility.Visible || !selected.ActiveInHierarchy ||
            !UiLayout.TryResolve(selected, (float)screen.ActualWidth, (float)screen.ActualHeight, out var box) || !box.Visible)
        {
            rectOutline.Visibility = Visibility.Collapsed;
            return;
        }
        Canvas.SetLeft(rectOutline, box.X);
        Canvas.SetTop(rectOutline, box.Y);
        rectOutline.Width = box.Width;
        rectOutline.Height = box.Height;
        rectOutline.Visibility = Visibility.Visible;
    }

    GameObject? PickCanvas(Point point) => EditingCanvas && sceneUI.IsVisible && !sceneUIDirty
        ? sceneUI.PickPreview(point) : null;

    bool BeginCanvasDrag(Point point)
    {
        if (PickCanvas(point) is not { } item || !UiLayout.CanEditAnchors(item) || item.Get<RectTransformComponent>() is not { } rect ||
            !UiLayout.TryResolve(item, (float)screen.ActualWidth, (float)screen.ActualHeight, out var box) || !box.Visible)
            return false;
        if (item != selected || SelectedObjects.Count > 1) Select(item);
        canvasDrag = new(rect, rect.AnchoredPosition, box.Scale);
        mouseAction = "canvas";
        return true;
    }

    void DragCanvas(Point point)
    {
        if (canvasDrag is not { } drag || !moved && !ExceedsDragThreshold(point)) return;
        moved = true;
        var offset = point - pressPoint;
        drag.Rect.AnchoredPosition = drag.Start + new Vector2((float)offset.X, -(float)offset.Y) / drag.Scale;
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
