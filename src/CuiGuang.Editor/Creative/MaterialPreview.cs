using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CuiGuang.Core;

namespace CuiGuang.Editor;

enum SurfaceChannel { Albedo, RGB, Alpha, Normal, AO, Roughness, Metallic, ORM, Emission }

/// <summary>Shared, scene-independent sphere and UV preview for material graphs and parameter instances.</summary>
sealed class MaterialPreview : Image
{
    const float Radius = .413f, CenterY = .466f;
    static readonly Brush Backlight = Fade(Color.FromArgb(92, 142, 165, 190));
    static readonly Brush Shadow = Fade(Color.FromArgb(236, 3, 5, 8));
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

    public bool IsFlat => flat;
    public int Repeat { get; private set; } = 1;
    public void InspectTiling(int count)
    {
        Repeat = count;
        Inspect(Channel);
    }
    public SurfaceChannel Channel { get; private set; }
    public void Inspect(SurfaceChannel channel)
    {
        Channel = channel;
        flat = true;
        Cursor = Cursors.Arrow;
        ResumeRender();
        SurfaceChanged?.Invoke();
    }
    public bool DeferRender { get; set; }
    public void ResumeRender()
    {
        DeferRender = false;
        Render();
        Source = bitmap;
    }
    public event Action<MaterialAsset, MaterialSlot?>? SurfaceShown;
    public event Action? SurfaceChanged;
    public void ToggleSurface()
    {
        flat = !flat;
        Channel = SurfaceChannel.Albedo;
        Cursor = flat ? Cursors.Arrow : Cursors.SizeWE;
        Render();
        SurfaceChanged?.Invoke();
    }

    static Brush Fade(Color color)
    {
        var brush = new RadialGradientBrush(color, Color.FromArgb(0, color.R, color.G, color.B));
        brush.Freeze();
        return brush;
    }

    protected override void OnRender(DrawingContext dc)
    {
        // Keep the edges transparent so the stage blends into either editor's viewport.
        if (Source != null && !flat)
        {
            var floor = new Point(size * .5, size * (CenterY + Radius));
            dc.DrawEllipse(Backlight, null, new(size * .5, size * .54), size * .5, size * .46);
            dc.DrawEllipse(Shadow, null, floor, size * .4, size * .095);
            dc.DrawEllipse(Shadow, null, floor, size * .23, size * .035);
        }
        base.OnRender(dc);
    }

    public void Show(MaterialAsset source, MaterialSlot? slot)
    {
        material = source;
        surface = slot;
        SurfaceShown?.Invoke(source, slot);
        if (!DeferRender) ResumeRender();
    }

    public void Animate(SurfaceAnimation? animation)
    {
        if (material == null) return;
        var updated = surface?.Clone() ?? new MaterialSlot();
        updated.Animation = animation;
        Show(material, updated);
    }

    static Vector4 Sample(TextureMap map, Vector2 uv, bool flat = false)
    {
        int w = map.Width, h = map.Height;
        var data = map.Bgra;
        Vector4 Texel(int x, int y)
        {
            int p = (y * w + x) * 4;
            return new(data[p + 2], data[p + 1], data[p], data[p + 3]);
        }
        static float Wrap(float t) => float.IsFinite(t) ? t - MathF.Floor(t) : 0;
        float u = Wrap(uv.X) * w, v = Wrap(uv.Y) * h;
        // Show exact texels on the plane. Filter across the wrap seam on the sphere.
        if (flat) return Texel(Math.Min((int)u, w - 1), Math.Min((int)v, h - 1)) / 255;
        u -= .5f; v -= .5f;
        int x0 = (int)MathF.Floor(u), y0 = (int)MathF.Floor(v);
        u -= x0; v -= y0;
        if (x0 < 0) x0 += w;
        if (y0 < 0) y0 += h;
        int x1 = x0 + 1 == w ? 0 : x0 + 1, y1 = y0 + 1 == h ? 0 : y0 + 1;
        return Vector4.Lerp(Vector4.Lerp(Texel(x0, y0), Texel(x1, y0), u),
            Vector4.Lerp(Texel(x0, y1), Texel(x1, y1), u), v) / 255;
    }

    static Vector3 RGB(Vector4 color) => new(color.X, color.Y, color.Z);
    internal static float PixelOpacity(MaterialSlot? slot, float tint, float sample)
    {
        float alpha = Math.Clamp(tint, 0, 1) * sample;
        return slot?.AlphaMode switch
        {
            MaterialAlphaMode.Opaque => 1,
            MaterialAlphaMode.Mask => alpha < slot.AlphaCutoff ? 0 : 1,
            MaterialAlphaMode.Auto when tint >= .999f && slot.Surface?.Model != SurfaceModel.Water
                => alpha < slot.AlphaCutoff ? 0 : 1,
            _ => alpha
        };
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
        var up = new Vector3(0, MathF.Cos(.26f), MathF.Sin(.26f));
        var rim = Vector3.Normalize(new Vector3(.8f, .5f, -.48f));
        static int Byte(float c) => (int)MathF.Round(255 * Math.Clamp(c, 0, 1));
        static int Rgb(Vector3 c, float alpha = 1) =>
            Byte(alpha) << 24 | Byte(c.X * alpha) << 16 | Byte(c.Y * alpha) << 8 | Byte(c.Z * alpha);
        static float Tone(float c) => MathF.Min(1, MathF.Pow(c / (1 + c * .64f), 1 / 2.2f));
        Parallel.For(0, size, y =>
        {
            for (int x = 0; x < size; x++)
            {
                int index = y * size + x;
                float u = (x + .5f - size * .5f) / (size * Radius), v = (size * CenterY - y - .5f) / (size * Radius);
                float depth = 1 - u * u - v * v;
                if (!flat && depth <= 0) { pixels[index] = 0; continue; }
                Vector3 normal = new(u, v, MathF.Sqrt(Math.Max(0, depth)));
                Vector2 uv = flat ? new((x + .5f) / size, (y + .5f) / size)
                    : new(.5f + (MathF.Atan2(u, normal.Z * up.Y - v * up.Z) + yaw) / MathF.Tau,
                        MathF.Acos(Math.Clamp(Vector3.Dot(normal, up), -1, 1)) / MathF.PI);
                if (flat) uv *= Repeat;
                if (slot != null) uv = uv * slot.Tiling + slot.Offset;
                var albedo = slot?.Albedo == null ? Vector4.One : Sample(slot.Albedo, uv, flat);
                var color = baseColor * RGB(albedo);
                var opacity = PixelOpacity(slot, tint.W, albedo.W);
                if (flat)
                {
                    var checker = new Vector3(((x / 16 + y / 16) & 1) == 1 ? .40f : .27f);
                    var channels = slot?.Orm == null || Channel is not (SurfaceChannel.AO or SurfaceChannel.Roughness
                        or SurfaceChannel.Metallic or SurfaceChannel.ORM) ? Vector3.One : RGB(Sample(slot.Orm, uv, true));
                    var resultChannel = Channel switch
                    {
                        SurfaceChannel.RGB => color,
                        SurfaceChannel.Alpha => new Vector3(tint.W * albedo.W),
                        SurfaceChannel.Normal => slot?.Normal == null ? new Vector3(.5f,.5f,1) : RGB(Sample(slot.Normal, uv, true)),
                        SurfaceChannel.AO => new Vector3(channels.X),
                        SurfaceChannel.Roughness => new Vector3(channels.Y * roughness),
                        SurfaceChannel.Metallic => new Vector3(channels.Z * metallic),
                        SurfaceChannel.ORM => channels,
                        SurfaceChannel.Emission => (slot?.EmissionMap == null ? color * color : RGB(Sample(slot.EmissionMap, uv, true))) * emission,
                        _ => Vector3.Lerp(checker, color, opacity)
                    };
                    pixels[index] = Rgb(resultChannel);
                    continue;
                }
                if (slot?.Normal != null)
                {
                    var local = RGB(Sample(slot.Normal, uv)) * 2 - Vector3.One;
                    var tangent = Vector3.Normalize(Vector3.Cross(up, normal));
                    var mapped = normal * local.Z + slot.NormalStrength *
                        (local.X * tangent + local.Y * Vector3.Cross(normal, tangent));
                    if (mapped.LengthSquared() > 1e-8f) normal = Vector3.Normalize(mapped);
                }
                var orm = slot?.Orm == null ? Vector3.One : RGB(Sample(slot.Orm, uv));
                float metal = metallic * orm.Z, rough = Math.Clamp(roughness * orm.Y, .04f, 1);
                // GGX key light, a soft overhead panel and a cool rim opposite the key.
                float nl = Math.Clamp(Vector3.Dot(normal, light), 0, 1);
                float nh = Math.Clamp(Vector3.Dot(normal, half), 0, 1);
                float nv = Math.Clamp(normal.Z, .01f, 1);
                float a = rough * rough, q = nh * nh * (a * a - 1) + 1, k = (rough + 1) * (rough + 1) / 8;
                float specular = a * a / (4 * MathF.PI * q * q * (nv * (1 - k) + k) * (nl * (1 - k) + k));
                var reflection = Vector3.Reflect(-Vector3.UnitZ, normal);
                float overhead = MathF.Max(0, reflection.Y);
                float floor = MathF.Max(0, -reflection.Y) * (.16f - .08f * reflection.X);
                float panel = MathF.Pow(overhead, 12 - 9 * rough) * (1 - rough);
                float spread = (reflection.Z + .24f) / (.1f + .7f * rough);
                float strip = MathF.Exp(-spread * spread - 3 * reflection.Y * reflection.Y)
                    * MathF.Max(0, reflection.X) * (1 - rough) * (1 - rough);
                float edge = MathF.Pow(MathF.Max(0, Vector3.Dot(rim, normal)), 3);
                var studio = new Vector3(.11f + floor + .43f * overhead + 1.8f * panel)
                    + new Vector3(.7f, .84f, 1) * (edge * (2 - rough) + 1.6f * strip);
                color *= color;
                var f0 = Vector3.Lerp(new Vector3(.04f), color, metal);
                var fresnel = Vector3.Lerp(f0, Vector3.One, MathF.Pow(1 - nv, 5));
                float ambient = (.21f + .12f * normal.Y + .32f * edge) * orm.X;
                var glow = slot?.EmissionMap == null ? color : RGB(Sample(slot.EmissionMap, uv));
                var result = color * ((1 - metal) * (ambient + nl * 1.1f)) + glow * emission
                    + f0 * (nl * specular * 2.1f) + fresnel * (studio * orm.X);
                float coverage = MathF.Min(1, depth * size * Radius * .5f);
                pixels[index] = Rgb(new(Tone(result.X), Tone(result.Y), Tone(result.Z)), coverage * opacity);
            }
        });
        bitmap.WritePixels(new Int32Rect(0, 0, size, size), pixels, size * 4, 0);
        InvalidateVisual();
    }
}
