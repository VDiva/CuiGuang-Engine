using System.Numerics;
using System.Runtime.InteropServices;
using Vortice.D3DCompiler;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    // Transient workbench texture. Dispatch only brush bounds and wrap UVs
    // in shader. No shader program or paint data is stored in the scene.
    ID3D11Buffer? brushPixels,brushParams,brushStaging;
    ID3D11ComputeShader? brushShader;
    ID3D11UnorderedAccessView? brushOutput;
    public readonly record struct BrushPoint(Vector4 Position,Vector4 Color,Vector4 Channels);
    const string PaintSource="""
        cbuffer Brush : register(b0) { float4 pointUV; float4 rgb; float4 props; };
        RWStructuredBuffer<uint> dst : register(u0);
        [numthreads(8,8,1)]
        void Main(uint3 thread : SV_DispatchThreadID)
        {
            float2 c = frac(pointUV.xy)*512;
            float r = pointUV.z*512;
            int2 at = int2(floor(c-r)) + int2(thread.xy);
            float2 d = (float2(at)+.5-c)/r;
            float a = saturate(3*(1-length(d)))*pointUV.w;
            if (a<=0) return;
            uint i = ((at.y+512)%512)*512+((at.x+512)%512);
            uint index = uint(props.w)*262144+i;
            uint src = dst[index];
            float3 v=float3(src&255,(src>>8)&255,(src>>16)&255)/255;
            float3 target=rgb.zyx;
            if (props.w==1) target=float3(props.x,props.y,v.z);
            if (props.w==2) target=normalize(float3(1,-d.y*props.z,d.x*props.z))*.5+.5;
            uint3 color=uint3(round(255*saturate(lerp(v,target,a))));
            dst[index]=(src&0xff000000u)|color.x|(color.y<<8)|(color.z<<16);
        }
        """;
    public void BrushPreview(byte[] pixels,ReadOnlySpan<BrushPoint> points)
    {
        const uint count=512*512*3;
        if(pixels.Length!=count*4)throw new ArgumentException("Expected three 512px BGRA textures.");
        brushShader??=Own(_device.CreateComputeShader(Compiler.Compile(PaintSource,"Main","BrushPreview","cs_5_0",ShaderFlags.OptimizationLevel1).Span));
        brushPixels??=Own(_device.CreateBuffer(new BufferDescription(count*4,BindFlags.UnorderedAccess,ResourceUsage.Default,CpuAccessFlags.None,
            ResourceOptionFlags.BufferStructured,4)));
        brushOutput??=Own(_device.CreateUnorderedAccessView(brushPixels,new UnorderedAccessViewDescription(brushPixels,Format.Unknown,0,count)));
        brushParams??=Own(_device.CreateBuffer(new BufferDescription(48,BindFlags.ConstantBuffer)));
        brushStaging??=Own(_device.CreateBuffer(new BufferDescription(count*4,BindFlags.None,ResourceUsage.Staging,CpuAccessFlags.Read)));
        _context.UpdateSubresource(pixels,brushPixels);
        _context.CSSetShader(brushShader);
        _context.CSSetConstantBuffer(0,brushParams);
        _context.CSSetUnorderedAccessView(0,brushOutput,uint.MaxValue);
        try
        {
            foreach(var p in points)
            {
                if(!(p.Position.Z>0 && p.Position.Z<=.25f) || p.Channels.W is not (0 or 1 or 2))throw new ArgumentOutOfRangeException(nameof(points));
                _context.UpdateSubresource(p,brushParams);
                uint n=(uint)MathF.Ceiling((p.Position.Z*1024+2)/8);
                _context.Dispatch(n,n,1);
            }
        }
        finally
        {
            _context.CSSetUnorderedAccessView(0,null!,uint.MaxValue);
            _context.CSSetConstantBuffer(0,null!);
            _context.CSSetShader(null!);
        }
        _context.CopyResource(brushStaging,brushPixels);
        var mapped=_context.Map(brushStaging,0,MapMode.Read);
        try{Marshal.Copy(mapped.DataPointer,pixels,0,pixels.Length);}
        finally{_context.Unmap(brushStaging,0);}
    }
}
