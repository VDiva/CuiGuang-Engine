using System.Numerics;

namespace CuiGuang.Core;

public enum RenderMode { ScreenSpaceOverlay, ScreenSpaceCamera, WorldSpace }

public sealed class RectTransformComponent : GameComponent
{
    // Preview resolves driven rectangles without changing saved anchors, undo
    // snapshots or prefab overrides. In play mode scripts see the arranged rect.
    internal struct Rect
    {
        public Vector2 AnchorMin, AnchorMax, AnchoredPosition, SizeDelta;
    }
    internal Rect Authored = new() { AnchorMin = new(.5f), AnchorMax = new(.5f), SizeDelta = new(100) };
    internal UiLayout.Node? Layout;
    internal Rect Resolved => Layout is { Applied:true } node ? node.Placement : Authored;
    Rect Current => Layout is { Playing:true } ? Resolved : Authored;
    void Invalidate() { if (Layout != null) Layout.Applied = false; }
    public Vector2 AnchorMin { get => Current.AnchorMin; set { Authored.AnchorMin = value; Invalidate(); } }
    public Vector2 AnchorMax { get => Current.AnchorMax; set { Authored.AnchorMax = value; Invalidate(); } }
    public Vector2 AnchoredPosition { get => Current.AnchoredPosition; set { Authored.AnchoredPosition = value; Invalidate(); } }
    public Vector2 SizeDelta { get => Current.SizeDelta; set { Authored.SizeDelta = value; Invalidate(); } }
    public Vector2 Pivot { get; set; } = new(.5f);
    public override void ResetRuntimeState() => Layout = null;
}

[RequireComponent(typeof(RectTransformComponent))]
public sealed class CanvasComponent : GameComponent
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public UiWindowMotion? WindowMotion { get; set; }
    public RenderMode RenderMode { get; set; }
    public string? CameraId { get; set; }
    public float PlaneDistance { get; set; } = 100;
    public bool PixelPerfect { get; set; }
    public bool OverrideSorting { get; set; }
    public int SortingOrder { get; set; }
    public int SortingLayerId { get; set; }
    public int TargetDisplay { get; set; }
    public float ScaleFactor { get; set; } = 1;
    public float ReferencePixelsPerUnit { get; set; } = 100;
    public int ScaleMode { get; set; }
    public int ScreenMatchMode { get; set; }
    public Vector2 ReferenceResolution { get; set; } = new(800,600);
    public float MatchWidthOrHeight { get; set; }
    internal Vector2 Viewport;
}

public readonly record struct UiBox(float X,float Y,float Width,float Height,float Scale,bool Visible,int SortingOrder);

public static partial class UiLayout
{
    internal static UiControllerComponent? ScrollView(GameObject? owner)
    {
        if (owner != null)
            foreach (var c in owner.Components)
                if (c is UiControllerComponent { Enabled:true, Kind:UiControllerKind.ScrollView } scroll)
                    return scroll;
        return null;
    }

    public static bool IsScrollView(GameObject owner) => ScrollView(owner) != null;

    public static GameObject? ScrollParent(GameObject owner)
    {
        for (var p = owner.Parent; p?.Get<RectTransformComponent>() != null; p = p.Parent)
            if (IsScrollView(p)) return p;
        return null;
    }

    internal static Vector2 ScrollRange(UiControllerComponent scroll, UiBox box)
    {
        var size = scroll.FittedContent ?? scroll.ContentSize;
        return new(scroll.Horizontal && float.IsFinite(size.X) ? Math.Max(0, size.X - box.Width / box.Scale) : 0,
            scroll.Vertical && float.IsFinite(size.Y) ? Math.Max(0, size.Y - box.Height / box.Scale) : 0);
    }

    internal static Vector2 ClampedOffset(UiControllerComponent scroll, UiBox box) =>
        ClampedOffset(scroll.ScrollOffset, ScrollRange(scroll, box));

    internal static Vector2 ClampedOffset(Vector2 offset, Vector2 range) =>
        new(float.IsFinite(offset.X) ? Math.Clamp(offset.X, 0, range.X) : 0,
            float.IsFinite(offset.Y) ? Math.Clamp(offset.Y, 0, range.Y) : 0);

    internal static Vector2 ContentExtent(GameObject? owner, UiBox box)
    {
        var size = new Vector2(box.Width, box.Height) / box.Scale;
        return ScrollView(owner) is {} scroll ? size + ScrollRange(scroll, box) : size;
    }

    public static int SortingLayer(GameObject obj)
    {
        for (GameObject? p = obj; p != null; p = p.Parent)
            if (p.Get<CanvasComponent>() is { } canvas &&
                (canvas.OverrideSorting || p.Parent?.Get<RectTransformComponent>() == null))
                return canvas.SortingLayerId;
        return 0;
    }

    // Editor hierarchy drops preserve authored UI units between canvases.
    // Inverting a world canvas scale here would enlarge a HUD button 100-fold.
    public static bool KeepWorldOnDrop(GameObject child, GameObject? parent) =>
        child.Get<RectTransformComponent>() == null ||
        (parent?.Get<RectTransformComponent>() == null && child.Parent?.Get<RectTransformComponent>() == null);

    public static bool IsWorldRoot(GameObject owner) =>
        owner.Parent?.Get<RectTransformComponent>() == null &&
        owner.Components.Any(c => c is CanvasComponent { RenderMode: RenderMode.WorldSpace });

    public static void SetRenderMode(GameObject owner, CanvasComponent canvas, RenderMode mode)
    {
        if (!Enum.IsDefined(mode)) throw new InvalidDataException("无效的画布渲染模式。");
        if (canvas.RenderMode == mode) return;
        canvas.RenderMode = mode;
        if (!IsWorldRoot(owner) || owner.Get<RectTransformComponent>() is not {} rect) return;
        // The stretched, screen-driven preset has no authored physical size.
        // Initialize it once. Switching back must preserve an edited world pose.
        if (rect.SizeDelta == Vector2.Zero)
        {
            rect.SizeDelta = Vector2.Max(Vector2.One, canvas.ReferenceResolution);
            if (owner.Scale == Vector3.One)
                owner.Scale = new Vector3(1 / Math.Max(1, canvas.ReferencePixelsPerUnit));
        }
    }

    public static bool CanEditAnchors(GameObject owner) =>
        owner.Get<RectTransformComponent>() != null &&
        !(owner.Parent?.Get<RectTransformComponent>() == null && owner.Components.Any(c => c is CanvasComponent)) &&
        (owner.Components.Any(c => c is UiControllerComponent { Enabled:true, Kind:UiControllerKind.LayoutElement, IgnoreLayout:true }) ||
            owner.Parent?.Components.Any(c => c is UiControllerComponent { Enabled:true } group && IsGroup(group.Kind)) != true);

    /// <summary>Axis values are low, center, high or stretch. Viewport dimensions are physical pixels.</summary>
    public static bool ApplyAnchorPreset(GameObject owner, int horizontal, int vertical,
        float width, float height, bool reset = false)
    {
        if ((uint)horizontal > 3 || (uint)vertical > 3 ||
            !float.IsFinite(width) || !float.IsFinite(height) || width <= 0 || height <= 0)
            throw new InvalidDataException("无效的锚点预设或视口尺寸。");
        if (!CanEditAnchors(owner))
            throw new InvalidOperationException("请选中不受布局组控制的 UI 元素。");
        var rect = owner.Get<RectTransformComponent>()!;
        var parent = owner.Parent == null ? new UiBox(0,0,width,height,1,true,0) : Resolve(owner.Parent,width,height,1).Box;
        if (parent.Scale <= 0 || parent.Width <= 0 || parent.Height <= 0)
            throw new InvalidOperationException("父容器尺寸无效，无法设置锚点。");

        // Work in parent canvas units. AnchoredPosition is measured from the
        // interpolation between the two anchors at the widget's existing pivot.
        var size = ContentExtent(owner.Parent, parent);
        var min = new Vector2(horizontal == 3 ? 0 : horizontal * .5f, vertical == 3 ? 0 : vertical * .5f);
        var max = new Vector2(horizontal == 3 ? 1 : min.X, vertical == 3 ? 1 : min.Y);
        var delta = rect.SizeDelta + size * ((rect.AnchorMax - rect.AnchorMin) - (max - min));
        var position = rect.AnchoredPosition + size * (rect.AnchorMin - min) + rect.Pivot * (delta - rect.SizeDelta);
        if (reset)
        {
            if (horizontal == 3) delta.X = 0;
            if (vertical == 3) delta.Y = 0;
            // Align matching edges and keep the element inside the parent, even with an off-center pivot.
            position = (rect.Pivot - min) * delta;
        }
        if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(delta.X) || !float.IsFinite(delta.Y))
            throw new InvalidDataException("预设产生了无效的矩形坐标。");
        if (rect.AnchorMin == min && rect.AnchorMax == max && rect.SizeDelta == delta && rect.AnchoredPosition == position)
            return false;
        (rect.AnchorMin,rect.AnchorMax,rect.SizeDelta,rect.AnchoredPosition) = (min,max,delta,position);
        return true;
    }

    public static float Opacity(GameObject owner)
    {
        float opacity=1;
        for(GameObject? p=owner;p!=null;p=p.Parent)
            foreach(var c in p.Components)
                if(c is UiControllerComponent {Enabled:true,Kind:UiControllerKind.CanvasGroup} group)
                    opacity*=Math.Clamp(group.Alpha,0,1);
        return opacity;
    }
    public static bool HasCamera(GameObject obj) => World.IsCamera(obj);
    public static bool TryResolve(GameObject owner,float width,float height,out UiBox box)
    {
        box = default;
        if (owner.Get<RectTransformComponent>() == null || width <= 0 || height <= 0) return false;
        box = Resolve(owner,width,height,0).Box;
        if (!float.IsFinite(box.X) || !float.IsFinite(box.Y) || !float.IsFinite(box.Scale) || box.Scale <= 0 ||
            !float.IsFinite(box.Width) || !float.IsFinite(box.Height) || box.Width <= 0 || box.Height <= 0)
            box = box with { Visible = false };
        return true;
    }

    // Keep the unrotated box for layout groups and anchor presets. The two
    // transforms take pivot-relative coordinates to the root canvas space.
    internal readonly record struct Pose(UiBox Box, GameObject? Root, CanvasComponent? Canvas,
        Vector2 Pivot, Matrix4x4 Local, Matrix4x4 Parent);

    internal static Pose Resolve(GameObject? owner,float width,float height,int depth = 0)
    {
        if (depth > 256) return default;
        if (owner?.Get<RectTransformComponent>() is not {} rect)
            return new(new(0,0,width,height,1,true,0),null,null,default,Matrix4x4.Identity,Matrix4x4.Identity);
        CanvasComponent? canvas = null;
        foreach (var c in owner.Components) if (c is CanvasComponent view) { canvas=view; break; }
        if (canvas != null && owner.Parent?.Get<RectTransformComponent>() == null)
        {
            canvas.Viewport = new(width,height);
            var rootSize = canvas.RenderMode == RenderMode.WorldSpace ? rect.SizeDelta : canvas.Viewport;
            return new(new(0,0,rootSize.X,rootSize.Y,CanvasScale(canvas,width,height),canvas.Enabled,canvas.SortingOrder),
                owner,canvas,rect.Pivot,Matrix4x4.Identity,Matrix4x4.Identity);
        }
        var pose = Resolve(owner.Parent,width,height,depth+1);
        var placement = rect.Resolved;
        var parent = pose.Box;
        var size = new Vector2(parent.Width,parent.Height);
        // Only the immediate children translate. Their descendants inherit the
        // transform, so no authored positions change while scrolling.
        var origin = Vector2.Zero;
        if (ScrollView(owner.Parent) is {} scroll && owner.Parent!.Get<RectTransformComponent>() != null)
        {
            var range = ScrollRange(scroll, parent);
            var scrollBy = ClampedOffset(scroll.ScrollOffset, range);
            size += range * parent.Scale;
            parent = parent with { X = parent.X - scrollBy.X * parent.Scale, Y = parent.Y - scrollBy.Y * parent.Scale };
            origin = new(-scrollBy.X + range.X * pose.Pivot.X, scrollBy.Y - range.Y * (1 - pose.Pivot.Y));
        }
        Vector2 lower = placement.AnchorMin * size + (placement.AnchoredPosition - rect.Pivot * placement.SizeDelta) * parent.Scale;
        Vector2 extent = size * (placement.AnchorMax - placement.AnchorMin) + placement.SizeDelta * parent.Scale;
        var box = new UiBox(parent.X + lower.X,parent.Y + size.Y - lower.Y - extent.Y,extent.X,extent.Y,parent.Scale,
            parent.Visible && canvas?.Enabled != false,canvas?.OverrideSorting == true ? canvas.SortingOrder : parent.SortingOrder);
        var offset = origin + placement.AnchoredPosition + size / parent.Scale *
            (placement.AnchorMin + rect.Pivot * (placement.AnchorMax - placement.AnchorMin) - pose.Pivot);
        var local = GameObject.Transform(new(offset,owner.Position.Z),owner.Rotation,owner.Scale);
        return new(box,pose.Root,pose.Canvas,rect.Pivot,local * pose.Local,pose.Local);
    }
    internal static float CanvasScale(CanvasComponent canvas,float w,float h)
    {
        if (canvas.RenderMode == RenderMode.WorldSpace) return 1;
        if (canvas.ScaleMode != 1) return Math.Max(.01f,canvas.ScaleFactor);
        float x = w / Math.Max(1,canvas.ReferenceResolution.X), y = h / Math.Max(1,canvas.ReferenceResolution.Y);
        return canvas.ScreenMatchMode switch
        {
            1 => MathF.Min(x,y), 2 => MathF.Max(x,y),
            _ => x * MathF.Pow(y / x,Math.Clamp(canvas.MatchWidthOrHeight,0,1))
        };
    }
}
