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
    private ID3D11Buffer? _scaleBuffer;
    private int _outputWidth, _outputHeight;
    private bool _resizeOutput;
    private bool IsScaled => _width != _outputWidth || _height != _outputHeight;
    public int InternalWidth => _width;
    public int InternalHeight => _height;

    private ResolutionController _resolution;
    private bool _dynamicTiming;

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

    private ID3D11Texture2D ScaleScene()
    {
        if (_scaledColor == null)
        {
            _scalePS ??= PostShader("PSScale","Spatial");
            _scaleBuffer ??= Own(_device.CreateBuffer(16,BindFlags.ConstantBuffer));
            _scaleInput = Own(_device.CreateShaderResourceView(_postColor),true);
            _scaledColor = Own(_device.CreateTexture2D(new Texture2DDescription(ColorFormat,
                (uint)_outputWidth,(uint)_outputHeight,mipLevels:1,bindFlags:BindFlags.RenderTarget)),true);
            _scaleTarget = Own(_device.CreateRenderTargetView(_scaledColor),true);
        }
        _context.OMSetRenderTargets(_scaleTarget!);
        _context.UpdateSubresource(new Vector4(1f/_outputWidth,1f/_outputHeight,_width,_height),_scaleBuffer!);
        _context.RSSetViewport(0,0,_outputWidth,_outputHeight);
        _context.RSSetState(_doubleSided);
        _context.IASetInputLayout(null);
        _context.VSSetShader(_skyVS);
        _context.PSSetConstantBuffer(11,_scaleBuffer!);
        _context.PSSetShaderResource(31,_scaleInput!);
        _context.PSSetShader(_scalePS);
        _context.Draw(3,0);
        _context.PSSetShaderResource(31,null!);
        _context.PSSetConstantBuffer(11,null!);
        _context.OMSetRenderTargets(Array.Empty<ID3D11RenderTargetView>());
        return _scaledColor;
    }
}
