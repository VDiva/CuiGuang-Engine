using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using CuiGuang.Core;
using CuiGuang.Rendering;

namespace CuiGuang;

internal sealed class GameSurface : Grid, IDisposable
{
    static readonly (Key Key, string Name)[] Keys = Enum.GetValues<Key>().Distinct()
        .Where(k => k >= Key.Cancel && k <= Key.OemClear && k != Key.ImeProcessed && k != Key.System)
        .Select(k => (k,k.ToString())).ToArray();
    readonly List<string> pressed = [];
    readonly Canvas ui = new();
    readonly Image stageImage = new() { IsHitTestVisible = false, Stretch = Stretch.Uniform };
    readonly Canvas movies = new() { IsHitTestVisible = false, ClipToBounds = true };
    readonly Dictionary<VideoPlayerComponent,VideoFrame> video = [];
    readonly List<VideoFrame> videoOrder = [];
    readonly Dictionary<string,VlcMediaView> videoTextures = new(StringComparer.Ordinal);
    readonly Effects effects = new() { IsHitTestVisible = false };
    // The 3D viewport draws these with the actual scene depth. A raster 2D
    // stage covers the viewport, so only that case keeps its WPF overlay.
    internal SceneParticles? SceneEffects => stageImage.Source == null ? effects.Particles : null;
    readonly List<HudControl> hud = [];
    readonly List<HudControl> visibleHud = [];
    SdfFontCache? textFonts;
    UiView displayedView;
    StudioBridge.GameAudio? audio;
    int hudVersion;
    float wheel;
    PlaySession? game;
    public Func<int,bool>? ClickFilter { get; set; }
    public Func<HudComponent, UiVisualState?>? PreviewButtonState { get; set; }
    public void ActivateButton(int index)
    {
        if ((uint)index >= hud.Count || game == null) throw new InvalidDataException("回放按钮不存在");
        var (owner,spec,_,_) = hud[index];
        if (spec.Kind != HudKind.Button || !owner.ActiveInHierarchy || !spec.Enabled || (spec.OnlyOnWin && !game.Won))
            throw new InvalidDataException("回放时界面状态不匹配");
        game.ClickHud(owner,spec);
    }
    string? root;

    public GameSurface()
    {
        RenderOptions.SetBitmapScalingMode(stageImage,BitmapScalingMode.NearestNeighbor);
        Children.Add(stageImage);
        Children.Add(effects); Children.Add(movies); Children.Add(ui);
        IsVisibleChanged += (_,_) =>
        {
            if (!IsVisible) foreach (var frame in video.Values) frame.Suspend();
        };
        PreviewMouseWheel += (_, e) =>
        {
            if (game == null) return;
            wheel += e.Delta / 120f;
            e.Handled = true;
        };
        PreviewMouseDown += (_, _) =>
        {
            if (game != null && Keyboard.FocusedElement is TextBox { IsMouseOver: false } field && IsAncestorOf(field))
                Keyboard.ClearFocus();
        };
        ClipToBounds = true;
        TextElement.SetFontFamily(this, new FontFamily("Microsoft YaHei UI"));
    }

    public void SampleInput(bool active)
    {
        pressed.Clear();
        if (active && Keyboard.FocusedElement is not TextBox)
        {
            foreach (var key in Keys) if (Keyboard.IsKeyDown(key.Key)) pressed.Add(key.Name);
            if (Mouse.LeftButton == MouseButtonState.Pressed) pressed.Add("Mouse0");
            if (Mouse.RightButton == MouseButtonState.Pressed) pressed.Add("Mouse1");
            if (Mouse.MiddleButton == MouseButtonState.Pressed) pressed.Add("Mouse2");
        }
        var p = Mouse.GetPosition(this);
        if (active) Input.PointerScrolled(wheel);
        wheel = 0;
        Input.Sample(pressed, new((float)p.X, (float)p.Y));
    }

    static Brush BrushFor(string hex)
    {
        try
        {
            if (hex.StartsWith('#') && hex.Length is 7 or 9)
            {
                var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); brush.Freeze(); return brush;
            }
        }
        catch (Exception) { }
        return Brushes.White;
    }

    public void Bind(PlaySession session, string? projectRoot)
    {
        Dispose();
        game = session; root = projectRoot;
        // Receive wheel input over the empty space between controls as well.
        Background = Brushes.Transparent;
        audio = new StudioBridge.GameAudio(game, projectRoot ?? "");
        game.Burst = effects.Burst;
        BindHud(session.Scene);
    }

    void BindHud(Scene scene)
    {
        hudVersion = PlaySession.UiVersion;
        ui.Children.Clear();
        hud.Clear();
        visibleHud.Clear();
        foreach (var owner in scene.Objects)
        {
            if (game == null && owner.Get<RectTransformComponent>() == null) continue;
            foreach (var spec in owner.Components.OfType<HudComponent>())
            {
                var text = new TextBlock { FontWeight = FontWeights.SemiBold, Foreground = BrushFor(spec.Color),
                    VerticalAlignment = VerticalAlignment.Center, Margin = new(12, 5, 12, 6) };
                var frame = new Border { Child = text, Background = BrushFor("#CE101C2B"), CornerRadius = new(5),
                    BorderThickness = new(3,0,0,0), BorderBrush = BrushFor(spec.Color), IsHitTestVisible = spec.Kind == HudKind.Button };
                if (spec.Kind == HudKind.Label && owner.Get<RectTransformComponent>() != null)
                {
                    frame.Background = null;
                    frame.BorderThickness = new(0);
                    text.Margin = new(0);
                    text.TextWrapping = TextWrapping.Wrap;
                }
                int index = hud.Count;
                if (spec.Kind == HudKind.Button)
                {
                    text.TextAlignment = TextAlignment.Center;
                    frame.Cursor = Cursors.Hand; frame.Background = BrushFor("#F52E4A60");
                    if (spec.ButtonStyle == null)
                    {
                        frame.MouseEnter += (_, _) => frame.Background = BrushFor("#FF42647B");
                        frame.MouseLeave += (_, _) => frame.Background = BrushFor("#F52E4A60");
                    }
                    frame.MouseLeftButtonDown += (_, e) =>
                    {
                        e.Handled = true;
                        if (ClickFilter?.Invoke(index) != false && game!=null) UiInput.Activate(game,owner,spec);
                    };
                }
                FrameworkElement control=frame;
                if(spec.Widget is { } widget)
                {
                    switch(widget.Kind)
                    {
                        case UiKind.Image:
                        case UiKind.RawImage:
                            frame.Child=null;
                            frame.Background=game != null && widget.Kind==UiKind.RawImage && widget.Picture==null ? null : BrushFor(spec.Color);
                            break;
                        case UiKind.Slider:
                            var slider=new Slider { IsMoveToPointEnabled=true,Focusable=false };
                            if (game != null) slider.ValueChanged += (_,_) =>
                                { if (!syncing && slider.IsEnabled) UiInput.SetSlider(spec, (float)slider.Value); };
                            control=slider;
                            break;
                        case UiKind.Toggle:
                            var toggle=new CheckBox { Foreground=text.Foreground,Focusable=false,VerticalContentAlignment=VerticalAlignment.Center };
                            if (game != null) toggle.Click += (_,_) =>
                                { if (toggle.IsEnabled) UiInput.SetToggle(spec, toggle.IsChecked == true); };
                            control=toggle;
                            break;
                        case UiKind.InputField:
                            var edit=new TextBox { VerticalContentAlignment=VerticalAlignment.Center, Focusable=game!=null };
                            if (game != null)
                            {
                                edit.TextChanged+=(_,_)=> { if(!syncing && !edit.IsReadOnly) UiInput.SetText(spec,edit.Text); };
                                edit.LostKeyboardFocus+=(_,_)=>UiInput.EndEdit(spec);
                                edit.KeyDown+=(_,e)=> {if(e.Key==Key.Return) {e.Handled=true; Keyboard.ClearFocus();}};
                            }
                            control=edit;
                            break;
                    }
                }
                var item = new HudControl(owner, spec, control, text);
                if (spec.HasCanvasText() && owner.Get<RectTransformComponent>() != null)
                {
                    item.Caption = new Image { Stretch = Stretch.Fill, IsHitTestVisible = false,
                        Margin = new Thickness(-frame.BorderThickness.Left,0,0,0) };
                    frame.Child = item.Caption;
                }
                if (game != null && UiInput.Clickable(spec))
                    control.PreviewMouseDown += (_, e) =>
                    {
                        if (!item.Anchored || game == null) return;
                        var point = e.GetPosition(this);
                        if (!Hits(item, point)) { e.Handled = true; return; }
                        if (e.ChangedButton != MouseButton.Left || (spec.Kind != HudKind.Button && control is not CheckBox))
                            return;
                        Input.PointerMoved(new((float)point.X, (float)point.Y));
                        if (UiInput.DeferScrollClick(game, owner, spec, new(.5f),
                            spec.Kind == HudKind.Button && ClickFilter != null ? () => ClickFilter?.Invoke(index) != false : null))
                            e.Handled = true;
                    };
                hud.Add(item);
                ui.Children.Add(control);
            }
        }
    }

    // Resolve the first live producer in scene order once for all receivers.
    // SubmitVideos can also be called independently after a pause or stop.
    void CollectVideoTextures(Scene scene)
    {
        videoTextures.Clear();
        foreach (var source in videoOrder) source.Publish(scene,videoTextures);
    }

    // Only mesh receivers need a copy for the separate scene renderer. RawImages
    // can use the decoder's WriteableBitmap directly, even with multiple views.
    public void SubmitVideos(Renderer.VideoInputs inputs)
    {
        if (game == null || videoOrder.Count == 0) return;
        CollectVideoTextures(game.Scene);
        if (videoTextures.Count == 0) return;
        foreach (var obj in game.Scene.Objects)
        {
            if (obj.Meshes.Count == 0 || obj.Get<CaptureDisplayComponent>() is not { } display ||
                (uint)display.Slot >= (uint)obj.Meshes.Count || !obj.ActiveInHierarchy ||
                obj.GetComponent<MeshRendererComponent>() is { Enabled:false }) continue;
            var name = display.Channel?.Trim();
            if (string.IsNullOrEmpty(name) || !videoTextures.Remove(name,out var source)) continue;
            var bitmap = (WriteableBitmap)source.Source;
            inputs.Submit(name,bitmap.PixelWidth,bitmap.PixelHeight,source.FrameId,source.CopyFrame);
            if (videoTextures.Count == 0) break;
        }
    }

    bool syncing;
    void SyncControl(FrameworkElement control,GameObject owner,HudComponent spec,UiWidget widget)
    {
        control.IsEnabled=spec.Interactable && UiInput.Allows(owner);
        syncing=true;
        try
        {
            switch(control)
            {
                case Slider slider:
                    slider.Minimum=widget.Min;slider.Maximum=widget.Max;
                    slider.IsSnapToTickEnabled=widget.WholeNumbers;
                    slider.Orientation=widget.Direction>1?Orientation.Vertical:Orientation.Horizontal;
                    slider.IsDirectionReversed=widget.Direction is 1 or 3;
                    slider.Value=widget.Value;
                    break;
                case CheckBox toggle:
                    toggle.Content=spec.Text;toggle.IsChecked=widget.Checked;
                    break;
                case TextBox edit:
                    edit.MaxLength=Math.Max(0,widget.CharacterLimit);edit.IsReadOnly=widget.ReadOnly;
                    if(edit.Text!=spec.Text)edit.Text=spec.Text;
                    break;
                case Border frame when widget.Kind is UiKind.Image or UiKind.RawImage:
                    if (widget.Kind == UiKind.RawImage && widget.RenderTexture.Length > 0 &&
                        videoTextures.TryGetValue(widget.RenderTexture,out var source) && source.Source is WriteableBitmap bitmap)
                    {
                        if (frame.Tag != bitmap)
                        {
                            frame.Tag = bitmap;
                            frame.Background = new ImageBrush(bitmap);
                        }
                    }
                    else if (frame.Tag != widget.Picture)
                    {
                        frame.Tag=widget.Picture;
                        frame.Background=widget.Kind==UiKind.RawImage?null:BrushFor(spec.Color);
                        if(widget.Picture==null)break;
                        try
                        {
                            using var stream=new MemoryStream(widget.Picture,false);
                            var image=new BitmapImage();
                            image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;
                            image.StreamSource=stream;image.EndInit();image.Freeze();
                            frame.Background=new ImageBrush(image);
                        }
                        catch(Exception ex) when(ex is IOException or ArgumentException or NotSupportedException or FormatException)
                        { CuiGuang.Debug.Log(ex.Message); }
                    }
                    if (frame.Background is ImageBrush brush)
                    {
                        var uv = widget.UV;
                        var viewbox = new Rect(uv.X,1-uv.Y-uv.W,Math.Abs(uv.Z),Math.Abs(uv.W));
                        var stretch = widget.PreserveAspect ? Stretch.Uniform : Stretch.Fill;
                        if (brush.Viewbox != viewbox) brush.Viewbox = viewbox;
                        if (brush.Stretch != stretch) brush.Stretch = stretch;
                    }
                    break;
            }
        }
        finally {syncing=false;}
    }

    unsafe void DrawStageAndFindVideos(Scene scene)
    {
        Stage2DComponent? stage = null;
        // Reuse the stage traversal to refresh video membership and scene order.
        // Scripts can replace objects and components without changing the count.
        videoOrder.Clear();
        for (int i = 0; i < scene.Objects.Count; i++)
        {
            var owner = scene.Objects[i];
            bool foundStage = false;
            for (int j = 0; j < owner.Components.Count; j++)
            {
                var component = owner.Components[j];
                if (component is VideoPlayerComponent clip)
                {
                    if (!video.TryGetValue(clip,out var source))
                        video.Add(clip,source = new VideoFrame(owner,clip,movies,root));
                    source.Bind(owner,i,j);
                    videoOrder.Add(source);
                }
                else if (!foundStage && component is Stage2DComponent { Enabled:true } active && owner.ActiveInHierarchy)
                {
                    stage = active;
                    foundStage = true;
                }
            }
        }
        if (stage == null || stage.Pixels.IsEmpty) { stageImage.Source = null; return; }
        int width = stage.FrameWidth, height = stage.FrameHeight;
        if (stageImage.Source is not WriteableBitmap frame || frame.PixelWidth != width || frame.PixelHeight != height)
            stageImage.Source = frame = new WriteableBitmap(width,height,96,96,PixelFormats.Bgr32,null);
        fixed (int* pixels = stage.Pixels)
            frame.WritePixels(new(0,0,width,height),(nint)pixels,stage.Pixels.Length*4,width*4);
    }

    public void Draw(FlyCamera camera, float dt)
    {
        if (game == null || ActualWidth <= 1 || ActualHeight <= 1) return;
        audio?.Sync(camera, game.Paused || dt <= 0);
        DrawStageAndFindVideos(game.Scene);
        effects.Visibility = stageImage.Source == null ? Visibility.Collapsed : Visibility.Visible;
        if (hudVersion != PlaySession.UiVersion) BindHud(game.Scene);
        foreach (var (clip,frame) in video)
        {
            // The editor's pause button freezes scene time independently of PlaySession.Paused.
            if (frame.Attached(game.Scene)) frame.Step(ActualWidth,ActualHeight,game.Paused || dt <= 0);
            else { frame.Close(); video.Remove(clip); }
        }
        CollectVideoTextures(game.Scene);
        DrawHud(game.Scene, new UiView(game.Scene, (float)ActualWidth, (float)ActualHeight, camera.View,
            camera.Projection((float)(ActualWidth / ActualHeight)), false));
        effects.Step(game.Scene, camera.View * camera.Projection((float)(ActualWidth / ActualHeight)), game.Paused ? 0 : dt);
    }

    // A separate, non-interactive instance previews canvas controls without creating
    // a play session, binding scripts or opening media files.
    public void DrawPreview(Scene scene, bool rebuild, UiView? view = null)
    {
        if (game != null) return;
        if (rebuild) BindHud(scene);
        if (ActualWidth > 0 && ActualHeight > 0) DrawHud(scene, view ?? UiView.Game(scene, (float)ActualWidth, (float)ActualHeight));
    }

    public GameObject? PickPreview(Point point)
    {
        for (int i = visibleHud.Count - 1; i >= 0; i--)
        {
            var item = visibleHud[i];
            if (item.Anchored && Hits(item, point)) return item.Owner;
        }
        return null;
    }

    bool Hits(HudControl item, Point point) =>
        item.Quad.TryHit(new((float)point.X, (float)point.Y), out var uv) &&
        displayedView.InsideScrollViews(item.Owner, new((float)point.X, (float)point.Y)) &&
        (item.Quad.Overlay || !displayedView.Occluded(item.Quad, uv));

    // WPF and the scene bitmap are separate surfaces. For meshes too large
    // for a vector clip, reject fully covered controls using a few ray tests.
    static bool Covered(UiView view, UiQuad quad) =>
        view.Occluded(quad, new(.5f)) && view.Occluded(quad, Vector2.Zero) &&
        view.Occluded(quad, Vector2.UnitX) && view.Occluded(quad, Vector2.UnitY) &&
        view.Occluded(quad, Vector2.One);

    void DrawHud(Scene scene, UiView view)
    {
        displayedView = view;
        visibleHud.Clear();
        int triangleBudget = 2000;
        foreach (var item in hud)
        {
            var (owner, spec, control, label) = item;
            bool visible = owner.ActiveInHierarchy && spec.Enabled && (!spec.OnlyOnWin || game?.Won == true);
            bool anchored = owner.Get<RectTransformComponent>() != null;
            UiQuad quad = default;
            if (anchored) visible = visible && view.TryProject(owner, out quad) && quad.Visible;
            Geometry? clip = null;
            if (visible && anchored && !quad.Overlay)
            {
                if (!MeshClip.TryBuild(scene, view, quad, ref triangleBudget, out clip))
                    visible = !Covered(view, quad);
            }
            if (visible && anchored) visible = MeshClip.ClipScrollViews(owner, view, quad, ref clip);
            item.Visual.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (!visible)
            {
                // A hidden receiver must not retain a retired decoder's bitmap.
                if (control is Border { Tag: WriteableBitmap } hidden)
                {
                    hidden.Tag = null;
                    hidden.Background = null;
                }
                continue;
            }
            var box = quad.Box;
            item.Quad = quad;
            item.Anchored = anchored;
            item.Order = (quad.Overlay || !anchored, game == null ? 0 : UiManager.GetLayer(owner),
                UiLayout.SortingLayer(owner), box.SortingOrder, quad.Overlay ? 0f : -quad.Depth, visibleHud.Count);
            visibleHud.Add(item);
            control.Opacity=UiLayout.Opacity(owner);
            control.IsHitTestVisible = UiInput.Clickable(spec) && spec.Widget?.RaycastTarget != false;
            if(spec.Widget is {} widget)SyncControl(control,owner,spec,widget);
            if (spec.Kind == HudKind.Button && control is Border button && spec.ButtonStyle is { } style)
            {
                var visual = PreviewButtonState?.Invoke(spec) ?? UiInput.ButtonState(game, owner, spec,
                    button.IsMouseOver, Mouse.LeftButton == MouseButtonState.Pressed);
                var color = style.Background(visual);
                if (!Equals(button.Tag, color)) { button.Tag = color; button.Background = BrushFor(color); }
            }
            item.SyncColor();
            label.FontSize = anchored ? Math.Clamp(spec.FontSize * box.Scale, 1, 256) :
                Math.Clamp(spec.FontSize * Math.Min(1, ActualWidth / 1050), 10, 140);
            var text = spec.DisplayText(game);
            if (game != null && spec.Kind == HudKind.Progress && spec.Widget==null)
            {
                int n = Math.Clamp((int)(12f * game.Score / Math.Max(1, game.Goal)), 0, 12);
                text += "   " + new string('▰', n) + new string('▱', 12 - n);
            }
            if (item.Caption != null && anchored)
                item.DrawCaption(textFonts ??= new(),text);
            else if (label.Text != text) label.Text = text;
            if (anchored)
            {
                control.Width = box.Width;
                control.Height = box.Height;
                if (spec.Widget is { Kind: UiKind.Image, Fill: < 1 } image)
                {
                    var fill = new Rect(0, 0, box.Width * Math.Max(0, image.Fill), box.Height);
                    var filled = control.Clip is RectangleGeometry geometry && geometry.Rect == fill ? geometry : new RectangleGeometry(fill);
                    clip = clip == null ? filled : new CombinedGeometry(GeometryCombineMode.Intersect, filled, clip);
                }
                control.Clip = clip;
                item.Place(ui, ActualWidth, ActualHeight);
            }
            else
            {
                if (!double.IsNaN(control.Width))
                {
                    control.Width = control.Height = double.NaN;
                    control.Clip = null;
                    item.ClearProjection(ui);
                }
                Canvas.SetLeft(control, Math.Clamp(spec.X,0,100) * ActualWidth / 100);
                Canvas.SetTop(control, Math.Clamp(spec.Y,0,100) * ActualHeight / 100);
            }
        }
        visibleHud.Sort(static (a, b) => a.Order.CompareTo(b.Order));
        for (int i = 0; i < visibleHud.Count; i++)
            if (Panel.GetZIndex(visibleHud[i].Visual) != i) Panel.SetZIndex(visibleHud[i].Visual, i);
    }

    static class MeshClip
    {
        sealed class Bounds
        {
            readonly Vector3 center, extent;
            public Bounds(Mesh mesh)
            {
                var lo = new Vector3(float.MaxValue);
                var hi = new Vector3(float.MinValue);
                foreach (ref readonly var vertex in mesh.Vertices.AsSpan())
                {
                    lo = Vector3.Min(lo, vertex.Position);
                    hi = Vector3.Max(hi, vertex.Position);
                }
                center = (lo + hi) * .5f;
                extent = (hi - lo) * .5f;
            }

            public bool Overlaps(Matrix4x4 m)
            {
                var c = Vector4.Transform(new Vector4(center, 1), m);
                var r = Vector4.Abs(new Vector4(m.M11, m.M12, m.M13, m.M14)) * extent.X
                      + Vector4.Abs(new Vector4(m.M21, m.M22, m.M23, m.M24)) * extent.Y
                      + Vector4.Abs(new Vector4(m.M31, m.M32, m.M33, m.M34)) * extent.Z;
                var lo = c - r;
                var hi = c + r;
                return hi.W > 0 && hi.Z > 0 && hi.X > 0 && hi.Y > 0 && lo.X < hi.Z && lo.Y < hi.Z;
            }
        }

        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Mesh, Bounds> bounds = new();

        public static bool ClipScrollViews(GameObject owner, UiView view, UiQuad quad, ref Geometry? clip)
        {
            Span<Vector4> planes = stackalloc Vector4[6];
            for (var parent = UiLayout.ScrollParent(owner); parent != null; parent = UiLayout.ScrollParent(parent))
            {
                if (!view.TryProject(parent, out var frame) || !frame.Visible ||
                    !UiClipProjection.TryCreate(frame, out var mask)) return false;

                // Transform the frame's six clipping planes into the child's local
                // UV space. Keep W until after clipping for perspective canvases.
                Vector4 Project(Vector4 p) => mask.X * ((p.X + p.W) * quad.Viewport.X * .5f)
                    + mask.Y * ((p.W - p.Y) * quad.Viewport.Y * .5f) + mask.Offset * p.W;
                var a = Project(quad.TopLeft);
                var u = Project(quad.TopRight) - a;
                var v = Project(quad.BottomLeft) - a;
                var h = new Vector4(u.Z,v.Z,a.Z,0);
                planes[0] = new(u.X,v.X,a.X,0);
                planes[1] = new(u.Y,v.Y,a.Y,0);
                planes[2] = h - planes[0];
                planes[3] = h - planes[1];
                planes[4] = new(u.W,v.W,a.W,0);
                planes[5] = new Vector4(quad.TopRight.W - quad.TopLeft.W,
                    quad.BottomLeft.W - quad.TopLeft.W, quad.TopLeft.W, 0) - planes[4];
                bool inside = true;
                foreach (var plane in planes)
                {
                    if (plane.Z + Math.Max(0, plane.X) + Math.Max(0, plane.Y) < 0) return false;
                    if (plane.Z + Math.Min(0, plane.X) + Math.Min(0, plane.Y) < 0) inside = false;
                }
                if (inside) continue;
                StreamGeometry? region = null;
                StreamGeometryContext? writer = null;
                Vector4 tl = new(0,0,1,0), tr = new(1,0,1,0), bl = new(0,1,1,0), br = new(1,1,1,0);
                try
                {
                    AddFace(tl, tr, br, planes, quad.Box, ref region, ref writer);
                    AddFace(tl, br, bl, planes, quad.Box, ref region, ref writer);
                }
                finally { writer?.Close(); }
                if (region == null) return false;
                region.Freeze();
                clip = clip == null ? region : new CombinedGeometry(GeometryCombineMode.Intersect, region, clip);
            }
            return true;
        }

        public static bool TryBuild(Scene scene, UiView view, UiQuad quad, ref int budget, out Geometry? visible)
        {
            visible = null;
            if (budget <= 0) return false;
            var a = quad.TopLeft;
            var u = quad.TopRight - a;
            var v = quad.BottomLeft - a;
            // In this basis a clip-space point becomes (u*h, v*h, h, depth gap).
            // Positive gap means a mesh lies in front of the canvas at that UV.
            var basis = new Matrix4x4(u.X,u.Y,u.Z,u.W, v.X,v.Y,v.Z,v.W, a.X,a.Y,a.Z,a.W, 0,0,-1,0);
            if (!Matrix4x4.Invert(basis, out var inverse)) return false;
            var worldToCanvas = view.ViewProjection * inverse;
            ReadOnlySpan<Vector4> planes = [
                new(u.Z,v.Z,a.Z,-1), new(u.W-u.Z,v.W-v.Z,a.W-a.Z,1),
                new(-u.W*1e-7f,-v.W*1e-7f,-a.W*1e-7f,1),
                Vector4.UnitX, Vector4.UnitY, new(-1,0,1,0), new(0,-1,1,0)
            ];
            StreamGeometry? mask = null;
            StreamGeometryContext? writer = null;
            try
            {
                // An angled UI plane can itself cross a frustum depth limit.
                for (int i = 0; i < 2; i++)
                {
                    var p = planes[i];
                    if (p.Z + Math.Min(0, p.X) + Math.Min(0, p.Y) >= 0) continue;
                    ReadOnlySpan<Vector4> outside = [-p];
                    Vector4 tl = new(0,0,1,0), tr = new(1,0,1,0), bl = new(0,1,1,0), br = new(1,1,1,0);
                    AddFace(tl, tr, br, outside, quad.Box, ref mask, ref writer);
                    AddFace(tl, br, bl, outside, quad.Box, ref mask, ref writer);
                }
                foreach (var obj in scene.Objects)
                {
                    if (obj.Meshes.Count == 0 || !obj.ActiveInHierarchy) continue;
                    var local = obj.World * worldToCanvas;
                    foreach (var mesh in obj.Meshes)
                    {
                        var indices = mesh.Indices;
                        if (indices.Length < 3 || !bounds.GetValue(mesh, static m => new Bounds(m)).Overlaps(local)) continue;
                        if (indices.Length / 3 > budget) return false;
                        budget -= indices.Length / 3;
                        var vertices = mesh.Vertices;
                        Vector4 Vertex(int i) => Vector4.Transform(vertices[indices[i]].Position, local);
                        for (int i = 0; i + 2 < indices.Length; i += 3)
                            AddFace(Vertex(i), Vertex(i+1), Vertex(i+2), planes, quad.Box, ref mask, ref writer);
                    }
                }
            }
            finally { writer?.Close(); }
            if (mask == null) return true;
            var rect = new RectangleGeometry(new Rect(0, 0, quad.Box.Width, quad.Box.Height));
            visible = new CombinedGeometry(GeometryCombineMode.Exclude, rect, mask);
            visible.Freeze();
            return true;
        }

        static void AddFace(Vector4 a, Vector4 b, Vector4 c, ReadOnlySpan<Vector4> planes, UiBox box,
            ref StreamGeometry? mask, ref StreamGeometryContext? writer)
        {
            Span<Vector4> input = stackalloc Vector4[12], output = stackalloc Vector4[12];
            input[0] = a; input[1] = b; input[2] = c;
            int count = 3;
            foreach (var plane in planes)
            {
                int n = 0;
                var previous = input[count - 1];
                float from = Vector4.Dot(previous, plane);
                foreach (var point in input[..count])
                {
                    float to = Vector4.Dot(point, plane);
                    if ((from >= 0) != (to >= 0)) output[n++] = Vector4.Lerp(previous, point, from / (from - to));
                    if (to >= 0) output[n++] = point;
                    previous = point;
                    from = to;
                }
                if (n < 3) return;
                count = n;
                var swap = input; input = output; output = swap;
            }
            Span<Point> polygon = stackalloc Point[12];
            double area = 0;
            for (int i = 0; i < count; i++)
            {
                var p = input[i];
                if (!(p.Z > 0)) return;
                polygon[i] = new Point(p.X / p.Z * box.Width, p.Y / p.Z * box.Height);
                if (i >= 2) area += System.Windows.Vector.CrossProduct(polygon[i - 1] - polygon[0], polygon[i] - polygon[0]);
            }
            if (!double.IsFinite(area) || Math.Abs(area) < 1e-6) return;
            // Give all faces the same winding, so overlapping triangles are
            // united by Nonzero rather than punching holes in one another.
            mask ??= new StreamGeometry { FillRule = FillRule.Nonzero };
            writer ??= mask.Open();
            writer.BeginFigure(polygon[0], true, true);
            for (int i = 1; i < count; i++) writer.LineTo(polygon[area > 0 ? i : count-i], false, false);
        }
    }

    sealed record HudControl(GameObject Owner, HudComponent Spec, FrameworkElement Control, TextBlock Label)
    {
        public Image? Caption;
        UiTextKey? captionKey;
        int captionWidth, captionHeight;
        public bool Anchored;
        public UiQuad Quad;
        public (bool Overlay, int Window, int Layer, int Canvas, float Depth, int Index) Order;
        Viewport3D? viewport;
        public FrameworkElement Visual => (FrameworkElement?)viewport ?? Control;

        string color = Spec.Color;
        public void SyncColor()
        {
            if (color != Spec.Color)
            {
                color = Spec.Color;
                var brush = BrushFor(color);
                Label.Foreground = brush;
                if (Control is CheckBox toggle) toggle.Foreground = brush;
                if (Control is Border frame)
                {
                    frame.BorderBrush = brush;
                    if (Spec.Widget?.Kind is UiKind.Image or UiKind.RawImage && frame.Background is SolidColorBrush)
                        frame.Background = brush;
                }
            }
            // SyncControl can replace the picture while the tint stays the same.
            if (Control is Border { Background: ImageBrush picture } && Label.Foreground is SolidColorBrush ink)
            {
                double opacity = ink.Color.A / 255d;
                if (picture.Opacity != opacity) picture.Opacity = opacity;
            }
        }

        public void DrawCaption(SdfFontCache cache,string text)
        {
            var key = UiTextKey.From(Spec,text,Quad.Box);
            // Reuse the bitmap while orbiting. Only switch resolution when the
            // projected plane crosses a magnification threshold.
            float zoom = Math.Max(Vector2.Distance(Quad.A,Quad.B)/Quad.Box.Width,
                Vector2.Distance(Quad.A,Quad.D)/Quad.Box.Height);
            float scale = zoom > 2 ? 4 : zoom > 1.1f ? 2 : 1;
            scale = Math.Min(scale,2048/MathF.Sqrt(Quad.Box.Width*Quad.Box.Height));
            int width = (int)Math.Clamp(Quad.Box.Width*scale,1,8192);
            int height = (int)Math.Clamp(Quad.Box.Height*scale,1,Math.Min(8192,4194304/width));
            if (key == captionKey && width == captionWidth && height == captionHeight) return;
            var layout = new UiTextLayout(cache,key);
            var pixels = UiTextBitmap.Render(layout,width,height);
            var image = BitmapSource.Create(width,height,96,96,PixelFormats.Pbgra32,null,pixels,width*4);
            image.Freeze();
            Caption!.Source = image;
            (captionKey,captionWidth,captionHeight) = (key,width,height);
        }

        public void ClearProjection(Canvas host)
        {
            if (viewport != null)
            {
                var plane = (Viewport2DVisual3D)viewport.Children[0];
                ((Grid)plane.Visual).Children.Clear();
                plane.Visual = null;
                host.Children.Remove(viewport);
                host.Children.Add(Control);
                viewport = null;
            }
            Control.RenderTransform = System.Windows.Media.Transform.Identity;
        }

        public void Place(Canvas host, double width, double height)
        {
            var q = Quad;
            if (q.TopLeft.W == q.TopRight.W && q.TopLeft.W == q.BottomLeft.W && q.TopLeft.W == q.BottomRight.W)
            {
                if (viewport != null) ClearProjection(host);
                var x = (q.B - q.A) / q.Box.Width;
                var y = (q.D - q.A) / q.Box.Height;
                var transform = new Matrix(x.X, x.Y, y.X, y.Y, q.A.X, q.A.Y);
                if (Control.RenderTransform.Value != transform) Control.RenderTransform = new MatrixTransform(transform);
                Canvas.SetLeft(Control, 0);
                Canvas.SetTop(Control, 0);
                return;
            }
            // A 2D RenderTransform cannot represent perspective. Map the same
            // interactive WPF visual onto a textured plane, preserving text
            // input, slider dragging, and the clip-space W at every corner.
            if (viewport == null)
            {
                host.Children.Remove(Control);
                Control.RenderTransform = System.Windows.Media.Transform.Identity;
                // EmissiveMaterial does not write the texture's alpha channel
                // when WPF composites this viewport over a transparent surface.
                var material = new DiffuseMaterial(Brushes.White);
                Viewport2DVisual3D.SetIsVisualHostMaterial(material, true);
                // Keep the texture extent fixed when a mesh obscures an edge.
                // Otherwise VisualBrush stretches the remaining pixels across the plane.
                var texture = new Grid { Background = Brushes.Transparent, Children = { Control } };
                var mesh = new MeshGeometry3D
                {
                    TextureCoordinates = [new(0,0), new(1,0), new(1,1), new(0,1)],
                    TriangleIndices = [0,3,2, 2,1,0, 0,1,2, 2,3,0]
                };
                viewport = new Viewport3D
                {
                    Camera = new PerspectiveCamera(new(0,0,0), new(0,0,-1), new(0,1,0), 90) { NearPlaneDistance = .045 },
                    Children =
                    {
                        new Viewport2DVisual3D { Geometry = mesh, Material = material, Visual = texture },
                        new ModelVisual3D { Content = new AmbientLight(Colors.White) }
                    }
                };
                host.Children.Add(viewport);
            }
            viewport.Width = width;
            viewport.Height = height;
            viewport.IsHitTestVisible = UiInput.Clickable(Spec) && Spec.Widget?.RaycastTarget != false;
            Point3D Vertex(Vector4 clip) => new(clip.X, clip.Y * height / width, -clip.W);
            var geometry = (MeshGeometry3D)((Viewport2DVisual3D)viewport.Children[0]).Geometry;
            var a = Vertex(q.TopLeft); var b = Vertex(q.TopRight);
            var c = Vertex(q.BottomRight); var d = Vertex(q.BottomLeft);
            var old = geometry.Positions;
            if (old.Count != 4 || old[0] != a || old[1] != b || old[2] != c || old[3] != d)
                geometry.Positions = [a, b, c, d];
        }
    }

    sealed class VideoFrame(GameObject owner, VideoPlayerComponent clip, Canvas host, string? root)
    {
        VlcMediaView? element;
        VideoPlayerComponent.VideoPlayback? playback;
        bool playing;
        int ownerIndex, componentIndex;
        public void Bind(GameObject next,int index,int slot) => (owner,ownerIndex,componentIndex) = (next,index,slot);

        public bool Attached(Scene scene)
        {
            // Playback callbacks can move or remove objects and components.
            if ((uint)ownerIndex >= (uint)scene.Objects.Count || scene.Objects[ownerIndex] != owner)
                ownerIndex = scene.Objects.IndexOf(owner);
            if ((uint)componentIndex >= (uint)owner.Components.Count || owner.Components[componentIndex] != clip)
                componentIndex = owner.Components.IndexOf(clip);
            return ownerIndex >= 0 && componentIndex >= 0;
        }

        public void Publish(Scene scene,Dictionary<string,VlcMediaView> textures)
        {
            if (clip.TargetTexture.Length > 0 && playback is { Current:true } && clip.Enabled && owner.ActiveInHierarchy &&
                element?.Source is WriteableBitmap && Attached(scene))
                textures.TryAdd(clip.TargetTexture,element);
        }

        public void Suspend()
        {
            if (playback != null) playback.Suspended = true;
            if (!playing || element == null) return;
            playing = false;
            element.Pause();
        }

        public void Close()
        {
            if (playback is { Current:true, HasStream:true }) clip.Stop();
            playback = null;
            if (element == null) return;
            var control = element;
            element = null;
            playing = false;
            host.Children.Remove(control);
            control.Dispose();
        }

        void Open(VideoPlayerComponent.VideoPlayback request)
        {
            playback = request;
            var control = element = new VlcMediaView
            {
                Stretch=Stretch.Uniform, IsMuted=clip.Mute, Volume=clip.Volume, SpeedRatio=clip.PlaybackRate
            };
            control.Opened += () =>
            {
                if (element != control || !request.Current) return;
                request.Opened(control.VideoWidth,control.VideoHeight,control.Duration);
                if (element == control && !request.Current) Close();
            };
            control.Failed += error =>
            {
                if (element != control) return;
                request.Failed("视频解码失败  ·  " + error.GetBaseException().Message);
                if (element == control) Close();
            };
            control.Ended += () =>
            {
                if (element != control) return;
                playing = false;
                var loop = request.Ended();
                if (element != control) return;
                if (!loop) { Close(); return; }
                if (clip.IsPlaying) { playing = true; control.Play(); }
            };
            host.Children.Add(control);
            control.Open(request,root);
        }

        static double Scale(float value,double extent) => float.IsFinite(value) ? Math.Clamp(value,0,100) * extent / 100 : 0;

        public void Step(double width, double height, bool paused)
        {
            var request = clip.Playback;
            if (request != playback) Close();
            if (request == null) return;
            var visible = clip.Enabled && owner.ActiveInHierarchy;
            request.Suspended = !visible || paused;
            try
            {
                if (element == null && visible) Open(request);
                if (element is not { } control || !request.Current) return;
                bool overlay = visible && clip.TargetTexture.Length == 0;
                var visibility = overlay ? Visibility.Visible : Visibility.Collapsed;
                if (control.Visibility != visibility) control.Visibility = visibility;
                if (overlay)
                {
                    double x = Scale(clip.X,width), y = Scale(clip.Y,height);
                    double w = Scale(clip.WidthPercent,width), h = Scale(clip.HeightPercent,height);
                    if (Canvas.GetLeft(control) != x) Canvas.SetLeft(control,x);
                    if (Canvas.GetTop(control) != y) Canvas.SetTop(control,y);
                    if (control.Width != w) control.Width = w;
                    if (control.Height != h) control.Height = h;
                }
                control.Volume=clip.Volume;
                control.IsMuted=clip.Mute;
                control.SpeedRatio=clip.PlaybackRate;
                if (playing != clip.IsPlaying)
                {
                    playing = clip.IsPlaying;
                    if (playing) control.Play(); else control.Pause();
                }
                if (request.TryGetSeek(out var seconds))
                {
                    control.Seek(seconds);
                    request.ReportPosition(seconds,true);
                }
                else if (request.Prepared && playing) request.ReportPosition(control.Position);
            }
            catch (Exception error)
            {
                request.Failed(error.GetBaseException().Message);
                Close();
            }
        }
    }

    internal static string? AudioPath(string? root, string relative) => Runtime.RuntimeAssets.AudioPath(root,relative);

    public void Dispose()
    {
        Background = null;
        wheel = 0;
        stageImage.Source = null;
        audio?.Dispose();
        audio = null;
        if (game != null) { game.Burst = null; game = null; }
        foreach (var frame in video.Values) frame.Close();
        video.Clear();
        videoOrder.Clear();
        videoTextures.Clear();
        ui.Children.Clear(); hud.Clear(); visibleHud.Clear(); displayedView = default; effects.Reset();
        textFonts?.Dispose();
        textFonts = null;
    }

    sealed class Effects : FrameworkElement
    {
        readonly SceneParticles particles = new();
        public SceneParticles Particles => particles;
        readonly Dictionary<string, Brush> colors = [];
        Matrix4x4 vp;

        public void Reset() { particles.Reset(); colors.Clear(); InvalidateVisual(); }
        public void Burst(Vector3 p) => particles.Burst(p);
        public void Step(Scene scene, Matrix4x4 viewProjection, float dt)
        {
            vp = viewProjection;
            bool redraw = particles.Items.Count != 0;
            particles.Step(scene,dt);
            if (IsVisible && (redraw || particles.Items.Count > 0)) InvalidateVisual();
        }
        protected override void OnRender(DrawingContext dc)
        {
            for (int i=0; i<particles.Items.Count; i++)
            {
                var p = particles.Items[i];
                var pt = Vector4.Transform(new Vector4(p.Position,1),vp);
                if (pt.W <= .01f || pt.Z < 0 || pt.Z > pt.W) continue;
                if (colors.Count > 8192) colors.Clear();
                if (!colors.TryGetValue(p.Color,out var color)) colors[p.Color] = color = BrushFor(p.Color);
                double r = p.DisplaySize * Math.Clamp(ActualWidth / 1500, .4, 1.8);
                if (p.Opacity < 1) dc.PushOpacity(p.Opacity);
                var center = new Point((1+pt.X/pt.W)*ActualWidth*.5,(1-pt.Y/pt.W)*ActualHeight*.5);
                if (p.Tail is { } end)
                {
                    var tail = Vector4.Transform(new Vector4(end,1),vp);
                    r = Math.Max(1,r) * .5;
                    if (tail.W > .01f && tail.Z >= 0 && tail.Z <= tail.W)
                    {
                        var pen = new Pen(color, r * 2) { EndLineCap = PenLineCap.Round };
                        dc.DrawLine(pen, center, new Point((1+tail.X/tail.W)*ActualWidth*.5,(1-tail.Y/tail.W)*ActualHeight*.5));
                    }
                }
                dc.DrawEllipse(color,null,center,r,r);
                if (p.Opacity < 1) dc.Pop();
            }
        }
    }
}
