using System.Numerics;

namespace CuiGuang.Core;

/// <summary>PNG-ready BGRA pixels. Only the base color is sRGB. Emission is normalized to retain HDR ratios.</summary>
public sealed record SurfaceMaps(TextureMap BaseColor, TextureMap Normal, TextureMap Orm, TextureMap Emission, float EmissionScale)
{
    public IEnumerable<TextureMap> Files(bool split)
    {
        yield return BaseColor;
        yield return Normal;
        yield return Emission;
        yield return Orm;
        if (!split) yield break;
        yield return Channel(BaseColor, 3, "Opacity");
        yield return Channel(Orm, 2, "AO");
        yield return Channel(Orm, 1, "Roughness");
        yield return Channel(Orm, 0, "Metallic");
    }

    static TextureMap Channel(TextureMap image, int channel, string name)
    {
        var src = image.Bgra;
        byte[] data = new byte[src.Length];
        for (int i = 0; i < data.Length; i += 4)
        {
            data[i] = data[i + 1] = data[i + 2] = src[i + channel];
            data[i + 3] = 255;
        }
        return new(name, image.Width, image.Height, data);
    }

    // Symmetric edge blending keeps the center unchanged, and makes both axes periodic including the corners.
    public static TextureMap FeatherEdges(TextureMap image, float width)
    {
        if (!image.Valid || width is not (> 0 and <= .5f)) throw new InvalidDataException("边缘宽度应在 0 到 50% 之间。");
        int w = image.Width, h = image.Height;
        byte[] pixels = [.. image.Bgra];
        void Axis(int size, int count, int stride, int line)
        {
            int n = Math.Min(size / 2, Math.Max(1, (int)MathF.Round(size * width)));
            for (int i = 0; i < n; i++)
            {
                float t = 1 - (float)i / n;
                float a = .5f * t * t * (3 - 2 * t);
                for (int j = 0; j < count; ++j)
                for (int k = 0; k < 4; ++k)
                {
                    int x = 4 * (j * line + i * stride) + k, y = x + 4 * (size - 1 - 2 * i) * stride;
                    float delta = (pixels[y] - pixels[x]) * a;
                    pixels[x] = (byte)(pixels[x] + delta + .5f);
                    pixels[y] = (byte)(pixels[y] - delta + .5f);
                }
            }
        }
        Axis(w, h, 1, w);
        Axis(h, w, w, 1);
        return new(image.Name, w, h, pixels);
    }
}

public sealed partial class SurfaceGraph
{
    // Evaluate the graph once per output texel. Never sample the t=0 fallback in place of a connected live channel.
    public static SurfaceMaps ExportPbr(MaterialAsset material, int index, int size, float time = 0,
        bool flipGreen = false, float feather = 0, CancellationToken cancel = default)
    {
        if (size is < 1 or > 2048 || !(time >= 0 && time <= 86400) || !(feather >= 0 && feather <= .5f))
            throw new ArgumentOutOfRangeException(nameof(size));
        var slot = material.Slots.GetValueOrDefault(index) ?? new MaterialSlot();
        var graph = material.Graphs.GetValueOrDefault(index);
        var plan = graph?.Compile();
        bool preserve = graph == null || graph.TintSource != null;
        var tint = slot.Tint ?? material.Tint;
        var rgb = new Vector3(tint.X, tint.Y, tint.Z);
        static Sampler? Read(TextureMap? map, bool alpha = false) => map is { Valid: true }
            ? new(map.Bgra, map.Width, map.Height, Vector2.One, Vector2.Zero, alpha) : null;
        var albedo = Read(slot.Albedo);
        var alphaMap = Read(slot.Albedo, true);
        var normal = Read(slot.Normal);
        var emission = Read(slot.EmissionMap);
        var orm = Read(slot.Orm);
        float metal = slot.Metallic >= 0 ? slot.Metallic : Math.Max(0, material.Metallic);
        float rough = slot.Roughness >= 0 ? slot.Roughness : material.Roughness < 0 ? .65f : material.Roughness;
        var fx = slot.Animation;
        var scroll = (fx?.Scroll ?? Vector2.Zero) * time;
        var shift = slot.Offset + new Vector2(scroll.X % 1, scroll.Y % 1);
        var (sin, cos) = MathF.SinCos(MathF.Tau * (((fx?.Rotation ?? 0) * time) % 1));
        float pulse = fx is { PulseHz: > 0 } ? .5f + .5f * MathF.Cos(MathF.Tau * time * fx.PulseHz) : 1;
        int length = size * size * 4;
        byte[] colors = new byte[length], normals = new byte[length], channels = new byte[length], lights = new byte[length];
        Vector3[] hdr = new Vector3[size * size];
        float[] peak = new float[size];
        static void Write(byte[] pixels, int i, Vector3 color, float alpha = 1)
        {
            pixels[4*i] = Byte(color.Z); pixels[4*i+1] = Byte(color.Y);
            pixels[4*i+2] = Byte(color.X); pixels[4*i+3] = Byte(alpha);
        }
        Parallel.For(0, size, new ParallelOptions { CancellationToken = cancel }, y =>
        {
            Span<Vector3> values = stackalloc Vector3[plan?.Ops.Length ?? 0];
            float high = 1;
            for (int x = 0; x < size; x++)
            {
                int i = y * size + x;
                float u = (x + .5f) / size, v = (y + .5f) / size;
                float dx = u - .5f, dy = v - .5f;
                var uv = new Vector2(.5f + dx*cos - dy*sin, .5f + dx*sin + dy*cos) * slot.Tiling + shift;
                if (plan != null) EvaluatePlan(plan, values, new(uv, new(u, 0, v), Vector3.UnitZ, Vector3.UnitZ, time));
                var color = preserve ? albedo?.Sample(uv.X, uv.Y) ?? Vector3.One : values[plan!.Color];
                color = Vector3.Clamp(color, Vector3.Zero, Vector3.One) * rgb;
                float alpha = plan is { Alpha: >= 0 } ? Luminance(values[plan.Alpha]) : alphaMap?.Sample(uv.X, uv.Y).X ?? 1;
                Write(colors, i, color, alpha * tint.W);
                Vector3 packed = orm?.Sample(uv.X, uv.Y) ?? Vector3.One;
                Write(channels, i, new(plan is { AO: >= 0 } ? Luminance(values[plan.AO]) : packed.X,
                    plan is { Rough: >= 0 } ? Luminance(values[plan.Rough]) : packed.Y * rough,
                    plan is { Metal: >= 0 } ? Luminance(values[plan.Metal]) : packed.Z * metal));
                var n = plan is { Normal: >= 0 } ? values[plan.Normal] : normal?.Sample(uv.X, uv.Y) ?? new Vector3(.5f, .5f, 1);
                n = (n * 2 - Vector3.One) * new Vector3(slot.NormalStrength, flipGreen ? -slot.NormalStrength : slot.NormalStrength, 1);
                n = n.LengthSquared() < 1e-8f ? Vector3.UnitZ : Vector3.Normalize(n);
                Write(normals, i, n * .5f + new Vector3(.5f));
                float strength = plan is { Glow: >= 0 } ? Math.Clamp(Luminance(values[plan.Glow]), 0, 16) : Math.Max(0, slot.Emission);
                var light = plan is { Emissive: >= 0 } ? values[plan.Emissive] : emission?.Sample(uv.X, uv.Y) ?? color * color;
                var e = Vector3.Clamp(light * (strength * pulse), Vector3.Zero, new Vector3(65504));
                high = Math.Max(high, Math.Max(e.X, Math.Max(e.Y, e.Z)));
                hdr[i] = e;
            }
            peak[y] = high;
        });
        float scale = peak.Max();
        for (int i = 0; i < hdr.Length; i++) Write(lights, i, hdr[i] / scale);
        TextureMap OutputMap(string name, byte[] bytes)
        {
            var map = new TextureMap(name, size, size, bytes);
            return feather == 0 ? map : SurfaceMaps.FeatherEdges(map, feather);
        }
        return new(OutputMap("BaseColor", colors), OutputMap("Normal", normals), OutputMap("ORM", channels),
            OutputMap("Emission", lights), scale);
    }
}
