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
            using var device = owner._device.QueryInterface<IDXGIDevice1>();
            device.SetMaximumFrameLatency(2);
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
            device.SetMaximumFrameLatency(2);
        }

        public Action<ID3D11Texture2D>? DrawOverlay { get; set; }

        public bool Present(Scene scene,RenderFrame data,PlaySession? hud=null,bool previewUi=false,
            SceneParticles? particles=null,UiView? uiView=null)
        {
            if(data.Width!=w || data.Height!=h)
            {
                chain.ResizeBuffers(2,(uint)data.Width,(uint)data.Height,ColorFormat,SwapChainFlags.None).CheckError();
                w=data.Width;h=data.Height;
            }
            bool showUi = previewUi || hud != null;
            if (videoFrames.Count != 0) PrepareVideos(scene,hud);
            displayedView = showUi ? uiView ?? new UiView(scene,w,h,data.View,data.Projection,false) : default;
            var image=owner.DrawScene(scene,data,showUi);
            using(var target=chain.GetBuffer<ID3D11Texture2D>(0))
            {
                owner._context.CopyResource(target,image);
                if (particles is { Items.Count: > 0 }) DrawParticles(target,data,particles);
                if (previewUi && hud == null)
                {
                    DrawUi(target, scene, null);
                    owner._context.RSSetViewport(0,0,w,h);
                    DrawOverlay?.Invoke(target);
                }
                else
                {
                    DrawOverlay?.Invoke(target);
                    DrawHud(target,hud);
                }
            }
            var result = chain.Present(screen!=null ? 0u : 1u, PresentFlags.None);
            result.CheckError();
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
            ReleaseScreen();
            ReleaseVideos();
            ReleaseLabels();
            particleVertices?.Dispose();
            particlePixels?.Dispose();
            particleBuffer?.Dispose();
            hudBuffer?.Dispose();
            ReleaseText();
            hudVertices?.Dispose();
            hudShader?.Dispose();
            hudBlend?.Dispose();
            chain.Dispose();
        }
    }
}
