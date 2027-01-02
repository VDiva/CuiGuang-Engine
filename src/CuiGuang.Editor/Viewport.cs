using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CuiGuang.Core;
using CuiGuang.Rendering;
using static CuiGuang.Editor.Kit;
using Vector = System.Windows.Vector;

namespace CuiGuang.Editor;

partial class Studio
{
    WriteableBitmap? frameBitmap, nextBitmap, gameBitmap, miniBitmap, nextSecondaryBitmap;
    Button projection = null!;
    Renderer? secondRenderer;
    DirectView? directView;
    void ToggleDirect()
    {
        if (directView != null)
        {
            directView.Dispose(); directView = null;
            gameImage.Source = gameBitmap;
            Log("游戏视口已切回兼容显示");
            return;
        }
        if (renderer.IsSoftware) { Log("软件渲染使用兼容显示"); return; }
        try
        {
            directView = new DirectView(this);
            ShowPane(Pane.Game);
            Log("游戏视口已启用 GPU 直显与独立渲染线程");
        }
        catch (Exception ex) { Log("无法启用直显  ·  " + ex.GetBaseException().Message); }
    }
    readonly Grid gameScreen = new() { Background = B(Dark), Focusable = true, ClipToBounds = true };
    readonly Image gameImage = new() { Stretch = Stretch.Fill, IsHitTestVisible = false };
    readonly Grid miniView = new() { HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Bottom, Margin = new(16), IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    readonly Image miniImage = new() { Stretch = Stretch.Fill };
    readonly TextBlock miniName = Text("", Fg, 11).Margin(6);
    double previousGame;
    float lastSurfaceTime;
    event Action? OnFrame;
    double previous, fpsStart;
    TimeSpan? previousTick;
    MouseButton capturedButton;
    bool numbersDirty;
    int count;
    Point last;
    string mouseAction = "";
    Vector3 pivot;
    int axis;
    Vector along;
    bool moved;
    static readonly string[] axisColors = ["#F07869", "#7FCE86", "#6CA4FF"];
    static readonly Vector3[] axes = [Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ];
    double overlayWidth, overlayHeight;
    Matrix4x4 lastVp;
    Vector3 lastPivot;

    UIElement BuildScreen()
    {
        grid = Tool("grid", "网格  G", ToggleGrid);
        shadow = Tool("sun", "实时阴影", () => { Remember(); scene.Shadows = !scene.Shadows; UpdateToolbar(); RebuildInspector(); });
        mode = Btn("着色", "切换实体 / 线框", ToggleWire);
        projection = Btn("透视", "透视 / 正交视图  O", ToggleProjection);
        perf = Tool("bars", "性能监控", () => { statsBox.Visibility = statsBox.IsVisible ? Visibility.Collapsed : Visibility.Visible; UpdateToolbar(); });
        var actions = Row(projection, mode, Line(), BuildTransformControls(), Line(), grid, shadow, perf, Line(), Tool("target", "重置场景视角  Home", Home),
            Tool("expand", "最大化视口  Shift+空格", () => ToggleZoom(Pane.Scene))).Margin(4);
        gameScreen.Children.Add(gameImage);
        gameScreen.Children.Add(gameUI);
        gameScreen.Children.Add(gameSurface);
        miniView.Children.Add(miniImage);
        var miniCaption = Box(miniName, "#B0141414", 22);
        miniCaption.VerticalAlignment = VerticalAlignment.Top;
        miniView.Children.Add(miniCaption);
        gameScreen.MouseDown += (_, _) => SetView(true);
        RenderOptions.SetBitmapScalingMode(gameImage, BitmapScalingMode.Linear);
        screen.Children.Add(viewport); screen.Children.Add(sceneUI); screen.Children.Add(overlay);
        overlay.Children.Add(rectOutline);
        screen.Children.Add(miniView);
        overlay.Children.Add(marquee); overlay.Children.Add(vertexMarker);
        Panel.SetZIndex(vertexMarker, 5);
        statsBox = Box(Row(Icon("bars", "#89D9A2", 14), stats.Margin(7, 0, 0)).Margin(9), "#CC141414", 25, 4).Margin(12);
        statsBox.HorizontalAlignment = HorizontalAlignment.Left; statsBox.VerticalAlignment = VerticalAlignment.Bottom; statsBox.IsHitTestVisible = false;
        screen.Children.Add(statsBox);
        RenderOptions.SetBitmapScalingMode(viewport, BitmapScalingMode.Linear);
        screen.MouseDown += PointerDown; screen.MouseMove += PointerMoved;
        screen.MouseLeave += (_, _) => { hotCompass = hotHandle = -1; overlayWidth = -1; };
        screen.MouseUp += (_, e) =>
        {
            if (e.ChangedButton != capturedButton || !screen.IsMouseCaptured) return;
            var point = e.GetPosition(screen);
            bool context = mouseAction == "fly" && !playing && !moved && !ExceedsDragThreshold(point);
            if (mouseAction == "select") CompleteMarquee(point);
            screen.ReleaseMouseCapture();
            e.Handled = true;
            if (context) SceneContextMenu(PickSceneObject(point));
        };
        screen.LostMouseCapture += (_, _) =>
        {
            if (mouseAction == "edit") EndHandleDrag();
            if (mouseAction == "canvas") EndCanvasDrag(true);
            marquee.Visibility = vertexMarker.Visibility = Visibility.Collapsed;
            sourceVertices = null; indexedSelection = null; overlayWidth = -1;
            mouseAction = ""; screen.Cursor = null;
            if (numbersDirty) { SyncNumbers(); numbersDirty = false; }
        };
        screen.MouseWheel += (_, e) =>
        {
            if (gameView) SetView(false);
            if (screen.IsMouseCaptured) return;
            if (camera.Orthographic)
            {
                var point = e.GetPosition(screen);
                var before = RayOriginAt(point);
                camera.OrthoHeight = Math.Clamp(camera.OrthoHeight * MathF.Pow(.85f, e.Delta / 120f), .015f, camera.FarPlane);
                camera.Position += before - RayOriginAt(point);
            }
            else if (SceneUiView().TryProject(selected, out var quad) && quad.Visible)
            {
                var ray = RayAt(e.GetPosition(screen));
                float depth = Vector3.Dot(quad.WorldCenter - camera.Position, camera.Forward);
                float target = Math.Clamp(depth * MathF.Pow(.85f, e.Delta / 120f), .06f, camera.FarPlane * .9f);
                camera.Position += ray * ((depth - target) / Vector3.Dot(camera.Forward, ray));
            }
            else camera.Position += camera.Forward * (e.Delta / 120f) * (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 1.2f : .48f);
            screen.Focus();
            e.Handled = true;
        };
        return actions;
    }

    void UpdateToolbar()
    {
        sceneTitle.Text = SceneLabel + "     ·     " + (project?.Name ?? "CuiGuang Studio");
        undo.IsEnabled = !playing && past.Count > 0; redo.IsEnabled = !playing && future.Count > 0;
        play.Content = Icon(playing ? "stop" : "play", playing ? "#FF776E" : "#72DD7E", 18);
        pause.IsEnabled = step.IsEnabled = playing;
        Highlight(pause, paused || BlueprintWatch.Local.Paused);
        if(BlueprintWatch.Local.Banner is {} debug) sceneTitle.Text = debug;
        for (int i = 0; i < tools.Length; i++)
        {
            tools[i].Background = B(i == tool && !gameView ? FocusBlue : "Transparent");
        }
        Highlight(grid, showGrid); Highlight(shadow, scene.Shadows); Highlight(perf, statsBox.Visibility == Visibility.Visible);
        shadow.Content = Icon("sun", scene.Shadows ? Accent : Soft, 17);
        projection.Content = Row(Icon("camera", Soft, 15), Text(camera.Orthographic ? "正交" : "透视").Margin(5, 0, 0));
        mode.Content = Row(Icon(wireframe ? "sphere" : "material", Soft, 15), Text(wireframe ? "线框" : "着色").Margin(5, 0, 0));
        overlayWidth = -1;
    }

    void SetTool(int value) { tool = value; SetView(false); }
    void SetView(bool value) => ShowPane(value ? Pane.Game : Pane.Scene);
    void Home() { camera.Match(MainCamera); SetView(false); }
    void ToggleGrid() { showGrid = !showGrid; SetView(false); }
    void ToggleWire() { wireframe = !wireframe; SetView(false); }
    void FocusObject()
    {
        if (selected.Source == World.Camera && SelectedObjects.Count == 1) { Home(); return; }
        if (SelectedObjects.Count == 1 && selected.Get<RectTransformComponent>() != null)
        {
            SetView(false);
            var view = SceneUiView();
            if (view.TryProject(selected, out var quad))
            {
                view.Frame(camera, quad);
                return;
            }
        }
        var (center, r) = SelectionBounds();
        camera.Position = center - camera.Forward * Math.Clamp(r * 2.3f, 1, 75);
        if (camera.Orthographic) camera.OrthoHeight = Math.Clamp(r * 2.4f, .015f, 300);
        SetView(false);
    }

    void ToggleProjection()
    {
        var center = SelectionBounds().Center;
        float distance = Vector3.Dot(center - camera.Position, camera.Forward);
        if (distance <= .05f) distance = 8;
        float span = 2 * MathF.Tan(FlyCamera.Fov / 2);
        if (camera.Orthographic) camera.Position += camera.Forward * (distance - camera.OrthoHeight / span);
        else camera.OrthoHeight = Math.Clamp(distance * span, .015f, camera.FarPlane);
        camera.Orthographic = !camera.Orthographic;
        overlayWidth = -1;
        SetView(false);
    }

    void CompassClick(int handle)
    {
        if (handle == 6) { ToggleProjection(); return; }
        var center = SelectionBounds().Center;
        float distance = Math.Clamp(Vector3.Distance(center, camera.Position), 1, camera.FarPlane * .8f);
        var direction = axes[handle % 3] * (handle < 3 ? -1 : 1);
        camera.Look(direction.Y != 0 ? 0 : MathF.Atan2(direction.X, -direction.Z),
            MathF.Asin(direction.Y));
        camera.Position = center - direction * distance;
        hotCompass = -1; overlayWidth = -1;
    }

    void PointerDown(object sender, MouseButtonEventArgs e)
    {
        screen.Focus();
        if (screen.IsMouseCaptured) return;
        if (gameView) SetView(false);
        capturedButton = e.ChangedButton;
        last = pressPoint = e.GetPosition(screen);
        pressKeys = Keyboard.Modifiers; pressCount = e.ClickCount;
        moved = false;
        int face = compass.CompassHit(last);
        if (capturedButton == MouseButton.Left && face >= 0)
        {
            CompassClick(face); e.Handled = true; return;
        }
        if (e.ChangedButton == MouseButton.Right) mouseAction = "fly";
        else if (e.ChangedButton == MouseButton.Middle || tool == 1) mouseAction = "pan";
        else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
        {
            pivot = SelectionBounds().Center;
            mouseAction = "orbit";
        }
        else
        {
            var handle = manipulator.HandleHit(last, tool);
            // Pull the centre along the UI plane. The arrows still move
            // individual world or local axes, including the depth axis.
            if (tool == 2 && handle == 3 && EditingCanvas) handle = -1;
            if (tool == 2 && Keyboard.IsKeyDown(Key.V) && FindSourceVertex(last) is { } vertex)
                BeginHandleDrag(3, last, vertex.World);
            else if (handle >= 0) BeginHandleDrag(handle, last);
            else if (!BeginCanvasDrag(last)) mouseAction = "select";
        }
        screen.Cursor = mouseAction switch { "pan" => Cursors.Hand, "select" => Cursors.Arrow, _ => Cursors.SizeAll };
        if (!screen.CaptureMouse()) { canvasDrag = null; handleDrag = null; mouseAction = ""; screen.Cursor = null; }
        e.Handled = true;
    }

    bool ExceedsDragThreshold(Point point) =>
        Math.Abs(point.X - pressPoint.X) >= SystemParameters.MinimumHorizontalDragDistance ||
        Math.Abs(point.Y - pressPoint.Y) >= SystemParameters.MinimumVerticalDragDistance;

    void PointerMoved(object sender, MouseEventArgs e)
    {
        var point = e.GetPosition(screen);
        if (!screen.IsMouseCaptured || mouseAction == "")
        {
            int compassHit = compass.CompassHit(point), handle = manipulator.HandleHit(point, tool);
            if (hotCompass == compassHit && hotHandle == handle) return;
            hotHandle = handle; hotCompass = compassHit; overlayWidth = -1;
            screen.Cursor = compassHit >= 0 ? Cursors.Hand : handle >= 0 ? Cursors.SizeAll : null;
            return;
        }
        // Don't nudge the camera while the right button may still be a click.
        if (mouseAction == "fly" && !moved)
        {
            if (!ExceedsDragThreshold(point)) return;
            moved = true;
        }
        Vector delta = point - last; last = point;
        ApplyPointerDelta(delta);
    }

    void ApplyPointerDelta(Vector delta)
    {
        float dx = (float)delta.X, dy = (float)delta.Y;
        var up = camera.Up;
        switch (mouseAction)
        {
            case "fly":
                var speed = .004f * preferences.LookSensitivity;
                camera.Look(camera.Yaw + dx * speed, camera.Pitch + (preferences.InvertY ? dy : -dy) * speed);
                break;
            case "pan": camera.Position += (-camera.Right * dx + up * dy) *
                (SceneUiView().TryProject(selected, out var quad) && quad.Visible ? UnitsPerPixel(quad.WorldCenter) :
                    camera.Orthographic ? camera.OrthoHeight / (float)screen.ActualHeight : .011f); break;
            case "orbit":
                var distance = Vector3.Distance(camera.Position, pivot);
                camera.Look(camera.Yaw - dx * .005f, camera.Pitch + dy * .005f);
                camera.Position = pivot - camera.Forward * distance; break;
            case "select": MarqueePreview(last); break;
            case "edit": DragHandle(delta); break;
            case "canvas": DragCanvas(last); break;
        }
    }

    void Input(float delta)
    {
        VertexHover();
        if (mouseAction != "fly") return;
        Vector3 dir = default;
        if (Keyboard.IsKeyDown(Key.W)) dir += camera.Forward;
        if (Keyboard.IsKeyDown(Key.S)) dir -= camera.Forward;
        if (Keyboard.IsKeyDown(Key.D)) dir += camera.Right;
        if (Keyboard.IsKeyDown(Key.A)) dir -= camera.Right;
        if (Keyboard.IsKeyDown(Key.E)) dir += Vector3.UnitY;
        if (Keyboard.IsKeyDown(Key.Q)) dir -= Vector3.UnitY;
        if (dir != default)
        {
            moved = true;
            float speed = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 12 : 4;
            if (SceneUiView().TryProject(selected, out var quad) && quad.Visible)
                speed *= Math.Max(1, UnitsPerPixel(quad.WorldCenter) * 80);
            camera.Position += Vector3.Normalize(dir) * speed * delta;
        }
    }

    void Advance(float dt)
    {
        if (!playing) { sceneTime += dt; return; }
        if (playback != null && playbackIndex >= playback.Frames.Count)
        {
            TogglePlay(); Log("回放完成，已还原编辑场景"); return;
        }
        SampleGame(ref dt);
        sceneTime += dt;
        session!.Step(dt);
        if (session.RestartRequested && !BlueprintWatch.Local.Paused) { BeginGame(); RefreshAll(); }
        else RefreshPlayHierarchy();
        if (selected.Components.Count != 0 && Keyboard.FocusedElement is not TextBox) SyncNumbers();
    }

    // The span is valid only while WPF's back buffer is locked. The renderer
    // copies directly into it and never retains a pointer past this call.
    static unsafe bool TryPresent(Renderer renderer, Image viewport, WriteableBitmap target,
        MotionStats? counters, out Renderer.PresentedFrame ready)
    {
        ready = default;
        if (!renderer.HasPendingFrame) return false;
        if (!target.TryLock(new Duration(TimeSpan.Zero)))
        {
            if (counters != null) counters.BitmapBusy++;
            return false;
        }
        try
        {
            int stride = target.BackBufferStride;
            var pixels = new Span<byte>(target.BackBuffer.ToPointer(), checked(stride * target.PixelHeight));
            if (!renderer.TryReadLatest(pixels, stride, out ready))
            {
                if (counters != null) counters.GpuBusy++;
                return false;
            }
            target.AddDirtyRect(new Int32Rect(0, 0, target.PixelWidth, target.PixelHeight));
        }
        finally { target.Unlock(); }
        if (viewport.Source != target) viewport.Source = target;
        return true;
    }

    GameObject? UpdateCameraPreview(bool editing, bool showGame, double width, double height)
    {
        // Keep the 16:9 inset below half the scene size in either direction.
        double unit = Math.Floor(Math.Min(16, Math.Min(width / 32, height / 18)));
        if (!editing || showGame || unit < 8 || !World.IsCamera(selected))
        {
            miniView.Visibility = Visibility.Collapsed;
            return null;
        }
        miniView.Width = 16 * unit;
        miniView.Height = 9 * unit;
        miniName.Text = selected.Name;
        miniView.Visibility = Visibility.Visible;
        return selected;
    }

    string? lastBlueprintBanner;
    void Draw(object? sender, EventArgs args)
    {
        if (closingWorkspace || WindowState == WindowState.Minimized) return;
        if (sceneRenderer == null && !playing && !screen.IsVisible && !gameScreen.IsVisible) return;
        // WPF may call Rendering more than once for a single display time. A fixed
        // wall-clock cutoff can also accidentally discard the tick after a slow frame.
        var tick = ((RenderingEventArgs)args).RenderingTime;
        if (previousTick == tick) return;
        double now = timer.Elapsed.TotalSeconds;
        if (sceneRenderer?.IsSoftware == true && now - previous < .06 && previous > 0) return;
        float dt = previousTick is { } lastTick ? (float)Math.Clamp((tick - lastTick).TotalSeconds, 0, .08) : 0;
        previousTick = tick;
        previous = now;
        Input(dt);
        try
        {
            BlueprintWatch.Local.Tick(Environment.TickCount64);
            if (!paused && !BlueprintWatch.Local.Paused) Advance(dt);
            if(lastBlueprintBanner!=BlueprintWatch.Local.Banner)
            {
                lastBlueprintBanner=BlueprintWatch.Local.Banner;
                UpdateToolbar();
                if(lastBlueprintBanner!=null) Log(lastBlueprintBanner);
            }
        }
        catch (Exception ex) { if (playing) TogglePlay(); Report(ex); return; }
        if (sceneRenderer != null) RecordPerformance(now);
        if (numbersDirty && inspector.IsVisible) { SyncNumbers(); numbersDirty = false; }
        try
        {
            bool editing = screen.IsVisible && screen.ActualWidth > 1 && screen.ActualHeight > 1;
            bool showGame = gameScreen.IsVisible && gameScreen.ActualWidth > 1 && gameScreen.ActualHeight > 1;
            DrawCanvasPreview(editing, showGame);
            var previewCamera = UpdateCameraPreview(editing, showGame, screen.ActualWidth, screen.ActualHeight);
            if (editing)
                RenderView(renderer, screen, viewport, ref frameBitmap, ref nextBitmap, false, now);
            // When both views are visible, give the working camera priority.
            if ((showGame && (!editing || now - previousGame >= .030)) || (previewCamera != null && miniView.ActualWidth > 1 && now - previousGame >= .07))
            {
                previousGame = now;
                gameCamera.Match(previewCamera ?? MainCamera,(int)gameScreen.ActualWidth,(int)gameScreen.ActualHeight);
                if (showGame && playing) gameSurface.Draw(gameCamera, paused || BlueprintWatch.Local.Paused ? 0 : Math.Clamp(sceneTime - lastSurfaceTime, 0, .1f));
                if (showGame && directView != null)
                {
                    try
                    {
                        var factor = Math.Min(VisualTreeHelper.GetDpi(gameScreen).DpiScaleX,
                            Math.Min(1920/gameScreen.ActualWidth,1080/gameScreen.ActualHeight));
                        int w = Math.Max(2,(int)Math.Round(gameScreen.ActualWidth*factor));
                        int h = Math.Max(2,(int)Math.Round(gameScreen.ActualHeight*factor));
                        gameCamera.Match(MainCamera,w,h);
                        var sun = Light;
                        directView.Draw(gameImage,scene,new(w,h,gameCamera.View,gameCamera.Projection((float)w/h),
                            gameCamera.Position,World.Sun(sun),sun.ActiveInHierarchy ? scene.SunIntensity : 0,
                            sceneTime,scene.Shadows,false,false,null) { AssetRoot = ProjectRoot, Pipeline = renderPipeline },
                            playing ? gameSurface.SceneEffects : null, playing ? gameSurface : null);
                    }
                    catch (Exception ex) { ToggleDirect(); Log("直显已停用  ·  " + ex.GetBaseException().Message); }
                }
                else
                {
                    secondRenderer ??= new Renderer(renderer.IsSoftware);
                    if (previewCamera != null)
                        RenderView(secondRenderer, miniView, miniImage, ref miniBitmap, ref nextSecondaryBitmap, true, now);
                    else
                        RenderView(secondRenderer, gameScreen, gameImage, ref gameBitmap, ref nextSecondaryBitmap, true, now);
                }
                lastSurfaceTime = sceneTime;
            }
        }
        catch (Exception ex) { CompositionTarget.Rendering -= Draw; Report(ex); }
    }

    void RenderView(Renderer device, Grid surface, Image image, ref WriteableBitmap? front,
        ref WriteableBitmap? back, bool game, double now)
    {
        var dpi = VisualTreeHelper.GetDpi(surface);
        double factor = Math.Min(dpi.DpiScaleX, Math.Min((device.IsSoftware ? 800 : 1920) / surface.ActualWidth,
            (device.IsSoftware ? 450 : 1080) / surface.ActualHeight));
        int w = Math.Max(2, (int)Math.Round(surface.ActualWidth * factor));
        int h = Math.Max(2, (int)Math.Round(surface.ActualHeight * factor));
        Renderer.PresentedFrame ready = default;
        var counters = game ? null : motionStats;
        if (counters != null) counters.Ticks++;
        bool presented = false;
        // Retain the displayed image while a resized frame is still rendering.
        if (back == null || w != back.PixelWidth || h != back.PixelHeight)
            back = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgra32, null);
        else if (TryPresent(device, image, back, counters, out ready))
        {
            var spare = front;
            front = back;
            back = spare != null && w == spare.PixelWidth && h == spare.PixelHeight
                ? spare : new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgra32, null);
            presented = true;
        }

        var cam = game ? gameCamera : camera;
        if (game) cam.Match(surface == miniView ? selected : MainCamera,w,h);
        var light = Light;
        var viewScene = game ? scene : PreviewScene();
        var data = new RenderFrame(w, h, cam.View, cam.Projection((float)w / h), cam.Position, World.Sun(light),
            light.ActiveInHierarchy ? scene.SunIntensity : 0, sceneTime, scene.Shadows,
            !game && wireframe, !game && showGrid, game ? null : preview?.Model ?? selected)
            { AssetRoot = ProjectRoot, Pipeline = renderPipeline, CameraOverride = surface == miniView ? selected : null };
        if (!game && preview == null) data = data with { Selection = SelectedObjects };
        var particles = game && playing && surface == gameScreen ? gameSurface.SceneEffects : null;
        if (game && playing && surface == gameScreen) gameSurface.SubmitVideos(device.VideoTextures);
        if (!device.TrySubmit(viewScene, data, particles) && counters != null) counters.QueueFull++;
        if (!presented || game) return;
        var shown = ready.Frame;
        UpdateHandles(shown.View * shown.Projection, shown.Selected == selected ? ready.Pivot : null);
        count++;
        if (now - fpsStart >= .5 || stats.Text == "")
        {
            var fps = now - fpsStart >= .5 ? (count / (now - fpsStart)).ToString("F0") : "–";
            stats.Text = $"{fps} FPS     ·     {ready.VisibleTriangles / 1000.0:0.#}k 三角形     ·     {w} × {h}";
            count = 0; fpsStart = now;
        }
        OnFrame?.Invoke();
    }
}
