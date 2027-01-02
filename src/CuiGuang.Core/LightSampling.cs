using System.Numerics;

namespace CuiGuang.Core;

/// <summary>CPU sampler shared by the light baker and the desktop IBL prefilter.</summary>
internal sealed class LightSampling(TextureMap map, bool srgb)
{
    readonly byte[] pixels = map.Bgra;
    internal TextureMap Source { get; } = map;
    readonly int width = map.Width, height = map.Height;
    readonly bool radiance = map.Radiance;
    public static Vector3 Linear(Vector3 rgb)
    {
        rgb = Vector3.Clamp(rgb, Vector3.Zero, Vector3.One);
        return rgb * (rgb * (rgb * .305306f + new Vector3(.682171f)) + new Vector3(.012523f));
    }

    public Vector3 Pixel(int x, int y)
    {
        int index = (y * width + x) * 4;
        var c = new Vector3(pixels[index+2], pixels[index+1], pixels[index]);
        if (radiance)
            return pixels[index+3] == 0 ? default :
                Vector3.Min(c * MathF.ScaleB(1, pixels[index+3]-136), new Vector3(65504));
        return srgb ? Linear(c / 255) : c / 255;
    }

    public Vector3 Sample(float u, float v, bool wrapV = false)
    {
        float x = (u - MathF.Floor(u)) * width - .5f;
        float y = (wrapV ? v - MathF.Floor(v) : Math.Clamp(v,0,1)) * height - .5f;
        int i = (int)MathF.Floor(x), j = (int)MathF.Floor(y);
        int i0 = i < 0 ? width-1 : i, i1 = i+1 == width ? 0 : i+1;
        int j0 = j < 0 ? (wrapV ? height-1 : 0) : j;
        int j1 = j+1 == height ? (wrapV ? 0 : height-1) : j+1;
        return Vector3.Lerp(Vector3.Lerp(Pixel(i0,j0),Pixel(i1,j0),x-i),
            Vector3.Lerp(Pixel(i0,j1),Pixel(i1,j1),x-i),y-j);
    }

    public Vector3 Panorama(Vector3 ray, float yaw = 0) =>
        Sample(.5f + (MathF.Atan2(ray.X,-ray.Z) + yaw) / MathF.Tau,
            MathF.Acos(Math.Clamp(ray.Y,-1,1)) / MathF.PI);
}
