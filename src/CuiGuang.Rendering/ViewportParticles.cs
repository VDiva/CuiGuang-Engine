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

        // Intersect a trail with each depth half-space before the perspective divide.
        // The GPU still clips its extruded pixel width against the viewport edges.
        static bool ClipTrail(ref Vector4 head, ref Vector4 tail)
        {
            static bool Clip(ref Vector4 a,ref Vector4 b,float da,float db)
            {
                if(da>=0 && db>=0)return true;
                if(da<0 && db<0)return false;
                var hit=Vector4.Lerp(a,b,da/(da-db));
                if(da<0)a=hit; else b=hit;
                return true;
            }
            return Clip(ref head,ref tail,head.W-.01f,tail.W-.01f)
                && Clip(ref head,ref tail,head.Z,tail.Z)
                && Clip(ref head,ref tail,head.W-head.Z,tail.W-tail.Z);
        }

        static Vector4 Project(Vector4 p,float size)=>new(p.X/p.W,p.Y/p.W,Math.Clamp(p.Z/p.W,0,1),size);

        // Match the player's screen-space particle layer, before controls and handles.
        unsafe void DrawParticles(ID3D11Texture2D target, RenderFrame frame, SceneParticles particles)
        {
            const int batch = 1024, vectors = 1 + batch * 3;
            particleVertices ??= owner._device.CreateVertexShader(ShaderLibrary.Get("Particles","VS").Span);
            particlePixels ??= owner._device.CreatePixelShader(ShaderLibrary.Get("Particles","PS").Span);
            particleBuffer ??= owner._device.CreateBuffer(vectors*16,BindFlags.ConstantBuffer,ResourceUsage.Dynamic,CpuAccessFlags.Write);
            hudBlend ??= owner._device.CreateBlendState(BlendDescription.AlphaBlend);
            var context = owner._context;
            var vp = frame.View * frame.Projection;
            float scale = Math.Clamp(w / 1500f, .4f, 1.8f);
            var view = owner.AcquireRenderTargetView(target, out var owned);
            using var temporary = owned ? view : null;
            context.OMSetRenderTargets(view);
            try
            {
                context.OMSetBlendState(hudBlend);
                context.RSSetViewport(0,0,w,h);
                context.RSSetState(owner._doubleSided);
                context.VSSetShader(particleVertices);
                context.PSSetShader(particlePixels);
                context.VSSetConstantBuffer(4,particleBuffer);
                context.PSSetConstantBuffer(4,particleBuffer);
                context.PSSetShaderResource(3,owner._postDepthView);
                int next=0;
                while (next<particles.Items.Count)
                {
                    int count=0;
                    var mapping=context.Map(particleBuffer,0,MapMode.WriteDiscard);
                    try
                    {
                        var data=new Span<Vector4>(mapping.DataPointer.ToPointer(),vectors);
                        data[0]=new(1f/w,1f/h,1,0);
                        while (count<batch && next<particles.Items.Count)
                        {
                            var p=particles.Items[next++];
                            var pt=Vector4.Transform(new Vector4(p.Position,1),vp);
                            float size=scale*p.DisplaySize;
                            Vector4 endpoint=default;
                            if(p.Tail is Vector3 tail)
                            {
                                var end=Vector4.Transform(new Vector4(tail,1),vp);
                                if(!ClipTrail(ref pt,ref end))continue;
                                endpoint=Project(end,1);
                            }
                            else if (pt.W<=.01f || pt.Z<0 || pt.Z>pt.W) continue;
                            int offset=1+count*3;
                            var tint=UiRichText.SceneColor(p.Color);
                            tint.W*=p.Opacity;
                            data[offset]=Project(pt,endpoint.W>0?Math.Max(1,size):2*size);
                            data[offset+1]=tint;
                            data[offset+2]=endpoint;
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
                context.PSSetConstantBuffer(4,null!);
                context.PSSetShaderResource(3,null!);
                context.OMSetBlendState(null!);
                context.OMSetRenderTargets(Array.Empty<ID3D11RenderTargetView>());
            }
        }
    }
}
