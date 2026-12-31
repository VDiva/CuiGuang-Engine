using Vortice.Direct3D11;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    private ID3D11PixelShader? _geometryPS, _deferredPS;
    private GBuffer? _gBuffer;
    private long DeferredTargetBytes => _gBuffer == null ? 0 : (long)_width * _height * Samples * 3 * 8;

    // Keep the views separate from _sizeResources so a switch to the forward
    // path releases the full-resolution buffers even without a viewport resize.
    private sealed class GBuffer : IDisposable
    {
        public readonly ID3D11RenderTargetView[] Targets = new ID3D11RenderTargetView[4];
        public readonly ID3D11ShaderResourceView[] Inputs = new ID3D11ShaderResourceView[3];

        public GBuffer(Renderer owner)
        {
            try
            {
                for (int i = 0; i < Inputs.Length; ++i)
                {
                    using var texture = owner._device.CreateTexture2D(new Texture2DDescription(
                        SceneColorFormat, (uint)owner._width, (uint)owner._height, mipLevels: 1,
                        bindFlags: BindFlags.RenderTarget | BindFlags.ShaderResource, sampleCount: owner.Samples));
                    Targets[i] = owner._device.CreateRenderTargetView(texture);
                    Inputs[i] = owner._device.CreateShaderResourceView(texture);
                }
                Targets[3] = owner._maskTarget;
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            // The last target belongs to the scene, not this G-buffer.
            for (int i = 0; i < Inputs.Length; ++i)
            {
                Inputs[i]?.Dispose();
                Targets[i]?.Dispose();
            }
        }
    }

    private void ReleaseDeferred()
    {
        _gBuffer?.Dispose();
        _gBuffer = null;
    }

    private void BeginDeferred()
    {
        _geometryPS ??= Own(_device.CreatePixelShader(ShaderLibrary.Get("Scene", "PSGBuffer", profile, Samples).Span));
        _deferredPS ??= Own(_device.CreatePixelShader(ShaderLibrary.Get("Scene", "PSDeferred", profile, Samples).Span));
        _gBuffer ??= new GBuffer(this);
        _context.OMSetRenderTargets(_gBuffer.Targets, _depth);
        _context.PSSetShader(_geometryPS);
    }

    private void ShadeDeferred()
    {
        // Detach all MRTs and writable depth before sampling them. The scene
        // mask already holds reflection/selection data from the geometry pass.
        _context.OMSetRenderTargets(_target);
        _context.RSSetState(_doubleSided);
        _context.IASetInputLayout(null);
        _context.VSSetShader(_skyVS);
        _context.PSSetShader(_deferredPS);
        for (uint i = 0; i < 3; ++i) _context.PSSetShaderResource(21 + i, _gBuffer!.Inputs[i]);
        _context.PSSetShaderResource(24, _depthView);
        _context.Draw(3, 0);
        for (uint i = 21; i <= 24; ++i) _context.PSSetShaderResource(i, null!);
        _context.OMSetRenderTargets(_sceneTargets, _depth);
    }
}
