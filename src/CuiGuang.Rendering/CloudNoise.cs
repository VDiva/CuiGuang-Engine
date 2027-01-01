using Vortice.Direct3D11;
using Vortice.DXGI;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    // One periodic 3D tile for both camera and sun rays. R stores the fBm
    // shape and G stores Worley F1. No work for scenes without clouds.
    const int CloudSize = 64, CloudTexelBytes = 2;
    static readonly Lazy<byte[]> CloudNoise = new(BuildCloudNoise);
    ID3D11ShaderResourceView? _cloudNoise;
    ID3D11PixelShader? _cloudShader;
    ID3D11RenderTargetView? _cloudTarget;
    ID3D11ShaderResourceView? _cloudLayer;
    bool _cloudsEnabled, _cloudSunEnabled;
    ID3D11PixelShader? _cloudSunShader;
    ID3D11RenderTargetView? _cloudSunTarget;
    ID3D11ShaderResourceView? _cloudSunView;
    int CloudSunSize => Math.Clamp(Math.Max(_width, _height) / 2, 128, 512);

    void BindCloudNoise()
    {
        if (_cloudNoise == null)
        {
            using var texture = _device.CreateTexture3D(new Texture3DDescription(Format.R8G8_UNorm,
                CloudSize, CloudSize, CloudSize, mipLevels: 0, bindFlags: BindFlags.ShaderResource | BindFlags.RenderTarget,
                miscFlags: ResourceOptionFlags.GenerateMips));
            const int row = CloudSize * CloudTexelBytes;
            _context.UpdateSubresource(CloudNoise.Value, texture, rowPitch: row, depthPitch: row * CloudSize);
            _cloudNoise = Own(_device.CreateShaderResourceView(texture));
            _context.GenerateMips(_cloudNoise);
        }
        _context.PSSetShaderResource(74, _cloudNoise);
    }

    // Store only in-scattered light and opacity. Reuse the same integration
    // for the sky and geometry behind the layer, independent of scene depth.
    void DrawCloudLayer()
    {
        uint w = (uint)(_width + 1) / 2, h = (uint)(_height + 1) / 2;
        _cloudShader ??= Own(_device.CreatePixelShader(ShaderLibrary.Get("Scene", "PSCloudLayer").Span));
        if (_cloudTarget == null)
        {
            using var texture = _device.CreateTexture2D(new Texture2DDescription(SceneColorFormat, w, h,
                mipLevels: 1, bindFlags: BindFlags.ShaderResource | BindFlags.RenderTarget));
            _cloudLayer = Own(_device.CreateShaderResourceView(texture), true);
            _cloudTarget = Own(_device.CreateRenderTargetView(texture), true);
        }
        _context.RSSetState(_doubleSided);
        _context.IASetInputLayout(null);
        _context.VSSetShader(_skyVS);
        if (_cloudSunEnabled) DrawCloudSun();
        _context.OMSetRenderTargets(_cloudTarget, null);
        _context.RSSetViewport(0, 0, w, h);
        if (_cloudSunEnabled)
        {
            _context.GenerateMips(_cloudSunView!);
            _context.PSSetShaderResource(76, _cloudSunView!);
        }
        _context.PSSetShader(_cloudShader);
        _context.Draw(3, 0);
        _context.IASetInputLayout(_layout);
    }

    // Project transmittance along the sun onto the cloud base once, so each
    // sample in the valley can use filtered lookups instead of another 3D march.
    void DrawCloudSun()
    {
        uint side = (uint)CloudSunSize;
        _cloudSunShader ??= Own(_device.CreatePixelShader(ShaderLibrary.Get("Scene", "PSCloudSun").Span));
        if (_cloudSunTarget == null)
        {
            using var texture = _device.CreateTexture2D(new Texture2DDescription(Format.R8_UNorm, side, side,
                mipLevels: 0, bindFlags: BindFlags.ShaderResource | BindFlags.RenderTarget,
                miscFlags: ResourceOptionFlags.GenerateMips));
            _cloudSunView = Own(_device.CreateShaderResourceView(texture), true);
            _cloudSunTarget = Own(_device.CreateRenderTargetView(texture), true);
        }
        _context.OMSetRenderTargets(_cloudSunTarget, null);
        _context.RSSetViewport(0, 0, side, side);
        _context.PSSetShader(_cloudSunShader);
        _context.Draw(3, 0);
    }

    static byte[] BuildCloudNoise()
    {
        const int size = CloudSize;
        var values = new float[size * size * size];
        var random = new Random(31973);
        static float Fade(float t) => t * t * (3 - 2 * t);
        float weight = 1, total = 0;
        for (int cells = 8; cells <= size; cells *= 2)
        {
            var lattice = new byte[cells * cells * cells];
            random.NextBytes(lattice);
            int step = size / cells;
            int next = 0;
            for (int z = 0; z < size; ++z)
            {
                int z0 = z / step * cells * cells, z1 = (z / step + 1) % cells * cells * cells;
                float fz = Fade(z % step / (float)step);
                for (int y = 0; y < size; ++y)
                {
                    int y0 = y / step * cells, y1 = (y / step + 1) % cells * cells;
                    float fy = Fade(y % step / (float)step);
                    for (int x = 0; x < size; ++x)
                    {
                        int x0 = x / step, x1 = (x0 + 1) % cells;
                        float fx = Fade(x % step / (float)step);
                        float Row(int at) => float.Lerp(lattice[at + x0], lattice[at + x1], fx);
                        values[next++] += weight * float.Lerp(float.Lerp(Row(z0+y0), Row(z0+y1), fy),
                            float.Lerp(Row(z1+y0), Row(z1+y1), fy), fz);
                    }
                }
            }
            total += weight;
            weight *= .55f;
        }
        var result = new byte[values.Length * CloudTexelBytes];
        for (int i = 0; i < values.Length; ++i)
            result[i * CloudTexelBytes] = (byte)MathF.Round(values[i] / total);
        BakeCloudCells(values, result);
        return result;
    }

    static void BakeCloudCells(float[] distanceSquared, byte[] result)
    {
        // F1 saturates at one cell width. Visit only that neighbourhood of
        // each feature point, wrapping texels across the power-of-two tile.
        const int cells = 8, radius = CloudSize / cells, mask = CloudSize - 1;
        Array.Fill(distanceSquared, (float)(radius * radius));
        var random = new Random(7531);
        for (int z = 0; z < cells; ++z)
        for (int y = 0; y < cells; ++y)
        for (int x = 0; x < cells; ++x)
        {
            float px = (x + random.NextSingle()) * radius;
            float py = (y + random.NextSingle()) * radius;
            float pz = (z + random.NextSingle()) * radius;
            for (int k = (int)pz - radius + 1; k <= (int)pz + radius; ++k)
            {
                float dz = k - pz;
                for (int j = (int)py - radius + 1; j <= (int)py + radius; ++j)
                {
                    float dy = j - py, yz = dy * dy + dz * dz;
                    if (yz >= radius * radius) continue;
                    int row = ((k & mask) * CloudSize + (j & mask)) * CloudSize;
                    for (int i = (int)px - radius + 1; i <= (int)px + radius; ++i)
                    {
                        float dx = i - px;
                        int at = row + (i & mask);
                        distanceSquared[at] = MathF.Min(distanceSquared[at], dx * dx + yz);
                    }
                }
            }
        }
        for (int i = 0; i < distanceSquared.Length; ++i)
            result[i * CloudTexelBytes + 1] = (byte)MathF.Round(MathF.Sqrt(distanceSquared[i]) * (255f / radius));
    }
}
