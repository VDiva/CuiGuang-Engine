using System.Numerics;
using CuiGuang.Core;
using Vortice.Direct3D11;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    public sealed partial class WindowOutput
    {
        ID3D11VertexShader? particleVertices;
        ID3D11PixelShader? particlePixels;
        ID3D11Buffer? particleBuffer;

        // Match the player's screen-space particle layer, before controls and handles.
        unsafe void DrawParticles(ID3D11Texture2D target, RenderFrame frame, SceneParticles particles)
        {
            const int batch = 1024;
            particleVertices ??= owner._device.CreateVertexShader(ShaderLibrary.Get("Particles","VS").Span);
            particlePixels ??= owner._device.CreatePixelShader(ShaderLibrary.Get("Particles","PS").Span);
            particleBuffer ??= owner._device.CreateBuffer(batch*32,BindFlags.ConstantBuffer,ResourceUsage.Dynamic,CpuAccessFlags.Write);
            hudBlend ??= owner._device.CreateBlendState(BlendDescription.AlphaBlend);
            var context = owner._context;
            var vp = frame.View * frame.Projection;
            float scale = Math.Clamp(w / 1500f, .4f, 1.8f);
            using var view = owner._device.CreateRenderTargetView(target);
            context.OMSetRenderTargets(view);
            try
            {
                context.OMSetBlendState(hudBlend);
                context.RSSetViewport(0,0,w,h);
                context.RSSetState(owner._solid);
                context.VSSetShader(particleVertices);
                context.PSSetShader(particlePixels);
                context.VSSetConstantBuffer(4,particleBuffer);
                int next=0;
                while (next<particles.Items.Count)
                {
                    int count=0;
                    var mapping=context.Map(particleBuffer,0,MapMode.WriteDiscard);
                    try
                    {
                        var data=new Span<Vector4>(mapping.DataPointer.ToPointer(),batch*2);
                        while (count<batch && next<particles.Items.Count)
                        {
                            var p=particles.Items[next++];
                            var pt=Vector4.Transform(new Vector4(p.Position,1),vp);
                            if (pt.W<=.01f || pt.Z<0 || pt.Z>pt.W) continue;
                            float r=2*scale*p.Size*(1-p.Age/p.Life);
                            data[count*2]=new(pt.X/pt.W,pt.Y/pt.W,r/w,r/h);
                            data[count*2+1]=CuiGuang.Core.UiRichText.SceneColor(p.Color);
                            count++;
                        }
                    }
                    finally { context.Unmap(particleBuffer,0); }
                    if (count>0) context.Draw((uint)count*6,0);
                }
            }
            finally
            {
                context.VSSetConstantBuffer(4,null!);
                context.OMSetBlendState(null!);
                context.OMSetRenderTargets(Array.Empty<ID3D11RenderTargetView>());
            }
        }
    }
}
