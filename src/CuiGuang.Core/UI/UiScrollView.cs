using System.Numerics;

namespace CuiGuang.Core;

public static partial class UiInput
{
    sealed class ScrollGesture(GameObject viewport, Vector2 start)
    {
        public readonly GameObject Viewport = viewport;
        public Vector2 Last = start;
        public bool Dragging;
        public GameObject? ClickOwner;
        public HudComponent? Click;
        public Vector2 UV;
        public Func<bool>? BeforeActivate;
    }

    // Hosts normally activate controls on press. Inside a viewport wait for
    // release, so a gesture starting over a button can become a drag.
    public static bool DeferScrollClick(PlaySession game, GameObject owner, HudComponent spec,
        Vector2 uv, Func<bool>? beforeActivate = null)
    {
        if (UiLayout.ScrollParent(owner) is not {} viewport) return false;
        if (Live(game, owner, spec) && Allows(owner) && spec.Widget?.RaycastTarget != false)
            focus.GetOrCreateValue(game).Scroll = new(viewport, Input.MousePosition)
            {
                ClickOwner = owner, Click = spec, UV = uv, BeforeActivate = beforeActivate
            };
        return true;
    }

    static GameObject? ScrollTarget(UiView view, Vector2 pixel)
    {
        GameObject? best = null;
        (bool, int, int, int, float) order = default;
        foreach (var node in view.Scene.Objects)
        {
            if (!UiLayout.IsScrollView(node) || !Allows(node) ||
                !view.TryProject(node, out var quad) || !quad.TryHit(pixel, out var uv) ||
                !view.InsideScrollViews(node, pixel) || view.Occluded(quad, uv)) continue;
            // Match HUD painting order, with the last sibling on top.
            var key = (quad.Overlay, UiManager.GetLayer(node), UiLayout.SortingLayer(node),
                quad.Box.SortingOrder, -quad.Depth);
            if (best != null && key.CompareTo(order) < 0) continue;
            best = node;
            order = key;
        }
        return best;
    }

    static bool MoveScroll(UiControllerComponent scroll, UiBox box, Vector2 delta)
    {
        var range = UiLayout.ScrollRange(scroll, box);
        var previous = UiLayout.ClampedOffset(scroll.ScrollOffset, range);
        var next = UiLayout.ClampedOffset(previous + delta, range);
        if (next == previous) return false;
        scroll.ScrollOffset = next;
        return true;
    }

    static void Wheel(UiView view, Vector2 pixel, Vector2 wheel)
    {
        // Pass the wheel to the enclosing viewport at the end of a nested list.
        for (var node = ScrollTarget(view, pixel); node != null; node = UiLayout.ScrollParent(node))
        {
            if (UiLayout.ScrollView(node) is not {} scroll || !view.TryProject(node, out var quad) ||
                !(scroll.ScrollSensitivity > 0) || !float.IsFinite(scroll.ScrollSensitivity)) continue;
            var range = UiLayout.ScrollRange(scroll, quad.Box);
            Vector2 delta = new(wheel.X, -wheel.Y);
            if (range.X > 0 && (range.Y == 0 || Input.GetKey("LeftShift") || Input.GetKey("RightShift")))
                delta = new(delta.X + delta.Y, 0);
            if (MoveScroll(scroll, quad.Box, delta * scroll.ScrollSensitivity)) return;
        }
    }

    static int DragThreshold(PlaySession game)
    {
        foreach (var node in game.Scene.Objects)
            foreach (var c in node.Components)
                if (c is UiControllerComponent { Enabled:true, Kind:UiControllerKind.EventSystem } events && node.ActiveInHierarchy)
                    return Math.Max(0, events.DragThreshold);
        return 10;
    }

    internal static void ScrollViews(PlaySession game)
    {
        focus.TryGetValue(game, out var state);
        var gesture = state?.Scroll;
        Vector2 pixel = Input.MousePosition, wheel = Input.MouseScrollDelta;
        if (gesture == null && !Input.GetMouseButtonDown(0) && wheel == default) return;
        var view = game.InputView ?? UiView.Game(game.Scene, 800, 600);
        if (wheel != default && float.IsFinite(wheel.LengthSquared()))
            Wheel(view, pixel, wheel);
        if (gesture == null)
        {
            if (!Input.GetMouseButtonDown(0) || ScrollTarget(view, pixel) is not {} target) return;
            state = focus.GetOrCreateValue(game);
            state.Scroll = new(target, pixel);
            return;
        }

        var node = gesture.Viewport;
        if (!view.Scene.Objects.Contains(node) || UiLayout.ScrollView(node) is not {} scroll ||
            !Allows(node) || !view.TryProject(node, out var quad))
        {
            state!.Scroll = null;
            return;
        }
        if (!gesture.Dragging && pixel != gesture.Last)
            gesture.Dragging = Vector2.Distance(gesture.Last, pixel) >= DragThreshold(game);
        if (gesture.Dragging && quad.TryScroll(gesture.Last, pixel, out var delta))
        {
            MoveScroll(scroll, quad.Box, delta);
            gesture.Last = pixel;
        }
        if (Input.GetMouseButton(0)) return;
        state!.Scroll = null;
        if (!gesture.Dragging && gesture.ClickOwner is {} owner && gesture.Click is {} spec &&
            Live(game, owner, spec) && Allows(owner) && UiLayout.ScrollParent(owner) == node &&
            view.TryProject(owner, out var hit) && hit.TryHit(pixel, out var uv) &&
            view.InsideScrollViews(owner, pixel) && !view.Occluded(hit, uv) &&
            gesture.BeforeActivate?.Invoke() != false)
            Activate(game, owner, spec, gesture.UV.X, gesture.UV.Y);
    }
}
