using Vortice.Direct3D11;
using Format = Vortice.DXGI.Format;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    ID3D11ShaderResourceView? _foamTexture;
    const int FoamSide = 512;
    static readonly Lazy<byte[]> FoamPattern = new(BuildFoamPattern);

    // Coverage, not colour. The mip chain integrates the small bubbles at a
    // distance. All random numbers are used once, never in the frame loop.
    ID3D11ShaderResourceView FoamTexture()
    {
        if (_foamTexture != null) return _foamTexture;
        using var tex = _device.CreateTexture2D(new Texture2DDescription(Format.R8G8B8A8_UNorm,
            FoamSide, FoamSide, mipLevels:0, bindFlags:BindFlags.ShaderResource | BindFlags.RenderTarget,
            miscFlags:ResourceOptionFlags.GenerateMips));
        _context.UpdateSubresource(FoamPattern.Value, tex, rowPitch:FoamSide*4);
        _foamTexture = Own(_device.CreateShaderResourceView(tex));
        _context.GenerateMips(_foamTexture);
        return _foamTexture;
    }

    static byte[] BuildFoamPattern()
    {
        const int size = FoamSide, mask = size-1;
        var data = new byte[size*size*4];
        var random = new Random(52379);
        static byte Pack(float x) => (byte)Math.Clamp(255*x+.5f,0,255);
        // A hierarchy of intersecting clusters, water-filled holes and
        // isolated bubbles. Each channel is periodic across both axes.
        void Scatter(int channel, int count, float min, float max, float softness)
        {
            for (int j=0; j<count; j++)
            {
                float x = size*random.NextSingle(), y = size*random.NextSingle();
                float u = random.NextSingle(), r = min+(max-min)*u*u;
                float alpha = .46f+.54f*random.NextSingle();
                float feather = Math.Max(.85f, r*softness);
                for (int iy=(int)(y-r-1); iy<=y+r+1; iy++)
                for (int ix=(int)(x-r-1); ix<=x+r+1; ix++)
                {
                    float d = MathF.Sqrt((ix-x)*(ix-x)+(iy-y)*(iy-y));
                    float a = Math.Clamp((r+.45f-d)/feather,0,1);
                    int k = (((iy&mask)*size)+(ix&mask))*4+channel;
                    data[k] = Math.Max(data[k],Pack(alpha*a*a*(3-2*a)));
                }
            }
        }
        Scatter(0, 680, 8, 50, .98f);
        Scatter(1, 3400, 1.6f, 16, .57f);
        Scatter(2, 16400, .68f, 3.65f, .48f);
        Scatter(3, 30000, .5f, 1.45f, .28f);
        return data;
    }
}
