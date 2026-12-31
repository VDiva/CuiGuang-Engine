using System.Numerics;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;

namespace CuiGuang.StudioBridge.Modeling;

// An orthographic camera has only one ray direction. Give the sky its own
// perspective camera, sharing the workbench orientation but never its zoom or pan.
internal sealed class ModelSky : Viewport3D
{
    static readonly Core.TextureMap LandscapeMap = Landscape();
    static readonly BitmapSource DefaultSky = Bitmap(LandscapeMap.Width,LandscapeMap.Height,LandscapeMap.Bgra);
    readonly PerspectiveCamera camera = new() { NearPlaneDistance = .01, FarPlaneDistance = 2 };
    readonly ImageBrush panorama = new(DefaultSky) { Stretch = Stretch.Fill };
    public Core.TextureMap LightingMap { get; private set; } = LandscapeMap;
    public bool BuiltIn => ReferenceEquals(LightingMap, LandscapeMap);
    public event Action? PanoramaChanged;

    public ModelSky()
    {
        IsHitTestVisible = false;
        Camera = camera;
        Children.Add(new ModelVisual3D { Content = new AmbientLight(Colors.White) });
        Children.Add(new ModelVisual3D { Content = new GeometryModel3D(Sphere(), new DiffuseMaterial(panorama)) });
        // WPF takes a horizontal field of view. Keep the horizon at the same
        // height when the user widens the viewport or a sidebar changes size.
        SizeChanged += (_, _) => camera.FieldOfView =
            360 / Math.PI * Math.Atan(.62 * Math.Max(1, ActualWidth) / Math.Max(1, ActualHeight));
    }

    public void Look(Vector3 eye, Vector3 up)
    {
        camera.LookDirection = new(-eye.X, -eye.Y, -eye.Z);
        camera.UpDirection = new(up.X, up.Y, up.Z);
    }

    public void SetPanorama(string? path)
    {
        if (path == null)
        {
            panorama.ImageSource = DefaultSky;
            LightingMap = LandscapeMap;
            PanoramaChanged?.Invoke();
            return;
        }
        try
        {
            if (new FileInfo(path).Length > 128L << 20) throw new InvalidDataException("天空球贴图最大为 128 MiB。");
            var map = StudioDocument.ReadSkyTexture(path, resize: true);
            // Keep the original RGBE radiance for the engine's image-based lighting.
            byte[] pixels = map.Radiance ? (byte[])map.Bgra.Clone() : map.Bgra;
            if (map.Radiance)
            {
                // RGBE to display RGB using a simple Reinhard curve. The sky
                // viewport is SDR and ignores byte four (the shared exponent).
                Parallel.For(0, map.Height, y =>
                {
                    int end = (y + 1) * map.Width * 4;
                    for (int i = y * map.Width * 4; i < end; i += 4)
                    {
                        int e = pixels[i + 3];
                        float scale = e == 0 ? 0 : MathF.ScaleB(1, e - 136);
                        for (int k = i; k < i + 3; k++)
                        {
                            float c = pixels[k] * scale;
                            pixels[k] = (byte)MathF.Round(255 * MathF.Sqrt(c / (1 + c)));
                        }
                    }
                });
            }
            panorama.ImageSource = Bitmap(map.Width, map.Height, pixels);
            LightingMap = map;
            PanoramaChanged?.Invoke();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new InvalidDataException("无法读取天空球贴图，请检查文件是否完整并有权访问。", e);
        }
    }

    static BitmapSource Bitmap(int width, int height, byte[] pixels)
    {
        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, pixels, width * 4);
        image.Freeze();
        return image;
    }

    static MeshGeometry3D Sphere()
    {
        const int slices = 96, rings = 48, stride = slices + 1;
        var mesh = new MeshGeometry3D();
        // Same convention as the scene renderer. The front is -Z at UV (.5,.5).
        // Split the seam so no triangle interpolates across the full panorama.
        for (int y = 0; y <= rings; y++)
        {
            double v = (double)y / rings;
            var (r, h) = Math.SinCos(v * Math.PI);
            for (int x = 0; x <= slices; x++)
            {
                double u = (double)x / slices;
                var (sin, cos) = Math.SinCos((u - .5) * Math.Tau);
                mesh.Positions.Add(new(r * sin, h, -r * cos));
                mesh.TextureCoordinates.Add(new(u, v));
                if (x == slices || y == rings) continue;
                int i = y * stride + x;
                if (y < rings - 1) Triangle(i, i + stride, i + stride + 1);
                if (y > 0) Triangle(i, i + stride + 1, i + 1);
            }
        }
        mesh.Freeze();
        return mesh;

        void Triangle(int a, int b, int c)
        {
            mesh.TriangleIndices.Add(a);
            mesh.TriangleIndices.Add(b);
            mesh.TriangleIndices.Add(c);
        }
    }

    // A quiet alpine panorama generated once, including the lower hemisphere.
    // Displace periodic midpoints so the silhouettes meet at the longitude seam.
    static Core.TextureMap Landscape()
    {
        const int width = 2048, height = width / 2;
        var random = new Random(32);
        float[] Ridge(float elevation, float amplitude)
        {
            var samples = new float[width];
            for (int i = 0; i < width; i += 128) samples[i] = elevation;
            for (int step = 64; step > 0; step /= 2, amplitude *= .59f)
                for (int i = step; i < width; i += step * 2)
                    samples[i] = (samples[i - step] + samples[(i + step) % width]) * .5f
                        + (random.NextSingle() - .4f) * amplitude;
            return samples;
        }
        var far = Ridge(.074f, .128f);
        var near = Ridge(.026f, .083f);
        var light = new (float Sin, float Cos)[width];
        for (int x = 0; x < width; x++)
            light[x] = MathF.SinCos(((x + .5f) / width - .5f) * MathF.Tau + 1.05f);
        // Sample a horizontal cloud layer, including at the zenith.
        var noise = new byte[256 * 256];
        random.NextBytes(noise);
        float Noise(float x, float y)
        {
            int a = (int)MathF.Floor(x), b = (int)MathF.Floor(y);
            float At(int i, int j) => noise[(i & 255) + (j & 255) * 256];
            return float.Lerp(float.Lerp(At(a, b), At(a + 1, b), x - a),
                float.Lerp(At(a, b + 1), At(a + 1, b + 1), x - a), y - b) / 255;
        }
        byte[] pixels = new byte[width * height * 4];
        Parallel.For(0, height, y =>
        {
            var (r, h) = MathF.SinCos((y + .5f) / height * MathF.PI);
            var sky = Vector3.Lerp(new(39, 72, 111), new(150, 181, 202), MathF.Exp(-MathF.Max(0, h) * 3));
            var ground = Vector3.Lerp(new(33, 42, 54), new(75, 95, 114), MathF.Exp(MathF.Min(0, h) * 5));
            for (int x = 0; x < width; x++)
            {
                var (sin, cos) = light[x];
                float glow = 1 / (1 + 20 * (1 - (.9887f * r * cos + .15f * h)));
                var color = ground + new Vector3(45, 22, 9) * glow;
                if (h >= 0)
                {
                    float radius = r * 2.5f / (.13f + h), u = sin * radius, v = cos * radius;
                    float mist = Noise(u, v) + .5f * Noise(u * 2, v * 2) + .25f * Noise(u * 4, v * 4)
                        + .125f * Noise(u * 8, v * 8) + .0625f * Noise(u * 16, v * 16);
                    var clouds = Vector3.Lerp(sky, new(197, 214, 229), Math.Clamp(mist - .95f, 0, .6f) * .53f);
                    var horizon = Vector3.Lerp(clouds, new(255, 211, 171), glow);
                    var cliffs = new Vector3(107, 135, 158) + new Vector3(63, 27, 8) * glow;
                    horizon = Vector3.Lerp(horizon, cliffs, Math.Clamp((far[x] - h) * 250 + .5f, 0, 1));
                    color = Vector3.Lerp(color, horizon, Math.Clamp((h - MathF.Max(near[x], .003f)) * 250 + .5f, 0, 1));
                }
                int p = (y * width + x) * 4;
                pixels[p] = (byte)color.Z;
                pixels[p + 1] = (byte)color.Y;
                pixels[p + 2] = (byte)color.X;
            }
        });
        return new("山谷", width, height, pixels);
    }
}
