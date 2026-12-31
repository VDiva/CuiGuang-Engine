using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CuiGuang.Core;

namespace CuiGuang.Editor;

/// <summary>Shared, scene-independent sphere and UV preview for material graphs and parameter instances.</summary>
sealed class MaterialPreview : Image
{
    readonly int size;
    readonly WriteableBitmap bitmap;
    readonly int[] pixels;
    MaterialAsset? material;
    MaterialSlot? surface;
    bool flat;
    Point last;
    float yaw = .65f, lightAngle = -.85f;

    public MaterialPreview(int size)
    {
        this.size = size;
        pixels = new int[size * size];
        bitmap = new(size, size, 96, 96, PixelFormats.Pbgra32, null);
        Width = Height = size;
        Cursor = Cursors.SizeWE;
        ToolTip = "左键拖动旋转材质球，右键切换底色贴图";
        MouseLeftButtonDown += (_, e) => { last = e.GetPosition(this); CaptureMouse(); };
        MouseLeftButtonUp += (_, _) => ReleaseMouseCapture();
        MouseRightButtonUp += (_, e) => { e.Handled = true; ToggleSurface(); };
        MouseMove += (_, e) =>
        {
            if (!IsMouseCaptured || flat) return;
            Point next = e.GetPosition(this);
            yaw += (float)(next.X - last.X) * .01f;
            lightAngle += (float)(next.Y - last.Y) * .015f;
            last = next;
            Render();
        };
    }

    public void ToggleSurface() { flat = !flat; Render(); }

    public void Show(MaterialAsset source, MaterialSlot? slot)
    {
        material = source;
        surface = slot;
        Render();
        Source = bitmap;
    }

    static Vector3 Sample(TextureMap map, Vector2 uv)
    {
        static int Coord(float t, int size) => Math.Clamp((int)((t - MathF.Floor(t)) * size), 0, size - 1);
        int p = (Coord(uv.Y, map.Height) * map.Width + Coord(uv.X, map.Width)) * 4;
        return new Vector3(map.Bgra[p + 2], map.Bgra[p + 1], map.Bgra[p]) / 255;
    }

    void Render()
    {
        if (material == null) return;
        var slot = surface;
        var tint = slot?.Tint ?? material.Tint;
        Vector3 baseColor = new(tint.X, tint.Y, tint.Z);
        float metallic = Math.Clamp(slot is { Metallic: >= 0 } ? slot.Metallic : material.Metallic, 0, 1);
        float roughness = slot is { Roughness: >= 0 } ? slot.Roughness : material.Roughness >= 0 ? material.Roughness : .65f;
        float emission = Math.Max(0, slot?.Emission ?? 0);
        var light = Vector3.Normalize(new Vector3(MathF.Sin(lightAngle), .76f, MathF.Cos(lightAngle)));
        var half = Vector3.Normalize(light + Vector3.UnitZ);
        static int Byte(float c) => (int)MathF.Round(255 * Math.Clamp(c, 0, 1));
        static int Rgb(Vector3 c) => unchecked((int)0xff000000) | Byte(c.X) << 16 | Byte(c.Y) << 8 | Byte(c.Z);
        static float Tone(float c) => MathF.Pow(c / (1 + c * .64f), 1 / 2.2f);
        Parallel.For(0, size, y =>
        {
            for (int x = 0; x < size; x++)
            {
                int index = y * size + x;
                float u = (2 * x + 1 - size) / (size * .94f), v = (size - 2 * y - 1) / (size * .94f);
                float depth = 1 - u * u - v * v;
                if (!flat && depth <= 0) { pixels[index] = 0; continue; }
                Vector3 normal = new(u, v, MathF.Sqrt(Math.Max(0, depth)));
                Vector2 uv = flat ? new((x + .5f) / size, (y + .5f) / size)
                    : new(.5f + (MathF.Atan2(u, normal.Z) + yaw) / MathF.Tau, MathF.Acos(v) / MathF.PI);
                if (slot != null) uv = uv * slot.Tiling + slot.Offset;
                var color = slot?.Albedo == null ? baseColor : baseColor * Sample(slot.Albedo, uv);
                if (flat) { pixels[index] = Rgb(color); continue; }
                if (slot?.Normal != null)
                {
                    var local = Sample(slot.Normal, uv) * 2 - Vector3.One;
                    var tangent = Vector3.Normalize(new Vector3(normal.Z, 0, -normal.X));
                    var mapped = normal * local.Z + slot.NormalStrength *
                        (local.X * tangent + local.Y * Vector3.Cross(normal, tangent));
                    if (mapped.LengthSquared() > 1e-8f) normal = Vector3.Normalize(mapped);
                }
                var orm = slot?.Orm == null ? Vector3.One : Sample(slot.Orm, uv);
                float metal = metallic * orm.Z, rough = Math.Clamp(roughness * orm.Y, .04f, 1);
                // GGX directional highlight and a soft studio reflection.
                float nl = Math.Clamp(Vector3.Dot(normal, light), 0, 1);
                float nh = Math.Clamp(Vector3.Dot(normal, half), 0, 1);
                float nv = Math.Clamp(normal.Z, .01f, 1);
                float a = rough * rough, q = nh * nh * (a * a - 1) + 1, k = (rough + 1) * (rough + 1) / 8;
                float specular = a * a / (4 * MathF.PI * q * q * (nv * (1 - k) + k) * (nl * (1 - k) + k));
                float reflection = Vector3.Reflect(-Vector3.UnitZ, normal).Y;
                float band = (reflection - .4f) / (.11f + .36f * rough);
                float studio = .12f + .38f * MathF.Max(0, reflection) + MathF.Exp(-band * band) * (1.8f - rough);
                color *= color;
                var f0 = Vector3.Lerp(new Vector3(.04f), color, metal);
                var fresnel = Vector3.Lerp(f0, Vector3.One, MathF.Pow(1 - nv, 5));
                var result = color * ((1 - metal) * (.2f * orm.X + nl * .88f) + emission)
                    + f0 * (nl * specular * 2.1f) + fresnel * (studio * orm.X);
                pixels[index] = Rgb(new(Tone(result.X), Tone(result.Y), Tone(result.Z)));
            }
        });
        bitmap.WritePixels(new Int32Rect(0, 0, size, size), pixels, size * 4, 0);
    }
}
