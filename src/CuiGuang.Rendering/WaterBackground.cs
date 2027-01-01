using Vortice.Direct3D11;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    private ID3D11DepthStencilView _waterDepth = null!;
    private ID3D11Texture2D? _waterCopy;
    private ID3D11ShaderResourceView? _waterCopyView;
    private ID3D11Texture2D? _waveDepthBuffer;
    private ID3D11DepthStencilView? _waveDepth;
    private ID3D11ShaderResourceView? _waveDepthView;

    private static bool DisplacedWater(in DrawCommand draw) =>
        draw.Data.Material.W == (int)Core.SurfaceModel.Water && draw.Data.Swell.W > 0 && draw.Data.Tint.W > .001f;

    // A folded wave may cover a sample several times, even on a single grid.
    // Find the front surface per MSAA sample without overwriting the opaque
    // depth used for refraction and non-water transparency.
    private ID3D11DepthStencilView? PrepareWaveDepth()
    {
        foreach (var draw in _transparent)
        {
            if (!DisplacedWater(draw)) continue;
            if (_waveDepth == null)
            {
                _waveDepthBuffer = Own(_device.CreateTexture2D(_depthBuffer.Description), true);
                var type = Samples == 1 ? DepthStencilViewDimension.Texture2D : DepthStencilViewDimension.Texture2DMultisampled;
                _waveDepth = Own(_device.CreateDepthStencilView(_waveDepthBuffer,
                    new DepthStencilViewDescription(type, DepthFormat)), true);
                _waveDepthView = Own(_device.CreateShaderResourceView(_waveDepthBuffer, _depthView.Description), true);
            }
            _context.CopyResource(_waveDepthBuffer!, _depthBuffer);
            _context.OMSetRenderTargets(Array.Empty<ID3D11RenderTargetView>(), _waveDepth);
            _context.OMSetDepthStencilState(_normalDepth);
            _context.IASetInputLayout(_layout);
            _context.VSSetShader(_mainVS);
            _context.PSSetShader(null);
            DrawTransparentBatches(false, depthOnly: true);
            return _waveDepth;
        }
        return null;
    }

    // Background for refraction. Flat water can reuse this depth for post.
    private bool PrepareWaterBackground(out ID3D11DepthStencilView? waves)
    {
        waves = null;
        foreach (var draw in _transparent)
        {
            if (draw.Graph?.Hlsl.Contains("CgDepthFade(",StringComparison.Ordinal) != true &&
                draw.Data.Layer.Glass.W <= 0 && (draw.Data.Material.W != (int)Core.SurfaceModel.Water || draw.Data.Grain.W == 0)) continue;
            _context.OMSetRenderTargets(Array.Empty<ID3D11RenderTargetView>());
            if (_resolved != null)
            {
                _context.ResolveSubresource(_resolved, 0, _color, 0, SceneColorFormat);
                PreparePostDepth();
            }
            else
            {
                // With one sample the main colour target is still being written.
                // The depth surface can be read through a read-only DSV.
                if (_waterCopy == null)
                {
                    _waterCopy = Own(_device.CreateTexture2D(new Texture2DDescription(SceneColorFormat,
                        (uint)_width, (uint)_height, mipLevels: 1, bindFlags: BindFlags.ShaderResource)), true);
                    _waterCopyView = Own(_device.CreateShaderResourceView(_waterCopy), true);
                }
                _context.CopyResource(_waterCopy, _color);
            }
            waves = PrepareWaveDepth();
            _context.OMSetRenderTargets(_sceneTargets, _waterDepth);
            _context.PSSetShaderResource(2, _waterCopyView ?? _colorView);
            _context.PSSetShaderResource(3, Samples == 1 ? _depthView : _postDepthView);
            return true;
        }
        return false;
    }
}
