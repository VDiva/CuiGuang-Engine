using CuiGuang.Core;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    private ID3D11PixelShader? _geometryPS, _deferredPS, _deferredSinglePS, _deferredSplitPS, _interiorPS;
    private ID3D11PixelShader? _materialPS, _opaqueMaterialPS, _boundGeometryPS;
    private ID3D11PixelShader? _halfBouncePS, _deferredBouncePS;
    private bool _litGeometry, _hasForwardSurfaces;
    // MaterialOptions.z == 1 is the ordinary High60 path.
    private const float DeferredOcclusion = 2;
    private ID3D11DepthStencilState? _markInterior, _testEdge;
    private ID3D11DepthStencilView? _interiorMask;
    private bool? _supportsInteriorMask;
    private bool? _supportsEmissionMS;
    private bool _needsTransmission;
    private GBuffer? _gBuffer;
    private long DeferredTargetBytes => _gBuffer == null ? 0 :
        (long)_width * _height * Samples * (16 + (_gBuffer.Compact ? 2 : 8) + (_interiorMask == null ? 0 : 2)) +
        (_gBuffer.BounceTarget == null ? 0 : 8L*((_width+1)/2)*((_height+1)/2));

    // Keep the views separate from _sizeResources so a switch to the forward
    // path releases the full-resolution buffers even without a viewport resize.
    private sealed class GBuffer : IDisposable
    {
        public readonly ID3D11RenderTargetView[] Targets = new ID3D11RenderTargetView[4];
        public readonly ID3D11ShaderResourceView[] Inputs = new ID3D11ShaderResourceView[3];

        public bool Compact { get; private set; }
        public ID3D11RenderTargetView? BounceTarget { get; private set; }
        public ID3D11ShaderResourceView? BounceInput { get; private set; }
        private int _compactFrames;

        public GBuffer(Renderer owner, bool compact)
        {
            try
            {
                Replace(owner, 0, SceneColorFormat);
                Replace(owner, 1, SceneColorFormat);
                Replace(owner, 2, compact ? Format.R16_Float : SceneColorFormat);
                Compact = compact;
                Targets[3] = owner._maskTarget;
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        private void Replace(Renderer owner, int index, Format format)
        {
            using var texture = owner._device.CreateTexture2D(new Texture2DDescription(
                format, (uint)owner._width, (uint)owner._height, mipLevels: 1,
                bindFlags: BindFlags.RenderTarget | BindFlags.ShaderResource, sampleCount: owner.Samples));
            var target = owner._device.CreateRenderTargetView(texture);
            ID3D11ShaderResourceView input;
            try { input = owner._device.CreateShaderResourceView(texture); }
            catch { target.Dispose(); throw; }
            Targets[index]?.Dispose();
            Inputs[index]?.Dispose();
            Targets[index] = target;
            Inputs[index] = input;
        }

        public void PrepareTransmission(Renderer owner, bool compact)
        {
            // Expand before the first transmitting draw. Don't reallocate every
            // time a branch or fence moves across the edge of the viewport.
            if (compact == Compact) { _compactFrames = 0; return; }
            if (compact && ++_compactFrames < 120) return;
            Replace(owner, 2, compact ? Format.R16_Float : SceneColorFormat);
            Compact = compact;
            _compactFrames = 0;
        }

        public void PrepareBounce(Renderer owner)
        {
            if (BounceTarget != null) return;
            using var texture = owner._device.CreateTexture2D(new Texture2DDescription(SceneColorFormat,
                (uint)(owner._width+1)/2,(uint)(owner._height+1)/2,mipLevels:1,
                bindFlags:BindFlags.RenderTarget | BindFlags.ShaderResource));
            var target = owner._device.CreateRenderTargetView(texture);
            try { BounceInput = owner._device.CreateShaderResourceView(texture); }
            catch { target.Dispose(); throw; }
            BounceTarget = target;
        }

        public void Dispose()
        {
            BounceTarget?.Dispose();
            BounceInput?.Dispose();
            // The last target belongs to the scene, not this G-buffer.
            for (int i = 0; i < Inputs.Length; ++i)
            {
                Inputs[i]?.Dispose();
                Targets[i]?.Dispose();
            }
        }
    }

    private void PrepareDeferredTargets(ref FrameData frame)
    {
        bool compact = !_needsTransmission && (Samples == 1 ||
            (_supportsEmissionMS ??= _device.CheckMultisampleQualityLevels(Format.R16_Float, Samples) > 0));
        if (_gBuffer == null) _gBuffer = new GBuffer(this, compact);
        else _gBuffer.PrepareTransmission(this, compact);
        frame.MaterialOptions.X = _gBuffer.Compact ? 1 : 0;
        // In this path depth is final after the G-buffer. Displaced water and
        // custom draws can still change it, so keep their post resolve intact.
        if (_performanceMode == RenderPerformance.High60 && Samples == 1 && _canUsePost &&
            profile == RenderProfile.Standard && _graph!.Asset.Preset == RenderPipelinePreset.HDRP &&
            _stillSample == 0 && !_captureOnly && (frame.Effects.Z > 0 ||
            (_graph.Asset.ContactShadows && frame.Flags.Y > 0)) &&
            !Array.Exists(_graph.Steps, static s => s.Op == RenderGraph.Operation.Custom) &&
            !_transparent.Exists(static d => DisplacedWater(d)))
            frame.MaterialOptions.Z = DeferredOcclusion;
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
        _hasForwardSurfaces = false;
        _litGeometry = lit;
        _geometryPS ??= Own(_device.CreatePixelShader(ShaderLibrary.Get("Scene", "PSGBuffer", profile, Samples).Span));
        _context.OMSetRenderTargets(_gBuffer!.Targets, _depth);
        _context.PSSetShader(_boundGeometryPS = _geometryPS);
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
        var shader = _geometryPS;
        if (simple)
        {
            // Early depth writes would occlude the background through holes in
            // alpha masks and dissolves. Those always use the coverage shader.
            bool solid = _performanceMode == RenderPerformance.High60 && profile == RenderProfile.Standard &&
                Samples == 1 && d.RenderFlags.X == 0 && d.RenderFlags.Y == 0 && d.Motion.W == 0;
            shader = solid
                ? _opaqueMaterialPS ??= PostShader("PSOpaqueMaterial","Scene")
                : _materialPS ??= Own(_device.CreatePixelShader(ShaderLibrary.Get("Scene","PSMaterial",profile).Span));
        }
        else _hasForwardSurfaces = true;
        if (shader == _boundGeometryPS) return;
        _context.PSSetShader(_boundGeometryPS = shader);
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

    private void ShadeDeferred(bool adaptive, in FrameData frame)
    {
        writingGBuffer = false;
        bool hasBounce = frame.SunColor.W > 0;
        // Adaptive shading already handles interiors once. Preserve full
        // per-sample lighting on its edges, on secondary cameras and in exports.
        bool split = hasBounce && Samples == 4 && !adaptive && _litGeometry &&
            profile == RenderProfile.Standard && _stillSample == 0 && !_captureOnly;
        bool halfBounce = hasBounce && _performanceMode == RenderPerformance.High60 && _litGeometry &&
            profile == RenderProfile.Standard && _graph!.Asset.Preset == RenderPipelinePreset.HDRP &&
            Samples == 1 && _stillSample == 0 && !_captureOnly;
        ref var lighting = ref (halfBounce ? ref _deferredBouncePS : ref (Samples == 1 ? ref _deferredSinglePS :
            ref (split ? ref _deferredSplitPS : ref _deferredPS)));
        lighting ??= Own(_device.CreatePixelShader(ShaderLibrary.Get("Scene",
            halfBounce ? "PSDeferredBounce" : split ? "PSDeferredSplit" : "PSDeferred", profile, Samples).Span));
        SetInteriorMask(adaptive);
        // Detach all MRTs and writable depth before sampling them. The scene
        // mask already holds reflection/selection data from the geometry pass.
        _context.OMSetRenderTargets(_target, _interiorMask);
        _context.RSSetState(_doubleSided);
        _context.IASetInputLayout(null);
        _context.VSSetShader(_skyVS);
        for (uint i = 0; i < 3; ++i) _context.PSSetShaderResource(21 + i, _gBuffer!.Inputs[i]);
        _context.PSSetShaderResource(24, _depthView);
        bool earlyAO = frame.MaterialOptions.Z == DeferredOcclusion && frame.Effects.Z > 0;
        if (earlyAO)
        {
            _context.PSSetShaderResource(3, _depthView);
            DrawOcclusion();
            _context.PSSetShaderResource(3, null!);
        }
        if (halfBounce)
        {
            _gBuffer!.PrepareBounce(this);
            _context.OMSetRenderTargets(_gBuffer.BounceTarget!);
            _context.RSSetViewport(0,0,(_width+1)/2,(_height+1)/2);
            _context.PSSetShader(_halfBouncePS ??= PostShader("PSHalfBounce","Scene"));
            _context.Draw(3,0);
        }
        if (halfBounce || earlyAO)
        {
            _context.OMSetRenderTargets(_target);
            _context.RSSetViewport(0,0,_width,_height);
            if (halfBounce) _context.PSSetShaderResource(46,_gBuffer!.BounceInput!);
        }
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
        _context.PSSetShader(lighting);
        _context.Draw(3, 0);
        if (earlyAO) _context.PSSetShaderResource(34,null!);
        if (halfBounce) _context.PSSetShaderResource(46,null!);
        if (_interiorMask != null) _context.OMSetDepthStencilState(_normalDepth);
        for (uint i = 21; i <= 24; ++i) _context.PSSetShaderResource(i, null!);
        _context.OMSetRenderTargets(_sceneTargets, _depth);
    }
}
