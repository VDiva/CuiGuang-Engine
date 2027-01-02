using System.Numerics;
using CuiGuang.Core;
using Vortice.Direct3D11;
using Vortice.Mathematics;
using Format = Vortice.DXGI.Format;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    readonly record struct SeaSettings(float Clarity, float Caustics, int Channel);
    readonly record struct SeaUniforms(Vector4 Optical, Vector4 Field, Vector4 Light);

    // One periodic sun projection is shared by every clear surface in this view.
    // No render target, pipeline state or draw is needed for conventional water.
    sealed class SeaFocus
    {
        public const int Width = 512, Cells = 192;
        public readonly ID3D11RenderTargetView Target;
        public readonly ID3D11ShaderResourceView View;
        public readonly ID3D11VertexShader Vertex;
        public readonly ID3D11PixelShader Pixel;
        public readonly ID3D11BlendState Add;
        public SeaFocus(Renderer r)
        {
            using var tex = r._device.CreateTexture2D(new Texture2DDescription(Format.R16_Float,
                Width, Width, mipLevels:0, bindFlags:BindFlags.RenderTarget | BindFlags.ShaderResource,
                miscFlags:ResourceOptionFlags.GenerateMips));
            Target = r.Own(r._device.CreateRenderTargetView(tex));
            View = r.Own(r._device.CreateShaderResourceView(tex));
            Vertex = r.Own(r._device.CreateVertexShader(ShaderLibrary.Get("SeaFocus", "VSFocus").Span));
            Pixel = r.Own(r._device.CreatePixelShader(ShaderLibrary.Get("SeaFocus", "PSFocus").Span));
            Add = r.Own(r._device.CreateBlendState(new BlendDescription(Blend.One, Blend.One, Blend.One, Blend.One)));
        }
    }

    ID3D11Buffer? _seaBuffer;
    ID3D11PixelShader? _seaPixel;
    SeaFocus? _seaFocus;
    ID3D11ShaderResourceView? _windSlopes;

    // Two independent, periodic sets of short-wave slopes. Use integer wave
    // numbers so displacement derivatives and filtered edges join exactly.
    ID3D11ShaderResourceView WindSlopes()
    {
        if (_windSlopes != null) return _windSlopes;
        const int side = 256;
        var bytes = new byte[side * side * 4];
        var random = new Random(73661);
        var cosine = new float[side];
        for (int j=0;j<side;j++) cosine[j]=MathF.Cos(j*MathF.Tau/side);
        for (int band=0;band<2;band++)
        {
            var slopes = new Vector2[side*side];
            for (int j=0;j<96;j++)
            {
                float k = 3*MathF.Pow(22,random.NextSingle());
                float angle = (random.NextSingle()-.5f)*(band==0 ? 1.8f : 2.9f);
                int x = (int)MathF.Round(k*MathF.Sin(angle)), y = (int)MathF.Round(k*MathF.Cos(angle));
                int phase = random.Next(side);
                var slope = Vector2.Normalize(new Vector2(x,y))*.024f;
                for (int row=0;row<side;row++)
                for (int col=0;col<side;col++)
                    slopes[row*side+col] += slope*cosine[(phase+x*col+y*row)&(side-1)];
            }
            static byte Pack(float v) => (byte)Math.Clamp(128+v*235,0,255);
            for (int i=0;i<slopes.Length;i++)
            {
                bytes[4*i+band*2] = Pack(slopes[i].X);
                bytes[4*i+band*2+1] = Pack(slopes[i].Y);
            }
        }
        using var tex = _device.CreateTexture2D(new Texture2DDescription(Format.R8G8B8A8_UNorm,
            side,side,mipLevels:0,bindFlags:BindFlags.ShaderResource|BindFlags.RenderTarget,
            miscFlags:ResourceOptionFlags.GenerateMips));
        _context.UpdateSubresource(bytes,tex,rowPitch:side*4);
        _windSlopes = Own(_device.CreateShaderResourceView(tex));
        _context.GenerateMips(_windSlopes);
        return _windSlopes;
    }

    void PrepareSeaFocus(RenderFrame frame)
    {
        if (_captureOnly || frame.Wireframe || frame.ViewMode != SceneViewMode.Lit) return;
        foreach (var draw in _transparent)
        {
            if (draw.Sea.Caustics <= 0 || draw.Sea.Clarity <= 0) continue;
            var focus = _seaFocus ??= new(this);
            _seaBuffer ??= Own(_device.CreateBuffer(48,BindFlags.ConstantBuffer));
            _context.UpdateSubresource(new SeaUniforms(default, default, new(_bakedSun,frame.Time)), _seaBuffer);
            _context.VSSetConstantBuffer(12, _seaBuffer);
            _context.OMSetRenderTargets(focus.Target, null);
            _context.ClearRenderTargetView(focus.Target, new Color4(0,0,0,0));
            _context.OMSetBlendState(focus.Add);
            _context.RSSetViewport(0,0,SeaFocus.Width,SeaFocus.Width);
            _context.RSSetState(_doubleSided);
            _context.IASetInputLayout(null);
            _context.VSSetShader(focus.Vertex);
            _context.PSSetShader(focus.Pixel);
            _context.Draw(6*SeaFocus.Cells*SeaFocus.Cells,0);
            _context.OMSetBlendState(null!);
            _context.OMSetRenderTargets(Array.Empty<ID3D11RenderTargetView>());
            _context.VSSetConstantBuffer(12,null!);
            _context.IASetInputLayout(_layout);
            _context.GenerateMips(focus.View);
            break;
        }
    }

    void BeginSea(SeaSettings settings, bool foam)
    {
        _seaBuffer ??= Own(_device.CreateBuffer(48,BindFlags.ConstantBuffer));
        Vector4 domain = default;
        float foamBlend = 0, transport = 0;
        if (settings.Channel >= 0)
        {
            foreach (var field in _fluidDomains)
            {
                if (Math.Clamp(field.Field.Channel, 0, 255) != settings.Channel) continue;
                if (field.Field.Vertical) break;
                field.RequestWaves = true;
                field.RequestFoam |= foam;
                domain = new(field.Center.X, field.Center.Z, 1/field.Size, 1f/field.Side);
                _context.PSSetShaderResource(47, field.Waves!);
                _context.PSSetShaderResource(48, field.View);
                if (foam && field.Detail is { } coordinates)
                {
                    _context.PSSetShaderResource(91, coordinates);
                    foamBlend = field.Blend;
                    transport = 1;
                }
                break;
            }
        }
        var optical = new Vector4(settings.Clarity, settings.Caustics, foamBlend, transport);
        _context.UpdateSubresource(new SeaUniforms(optical,domain,default), _seaBuffer);
        _context.PSSetConstantBuffer(12, _seaBuffer);
        _context.PSSetShaderResource(90,WindSlopes());
        if (foam) _context.PSSetShaderResource(92,FoamTexture());
        if (settings.Caustics > 0 && _seaFocus != null) _context.PSSetShaderResource(49,_seaFocus.View);
        BindCloudNoise();
        _context.PSSetShader(_seaPixel ??= Own(_device.CreatePixelShader(ShaderLibrary.Get("ClearSea","PSClearSea").Span)));
    }

    void EndSea()
    {
        _context.PSSetShaderResource(47,null!);
        _context.PSSetShaderResource(48,null!);
        _context.PSSetShaderResource(49,null!);
        _context.PSSetShaderResource(90,null!);
        _context.PSSetShaderResource(91,null!);
        _context.PSSetShaderResource(92,null!);
        if (!_cloudsEnabled) _context.PSSetShaderResource(74,null!);
        _context.PSSetConstantBuffer(12,null!);
        _context.PSSetShader(_mainPS);
    }
}
