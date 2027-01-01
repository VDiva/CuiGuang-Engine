using CuiGuang.Core;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    // Two display-space mattes allow alpha recovery even when the swap-chain
    // target has an opaque alpha channel. The returned array is borrowed.
    public byte[] RenderParticlesOnly(RenderFrame frame,SceneParticles particles,bool whiteBackground)
    {
        var pipeline=frame.Pipeline ?? Pipeline.Asset;
        if (pipeline.RenderScale!=1) frame=frame with {Pipeline=pipeline with { RenderScale=1 }};
        var target=DrawScene(new Scene(),frame,uiDepth:true,overlay:true);
        try
        {
            var view=AcquireRenderTargetView(target,out bool owned);
            using var temporary=owned?view:null;
            float shade=whiteBackground?1:0;
            _context.ClearRenderTargetView(view,new(shade,shade,shade,1));
            if(particles.Items.Count!=0)DrawParticleLayer(target,frame,particles);
        }
        finally { EndGpuFrame(); }
        return ReadPixels(target);
    }
}
