using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CuiGuang.Core;
using CuiGuang.Rendering;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelView
{
    readonly Image engineImage = new() { Stretch = Stretch.Fill, IsHitTestVisible = false };
    readonly DispatcherTimer poll = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(5) };
    readonly ModelEngineMesh engineMesh = new();
    readonly DispatcherTimer surfaceTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1d / 30) };
    readonly System.Diagnostics.Stopwatch surfaceTime = new();
    readonly Scene scene = new();
    readonly GameObject rim = new("轮廓光");
    readonly GameObject fill = new("补光");
    readonly GameObject key = new("主光") { Source = World.Light };
    EnvironmentComponent lighting = null!;
    Renderer? renderer;
    WriteableBitmap? bitmap, nextBitmap;
    RenderFrame? pending;
    Task? readbackSignal;
    WeakReference<ModelView>? readbackOwner;
    bool smoothMesh, meshDirty, redraw, queued;
    ModelMaterial[]? pendingMaterials;
    Vector3 pivot;
    float scale = 1;
    public bool EngineEnabled { get; set; } = true;
    public bool EngineActive => EngineEnabled && !showingWeights;
    public bool Shadows { get; set; } = true;
    public bool HighQuality { get; set; } = true;
    public float Exposure { get; set; }
    public SceneViewMode Shading { get; set; }
    public RenderPipelineAsset Pipeline { get; private set; } = new();
    public string? RenderError { get; private set; }
    public event Action<string>? RenderFailed;
    internal WriteableBitmap? EngineBitmap => EngineActive ? bitmap : null;
    internal string? DeviceName => renderer?.DeviceName;

    void InitializeEngineView()
    {
        scene.Objects.Add(engineMesh.Actor);
        scene.Objects.Add(key);
        rim.Add(new PointLightComponent { Color = new(.65f,.8f,1), Intensity = 32, Range = 10 });
        scene.Objects.Add(rim);
        fill.Add(new PointLightComponent { Color = new(1,.72f,.49f), Intensity = 115, Range = 16 });
        scene.Objects.Add(fill);
        RenderOptions.SetBitmapScalingMode(engineImage, BitmapScalingMode.HighQuality);
        poll.Tick += (_,_) => DrawFrame(false);
        surfaceTimer.Tick += (_,_) =>
        {
            if (EngineActive && IsVisible && IsLoaded) RequestFrame();
            else StopSurfaceAnimation();
        };
        Sky.PanoramaChanged += RequestFrame;
        Loaded += (_,_) => RequestFrame();
        IsVisibleChanged += (_,_) =>
        {
            if (IsVisible) RequestFrame();
            else { StopReadback(); StopSurfaceAnimation(); }
        };
        Unloaded += (_,_) => ReleaseRenderer();
    }

    public void Configure(RenderPipelineAsset? pipeline)
    {
        Pipeline = pipeline ?? new();
        bool toon = Pipeline.Preset == RenderPipelinePreset.Toon;
        key.Components.Clear();
        lighting = EnvironmentComponent.ForPreset(Pipeline.Preset);
        lighting.SunRadiance = toon ? new(4.48f,4.18f,3.95f) : new(3.55f,3.2f,2.91f);
        lighting.FogDensity = 0;
        lighting.Cascades = false;
        lighting.Vignette = .1f;
        lighting.Ambient = toon ? .92f : .73f;
        lighting.Bloom = toon ? .33f : lighting.Bloom*.13f;
        rim.Get<PointLightComponent>()!.Intensity = toon ? 74 : 32;
        fill.Get<PointLightComponent>()!.Intensity = toon ? 65 : 115;
        key.Add(lighting);
        RequestFrame();
    }

    public void RequestFrame()
    {
        if (!EngineActive || !IsLoaded || !IsVisible) return;
        redraw = true;
        if (queued || poll.IsEnabled) return;
        queued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
        {
            queued = false;
            DrawFrame(false);
        }));
    }

    Renderer Device => renderer ??= new Renderer(Environment.GetCommandLineArgs().Contains("--warp")) { StreamedModel = engineMesh.Actor };

    internal void PrewarmRenderer()
    {
        try { _ = Device; }
        catch (Exception e) { FailRenderer(e); }
    }

    void StopSurfaceAnimation()
    {
        surfaceTimer.Stop();
        surfaceTime.Reset();
    }

    internal void ReleaseRenderer()
    {
        StopSurfaceAnimation();
        StopReadback();
        renderer?.Dispose();
        renderer = null;
        pending = null;
        engineImage.Source = bitmap = nextBitmap = null;
    }

    void StopReadback()
    {
        readbackSignal = null;
        poll.Stop();
    }

    // DXGI completion can arrive after an exact capture, unload or another
    // submission. Keep neither the window nor its device alive during the wait.
    static async Task WakeReadback(Task signal, WeakReference<ModelView> owner)
    {
        await signal.ConfigureAwait(false);
        if (!owner.TryGetTarget(out var view) || view.Dispatcher.HasShutdownStarted) return;
        _ = view.Dispatcher.InvokeAsync(() =>
        {
            if (view.readbackSignal == signal) view.DrawFrame(false);
        }, DispatcherPriority.Render);
    }

    void FailRenderer(Exception error)
    {
        ReleaseRenderer();
        EngineEnabled = false;
        RenderError = error.GetBaseException().Message;
        UpdateSimpleMesh();
        RenderFailed?.Invoke(RenderError);
    }

    // One in-flight GPU readback. Edits between two presents collapse into a
    // single most-recent submission. No rendering or polling while idle.
    void DrawFrame(bool capture)
    {
        if (!EngineActive || !IsLoaded || !IsVisible || doc == null || ActualWidth < 2 || ActualHeight < 2)
        {
            StopReadback();
            return;
        }
        try
        {
            if (pending != null && !capture)
            {
                if (!TryPresent(pending))
                {
                    poll.Start();
                    return;
                }
                pending = null;
                StopReadback();
            }
            if (!redraw && !capture) return;
            redraw = false;
            var device = Device;
            if (meshDirty)
            {
                engineMesh.Update(doc, vertices, smoothMesh);
                NormalizeModel();
            }
            if (pendingMaterials != null) engineMesh.RefreshMaterials(pendingMaterials);
            if (meshDirty || pendingMaterials != null || !surfaceTimer.IsEnabled)
            {
                if (engineMesh.Animated)
                {
                    surfaceTime.Start();
                    surfaceTimer.Start();
                }
                else StopSurfaceAnimation();
            }
            pendingMaterials = null;
            meshDirty = false;
            var frame = MakeFrame();
            if (capture)
            {
                StopReadback();
                pending = null;
                var target = FrameTarget(frame);
                CuiGuang.Editor.ProjectRendering.RenderSnapshot(device, scene, frame, target);
                Present(target);
            }
            else
            {
                if (!device.TrySubmit(scene, frame)) throw new InvalidOperationException("渲染队列未释放。");
                pending = frame;
                // The timer remains the fallback if a signal is unavailable or
                // WPF still owns the bitmap when the notification arrives.
                poll.Start();
                readbackSignal = device.TryNotifyReadback();
                if (readbackSignal != null) _ = WakeReadback(readbackSignal, readbackOwner ??= new(this));
            }
        }
        catch (Exception e) { FailRenderer(e); }
    }

    // MCP and PNG exports require this exact camera and pose, even immediately
    // after a slider change. RenderInto discards any older queued readback.
    public void FlushFrame() => DrawFrame(true);

    // Keep showing the last complete image during a resize. Reuse the new
    // target across polls, even if the first poll precedes GPU completion.
    WriteableBitmap FrameTarget(RenderFrame frame)
    {
        if (bitmap != null && bitmap.PixelWidth == frame.Width && bitmap.PixelHeight == frame.Height)
            return bitmap;
        if (nextBitmap == null || nextBitmap.PixelWidth != frame.Width || nextBitmap.PixelHeight != frame.Height)
            nextBitmap = new WriteableBitmap(frame.Width, frame.Height, 96, 96, PixelFormats.Bgra32, null);
        return nextBitmap;
    }

    unsafe bool TryPresent(RenderFrame frame)
    {
        var target = FrameTarget(frame);
        if (!target.TryLock(new Duration(TimeSpan.Zero))) return false;
        try
        {
            int stride = target.BackBufferStride;
            var pixels = new Span<byte>(target.BackBuffer.ToPointer(), checked(stride * target.PixelHeight));
            if (!renderer!.TryReadLatest(pixels, stride, out _)) return false;
            target.AddDirtyRect(new Int32Rect(0,0,frame.Width,frame.Height));
        }
        finally { target.Unlock(); }
        Present(target);
        return true;
    }

    void Present(WriteableBitmap target)
    {
        nextBitmap = null;
        if (bitmap != target) engineImage.Source = bitmap = target;
        engineImage.Visibility = Visibility.Visible;
        RenderError = null;
    }

    // The scene renderer works in metres. Normalize only the preview transform so
    // the near shadow cascade, SSAO and studio lights also fit tiny or huge assets.
    void NormalizeModel()
    {
        if (vertices.Length == 0) return;
        var min = vertices[0];
        var max = min;
        foreach (var p in vertices)
        {
            min = Vector3.Min(min,p);
            max = Vector3.Max(max,p);
        }
        pivot = (min+max)*.5f;
        scale = 8 / Math.Max((max-min).Length(),.0001f);
        engineMesh.Actor.Scale = new(scale);
        engineMesh.Actor.Position = -pivot*scale;
    }

    RenderFrame MakeFrame()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        double density = renderer!.IsSoftware ? 1 : HighQuality ? Math.Max(dpi.DpiScaleX,2) : dpi.DpiScaleX;
        double pixels = Math.Min(density,(renderer.IsSoftware ? 960 : 2200) / Math.Max(ActualWidth,ActualHeight));
        int width = Math.Max(2,(int)Math.Round(ActualWidth*pixels));
        int height = Math.Max(2,(int)Math.Round(ActualHeight*pixels));
        // Use the actual aspect, even if DPI scaling rounded the buffer dimensions.
        float span = Span*scale;
        var delta = (Center-pivot)*scale;
        var target = delta - eye*Vector3.Dot(delta,eye);
        if(Perspective)target=delta;
        var camera = target + eye*(Perspective?PerspectiveDistance*scale:7);
        var sun = UpdateStudioLights();
        return new RenderFrame(width,height,Matrix4x4.CreateLookAt(camera,target,up),
            Perspective?Matrix4x4.CreatePerspective(span*.001f,span*.001f*(float)(ActualHeight/ActualWidth),PerspectiveDistance*scale*.001f,Math.Max(24,span*10)):
            Matrix4x4.CreateOrthographic(span,span*(float)(ActualHeight/ActualWidth),.01f,24),
            camera,sun,1,(float)surfaceTime.Elapsed.TotalSeconds,Shadows,false,false,null)
            { Pipeline=Pipeline, TransparentBackground=true, ViewMode=Shading,
              ToonOutlineWidth=Math.Max(1,(int)Math.Round(pixels)) };
    }

    // Match SurfaceTransform and materialUV for both picking and brush placement.
    internal Vector2 MaterialUV(ModelMaterial material, Vector2 uv, Vector3 position)
    {
        if (!EngineActive || material.Engine?.Slots[0] is not { } slot) return uv;
        var offset = slot.Offset;
        if (slot.Animation is { } motion)
        {
            if (motion.WorldXZ)
            {
                var world = (position - pivot) * scale;
                uv = new(world.X, world.Z);
            }
            float time = (float)surfaceTime.Elapsed.TotalSeconds;
            var shift = motion.Scroll * time;
            offset += new Vector2(shift.X % 1, shift.Y % 1);
            if (motion.Rotation != 0)
            {
                float angle = MathF.Tau * ((motion.Rotation * time) % 1);
                uv = Vector2.Transform(uv, Matrix3x2.CreateRotation(angle, new Vector2(.5f)));
            }
        }
        return uv * slot.Tiling + offset;
    }

    // Test the displayed triangles directly. This avoids keeping a duplicate
    // WPF mesh alive or relying on engine batch order for face/part selection.
    (int Face,int Vertex,Vector3 Position)? PickEngine(Point point)
    {
        if (doc == null) return null;
        var origin = Unproject(point);
        var direction=eye;
        if(Perspective)
        {
            var lens=Center+eye*PerspectiveDistance;
            direction=Vector3.Normalize(lens-origin);origin=lens;
        }
        float nearest = float.NegativeInfinity;
        int face = -1;
        for (int i=0; i<doc.Indices.Count; i+=3)
        {
            var a = vertices[doc.Indices[i]];
            var ab = vertices[doc.Indices[i+1]] - a;
            var ac = vertices[doc.Indices[i+2]] - a;
            var h = Vector3.Cross(-direction,ac);
            float det = Vector3.Dot(ab,h);
            if (det == 0) continue;
            var offset = origin-a;
            float u = Vector3.Dot(offset,h)/det;
            if (u < 0 || u > 1) continue;
            var q = Vector3.Cross(offset,ab);
            float v = Vector3.Dot(-direction,q)/det;
            if (v < 0 || u+v > 1) continue;
            float depth = -Vector3.Dot(ac,q)/det;
            if (depth <= nearest || Perspective && -depth<PerspectiveDistance*.001f) continue;
            var material = doc.Materials[doc.FaceMaterials[i/3]];
            if (det < 0 && !material.DoubleSided) continue;
            if (material.Alpha != SharpGLTF.Schema2.AlphaMode.OPAQUE)
            {
                var uv = doc.UV[doc.Indices[i]]*(1-u-v) + doc.UV[doc.Indices[i+1]]*u + doc.UV[doc.Indices[i+2]]*v;
                if (!engineMesh.Covers(material, MaterialUV(material, uv, origin + direction * depth))) continue;
            }
            nearest = depth;
            face = i/3;
        }
        if (face < 0) return null;
        int vertex = Enumerable.Range(3*face,3).Select(i=>doc.Indices[i]).MinBy(i=>(Project(vertices[i])-point).LengthSquared);
        return (face,vertex,origin+direction*nearest);
    }
}
