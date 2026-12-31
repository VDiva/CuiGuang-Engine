using System.Numerics;
using System.Runtime.CompilerServices;
using CuiGuang.Core;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    public sealed partial class WindowOutput
    {
        const int AtlasSize = 2048, TextBatch = 512;
        struct TextItem
        {
            public Vector4 Box, Region, Top, Bottom, Effect;
        }

        readonly SdfFontCache textFonts = new();
        readonly Dictionary<byte[],Vector4> atlasRegions = [];
        ID3D11VertexShader? textVertices;
        ID3D11PixelShader? textPixels;
        ID3D11Texture2D? textAtlas;
        ID3D11ShaderResourceView? textView;
        ID3D11Buffer? textBuffer;
        TextItem[]? textBatch;
        int atlasX, atlasY, rowHeight;

        void ReleaseText()
        {
            textFonts.Dispose();
            atlasRegions.Clear();
            textVertices?.Dispose();
            textPixels?.Dispose();
            textBuffer?.Dispose();
            textView?.Dispose();
            textAtlas?.Dispose();
        }

        unsafe void DrawText(Label label,PlaySession? session)
        {
            var key = UiTextKey.From(label.Spec,label.Spec.DisplayText(session),label.Quad.Box);
            if (label.Layout?.Key != key) label.Layout = new(textFonts,key);
            if (label.Layout.Quads.Count == 0) return;
            var device = owner._device;
            var context = owner._context;
            textVertices ??= device.CreateVertexShader(ShaderLibrary.Get("Hud","VSText").Span);
            textPixels ??= device.CreatePixelShader(ShaderLibrary.Get("Hud","PSText").Span);
            textAtlas ??= device.CreateTexture2D(new Texture2DDescription(Format.R8_UNorm,AtlasSize,AtlasSize,
                mipLevels:1,bindFlags:BindFlags.ShaderResource));
            textView ??= device.CreateShaderResourceView(textAtlas);
            textBatch ??= new TextItem[TextBatch];
            textBuffer ??= device.CreateBuffer((uint)(TextBatch*Unsafe.SizeOf<TextItem>()),BindFlags.ConstantBuffer,
                ResourceUsage.Dynamic,CpuAccessFlags.Write);
            context.VSSetShader(textVertices);
            context.PSSetShader(textPixels);
            context.VSSetConstantBuffer(5,textBuffer);
            int count = 0;
            try
            {
                var extent = new Vector4(key.Width,key.Height,key.Width,key.Height);
                foreach (var q in label.Layout.Quads)
                {
                    if (q.Box.X >= key.Width || q.Box.Y >= key.Height || q.Box.X+q.Box.Z <= 0 || q.Box.Y+q.Box.W <= 0) continue;
                    Vector4 region = default;
                    if (q.Scale > 0 && !atlasRegions.TryGetValue(q.Glyph.Pixels,out region))
                    {
                        int width = q.Glyph.Width, height = q.Glyph.Height;
                        if (atlasX + width > AtlasSize)
                        {
                            atlasY += rowHeight;
                            atlasX = rowHeight = 0;
                        }
                        if (atlasY + height > AtlasSize)
                        {
                            // Retire pending draws before reusing their coordinates.
                            Flush();
                            atlasX = atlasY = rowHeight = 0;
                            atlasRegions.Clear();
                        }
                        region = new Vector4(atlasX,atlasY,width,height);
                        var box = new Vortice.Mathematics.Box(atlasX,atlasY,0,atlasX+width,atlasY+height,1);
                        fixed (byte* pixels = q.Glyph.Pixels)
                            context.UpdateSubresource(textAtlas,0,box,(nint)pixels,(uint)width,0);
                        atlasRegions.Add(q.Glyph.Pixels,region);
                        atlasX += width;
                        rowHeight = Math.Max(rowHeight,height);
                    }
                    textBatch[count++] = new TextItem { Box = q.Box/extent, Region = region,
                        Top = q.Top, Bottom = q.Bottom, Effect = new(q.Scale,q.Expand,q.Softness,0) };
                    if (count == TextBatch) Flush();
                }
                Flush();
            }
            finally
            {
                context.PSSetShaderResource(2,null!);
                context.VSSetConstantBuffer(5,null!);
                context.VSSetShader(hudVertices);
                context.PSSetShader(hudShader);
            }

            void Flush()
            {
                if (count == 0) return;
                var mapping = context.Map(textBuffer,0,MapMode.WriteDiscard);
                try { textBatch.AsSpan(0,count).CopyTo(new Span<TextItem>(mapping.DataPointer.ToPointer(),count)); }
                finally { context.Unmap(textBuffer,0); }
                context.PSSetShaderResource(2,textView);
                context.Draw((uint)count*6,0);
                context.PSSetShaderResource(2,null!);
                count = 0;
            }
        }
    }
}
