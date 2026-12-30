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
    WriteableBitmap? frameBitmap, nextBitmap, gameBitmap, nextGameBitmap;
    Renderer? secondRenderer;
    readonly Grid gameScreen = new() { Background = B(Dark), Focusable = true, ClipToBounds = true };
    readonly Image gameImage = new() { Stretch = Stretch.Fill, IsHitTestVisible = false };
    double previousGame;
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
    readonly List<(Point origin, Point end, int axis)> handles = [];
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
        perf = Tool("bars", "性能监控", () => { statsBox.Visibility = statsBox.IsVisible ? Visibility.Collapsed : Visibility.Visible; UpdateToolbar(); });
        var actions = Row(mode, Line(), grid, shadow, perf, Line(), Tool("target", "重置场景视角  Home", Home),
            Tool("expand", "最大化视口  Shift+空格", () => ToggleZoom(Pane.Scene))).Margin(4);
        gameScreen.Children.Add(gameImage);
        gameScreen.MouseDown += (_, _) => SetView(true);
        RenderOptions.SetBitmapScalingMode(gameImage, BitmapScalingMode.Linear);
        screen.Children.Add(viewport); screen.Children.Add(overlay);
        statsBox = Box(Row(Icon("bars", "#89D9A2", 14), stats.Margin(7, 0, 0)).Margin(9), "#C3171A21", 25, 4).Margin(12);
        statsBox.HorizontalAlignment = HorizontalAlignment.Left; statsBox.VerticalAlignment = VerticalAlignment.Bottom; statsBox.IsHitTestVisible = false;
        screen.Children.Add(statsBox);
        RenderOptions.SetBitmapScalingMode(viewport, BitmapScalingMode.Linear);
        screen.MouseDown += PointerDown; screen.MouseMove += PointerMoved;
        screen.MouseUp += (_, e) =>
        {
            if (e.ChangedButton == capturedButton && screen.IsMouseCaptured) screen.ReleaseMouseCapture();
        };
        screen.LostMouseCapture += (_, _) =>
        {
            mouseAction = ""; screen.Cursor = null;
            if (numbersDirty) { SyncNumbers(); numbersDirty = false; }
        };
        screen.MouseWheel += (_, e) =>
        {
            if (gameView) SetView(false);
            camera.Position += camera.Forward * (e.Delta / 120f) * (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 1.2f : .48f);
            screen.Focus();
        };
        return actions;
    }

    void UpdateToolbar()
    {
        sceneTitle.Text = SceneLabel + "   /   CuiGuang Studio";
        undo.IsEnabled = !playing && past.Count > 0; redo.IsEnabled = !playing && future.Count > 0;
        play.Content = Icon(playing ? "stop" : "play", playing ? Accent : Fg, 16); play.Background = B(playing ? Active : "#393D45");
        pause.IsEnabled = step.IsEnabled = playing; pause.Background = B(paused ? Active : "#393D45");
        for (int i = 0; i < tools.Length; i++)
        {
            Highlight(tools[i], i == tool && !gameView);
            if (tools[i].Content is Viewbox old && old.Child is Grid g && g.Children[0] is System.Windows.Shapes.Path path)
                path.Stroke = B(i == tool && !gameView ? Accent : Fg);
        }
        Highlight(grid, showGrid); Highlight(shadow, scene.Shadows); Highlight(perf, statsBox.Visibility == Visibility.Visible);
        shadow.Content = Icon("sun", scene.Shadows ? Accent : Soft, 17);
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
        if (selected.Source == World.Camera) { Home(); return; }
        var (center, r) = scene.BoundsOf(selected);
        camera.Position = center - camera.Forward * Math.Clamp(r * 2.3f, 1, 75);
        SetView(false);
    }

    void PointerDown(object sender, MouseButtonEventArgs e)
    {
        screen.Focus();
        if (screen.IsMouseCaptured) return;
        if (gameView) SetView(false);
        capturedButton = e.ChangedButton;
        last = e.GetPosition(screen);
        moved = false;
        if (e.ChangedButton == MouseButton.Right) mouseAction = "fly";
        else if (e.ChangedButton == MouseButton.Middle || tool == 1) mouseAction = "pan";
        else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
        {
            pivot = scene.BoundsOf(selected).Center;
            mouseAction = "orbit";
        }
        else
        {
            foreach (var h in handles)
            {
                Vector ab = h.end - h.origin;
                if (ab.LengthSquared < 4) continue;
                var closest = h.origin + Math.Clamp((last - h.origin) * ab / ab.LengthSquared, 0, 1) * ab;
                if ((last - closest).Length > 9) continue;
                axis = h.axis; along = ab; along.Normalize(); mouseAction = "edit"; break;
            }
            if (mouseAction != "edit")
            {
                var ray = RayAt(last);
                var obj = World.Pick(scene, camera.Position, ray);
                if (obj != null) { Select(obj); if (e.ClickCount == 2) FocusObject(); }
                return;
            }
        }
        screen.Cursor = mouseAction == "pan" ? Cursors.Hand : Cursors.SizeAll;
        if (!screen.CaptureMouse()) { mouseAction = ""; screen.Cursor = null; }
        e.Handled = true;
    }

    void PointerMoved(object sender, MouseEventArgs e)
    {
        if (!screen.IsMouseCaptured || mouseAction == "") return;
        var point = e.GetPosition(screen);
        Vector delta = point - last; last = point;
        ApplyPointerDelta(delta);
    }

    void ApplyPointerDelta(Vector delta)
    {
        float dx = (float)delta.X, dy = (float)delta.Y;
        var up = Vector3.Cross(camera.Right, camera.Forward);
        switch (mouseAction)
        {
            case "fly": camera.Look(camera.Yaw + dx * .004f, camera.Pitch - dy * .004f); break;
            case "pan": camera.Position += (-camera.Right * dx + up * dy) * .011f; break;
            case "orbit":
                var distance = Vector3.Distance(camera.Position, pivot);
                camera.Look(camera.Yaw - dx * .005f, camera.Pitch + dy * .005f);
                camera.Position = pivot - camera.Forward * distance; break;
            case "edit":
                if (delta.Length < .001) break;
                if (!moved) { Remember(); moved = true; }
                float amount = (float)(along * delta);
                if (tool == 2)
                {
                    var world = selected.WorldPosition;
                    selected.TrySetWorldPosition(world + axes[axis] * (amount * .0018f * Math.Max(1, Vector3.Distance(world, camera.Position))));
                }
                if (tool == 3) selected.Rotation += axes[axis] * amount * .75f;
                if (tool == 4) selected.Scale = Vector3.Max(new Vector3(.001f), selected.Scale + axes[axis] * amount * .012f);
                // Several pointer samples can arrive before one composition tick.
                numbersDirty = true;
                break;
        }
    }

    void Input(float delta)
    {
        if (mouseAction != "fly") return;
        Vector3 dir = default;
        if (Keyboard.IsKeyDown(Key.W)) dir += camera.Forward;
        if (Keyboard.IsKeyDown(Key.S)) dir -= camera.Forward;
        if (Keyboard.IsKeyDown(Key.D)) dir += camera.Right;
        if (Keyboard.IsKeyDown(Key.A)) dir -= camera.Right;
        if (Keyboard.IsKeyDown(Key.E)) dir += Vector3.UnitY;
        if (Keyboard.IsKeyDown(Key.Q)) dir -= Vector3.UnitY;
        if (dir != default) camera.Position += Vector3.Normalize(dir) * (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 12 : 4) * delta;
    }

    void Advance(float dt)
    {
        sceneTime += dt;
        if (!playing) return;
        scene.Update(dt);
        if (selected.Components.Count != 0 && Keyboard.FocusedElement is not TextBox) SyncNumbers();
    }

    // The span is valid only while WPF's back buffer is locked. The renderer
    // copies directly into it and never retains a pointer past this call.
    static unsafe bool TryPresent(Renderer renderer, Image viewport, WriteableBitmap target, out Renderer.PresentedFrame ready)
    {
        ready = default;
        if (!renderer.HasPendingFrame || !target.TryLock(new Duration(TimeSpan.Zero))) return false;
        try
        {
            int stride = target.BackBufferStride;
            var pixels = new Span<byte>(target.BackBuffer.ToPointer(), checked(stride * target.PixelHeight));
            if (!renderer.TryReadLatest(pixels, stride, out ready)) return false;
            target.AddDirtyRect(new Int32Rect(0, 0, target.PixelWidth, target.PixelHeight));
        }
        finally { target.Unlock(); }
        if (viewport.Source != target) viewport.Source = target;
        return true;
    }

    void Draw(object? sender, EventArgs args)
    {
        if (WindowState == WindowState.Minimized) return;
        // WPF may call Rendering more than once for a single display time. A fixed
        // wall-clock cutoff can also accidentally discard the tick after a slow frame.
        var tick = ((RenderingEventArgs)args).RenderingTime;
        if (previousTick == tick) return;
        double now = timer.Elapsed.TotalSeconds;
        if (renderer.IsSoftware && now - previous < .06 && previous > 0) return;
        float dt = previousTick is { } lastTick ? (float)Math.Clamp((tick - lastTick).TotalSeconds, 0, .08) : 0;
        previousTick = tick;
        previous = now;
        Input(dt);
        if (!paused) Advance(dt);
        if (numbersDirty) { SyncNumbers(); numbersDirty = false; }
        try
        {
            bool editing = screen.IsVisible && screen.ActualWidth > 1 && screen.ActualHeight > 1;
            bool showGame = gameScreen.IsVisible && gameScreen.ActualWidth > 1 && gameScreen.ActualHeight > 1;
            if (editing)
                RenderView(renderer, screen, viewport, ref frameBitmap, ref nextBitmap, false, now);
            // When both views are visible, give the working camera priority.
            if (showGame && (!editing || now - previousGame >= .030))
            {
                previousGame = now;
                secondRenderer ??= new Renderer(renderer.IsSoftware);
                gameCamera.Match(MainCamera);
                RenderView(secondRenderer, gameScreen, gameImage, ref gameBitmap, ref nextGameBitmap, true, now);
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
        bool presented = false;
        // Retain the displayed image while a resized frame is still rendering.
        if (back == null || w != back.PixelWidth || h != back.PixelHeight)
            back = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgra32, null);
        else if (TryPresent(device, image, back, out ready))
        {
            var spare = front;
            front = back;
            back = spare != null && w == spare.PixelWidth && h == spare.PixelHeight
                ? spare : new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgra32, null);
            presented = true;
        }

        var cam = game ? gameCamera : camera;
        var light = Light;
        var viewScene = game ? scene : PreviewScene();
        var data = new RenderFrame(w, h, cam.View, cam.Projection((float)w / h), cam.Position, World.Sun(light),
            light.ActiveInHierarchy ? scene.SunIntensity : 0, sceneTime, scene.Shadows && light.ActiveInHierarchy,
            !game && wireframe, !game && showGrid, game ? null : preview?.Model ?? selected);
        device.TrySubmit(viewScene, data);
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
