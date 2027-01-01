using Vortice.Direct3D11;
using Vortice.DXGI;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    private readonly ID3D11PixelShader? _depthPS;
    private ID3D11RenderTargetView? _postDepthTarget;
    private ID3D11ShaderResourceView _postDepthView = null!;

    private void ResizePostDepth(uint width, uint height)
    {
        if (Samples == 1)
        {
            _postDepthTarget = null;
            _postDepthView = _depthView;
            return;
        }

        // AO, reflections and focus each sample many neighbors. Keep one
        // contiguous R32 surface instead of fetching the MSAA buffer on every tap.
        using var depth = _device.CreateTexture2D(new Texture2DDescription(Format.R32_Float,
            width, height, mipLevels: 1, bindFlags: BindFlags.ShaderResource | BindFlags.RenderTarget));
        _postDepthTarget = Own(_device.CreateRenderTargetView(depth), true);
        _postDepthView = Own(_device.CreateShaderResourceView(depth), true);
    }

    private void PreparePostDepth(ID3D11ShaderResourceView? source = null)
    {
        source ??= _depthView;
        if (Samples == 1)
        {
            _postDepthView = source;
            return;
        }
        // The sky and post passes share the fullscreen triangle and viewport.
        _context.OMSetRenderTargets(_postDepthTarget!);
        _context.PSSetShaderResource(9, source);
        _context.PSSetShader(_depthPS);
        _context.Draw(3, 0);
        _context.PSSetShaderResource(9, null!);
    }
}
