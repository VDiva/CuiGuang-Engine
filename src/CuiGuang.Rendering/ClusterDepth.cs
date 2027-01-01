using System.Numerics;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    private ID3D11ComputeShader? _depthTilesCS, _singleDepthTilesCS, _depthReduceCS;
    private ClusterDepthPyramid? _clusterDepth;
    private long _clusterDepthBytes;

    // The texture and views are released with all other size-dependent resources.
    private void ResetClusterDepth()
    {
        _clusterDepth = null;
        _clusterDepthBytes = 0;
    }

    private sealed class ClusterDepthPyramid
    {
        public readonly uint Width, Height;
        public readonly ID3D11ShaderResourceView View;
        public readonly ID3D11ShaderResourceView[] Reads;
        public readonly ID3D11UnorderedAccessView[] Writes;

        public ClusterDepthPyramid(Renderer owner)
        {
            // Exact powers of two preserve the pixel >> (3 + mip) lookup even
            // at odd resolutions, including the last row and column.
            Width = BitOperations.RoundUpToPowerOf2((uint)(owner._width + 7) / 8);
            Height = BitOperations.RoundUpToPowerOf2((uint)(owner._height + 7) / 8);
            int levels = 1 + BitOperations.Log2(Math.Max(Width, Height));
            var device = owner._device;
            using var texture = device.CreateTexture2D(new Texture2DDescription(Format.R32_Float,
                Width, Height, mipLevels: (uint)levels, bindFlags: BindFlags.ShaderResource | BindFlags.UnorderedAccess));
            View = owner.Own(device.CreateShaderResourceView(texture), true);
            // Bind disjoint subresources when reducing adjacent levels.
            Reads = new ID3D11ShaderResourceView[levels - 1];
            Writes = new ID3D11UnorderedAccessView[levels];
            for (uint i = 0; i < levels; i++)
            {
                if (i < Reads.Length)
                    Reads[i] = owner.Own(device.CreateShaderResourceView(texture, new ShaderResourceViewDescription(
                        ShaderResourceViewDimension.Texture2D, Format.R32_Float, mostDetailedMip: i, mipLevels: 1)), true);
                Writes[i] = owner.Own(device.CreateUnorderedAccessView(texture, new UnorderedAccessViewDescription(
                    UnorderedAccessViewDimension.Texture2D, Format.R32_Float, mipSlice: i)), true);
            }
            owner._clusterDepthBytes = MipBytes((int)Width, (int)Height, sizeof(float));
        }
    }

    // The caller unbinds the scene DSV first and restores the OM targets afterwards.
    private ID3D11ShaderResourceView BuildClusterDepth()
    {
        ref var tiles = ref (Samples == 1 ? ref _singleDepthTilesCS : ref _depthTilesCS);
        tiles ??= Own(_device.CreateComputeShader(
            ShaderLibrary.Get("ClusterDepth", "CSDepthTiles", samples: Samples).Span));
        _depthReduceCS ??= Own(_device.CreateComputeShader(ShaderLibrary.Get("ClusterDepth", "CSDepthReduce").Span));
        var depth = _clusterDepth ??= new ClusterDepthPyramid(this);
        _context.CSSetShader(tiles);
        _context.CSSetShaderResource(0, _depthView);
        _context.CSSetUnorderedAccessView(0, depth.Writes[0], uint.MaxValue);
        _context.Dispatch(depth.Width, depth.Height, 1);
        _context.CSSetShaderResource(0, null!);
        _context.CSSetShader(_depthReduceCS);
        for (int i = 1; i < depth.Writes.Length; i++)
        {
            // Move the UAV first so mip i-1 is no longer bound for writing.
            _context.CSSetUnorderedAccessView(0, depth.Writes[i], uint.MaxValue);
            _context.CSSetShaderResource(1, depth.Reads[i - 1]);
            _context.Dispatch(Math.Max(1u, ((depth.Width >> i) + 7) / 8),
                Math.Max(1u, ((depth.Height >> i) + 7) / 8), 1);
        }
        _context.CSSetUnorderedAccessView(0, null!, uint.MaxValue);
        _context.CSSetShaderResource(1, null!);
        _context.CSSetShader(null!);
        return depth.View;
    }
}
