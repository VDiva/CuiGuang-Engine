using System.Diagnostics;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CuiGuang.Core;
using CuiGuang.PlayKit.Effects;
using CuiGuang.Rendering;

namespace CuiGuang.PlayKit;

// Keep project paths within the active editor instead of exposing them as OS drag data.
internal static class ArtAssetDrag
{
    [field: ThreadStatic] internal static string? Path { get; set; }
}

/// <summary>A lazy, isolated renderer. Never writes preview state back to the project scene.</summary>
internal sealed partial class EnginePreview : Grid
{
    readonly Image current = new() { Stretch = Stretch.Uniform };
    readonly Image reference = new() { Stretch = Stretch.Uniform };
    readonly TextBlock stats = new()
    {
        Margin = new(6), Padding = new(5, 2, 5, 2), Foreground = Brushes.White,
        Background = new SolidColorBrush(Color.FromArgb(176, 23, 26, 32)),
        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom,
        FontSize = 11, TextWrapping = TextWrapping.Wrap
    };
    readonly DispatcherTimer refresh;
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly SceneParticles particles = new();
    readonly bool fx;
    Renderer? renderer;
    Scene scene = new();
    GameObject? model;
    Vector3 focus;
    float radius, yaw, pitch, zoom = 1, lightAngle = -.65f;
    float seconds, sun = 3.5f;
    float? surfaceTime;
    internal void SetSurfaceTime(float? time){surfaceTime=time;Request();}
    Point last;
    double samplingMs;
    internal FxStats SampleStats => particles.PreviewStats;
    internal int ParticleCount => particles.Items.Count;
    internal double SamplingMs => samplingMs;
    MaterialAsset? asset;
    MaterialSlot? slot;
    WriteableBitmap? frame;
    bool dirty, inContext, animate, failed, starting, captureNext;
    int slotIndex, lastSlot = -1;
    MaterialSlot? lastSurface;
    public Func<(Scene Scene, GameObject Target)>? SceneSource { get; set; }
    public bool ShowGrid { get; set; }
    public bool Comparing => reference.Source != null;

    public EnginePreview(bool particlesMode)
    {
        fx = particlesMode;
        Visibility = Visibility.Collapsed;
        Background = new SolidColorBrush(Color.FromRgb(26, 29, 35));
        ClipToBounds = true;
        Cursor = Cursors.SizeAll;
        Children.Add(current);
        Children.Add(reference);
        Children.Add(stats);
        refresh = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(42) };
        refresh.Tick += (_, _) => Draw();
        IsVisibleChanged += (_, _) => { if (IsVisible) Request(); else refresh.Stop(); };
        Unloaded += (_, _) => { refresh.Stop(); renderer?.Dispose(); renderer = null; };
        Loaded += (_, _) => Request();
        SizeChanged += (_, _) => { ClipReference(); Request(); };
        MouseDown += (_, e) =>
        {
            last = e.GetPosition(this);
            if (e.ClickCount == 2) Reset();
            CaptureMouse();
            e.Handled = true;
        };
        MouseUp += (_, _) => ReleaseMouseCapture();
        MouseMove += (_, e) =>
        {
            if (!IsMouseCaptured) return;
            var p = e.GetPosition(this);
            if (e.RightButton == MouseButtonState.Pressed) lightAngle += (float)(p.X - last.X) * .012f;
            else
            {
                yaw -= (float)(p.X - last.X) * .01f;
                pitch = Math.Clamp(pitch + (float)(p.Y - last.Y) * .01f, -1.53f, 1.53f);
            }
            last = p;
            Request();
        };
        MouseWheel += (_, e) => { zoom = Math.Clamp(zoom * MathF.Pow(.9f, e.Delta / 120f), .16f, 8); Request(); e.Handled = true; };
        ToolTip = "左键环绕，右键调整光向，滚轮缩放，双击复位";
    }

    public void Reset()
    {
        failed = false;
        yaw = fx ? .31f : .37f;
        pitch = fx ? .44f : .22f;
        lightAngle = -.65f;
        zoom = 1;
        Request();
    }

    public void Studio(GameObject? shape = null)
    {
        scene = new Scene();
        model = shape;
        inContext = false;
        if (model != null)
        {
            scene.Objects.Add(model);
            (focus, radius) = model.Bounds();
            radius = Math.Max(.02f, radius);
        }
        else { focus = new(0, .85f, 0); radius = 3.2f; }
        SetLight(fx ? 2 : 0);
        SurfaceChanged();
    }

    public void SetLight(int index)
    {
        var env = scene.Objects.Select(o => o.Get<EnvironmentComponent>()).FirstOrDefault(e => e != null);
        if (env == null)
        {
            var owner = new GameObject("预览环境");
            env = owner.Add(new EnvironmentComponent());
            scene.Objects.Add(owner);
        }
        (sun, env.SkyBrightness, env.Ambient, env.SunRadiance) = index switch
        {
            1 => (4f, .72f, .75f, new Vector3(1, .64f, .33f)),
            2 => (1f, .035f, .18f, new Vector3(.45f, .6f, 1)),
            _ => (3.5f, 1f, 1f, Vector3.One)
        };
        Request();
    }

    public void UseSelection()
    {
        if (SceneSource == null) throw new InvalidOperationException("请先在场景里选择对象。");
        var snapshot = SceneSource();
        if (!fx && snapshot.Target.Meshes.Count == 0) throw new InvalidOperationException("请选择带网格的场景对象。");
        scene = snapshot.Scene;
        model = snapshot.Target;
        inContext = true;
        (focus, radius) = model.Bounds();
        if (fx) { focus = model.WorldPosition + Vector3.UnitY * .85f; radius = MathF.Max(3.2f, radius); }
        radius = Math.Max(.02f, radius);
        sun = 3.5f;
        SurfaceChanged();
    }

    void SurfaceChanged()
    {
        lamps.Clear();
        lastFrame=null;
        lastSlot = -1;
        lastSurface = null;
        if (!fx) ApplyMaterial();
        Reset();
        Visibility = Visibility.Visible;
    }

    public void Material(MaterialAsset source, MaterialSlot? material, int index)
    {
        asset = source;
        slot = material;
        slotIndex = index;
        animate = slot?.Shader?.Dynamic==true || slot?.Animation is { } a && (a.Scroll != Vector2.Zero || a.Rotation != 0 || a.PulseHz > 0);
        ApplyMaterial();
        Request();
    }

    void ApplyMaterial()
    {
        if (asset == null || model == null) return;
        var surface = slot ?? new MaterialSlot { Tint = asset.Tint, Metallic = asset.Metallic, Roughness = asset.Roughness };
        if (inContext)
        {
            if (lastSlot >= 0)
            {
                if (lastSurface == null) model.MaterialSlots.Remove(lastSlot);
                else model.MaterialSlots[lastSlot] = lastSurface;
            }
            lastSlot = Math.Min(slotIndex, model.Meshes.Count - 1);
            lastSurface = model.MaterialSlots.GetValueOrDefault(lastSlot);
            var overlay = surface.Clone();
            overlay.Tint ??= asset.Tint;
            if (overlay.Metallic < 0) overlay.Metallic = asset.Metallic;
            if (overlay.Roughness < 0) overlay.Roughness = asset.Roughness;
            model.MaterialSlots[lastSlot] = overlay;
        }
        else
        {
            model.Tint = asset.Tint;
            model.Metallic = asset.Metallic;
            model.Roughness = asset.Roughness;
            for (int i = 0; i < model.Meshes.Count; i++) model.MaterialSlots[i] = surface;
        }
    }

    public void PreviewEffect(FxGraph graph, float time)
    {
        seconds = time;
        lens=FxLens.At(graph,time);
        particles.PreviewPath=Rig.Historical && !inContext && Rig.Mode!=FxRigMode.Static?Rig.Sample:null;
        var start = Stopwatch.GetTimestamp();
        particles.Preview(graph, time, inContext ? model?.World : Rig.Sample(time), scene, inContext ? model : null);
        samplingMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        Request();
    }

    public void Compare()
    {
        if (secondMaterial!=null) { SetComparison(null);return; }
        if (reference.Source == null && frame == null) Draw();
        if (frame == null) { captureNext = !captureNext; return; }
        reference.Source = reference.Source == null ? frame?.Clone() : null;
        ClipReference();
        Request();
    }

    void ClipReference() => reference.Clip = new RectangleGeometry(new Rect(0, 0, ActualWidth * .5, ActualHeight));

    void Request()
    {
        if (failed) return;
        dirty = true;
        if (!starting && IsVisible && IsLoaded && !refresh.IsEnabled) refresh.Start();
    }

    async void StartDevice()
    {
        if (starting) return;
        starting = true;
        stats.Text = "正在准备游戏渲染器…";
        bool software = Environment.GetCommandLineArgs().Contains("--warp");
        try
        {
            // A development build can compile shader variants on first use. Keep typing,
            // scrubbing and changing tabs responsive while the device is prepared.
            var ready = await Task.Run(() => new Renderer(software) { EnableGpuProfiling = true, BackgroundGraphCompilation = true });
            if (IsLoaded && IsVisible) renderer = ready;
            else ready.Dispose();
        }
        catch (Exception ex) { Fail(ex); }
        finally { starting = false; }
        if (renderer != null) Request();
    }

    void Fail(Exception ex)
    {
        stats.Text = "预览未完成，双击重试  " + ex.GetBaseException().Message;
        renderer?.Dispose(); renderer = null;
        failed = true;
    }

    void Draw()
    {
        if (!IsVisible || !IsLoaded || ActualWidth < 4 || ActualHeight < 4 || (!dirty && !Continuous))
        {
            refresh.Stop();
            return;
        }
        if (renderer == null)
        {
            refresh.Stop();
            StartDevice();
            return;
        }
        dirty = false;
        try
        {
            double factor = Math.Min(1.25, (renderer.IsSoftware ? 320 : 720) / Math.Max(ActualWidth, ActualHeight));
            int w = Math.Max(32, (int)(ActualWidth * factor)), h = Math.Max(32, (int)(ActualHeight * factor));
            float aspect = (float)w / h;
            float distance = radius * 2.9f * zoom / Math.Min(1, aspect);
            var angle=yaw+(Spin?(float)clock.Elapsed.TotalSeconds*.43f:0);
            var eye = focus + Vector3.Transform(Vector3.UnitZ * distance, Quaternion.CreateFromYawPitchRoll(angle, -pitch, 0));
            var view = Matrix4x4.CreateLookAt(eye, focus, Vector3.UnitY);
            var projection = Matrix4x4.CreatePerspectiveFieldOfView(.78f, aspect, Math.Max(.001f, distance * .001f), Math.Max(500, distance * 30));
            var light = Vector3.Normalize(new Vector3(MathF.Sin(lightAngle), .9f, MathF.Cos(lightAngle)));
            var data = new RenderFrame(w, h, view, projection, eye, light, sun, fx ? seconds : surfaceTime??(float)clock.Elapsed.TotalSeconds,
                inContext, false, ShowGrid, null);
            if(fx)data=lens.Camera(data,distance);
            renderer.ParticleQuality=particles.Quality;
            renderer.ParticleOverdraw=Overdraw;
            renderer.EnableGpuParticleMotion=Compute;
            renderer.ParticleGpuTimeBudgetMs=ParticleFrameBudget;
            renderer.MaterialHeatmap=Heat;
            if (Heat) data=data with {ViewMode=SceneViewMode.Unlit};
            if (secondMaterial!=null) RenderComparison(data);
            lastFrame=data;
            var pixels = fx ? renderer.RenderParticles(scene, data, particles) : renderer.Render(scene, data);
            if(fx && !Overdraw)pixels=lens.Process(pixels,w,h);
            if (frame == null || frame.PixelWidth != w || frame.PixelHeight != h)
                current.Source = frame = new WriteableBitmap(w,h,96,96,PixelFormats.Bgra32,null);
            frame.WritePixels(new Int32Rect(0,0,w,h), pixels, w * 4, 0);
            if (captureNext)
            {
                captureNext = false;
                reference.Source = frame.Clone();
                ClipReference();
            }
            string gpu = renderer.LastGpuTiming is { } timing ? $"  GPU {(fx ? timing.Overlay : timing.Total):0.00} ms" : "";
            string counts = fx ? $"  本帧提交 {renderer.LastSubmittedParticles}  ·  {renderer.LastParticleBatches} 批  采样 {samplingMs:0.00} ms" : "";
            if (fx && renderer.LastGpuSimulatedParticles > 0)
                counts += $"  GPU 运动 {renderer.LastGpuSimulatedParticles}";
            stats.Text = (Comparing ? secondMaterial!=null ? "左侧对照材质  │  " : "左侧参考  │  " : "") + (inContext ? $"场景 · {model!.Name}" : "游戏渲染") + counts + gpu+Diagnostics();
            refresh.Interval = TimeSpan.FromMilliseconds(renderer.IsSoftware ? 110 : 42);
        }
        catch (Exception ex) { Fail(ex); }
        if (!Continuous || failed) refresh.Stop();
    }
}
