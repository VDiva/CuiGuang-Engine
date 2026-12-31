using System.Numerics;
using System.Windows.Media;

namespace CuiGuang.StudioBridge.Modeling;

internal static class ModelPatina
{
    // Bake a tintable, tileable wear mask. Keep the original base factor and
    // surface controls editable in the workbench and in exported glTF materials.
    public static ModelMaterial Weather(ModelMaterial input)
    {
        const int size = 512, mask = size - 1;
        var tint = input.BaseColor;
        var paint = Color.FromScRgb(1, tint.X, tint.Y, tint.Z);
        var random = new Random((paint.R << 16) | (paint.G << 8) | paint.B);
        var damage = new float[size*size];
        var grain = new byte[size*size];
        random.NextBytes(grain);
        static int At(int x, int y) => (y & mask) * size + (x & mask);
        float Unit() => random.NextSingle();

        // On the rounded box, front and back project to [.25,1] and [0,.75].
        // Bias clustered impacts toward the exposed perimeter, with less wear
        // where the rims of those projections overlap the broad painted faces.
        for (int n = 0; n < 480; n++)
        {
            float x = Unit()*size, y = Unit()*size;
            float u = MathF.Abs(x/size - .5f), v = MathF.Abs(y/size - .5f);
            float edge = Math.Clamp((MathF.Max(u,v) - .32f)*7, 0, 1);
            float band = MathF.Min(MathF.Abs(u-.2f), MathF.Abs(v-.2f));
            if (Unit() > .065f + edge*.85f + .25f*MathF.Max(0, 1 - band*13)) continue;
            float spread = 1 + (4 + 2*edge)*Unit()*Unit();
            float angle = (u > v ? MathF.PI/2 : 0) + (Unit()-.5f)*1.6f;
            var (sin, cos) = MathF.SinCos(angle);
            int count = random.Next(2, 9);
            for (int j = 0; j < count; j++)
            {
                float along = (Unit()-.5f)*spread*4, across = (Unit()-.5f)*spread*1.3f;
                float cx = x + cos*along + sin*across;
                float cy = y + sin*along - cos*across;
                float r = .55f + spread * Unit() * .78f;
                for (int b = (int)(cy-r-1); b <= cy+r+1; b++)
                    for (int a = (int)(cx-r-1); a <= cx+r+1; a++)
                    {
                        float depth = 1 + r - MathF.Sqrt((cx-a)*(cx-a) + (cy-b)*(cy-b));
                        int k = At(a,b);
                        damage[k] = MathF.Max(damage[k], depth);
                    }
            }
        }
        // Short hairline abrasions stay shallower than chipped paint.
        for (int i = 0; i < 105; i++)
        {
            float x = Unit()*size, y = Unit()*size;
            var (dx, dy) = MathF.SinCos(Unit()*MathF.Tau);
            int length = random.Next(5, 29);
            for (int j = 0; j < length; j++)
            {
                int k = At((int)(x+j*dx), (int)(y+j*dy));
                damage[k] = MathF.Max(damage[k], (.22f + .5f*Unit()) * MathF.Sin(j*MathF.PI/length));
            }
        }

        // Warm oxide is stored relative to the paint colour so multiplying by
        // the material tint in both preview and player produces the same finish.
        var oxide = Vector3.Min(new(1), new Vector3(158, 101, 52) /
            Vector3.Max(new(1), new Vector3(paint.R, paint.G, paint.B)));
        var exposed = Vector3.Lerp(new(.85f,.56f,.37f), oxide, .65f);
        float Noise(int x, int y, int period)
        {
            float Sample(int a, int b) => grain[At(a*period,b*period)] / 255f;
            int i = x / period, j = y / period;
            float tx = (float)(x % period) / period, ty = (float)(y % period) / period;
            return float.Lerp(float.Lerp(Sample(i,j), Sample(i+1,j), tx),
                float.Lerp(Sample(i,j+1), Sample(i+1,j+1), tx), ty);
        }
        var pixels = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                int k = At(x,y);
                float speck = grain[k] / 255f;
                float stain = Noise(x,y,32)*.65f + Noise(x,y,8)*.35f;
                float depth = damage[k] * (.34f + 1.32f*speck);
                float baseValue = .923f + .075f*stain + .046f*(speck-.5f);
                float shade = Math.Clamp(damage[At(x-1,y-1)] - damage[At(x+1,y+1)], -1, 1);
                float chip = Math.Clamp((depth-.65f)*1.6f, 0, 1);
                var color = Vector3.Lerp(new(baseValue - MathF.Min(.2f, depth*.23f)),
                    exposed * (.65f + .34f*stain + .25f*speck), chip) + new Vector3(.115f*shade);
                color = Vector3.Clamp(color, Vector3.Zero, Vector3.One)*255;
                pixels[k*4] = (byte)color.Z;
                pixels[k*4+1] = (byte)color.Y;
                pixels[k*4+2] = (byte)color.X;
                pixels[k*4+3] = 255;
            }
        return input with { Albedo = ModelTexture.Encode(new Core.TextureMap(input.Name+" · 旧化", size, size, pixels)) };
    }
}
