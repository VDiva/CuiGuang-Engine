using System.Numerics;
using CuiGuang.Core;
using static System.Numerics.Vector3;

namespace CuiGuang.StudioBridge;

internal static class SkyboxFaces
{
    // Views from inside the cube. Front looks down -Z, right is +X, up is +Y.
    // Image rows run downwards: the top edge of the ceiling points towards +Z.
    readonly record struct Face(string Code, string Axis, string Name, Vector3 Forward, Vector3 Right, Vector3 Down);
    static readonly Face[] Faces =
    [
        new("px", "+x", "right",  UnitX,  UnitZ, -UnitY),
        new("nx", "-x", "left",  -UnitX, -UnitZ, -UnitY),
        new("py", "+y", "up",     UnitY,  UnitX, -UnitZ),
        new("ny", "-y", "down",  -UnitY,  UnitX,  UnitZ),
        new("pz", "+z", "back",   UnitZ, -UnitX, -UnitY),
        new("nz", "-z", "front", -UnitZ,  UnitX, -UnitY)
    ];

    public static TextureMap Convert(IReadOnlyList<string> paths, Func<string, TextureMap> read)
    {
        const string hint = "请选择 6 张同尺寸方图，文件名分别以 px、nx、py、ny、pz、nz 结尾（正前方为 nz，正上方为 py）。";
        if (paths.Count != Faces.Length) throw new InvalidDataException(hint);
        var ordered = new string[Faces.Length];
        foreach (var path in paths)
        {
            string stem = Path.GetFileNameWithoutExtension(path);
            bool Ends(string suffix) => stem.EndsWith(suffix, StringComparison.OrdinalIgnoreCase);
            int index = Array.FindIndex(Faces, f => Ends(f.Code) || Ends(f.Axis) || Ends(f.Name));
            if (index < 0) throw new InvalidDataException($"无法识别「{stem}」的方向。{hint}");
            if (ordered[index] != null) throw new InvalidDataException($"方向 {Faces[index].Code} 重复。{hint}");
            ordered[index] = path;
        }

        TextureMap ReadFace(int i)
        {
            var map = read(ordered[i]);
            if (!map.Valid || map.Width != map.Height || map.Width > 4096)
                throw new InvalidDataException($"「{map.Name}」必须是有效的正方形贴图，最大 4096 × 4096。");
            return map;
        }

        // Process one decoded face at a time, even for six 4096² inputs.
        var image = ReadFace(0);
        int side = image.Width;
        int width = 4 * Math.Clamp(side, 2, 1024); // At least four rows to sample all six axes.
        var panorama = new TextureMap($"六面天空盒 · {Path.GetFileName(ordered[5])}", width, width / 2,
            new byte[width * (width / 2) * 4]) { Radiance = image.Radiance };
        var equator = new Vector3[width];
        for (int x = 0; x < width; x++)
        {
            var (sin, cos) = MathF.SinCos(((x + .5f) / width - .5f) * MathF.Tau);
            equator[x] = new(sin, 0, -cos);
        }
        for (int i = 0; i < Faces.Length; i++)
        {
            if (i != 0) image = ReadFace(i);
            if (image.Width != side) throw new InvalidDataException("天空盒的 6 张方图必须尺寸一致。");
            if (image.Radiance != panorama.Radiance) throw new InvalidDataException("天空盒的 6 张方图不能混用 HDR 和普通图片。");
            Project(Faces[i], image, panorama, equator);
        }
        return panorama;
    }

    // Inverse of environment() in Scene.hlsl. Texel centres are half a pixel in
    // from each edge, so clamp both coordinates before finding the four taps.
    static void Project(Face face, TextureMap image, TextureMap panorama, Vector3[] equator)
    {
        int side = image.Width;
        byte[] source = image.Bgra, dest = panorama.Bgra;
        Parallel.For(0, panorama.Height, y =>
        {
            var (radius, height) = MathF.SinCos((y + .5f) * MathF.PI / panorama.Height);
            for (int x = 0; x < equator.Length; x++)
            {
                Vector3 ray = equator[x] * radius + UnitY * height;
                float depth = Dot(ray, face.Forward);
                float u = Dot(ray, face.Right), v = Dot(ray, face.Down);
                if (MathF.Abs(u) > depth || MathF.Abs(v) > depth) continue;
                float px = Math.Clamp((u / depth + 1) * side * .5f - .5f, 0, side - 1);
                float py = Math.Clamp((v / depth + 1) * side * .5f - .5f, 0, side - 1);
                int left = (int)px, top = (int)py;
                int right = Math.Min(left + 1, side - 1), bottom = Math.Min(top + 1, side - 1);
                Vector3 a = Lerp(Pixel(left, top), Pixel(right, top), px - left);
                Vector3 b = Lerp(Pixel(left, bottom), Pixel(right, bottom), px - left);
                Store(dest, 4 * (y * equator.Length + x), Lerp(a, b, py - top), image.Radiance);
            }
        });

        Vector3 Pixel(int x, int y)
        {
            int n = 4 * (y * side + x);
            if (!image.Radiance) return new(Linear[source[n]], Linear[source[n + 1]], Linear[source[n + 2]]);
            int e = source[n + 3];
            return e == 0 ? Zero : new Vector3(source[n], source[n + 1], source[n + 2]) * MathF.ScaleB(1, e - 136);
        }
    }

    static readonly float[] Linear = Enumerable.Range(0, 256).Select(i =>
    {
        float c = i / 255f;
        return c <= .04045f ? c / 12.92f : MathF.Pow((c + .055f) / 1.055f, 2.4f);
    }).ToArray();

    static void Store(byte[] dest, int offset, Vector3 color, bool hdr)
    {
        float peak = MathF.Max(color.X, MathF.Max(color.Y, color.Z));
        int exponent = !hdr ? 255 : peak == 0 ? 0 : Math.Clamp(MathF.ILogB(peak) + 129, 1, 255);
        byte Encode(float c)
        {
            float value = hdr ? MathF.ScaleB(c, 136 - exponent) :
                255 * (c <= .0031308f ? c * 12.92f : 1.055f * MathF.Pow(c, 1 / 2.4f) - .055f);
            return (byte)Math.Clamp(MathF.Round(value), 0, 255);
        }
        dest[offset] = Encode(color.X);
        dest[offset + 1] = Encode(color.Y);
        dest[offset + 2] = Encode(color.Z);
        dest[offset + 3] = (byte)exponent;
    }
}
