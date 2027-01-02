using System.Runtime.CompilerServices;
using CuiGuang.Core;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    readonly List<(GpuMesh Mesh, ObjectData Data, ID3D11ShaderResourceView Image)> _meshOverlays = [];
    ID3D11VertexShader? _meshOverlayVS;
    ID3D11PixelShader? _meshOverlayPS;

    void DrawMeshOverlays(ID3D11RenderTargetView target)
    {
        _meshOverlayVS ??= Own(_device.CreateVertexShader(ShaderLibrary.Get("MeshOverlay","VS").Span));
        _meshOverlayPS ??= Own(_device.CreatePixelShader(ShaderLibrary.Get("MeshOverlay","PS").Span));
        _context.OMSetRenderTargets(target);
        _context.RSSetViewport(0,0,_outputWidth,_outputHeight);
        _context.RSSetState(_doubleSided);
        _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        _context.IASetInputLayout(_layout);
        _context.VSSetShader(_meshOverlayVS);
        _context.VSSetConstantBuffer(1,_objectBuffer);
        _context.PSSetShader(_meshOverlayPS);
        _context.PSSetSampler(2,_clampSampler);
        _context.OMSetBlendState(_alphaBlend);
        foreach (var (mesh,data,image) in _meshOverlays)
        {
            var indices = mesh.Geometry(0);
            _context.UpdateSubresource(data,_objectBuffer);
            _context.PSSetShaderResource(1,image);
            _context.IASetVertexBuffer(0,mesh.Vertices,(uint)Unsafe.SizeOf<Vertex>());
            _context.IASetIndexBuffer(indices.Buffer,Format.R32_UInt,0);
            _context.DrawIndexed(indices.Count,indices.Start,0);
            DrawCalls++;
        }
        _context.PSSetShaderResource(1,null!);
        _context.OMSetBlendState(null!);
        _context.OMSetRenderTargets(Array.Empty<ID3D11RenderTargetView>());
    }
}
