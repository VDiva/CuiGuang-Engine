using System.Numerics;

namespace CuiGuang.Core;

public sealed partial class PlaySession
{
    internal UiView? InputView;
}

/// <summary>A rectangle projected into the current view. Clip coordinates keep W
/// so both rasterization and pointer coordinates can use the same perspective.</summary>
public readonly struct UiQuad
{
    public UiBox Box { get; }
    public bool Overlay { get; }
    public float Depth { get; }
    public Vector4 TopLeft { get; }
    public Vector4 TopRight { get; }
    public Vector4 BottomLeft { get; }
    public Vector4 BottomRight { get; }
    public Vector2 Viewport { get; }
    public Matrix4x4 LocalToWorld { get; }
    public Matrix4x4 ParentToWorld { get; }
    public Vector3 WorldCenter { get; }
    public Vector3 WorldSize => Vector3.Abs(Right) + Vector3.Abs(Down);
    internal Vector3 Right { get; }
    internal Vector3 Down { get; }
    public Vector4 Pivot { get; }
    public Vector4 AxisX { get; }
    public Vector4 AxisY { get; }
    public Vector4 AxisZ { get; }

    internal UiQuad(UiLayout.Pose pose, Matrix4x4 root, Matrix4x4 viewProjection, Vector2 viewport,
        bool overlay, bool worldRoot)
    {
        Viewport = viewport;
        Box = pose.Box;
        Overlay = overlay;
        LocalToWorld = pose.Local * root;
        ParentToWorld = worldRoot ? pose.Root!.Parent?.World ?? Matrix4x4.Identity : pose.Parent * root;
        var parent = ParentToWorld * viewProjection;
        AxisX = Vector4.Transform(Vector4.UnitX,parent);
        AxisY = Vector4.Transform(Vector4.UnitY,parent);
        AxisZ = Vector4.Transform(Vector4.UnitZ,parent);
        Pivot = Vector4.Transform(new Vector4(LocalToWorld.Translation,1),viewProjection);
        var rootClip = Vector4.Transform(new Vector4(root.Translation,1),viewProjection);
        Depth = overlay ? 0 : rootClip.Z / Math.Max(.00001f,rootClip.W);
        Right = Vector3.TransformNormal(Vector3.UnitX * (Box.Width / Box.Scale),LocalToWorld);
        Down = Vector3.TransformNormal(-Vector3.UnitY * (Box.Height / Box.Scale),LocalToWorld);
        var start = LocalToWorld.Translation - Right * pose.Pivot.X - Down * (1 - pose.Pivot.Y);
        WorldCenter = start + .5f * (Right + Down);
        TopLeft = Vector4.Transform(new Vector4(start,1),viewProjection);
        TopRight = Vector4.Transform(new Vector4(start + Right,1),viewProjection);
        BottomLeft = Vector4.Transform(new Vector4(start + Down,1),viewProjection);
        BottomRight = Vector4.Transform(new Vector4(start + Right + Down,1),viewProjection);
    }

    public Vector2 Pixel(Vector4 clip) =>
        (new Vector2(clip.X,-clip.Y) / clip.W + Vector2.One) * (.5f * Viewport);
    public Vector2 A => Pixel(TopLeft);
    public Vector2 B => Pixel(TopRight);
    public Vector2 C => Pixel(BottomRight);
    public Vector2 D => Pixel(BottomLeft);

    static int Outside(Vector4 p) => (p.X < -p.W ? 1 : 0) | (p.X > p.W ? 2 : 0)
        | (p.Y < -p.W ? 4 : 0) | (p.Y > p.W ? 8 : 0) | (p.Z < 0 ? 16 : 0) | (p.Z > p.W ? 32 : 0);
    public bool Visible => (Outside(TopLeft) & Outside(TopRight) & Outside(BottomLeft) & Outside(BottomRight)) == 0;

    // Clip before perspective division so a corner behind the eye cannot flip
    // an editor outline across the viewport.
    public bool TryGetEdge(int index, out Vector2 from, out Vector2 to)
    {
        var (a,b) = index switch
        {
            0 => (TopLeft,TopRight), 1 => (TopRight,BottomRight),
            2 => (BottomRight,BottomLeft), 3 => (BottomLeft,TopLeft),
            _ => throw new ArgumentOutOfRangeException(nameof(index))
        };
        from = to = default;
        static bool Clip(ref Vector4 a, ref Vector4 b, float start, float end)
        {
            if (start < 0 && end < 0) return false;
            if (start < 0) a = Vector4.Lerp(a,b,start/(start-end));
            else if (end < 0) b = Vector4.Lerp(b,a,end/(end-start));
            return true;
        }
        if (!Clip(ref a,ref b,a.Z,b.Z) || !Clip(ref a,ref b,a.W-a.Z,b.W-b.Z) ||
            !Clip(ref a,ref b,a.W+a.X,b.W+b.X) || !Clip(ref a,ref b,a.W-a.X,b.W-b.X) ||
            !Clip(ref a,ref b,a.W+a.Y,b.W+b.Y) || !Clip(ref a,ref b,a.W-a.Y,b.W-b.Y) ||
            a.W <= 0 || b.W <= 0) return false;
        from = Pixel(a);
        to = Pixel(b);
        return true;
    }

    // Solve (origin + s*x + t*y).xy == ndc * (origin + s*x + t*y).w.
    // Unlike inverse interpolation in the bounding box this works on oblique planes.
    bool Intersect(Vector2 pixel, Vector4 origin, Vector4 x, Vector4 y, out Vector2 point)
    {
        var ndc = (pixel * 2 / Viewport - Vector2.One) * new Vector2(1,-1);
        Vector2 Project(Vector4 p) => new Vector2(p.X,p.Y) - ndc * p.W;
        static float Cross(Vector2 a,Vector2 b) => a.X*b.Y - a.Y*b.X;
        var a = Project(x);
        var b = Project(y);
        var offset = -Project(origin);
        point = new Vector2(Cross(offset,b),Cross(a,offset)) / Cross(a,b);
        if (!float.IsFinite(point.X) || !float.IsFinite(point.Y)) return false;
        var hit = origin + x * point.X + y * point.Y;
        return hit.W > 0 && hit.Z >= 0 && hit.Z <= hit.W;
    }

    public bool TryHit(Vector2 pixel, out Vector2 uv)
    {
        if (!Intersect(pixel,TopLeft,TopRight-TopLeft,BottomLeft-TopLeft,out uv)) return false;
        // Preserve the half-open pixel edges of the original screen HUD.
        static float Edge(float x) => MathF.Abs(x) < 1e-6f ? 0 : MathF.Abs(x-1) < 1e-6f ? 1 : x;
        uv = new(Edge(uv.X),Edge(uv.Y));
        return uv.X is >= 0 and < 1 && uv.Y is >= 0 and < 1;
    }

    public bool TryDrag(Vector2 fromPixel, Vector2 toPixel, out Vector2 anchoredDelta)
    {
        anchoredDelta = default;
        if (!Intersect(fromPixel,Pivot,AxisX,AxisY,out var start) ||
            !Intersect(toPixel,Pivot,AxisX,AxisY,out var end)) return false;
        anchoredDelta = end - start;
        return true;
    }

    // Unlike dragging a widget in its parent, a scroll gesture is measured
    // along the viewport's own axes, including its scale and rotation.
    internal bool TryScroll(Vector2 fromPixel, Vector2 toPixel, out Vector2 delta)
    {
        delta = default;
        var x = TopRight - TopLeft;
        var y = BottomLeft - TopLeft;
        if (!Intersect(fromPixel, TopLeft, x, y, out var from) ||
            !Intersect(toPixel, TopLeft, x, y, out var to)) return false;
        delta = (from - to) * new Vector2(Box.Width, Box.Height) / Box.Scale;
        return true;
    }
}

/// <summary>Projects UI for either an editing camera or the game. In Scene,
/// screen canvases have a physical plane and never follow the editing camera.</summary>
public readonly struct UiView
{
    readonly Scene scene;
    internal Scene Scene => scene;
    readonly Vector2 viewport, layout;
    internal Vector2 LayoutSize => layout;
    readonly Matrix4x4 viewProjection;
    public Matrix4x4 ViewProjection => viewProjection;
    readonly bool sceneView;

    public UiView(Scene scene, float width, float height, Matrix4x4 view, Matrix4x4 projection,
        bool sceneView, float layoutWidth = 0, float layoutHeight = 0)
    {
        this.scene = scene;
        viewport = new(width,height);
        layout = layoutWidth > 0 && layoutHeight > 0 ? new(layoutWidth,layoutHeight) : viewport;
        viewProjection = view * projection;
        this.sceneView = sceneView;
        UiLayout.Ensure(scene, layout.X, layout.Y);
        if (!sceneView && PlaySession.Current is {} game && game.Scene == scene && width > 0 && height > 0)
        {
            // Use the final viewport after layout, including late edits and
            // resizes while paused. A removed viewport unregisters its list.
            if (game.VirtualLists is {} lists)
                for (int i = lists.Count - 1; i >= 0; i--) lists[i].Refresh(layout);
            game.InputView = this;
        }
    }

    // Never match a live lens onto this read-only fallback. A headless or
    // overlay-only scene uses the same default view at every resolution.
    static readonly FlyCamera defaultLens = new();
    public static UiView Game(Scene scene, float width, float height)
    {
        var camera = defaultLens;
        if (World.FindMainCamera(scene) is {} main)
        {
            camera = new FlyCamera();
            camera.Match(main,(int)MathF.Round(width),(int)MathF.Round(height));
        }
        return new(scene,width,height,camera.View,camera.Projection(width / Math.Max(1,height)),false);
    }

    static GameObject? Camera(Scene? scene, UiLayout.Pose pose)
    {
        if (scene == null || pose.Canvas is not { RenderMode: RenderMode.ScreenSpaceCamera } canvas)
            return null;
        // Avoid a captured predicate per projected quad, including overlays.
        GameObject? camera = null;
        if (canvas.CameraId is { Length: > 0 } id)
        {
            foreach (var candidate in scene.Objects)
                if (candidate.ScriptId == id && UiLayout.HasCamera(candidate)) { camera = candidate; break; }
        }
        else camera = World.FindMainCamera(scene);
        // A camera parented under its own driven canvas would depend on its own projection.
        for (var p = camera; p != null; p = p.Parent)
            if (p == pose.Root) return null;
        return camera;
    }

    static Matrix4x4 RootTransform(Scene? scene, UiLayout.Pose pose, Vector2 layout, out bool screen)
    {
        screen = false;
        if (pose.Canvas?.RenderMode == RenderMode.WorldSpace) return pose.Root!.World;
        var pivot = pose.Root?.Get<RectTransformComponent>()?.Pivot ?? Vector2.Zero;
        var scale = pose.Box.Scale;
        if (Camera(scene,pose) is {} source)
        {
            var camera = new FlyCamera();
            camera.Match(source,(int)MathF.Round(layout.X),(int)MathF.Round(layout.Y));
            var distance = pose.Canvas!.PlaneDistance;
            float units = (camera.Orthographic ? camera.OrthoHeight : 2 * distance * MathF.Tan(camera.FieldOfView / 2)) / layout.Y;
            var center = camera.Position + camera.Forward * distance;
            var offset = (pivot - new Vector2(.5f)) * layout * units;
            var origin = center + camera.Right * offset.X + camera.Up * offset.Y;
            return Matrix4x4.CreateScale(scale * units) * Matrix4x4.CreateWorld(origin,camera.Forward,camera.Up);
        }
        screen = true;
        return Matrix4x4.CreateScale(scale) * Matrix4x4.CreateTranslation(new Vector3(pivot * layout,0));
    }

    internal static Matrix4x4 ScriptTransform(GameObject owner)
    {
        var root = owner;
        while (root.Parent?.Get<RectTransformComponent>() != null) root = root.Parent;
        var canvas = root.Components.OfType<CanvasComponent>().FirstOrDefault();
        if (canvas == null)
        {
            // A detached RectTransform has no screen-sized parent. Its pivot
            // position is the authored anchor offset.
            var detached = UiLayout.Resolve(owner,0,0);
            return detached.Local * (root.Parent?.World ?? Matrix4x4.Identity);
        }
        var size = canvas.Viewport == default ? canvas.ReferenceResolution : canvas.Viewport;
        var pose = UiLayout.Resolve(owner,size.X,size.Y);
        return pose.Local * RootTransform(PlaySession.Current?.Scene,pose,size,out _);
    }

    // One cursor per HUD pass. Siblings share their parent's clip bounds.
    // TryProject itself must still return geometry for offscreen editor handles.
    internal struct HudProjector(UiView view)
    {
        GameObject? previous;
        bool clip;
        float top, bottom;
        public int Culled { get; private set; }

        public bool TryVisible(GameObject owner, RectTransformComponent rect, out UiQuad quad)
        {
            var parent = owner.Parent;
            if (previous != parent)
            {
                previous = parent;
                clip = false;
                if (!view.sceneView && parent != null && UiLayout.ScrollView(parent) is {} scroll &&
                    parent.Get<RectTransformComponent>() != null)
                {
                    var pose = UiLayout.Resolve(parent, view.layout.X, view.layout.Y);
                    if (pose.Canvas?.RenderMode == RenderMode.ScreenSpaceOverlay && pose.Box.Scale > 0 &&
                        pose.Box.Height > 0 && pose.Local.M31 == 0 && pose.Local.M32 == 0)
                    {
                        // Layout groups drive each row from the top of the content.
                        // Retain rows touching an edge despite floating-point roundoff.
                        float offset = UiLayout.ClampedOffset(scroll, pose.Box).Y;
                        float margin = 1 + UiLayout.ScrollRange(scroll, pose.Box).Y * 0.000001f;
                        top = offset - margin;
                        bottom = offset + pose.Box.Height / pose.Box.Scale + margin;
                        clip = true;
                    }
                }
            }
            if (clip)
            {
                var p = rect.Resolved;
                if (p.AnchorMin.Y == 1 && p.AnchorMax.Y == 1 && p.SizeDelta.Y > 0 &&
                    owner.Rotation == Vector3.Zero && owner.Scale == Vector3.One)
                {
                    float y = -p.AnchoredPosition.Y - p.SizeDelta.Y * (1 - rect.Pivot.Y);
                    if (y > bottom || y + p.SizeDelta.Y < top)
                    {
                        Culled++;
                        quad = default;
                        return false;
                    }
                }
            }
            return view.TryProject(owner, out quad) && quad.Visible;
        }
    }

    public bool TryProject(GameObject owner, out UiQuad quad)
    {
        quad = default;
        if (owner.Get<RectTransformComponent>() == null || !owner.ActiveInHierarchy ||
            viewport.X <= 0 || viewport.Y <= 0) return false;
        var pose = UiLayout.Resolve(owner,layout.X,layout.Y);
        if (!pose.Box.Visible || !(pose.Box.Width > 0 && pose.Box.Height > 0 && pose.Box.Scale > 0)) return false;
        var root = RootTransform(scene,pose,layout,out bool screen);
        bool overlay = screen && !sceneView;
        var projection = viewProjection;
        if (overlay)
        {
            // Overlay preserves XY rotation/scale but is independent of the depth buffer.
            projection = Matrix4x4.CreateScale(2/layout.X,2/layout.Y,0) * Matrix4x4.CreateTranslation(-1,-1,.5f);
        }
        quad = new(pose,root,projection,viewport,overlay,pose.Root == owner &&
            pose.Canvas?.RenderMode == RenderMode.WorldSpace);
        return float.IsFinite(quad.WorldCenter.LengthSquared()) && float.IsFinite(quad.WorldSize.LengthSquared()) &&
            float.IsFinite(quad.Depth) && Vector3.Cross(quad.Right,quad.Down).LengthSquared() > 0;
    }

    public bool InsideScrollViews(GameObject owner, Vector2 pixel)
    {
        for (var p = UiLayout.ScrollParent(owner); p != null; p = UiLayout.ScrollParent(p))
            if (!TryProject(p, out var frame) || !frame.TryHit(pixel, out _))
                return false;
        return true;
    }

    public bool Occluded(UiQuad quad, Vector2 uv)
    {
        if (quad.Overlay || !Matrix4x4.Invert(viewProjection,out var inverse)) return false;
        var hit = quad.WorldCenter + quad.Right * (uv.X-.5f) + quad.Down * (uv.Y-.5f);
        var clip = Vector4.Transform(new Vector4(hit,1),viewProjection);
        clip.Z = 0;
        var near = Vector4.Transform(clip,inverse);
        var origin = new Vector3(near.X,near.Y,near.Z) / near.W;
        var ray = hit - origin;
        return World.TryPick(scene,origin,ray,out _,far:ray.Length() - .0001f);
    }

    public void Frame(FlyCamera camera, UiQuad quad)
    {
        var direction = Vector3.Normalize(Vector3.Cross(quad.Right,quad.Down));
        camera.Look(MathF.Atan2(direction.X,-direction.Z),MathF.Asin(Math.Clamp(direction.Y,-1,1)));
        float Span(Vector3 axis) => MathF.Abs(Vector3.Dot(axis,quad.Right)) + MathF.Abs(Vector3.Dot(axis,quad.Down));
        var height = MathF.Max(Span(camera.Up),Span(camera.Right) * viewport.Y / viewport.X);
        camera.OrthoHeight = MathF.Max(.015f,height * 1.2f);
        var distance = MathF.Max(.1f,camera.OrthoHeight / (2*MathF.Tan(camera.FieldOfView/2)));
        camera.FarPlane = MathF.Max(350,distance*4);
        camera.Position = quad.WorldCenter - camera.Forward * distance;
    }
}
