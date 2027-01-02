using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using CuiGuang.Core;
using CuiGuang.Rendering;
using Vortice.Direct3D9;

namespace CuiGuang;

// WPF D3DImage consumes a D3D9Ex surface. The D3D11 render thread publishes a
// matching shared BGRA texture, so neither the CPU nor the UI maps any pixels.
internal sealed class DirectView : IDisposable
{
    readonly IDirect3D9Ex api;
    readonly IDirect3DDevice9Ex device;
    readonly D3DImage image = new();
    readonly IDirect3DTexture9?[] textures = new IDirect3DTexture9?[2];
    readonly IDirect3DSurface9?[] surfaces = new IDirect3DSurface9?[2];
    readonly Renderer.DirectFrames frames;
    readonly Renderer.DirectFrames.Output[] opened = new Renderer.DirectFrames.Output[2];
    public int Count { get; private set; }
    public int Triangles { get; private set; }
    public int DrawCalls { get; private set; }
    public bool EnableGpuProfiling { set => frames.EnableGpuProfiling = value; }
    public Renderer.GpuTiming? Timing { get; private set; }
    public Renderer.ResourceStats? Resources { get; private set; }
    public RenderEcsStats? RenderStats { get; private set; }
    int missed;

    public DirectView(Window window)
    {
        var hwnd = new WindowInteropHelper(window).EnsureHandle();
        api = D3D9.Direct3DCreate9Ex();
        try
        {
            device = api.CreateDeviceEx(0,DeviceType.Hardware,hwnd,
                CreateFlags.HardwareVertexProcessing | CreateFlags.Multithreaded | CreateFlags.FpuPreserve,
                new PresentParameters { Windowed=true, SwapEffect=SwapEffect.Discard, BackBufferWidth=1,
                    BackBufferHeight=1, DeviceWindowHandle=hwnd, PresentationInterval=PresentInterval.Immediate });
            frames = new();
        }
        catch { device?.Dispose(); api.Dispose(); throw; }
    }

    public void Draw(Image target, Scene scene, RenderFrame frame, SceneParticles? particles = null, GameSurface? surface = null)
    {
        // Attach before the first dirty region so the compositor can acknowledge it.
        if (target.Source != image) target.Source = image;
        if (!image.IsFrontBufferAvailable) throw new InvalidOperationException("WPF 前台缓冲不可用");
        if (frames.Peek(out var output))
        {
            var i = output.Slot;
            if (opened[i].Handle != output.Handle || opened[i].Width != output.Width || opened[i].Height != output.Height)
            {
                surfaces[i]?.Dispose(); textures[i]?.Dispose();
                nint handle = output.Handle;
                textures[i] = device.CreateTexture((uint)output.Width,(uint)output.Height,1,Usage.RenderTarget,
                    Format.A8R8G8B8,Pool.Default,ref handle);
                surfaces[i] = textures[i]!.GetSurfaceLevel(0);
                opened[i] = output;
            }
            // D3DImage.LockImpl increments its lock count even on timeout. Always balance
            // TryLock with Unlock, or a single busy compositor can stall all future frames.
            bool writable = image.TryLock(new Duration(TimeSpan.Zero));
            try
            {
                if (!writable)
                {
                    if (++missed >= 90) throw new TimeoutException("WPF 合成超时，已切回兼容显示");
                    return;
                }
                missed = 0;
                image.SetBackBuffer(D3DResourceType.IDirect3DSurface9,surfaces[i]!.NativePointer);
                image.AddDirtyRect(new Int32Rect(0,0,output.Width,output.Height));
            }
            finally { image.Unlock(); }
            Count++; Triangles = output.Triangles; DrawCalls = output.Draws;
            Timing = output.Timing; Resources = output.Resources;
            RenderStats = output.RenderStats;
            frames.Presented();
        }
        if (frames.Idle)
        {
            surface?.SubmitVideos(frames.VideoTextures);
            frames.Submit(scene,frame,particles);
        }
    }
    public void Dispose()
    {
        bool writable = image.TryLock(new Duration(TimeSpan.FromMilliseconds(50)));
        try
        {
            if (writable) image.SetBackBuffer(D3DResourceType.IDirect3DSurface9, IntPtr.Zero);
        }
        finally { image.Unlock(); }
        foreach (var s in surfaces) s?.Dispose();
        foreach (var t in textures) t?.Dispose();
        frames.Dispose(); device.Dispose(); api.Dispose();
    }
}
