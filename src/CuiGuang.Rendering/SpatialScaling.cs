using System.Numerics;
using CuiGuang.Core;
using Vortice.Direct3D11;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    private ID3D11Texture2D? _scaledColor;
    private ID3D11ShaderResourceView? _scaleInput;
    private ID3D11RenderTargetView? _scaleTarget;
    private ID3D11PixelShader? _scalePS;
    private ID3D11PixelShader? _temporalScalePS;
    private ID3D11Buffer? _scaleBuffer;
    private int _outputWidth, _outputHeight;
    private bool _resizeOutput;
    private bool IsScaled => _width != _outputWidth || _height != _outputHeight;
    public int InternalWidth => _width;
    public int InternalHeight => _height;

    private ResolutionController _resolution;
    private bool _dynamicTiming;
    public double ResolutionP90Milliseconds => _resolution.P90;
    public string ResolutionDecision => _dynamicTiming ? _resolution.Decision ?? "waiting" : "fixed";
    public int ResolutionSampleFrame { get; private set; }

    private RenderFrame PrepareScale(RenderFrame frame, RenderPipelineAsset asset, bool gameView)
    {
        if (frame.Width is <1 or >16384 || frame.Height is <1 or >16384)
            throw new ArgumentOutOfRangeException(nameof(frame),"Invalid D3D11 viewport dimensions.");
        _resizeOutput = _outputWidth!=frame.Width || _outputHeight!=frame.Height;
        _outputWidth=frame.Width;
        _outputHeight=frame.Height;
        bool auto = gameView && !IsSoftware && asset.DynamicResolution != null;
        if (!auto || _resizeOutput) _resolution = default;
        _dynamicTiming = false;
        ResolutionSampleFrame = 0;
        if (!auto && asset.RenderScale >= 1) return frame;
        if (_captureOnly || _stillSample!=0 || frame.TransparentBackground ||
            frame.ViewMode!=SceneViewMode.Lit || frame.Wireframe || ParticleOverdraw ||
            _frameCamera?.Get<PixelPerfectCameraComponent>() != null)
        {
            _resolution = default;
            return frame;
        }
        float scale = asset.RenderScale;
        if (auto)
        {
            _dynamicTiming = true;
            var sample = LastGpuTiming.GetValueOrDefault();
            ResolutionSampleFrame = sample.Frame;
            scale = _resolution.Update(asset, _frameNumber, sample.Frame, sample.Total);
        }
        if (scale >= 1) return frame;
        int width = Math.Max(1,(int)Math.Round(frame.Width*scale));
        int height = Math.Max(1,(int)Math.Round(frame.Height*scale));
        return frame with { Width=width, Height=height };
    }

    private void ResetScale()
    {
        _scaledColor=null;
        _scaleInput=null;
        _scaleTarget=null;
    }

    private ID3D11Texture2D ScaleScene((ID3D11Texture2D Texture, ID3D11RenderTargetView View)? destination)
    {
        if (destination == null && _scaledColor == null)
        {
            _scaledColor = Own(_device.CreateTexture2D(new Texture2DDescription(ColorFormat,
                (uint)_outputWidth,(uint)_outputHeight,mipLevels:1,bindFlags:BindFlags.RenderTarget)),true);
            _scaleTarget = Own(_device.CreateRenderTargetView(_scaledColor),true);
        }
        var view = destination?.View ?? _scaleTarget!;
        _scaleBuffer ??= Own(_device.CreateBuffer(16,BindFlags.ConstantBuffer));
        _context.UpdateSubresource(new Vector4(1f/_outputWidth,1f/_outputHeight,_width,_height),_scaleBuffer!);
        _context.RSSetViewport(0,0,_outputWidth,_outputHeight);
        _context.RSSetState(_doubleSided);
        _context.IASetInputLayout(null);
        _context.VSSetShader(_skyVS);
        _context.PSSetConstantBuffer(11,_scaleBuffer!);
        if (TemporalUpscaleActive)
        {
            // High60 tone maps once at internal resolution. Resolve into a pair of
            // native-size destinations so neither grain nor UI re-enters history.
            BindReactiveCoverage();
            _displayTargets[0] = _nextHistory!.Target;
            _displayTargets[1] = view;
            _context.OMSetRenderTargets(_displayTargets,null);
            Array.Clear(_displayTargets);
            _context.PSSetConstantBuffer(8,_postBuffer!);
            _context.PSSetShaderResource(3,_postDepthView);
            if (_post.PreviousLook.Y > 0) _context.PSSetShaderResource(37,_rigidMotionTarget!.Input);
            _context.PSSetShaderResource(31,_finishSource!.Input);
            _context.PSSetShaderResource(32,_history!.Input);
            _context.PSSetShader(_temporalScalePS ??= PostShader("PSTemporalScale"));
        }
        else
        {
            _context.OMSetRenderTargets(view);
            _context.PSSetShaderResource(31,_scaleInput ??= Own(_device.CreateShaderResourceView(_postColor),true));
            _context.PSSetShader(_scalePS ??= PostShader("PSScale","Spatial"));
        }
        _context.Draw(3,0);
        if (TemporalUpscaleActive)
        {
            EndReactiveCoverage();
            (_history,_nextHistory)=(_nextHistory,_history);
            _context.PSSetConstantBuffer(8,null!);
            _context.PSSetShaderResource(3,null!);
            if (_post.PreviousLook.Y > 0) _context.PSSetShaderResource(37,null!);
            _context.PSSetShaderResource(32,null!);
        }
        _context.PSSetShaderResource(31,null!);
        _context.PSSetConstantBuffer(11,null!);
        _context.OMSetRenderTargets(Array.Empty<ID3D11RenderTargetView>());
        return destination?.Texture ?? _scaledColor!;
    }
}
