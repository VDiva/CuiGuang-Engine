using CuiGuang.Core;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    private ID3D11PixelShader? _geometryPS, _deferredPS, _deferredSinglePS, _interiorPS;
    private ID3D11PixelShader? _materialPS;
    private bool _litGeometry, _usingMaterialPS;
    private ID3D11DepthStencilState? _markInterior, _testEdge;
    private ID3D11DepthStencilView? _interiorMask;
    private bool? _supportsInteriorMask;
    private GBuffer? _gBuffer;
    private long DeferredTargetBytes => _gBuffer == null ? 0 :
        (long)_width * _height * Samples * (3 * 8 + (_interiorMask == null ? 0 : 2));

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
        _interiorMask?.Dispose();
        _interiorMask = null;
        _gBuffer?.Dispose();
        _gBuffer = null;
    }

    private void BeginDeferred(bool lit)
    {
        writingGBuffer = true;
        _litGeometry = lit;
        _usingMaterialPS = false;
        _geometryPS ??= Own(_device.CreatePixelShader(ShaderLibrary.Get("Scene", "PSGBuffer", profile, Samples).Span));
        ref var lighting = ref (Samples == 1 ? ref _deferredSinglePS : ref _deferredPS);
        lighting ??= Own(_device.CreatePixelShader(ShaderLibrary.Get("Scene", "PSDeferred", profile, Samples).Span));
        _gBuffer ??= new GBuffer(this);
        _context.OMSetRenderTargets(_gBuffer.Targets, _depth);
        _context.PSSetShader(_geometryPS);
    }

    private void BindGeometryShader(in DrawCommand draw)
    {
        // Match the forward fallbacks in writeGeometry. A graph always uses
        // the full variant as its own shader may still be compiling.
        var d = draw.Data;
        bool simple = _litGeometry && draw.Graph == null && d.RenderFlags.Z == 0 &&
            d.Material.W != (float)SurfaceModel.Water && d.BakeOrigin.W == 0 && d.ProbeAmbient.W == 0 &&
            d.Toon.X == 0 && d.Glow.W == 0 && d.Layer.Coat.Y == 0 && d.Layer.Highlight.W == 0 &&
            d.Layer.Display.X == 0 && d.Layer.Display.W == 0;
        if (simple == _usingMaterialPS) return;
        if (simple) _materialPS ??= Own(_device.CreatePixelShader(ShaderLibrary.Get("Scene","PSMaterial",profile).Span));
        _context.PSSetShader(simple ? _materialPS : _geometryPS);
        _usingMaterialPS = simple;
    }

    private void SetInteriorMask(bool enabled)
    {
        if (!enabled || Samples != 4 ||
            !(_supportsInteriorMask ??= _device.CheckMultisampleQualityLevels(Format.D16_UNorm, 4) > 0))
        {
            _interiorMask?.Dispose();
            _interiorMask = null;
            return;
        }
        if (_interiorMask != null) return;
        _interiorPS ??= Own(_device.CreatePixelShader(ShaderLibrary.Get("Scene", "PSInterior", profile, Samples).Span));
        _markInterior ??= Own(_device.CreateDepthStencilState(
            new DepthStencilDescription(true, DepthWriteMask.All, ComparisonFunction.Always)));
        _testEdge ??= Own(_device.CreateDepthStencilState(
            new DepthStencilDescription(true, DepthWriteMask.Zero, ComparisonFunction.Greater)));
        using var texture = _device.CreateTexture2D(new Texture2DDescription(
            Format.D16_UNorm, (uint)_width, (uint)_height, mipLevels: 1,
            bindFlags: BindFlags.DepthStencil, sampleCount: Samples));
        _interiorMask = _device.CreateDepthStencilView(texture);
    }

    private void ShadeDeferred(bool adaptive)
    {
        writingGBuffer = false;
        SetInteriorMask(adaptive);
        // Detach all MRTs and writable depth before sampling them. The scene
        // mask already holds reflection/selection data from the geometry pass.
        _context.OMSetRenderTargets(_target, _interiorMask);
        _context.RSSetState(_doubleSided);
        _context.IASetInputLayout(null);
        _context.VSSetShader(_skyVS);
        for (uint i = 0; i < 3; ++i) _context.PSSetShaderResource(21 + i, _gBuffer!.Inputs[i]);
        _context.PSSetShaderResource(24, _depthView);
        if (_interiorMask != null)
        {
            // VSSky emits z=1. Pixels discarded by PSInterior keep z=0, so
            // only their samples reach the original per-sample lighting shader.
            _context.ClearDepthStencilView(_interiorMask, DepthStencilClearFlags.Depth, 0, 0);
            _context.OMSetDepthStencilState(_markInterior);
            _context.PSSetShader(_interiorPS);
            _context.Draw(3, 0);
            _context.OMSetDepthStencilState(_testEdge);
        }
        _context.PSSetShader(Samples == 1 ? _deferredSinglePS : _deferredPS);
        _context.Draw(3, 0);
        if (_interiorMask != null) _context.OMSetDepthStencilState(_normalDepth);
        for (uint i = 21; i <= 24; ++i) _context.PSSetShaderResource(i, null!);
        _context.OMSetRenderTargets(_sceneTargets, _depth);
    }
}
