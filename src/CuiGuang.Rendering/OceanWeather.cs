using System.Numerics;
using CuiGuang.Core;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    // Keep the primitive serializable as a quad. All oceans of a given detail
    // share immutable geometry, even when wave direction and dimensions differ.
    private static readonly Lazy<Mesh> SmallGrid = new(() => BuildGrid(48));
    private static readonly Lazy<Mesh> MediumGrid = new(() => BuildGrid(128));
    private static readonly Lazy<Mesh> LargeGrid = new(() => BuildGrid(320));

    private static Mesh OceanGrid(in Matrix4x4 world, float wavelength)
    {
        float span = MathF.Sqrt(Math.Max(world.M11*world.M11 + world.M13*world.M13,
                                         world.M31*world.M31 + world.M33*world.M33));
        return (span < wavelength*2 ? SmallGrid : span < wavelength*6 ? MediumGrid : LargeGrid).Value;
    }

    private static Mesh BuildGrid(int n)
    {
        var v = new Vertex[(n+1)*(n+1)];
        var indices = new int[6*n*n];
        for (int z=0; z<=n; ++z)
        for (int x=0; x<=n; ++x)
        {
            var uv = new Vector2(x,z)/n;
            v[z*(n+1)+x] = new(new(uv.X-.5f,0,uv.Y-.5f), Vector3.UnitY, Vector4.One, uv);
        }
        // The water depth prepass resolves overlapping crests regardless
        // of the order in which the grid cells reach the rasterizer.
        int at = 0;
        for (int z=0; z<n; ++z)
        for (int x=0; x<n; ++x)
        {
            int i = z*(n+1)+x;
            indices[at++] = i; indices[at++] = i+n+1; indices[at++] = i+n+2;
            indices[at++] = i+n+2; indices[at++] = i+1; indices[at++] = i;
        }
        return new(v,indices,new("Ocean",.13f,Kind:(int)SurfaceModel.Water));
    }

    private static void PrepareWeather(Scene scene, RenderFrame input, ref FrameData frame)
    {
        if (input.Time < -5 || input.Wireframe ||
            ClimateComponent.Find(scene) is not { UsesWeatherMeshes: false } climate) return;
        float amount = float.IsFinite(climate.Density) ? Math.Clamp(climate.Density,0,1) : 0;
        if (amount <= 0) return;
        float rain = climate.Weather is SkyWeather.Rain or SkyWeather.Thunderstorm ? amount : 0;
        float snow = climate.Weather == SkyWeather.Snow ? amount : 0;
        float storm = climate.Weather == SkyWeather.Thunderstorm ? amount : 0;
        float fog = climate.Weather == SkyWeather.Fog ? amount : 0;
        float wind = float.IsFinite(climate.Wind) ? Math.Clamp(climate.Wind,-12,12) : 0;
        float flash = storm * ClimateComponent.Lightning(Math.Max(0,input.Time));
        float daylight = Math.Clamp(frame.SunIntensity.W,0,1);
        frame.Weather = new(rain,snow,storm,fog);
        frame.Atmosphere = new(wind,flash,climate.Clouds ? amount : 0,daylight);
        // Modulate only this frame. Switching to Clear or disabling the
        // controller restores the original environment without a backup.
        float overcast = .55f*rain + .38f*storm + .69f*snow + .81f*fog;
        frame.SunColor *= new Vector4(1 - overcast, 1 - overcast, 1 - overcast, 1);
        frame.Sky.Z *= 1 - .40f*rain - .31f*storm + .12f*snow + .21f*flash;
        frame.Sky.W *= 1 + .22f*snow + .18f*fog + .46f*flash;
        frame.Grade.X *= 1 - .2f*rain - .16f*snow - .35f*fog;
        frame.Grade.Z -= .23f*rain + .22f*snow + .1f*fog;
    }

    private void DrawSpray()
    {
        foreach (var draw in _transparent)
        {
            var data = draw.Data;
            bool contact = draw.Disturbance != null && data.Swell.W>0;
            if ((!contact && (data.Swell.Z < .04f || data.RenderFlags.W <= 0)) ||
                data.Grain.Z <= 0 || data.Tint.W <= 0)
                continue;
            if (contact) _context.VSSetShaderResource(16,draw.Disturbance!);
            if (draw.NearShore!=null) _context.VSSetShaderResource(18,draw.NearShore);
            _context.IASetInputLayout(null);
            _context.RSSetState(_doubleSided);
            _context.VSSetShader(_sprayVS);
            _context.PSSetShader(_sprayPS);
            _context.UpdateSubresource(data, _objectBuffer);
            _context.Draw(160*160*6,0);
            DrawCalls++;
            if (contact && data.Swell.Z>0 && data.RenderFlags.W>0) DrawImpacts(draw.Disturbance!);
        }
    }

    private void DrawWeather(in FrameData frame)
    {
        float amount = frame.Weather.X + frame.Weather.Y;
        if (amount <= 0) return;
        _context.IASetInputLayout(null);
        _context.RSSetState(_doubleSided);
        _context.OMSetDepthStencilState(_transparentDepth);
        _context.OMSetBlendState(_alphaBlend);
        _context.VSSetShader(_weatherVS);
        _context.PSSetShader(_weatherPS);
        _context.Draw(6u * (uint)Math.Ceiling(amount * (frame.Weather.Y > 0 ? 33000 : 18500)),0);
        _context.OMSetBlendState(null!);
        DrawCalls++;
    }
}
