using CuiGuang.Core;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    // A single producer hands a frozen snapshot to a dedicated D3D11 thread. At most
    // one frame is outstanding. Only the back texture may be touched by the producer.
    public sealed class DirectFrames : IDisposable
    {
        public readonly record struct Output(nint Handle, int Slot, int Width, int Height, int Triangles, int Draws)
        {
            public GpuTiming? Timing { get; init; }
            public ResourceStats? Resources { get; init; }
            public RenderEcsStats? RenderStats { get; init; }
        }
        public volatile bool EnableGpuProfiling;
        readonly RenderSnapshot snapshot = new();
        readonly SceneParticles particleSnapshot = new();
        readonly AutoResetEvent ready = new(false);
        readonly Thread thread;
        RenderFrame frame = null!;
        Output output;
        Exception? error;
        volatile bool stopping;
        volatile int state; // 0 idle, 1 rendering, 2 available, 3 failed
        public bool Idle => state == 0;
        readonly VideoInputs videoInputs = new();
        public VideoInputs VideoTextures => Idle && !stopping ? videoInputs :
            throw new InvalidOperationException("只能在直显线程空闲时提交视频。");
        public DirectFrames()
        {
            thread = new Thread(Run) { Name = "CuiGuang.D3D11", IsBackground = true };
            thread.Start();
        }
        public void Submit(Scene scene, RenderFrame input)
            => Submit(scene, input, null);
        public void Submit(Scene scene, RenderFrame input, SceneParticles? particles)
        {
            ObjectDisposedException.ThrowIf(stopping,this);
            if (state != 0) throw new InvalidOperationException("尚有未呈现的帧");
            snapshot.Capture(scene);
            particleSnapshot.CaptureFrame(particles);
            frame = input with { Selected=null, Selection=null };
            state = 1;
            ready.Set();
        }
        public bool Peek(out Output value)
        {
            int status = state;
            if (status == 3) throw new InvalidOperationException("直显线程失败",error);
            value = status == 2 ? output : default;
            return status == 2;
        }
        // Call only after switching the consumer away from the previous texture.
        public void Presented()
        {
            if (state != 2) throw new InvalidOperationException("没有可呈现的帧");
            state = 0;
        }
        void Run()
        {
            var slots = new ID3D11Texture2D?[2];
            try
            {
                using var renderer = new Renderer { videoInputs = this.videoInputs };
                if (renderer.IsSoftware) throw new NotSupportedException("WARP 不支持此直显路径");
                using var fence = renderer._device.CreateQuery(QueryType.Event, QueryFlags.None);
                var context = renderer._context;
                int next = 0;
                long nextResources = 0;
                ResourceStats? resources = null;
                while (!stopping)
                {
                    ready.WaitOne();
                    if (stopping) break;
                    var input = frame;
                    renderer.EnableGpuProfiling = EnableGpuProfiling;
                    var color = renderer.DrawWithParticles(snapshot.Scene,input,particleSnapshot);
                    uint w = (uint)input.Width, h = (uint)input.Height;
                    var tex = slots[next];
                    if (tex == null || tex.Description.Width != w || tex.Description.Height != h)
                    {
                        slots[next] = null;
                        tex?.Dispose();
                        tex = slots[next] = renderer._device.CreateTexture2D(new Texture2DDescription(
                            ColorFormat, w, h, mipLevels:1, bindFlags:BindFlags.RenderTarget | BindFlags.ShaderResource,
                            miscFlags:ResourceOptionFlags.Shared));
                    }
                    context.CopyResource(tex,color);
                    context.End(fence);
                    context.Flush();
                    long deadline = Environment.TickCount64 + 3000;
                    while (!context.IsDataAvailable(fence,AsyncGetDataFlags.DoNotFlush))
                    {
                        if (stopping) return;
                        if (Environment.TickCount64 >= deadline) throw new TimeoutException("GPU 直显超时");
                        Thread.Sleep(1);
                    }
                    using var surface = tex.QueryInterface<IDXGIResource>();
                    if (!renderer.EnableGpuProfiling) resources = null;
                    else if (!resources.HasValue || Environment.TickCount64 >= nextResources)
                    {
                        resources = renderer.GetResourceStats();
                        nextResources = Environment.TickCount64 + 250;
                    }
                    output = new(surface.SharedHandle,next,input.Width,input.Height,renderer.VisibleTriangleCount,renderer.DrawCalls)
                    {
                        Timing = renderer.LastGpuTiming, Resources = resources, RenderStats = renderer.RenderStats
                    };
                    next ^= 1;
                    state = 2;
                }
            }
            catch (Exception ex) { error = ex; state = 3; }
            finally { foreach (var target in slots) target?.Dispose(); ready.Dispose(); }
        }
        public void Dispose()
        {
            if (stopping) return;
            stopping = true;
            try { ready.Set(); } catch (ObjectDisposedException) { }
            thread.Join();
        }
    }
}
