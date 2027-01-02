using CuiGuang.Core;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace CuiGuang.Rendering;
public sealed partial class Renderer
{
    /// <summary>Optional flip-model presentation for native game windows without CPU readback.
    /// Use on the renderer thread. Dispose before the renderer and the child HWND.</summary>
    public sealed partial class WindowOutput:IDisposable
    {
        readonly Renderer owner;
        readonly IDXGISwapChain1 chain;
        ID3D11Texture2D? backBuffer;
        ID3D11RenderTargetView? backView;
        bool disposed;
        IDXGIOutput? screen;
        bool navigating;
        // Scene flight submits the latest pose, then waits for the monitor
        // before sampling input again. Avoid building a burst of old poses
        // when switching from an idle editor to continuous movement.
        public bool Navigating
        {
            get => navigating;
            set
            {
                if (navigating == value) return;
                navigating = value;
                if (!value) ReleaseScreen();
                else if (chain.GetContainingOutput(out var output).Success && output != null)
                {
                    screen = output;
                    using var device = owner._device.QueryInterface<IDXGIDevice1>();
                    device.SetMaximumFrameLatency(3);
                }
            }
        }

        void ReleaseScreen()
        {
            if (screen == null) return;
            screen.Dispose();
            screen = null;
            if (!owner.DeviceLost)
            {
                using var device = owner._device.QueryInterface<IDXGIDevice1>();
                device.SetMaximumFrameLatency(2);
            }
        }
        int w,h;
        public WindowOutput(Renderer renderer,nint handle,int width,int height)
        {
            owner=renderer; w=width; h=height;
            using var device=owner._device.QueryInterface<IDXGIDevice1>();
            using var adapter=device.GetAdapter();
            using var factory=adapter.GetParent<IDXGIFactory2>();
            var desc=new SwapChainDescription1
            {
                Width=(uint)w,Height=(uint)h,Format=ColorFormat,
                SampleDescription=new SampleDescription(1,0),BufferUsage=Usage.RenderTargetOutput,
                BufferCount=2,Scaling=Scaling.Stretch,SwapEffect=SwapEffect.FlipDiscard,AlphaMode=AlphaMode.Ignore
            };
            chain=factory.CreateSwapChainForHwnd(owner._device,handle,desc);
            try
            {
                factory.MakeWindowAssociation(handle, WindowAssociationFlags.IgnoreAltEnter);
                device.SetMaximumFrameLatency(2);
            }
            catch { chain.Dispose(); throw; }
        }

        public Action<ID3D11Texture2D>? DrawOverlay { get; set; }
        /// <summary>Read back one composited BGRA8 frame. Pixels are borrowed until the next render.</summary>
        public Action<byte[]>? CaptureNextFrame { get; set; }

        void ReleaseBackBuffer()
        {
            backView?.Dispose();
            backView = null;
            backBuffer?.Dispose();
            backBuffer = null;
        }

        public double PresentMilliseconds { get; private set; }
        /// <summary>Enable the player resolution controller in a benchmark without a live HUD.</summary>
        public bool EnableGameResolution { get; init; }
        /// <summary>Request optional DXGI events. A displayed event may refer to an earlier submission.</summary>
        public bool TrackPresentation { get; set; }
        public uint? SubmittedPresentId { get; private set; }
        public FrameStatistics? LatestDisplayEvent { get; private set; }
        public long PresentStartedQpc { get; private set; }
        public long PresentEndedQpc { get; private set; }
        bool statisticsUnavailable;
        // Companion orthographic panes share a clock with the main viewport.
        // Only that viewport should wait for vertical blank.
        public bool Auxiliary { get; init; }
        public bool Present(Scene scene,RenderFrame data,PlaySession? hud=null,bool previewUi=false,
            SceneParticles? particles=null,UiView? uiView=null)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            try { return PresentCore(scene, data, hud, previewUi, particles, uiView); }
            catch (SharpGen.Runtime.SharpGenException ex)
            {
                owner.CheckDeviceLost(ex.ResultCode);
                throw;
            }
        }

        bool PresentCore(Scene scene,RenderFrame data,PlaySession? hud,bool previewUi,
            SceneParticles? particles,UiView? uiView)
        {
            if(data.Width!=w || data.Height!=h)
            {
                ReleaseBackBuffer();
                chain.ResizeBuffers(2,(uint)data.Width,(uint)data.Height,ColorFormat,SwapChainFlags.None).CheckError();
                w=data.Width;h=data.Height;
            }
            bool showUi = previewUi || hud != null;
            displayedView = showUi ? uiView ?? new UiView(scene,w,h,data.View,data.Projection,false) : default;
            bool hdr = !owner.ParticleOverdraw && particles is { Items.Count: > 0 } && (data.Pipeline ?? owner.Pipeline.Asset).HdrParticles &&
                data.ViewMode == SceneViewMode.Lit;
            // D3D11 flip-model swap chains retain buffer 0 across presents until ResizeBuffers.
            var target = backBuffer ??= chain.GetBuffer<ID3D11Texture2D>(0);
            var view = backView ??= owner._device.CreateRenderTargetView(target);
            try
            {
                var image=owner.DrawScene(scene,data,showUi || particles is { Items.Count: > 0 },overlay:true,
                    particles:particles,gameView:EnableGameResolution || hud != null && !Auxiliary,
                    backgroundReload:hud != null && CaptureNextFrame == null,window:(target,view),
                    videoSource:videoFrames.Count != 0 || hud != null ? this : null,session:hud);
                owner._cachedTargetRtv = view;
                owner._cachedTarget = target;
                if (!ReferenceEquals(target,image))
                {
                    owner.BeginDetail(GpuSection.Copy);
                    owner._context.CopyResource(target,image);
                    owner.EndDetail(GpuSection.Copy);
                }
                owner.BeginDetail(GpuSection.Interface);
                if (particles is { Items.Count: > 0 })
                {
                    if (!hdr && !owner.IsScaled && (owner._meshOverlays.Count == 0 || owner.ParticleOverdraw))
                        DrawParticles(target,data,particles);
                }
                else
                {
                    owner.LastParticleBatches = owner.LastSubmittedParticles = owner.LastGpuSimulatedParticles = 0;
                    owner.LastLodCulled=particles?.LodCulled??0;owner.LastParticleDispatches=0;
                    owner.ClearParticleCounts();
                    if(owner.ParticleOverdraw)owner.ClearParticleOverdraw(target);
                }
                if (previewUi && hud == null)
                {
                    DrawUi(target, scene, null);
                    owner._context.RSSetViewport(0,0,w,h);
                    DrawOverlay?.Invoke(target);
                }
                else
                {
                    DrawOverlay?.Invoke(target);
                    // Studio can filter the presented objects without disabling
                    // gameplay. Use the same set for HUD drawing and picking.
                    DrawUi(target,hud == null ? null : scene,hud);
                }
                owner.EndDetail(GpuSection.Interface);
                owner.EndGpuFrame();
                if (CaptureNextFrame is { } capture)
                {
                    CaptureNextFrame = null;
                    capture(owner.ReadPixels(target));
                }
            }
            catch
            {
                // A failed post or overlay can leave the swap chain bound across a resize.
                owner._context.OMSetRenderTargets(Array.Empty<ID3D11RenderTargetView>());
                throw;
            }
            finally
            {
                owner._cachedTarget = null;
                owner._cachedTargetRtv = null;
            }
            PresentStartedQpc = owner.EnableGpuProfiling || TrackPresentation ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            var result = chain.Present(screen!=null || Auxiliary ? 0u : 1u, PresentFlags.None);
            PresentEndedQpc = PresentStartedQpc==0 ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
            PresentMilliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(PresentStartedQpc,PresentEndedQpc).TotalMilliseconds;
            result.CheckError();
            SubmittedPresentId = null;
            LatestDisplayEvent = null;
            if (TrackPresentation && !statisticsUnavailable && result.Code==0)
            {
                try
                {
                    SubmittedPresentId = chain.LastPresentCount;
                    if (chain.GetFrameStatistics(out var info).Success && info.PresentCount!=0)
                        LatestDisplayEvent = info;
                }
                catch (SharpGen.Runtime.SharpGenException) { statisticsUnavailable = true; }
            }
            // Remote or disconnected displays may not expose a vertical
            // blank signal. Fall back to the regular synchronized swap chain.
            if (screen != null)
            {
                try { screen.WaitForVBlank(); }
                catch (SharpGen.Runtime.SharpGenException) { ReleaseScreen(); }
            }
            return result.Code==0;
        }
        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            DrawOverlay = null;
            CaptureNextFrame = null;
            ReleaseScreen();
            ReleaseVideos();
            ReleaseLabels();
            hudBuffer?.Dispose();
            scrollBuffer?.Dispose();
            ReleaseText();
            hudVertices?.Dispose();
            hudShader?.Dispose();
            hudBlend?.Dispose();
            ReleaseBackBuffer();
            chain.Dispose();
        }
    }
}
