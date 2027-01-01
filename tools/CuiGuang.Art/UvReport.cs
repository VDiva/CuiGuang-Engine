using System.Numerics;
using System.Text.Json;
using CuiGuang.Core;

namespace CuiGuang.Art;

internal static class UvReport
{
    const int Size = 512;
    const int MaxSamples = 64_000_000;

    static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - b.X * a.Y;

    public static ArtResult Inspect(Scene scene, string name, string destination)
    {
        var rows = new List<object>();
        var pixels = new byte[Size * Size * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            int c = i / 4;
            bool grid = (c % Size) % 64 == 0 || (c / Size) % 64 == 0;
            pixels[i] = (byte)(grid ? 88 : 51);
            pixels[i + 1] = (byte)(grid ? 66 : 37);
            pixels[i + 2] = (byte)(grid ? 55 : 28);
            pixels[i + 3] = 255;
        }
        int triangles = 0, empty = 0, outside = 0, overlap = 0;
        long budget = MaxSamples;
        var mask = new byte[Size * Size];
        foreach (var o in scene.Objects)
        foreach (var mesh in o.Meshes)
        {
            Array.Clear(mask);
            int degenerate = 0, strays = 0, covered = 0, repeated = 0;
            for (int i = 0; i < mesh.Indices.Length; i += 3)
            {
                Vector2 Point(int k) => mesh.Vertices[mesh.Indices[i + k]].UV;
                Vector2 a = Point(0), b = Point(1), c = Point(2);
                var lo = Vector2.Min(a, Vector2.Min(b, c));
                var hi = Vector2.Max(a, Vector2.Max(b, c));
                if (lo.X < 0 || lo.Y < 0 || hi.X > 1 || hi.Y > 1) strays++;
                var area = Cross(b - a, c - a);
                if (!float.IsFinite(area) || Math.Abs(area) < 1e-10f) { degenerate++; continue; }
                // Rasterise within [0,1] only. Exclude common edges and sample off the pixel diagonal.
                if (area < 0) (b, c) = (c, b);
                int Min(float v) => (int)(Math.Clamp(v, 0, 1) * Size);
                int Max(float v) => (int)MathF.Ceiling(Math.Clamp(v, 0, 1) * Size);
                int x0 = Min(lo.X), y0 = Min(lo.Y), x1 = Max(hi.X), y1 = Max(hi.Y);
                budget -= (x1 - x0) * (y1 - y0);
                if (budget < 0) continue;
                for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++)
                {
                    var p = new Vector2(x + .473f, y + .517f) / Size;
                    if (Cross(b - a, p - a) <= 0 || Cross(c - b, p - b) <= 0 || Cross(a - c, p - c) <= 0) continue;
                    int pixel = y * Size + x;
                    int j = pixel * 4;
                    if (mask[pixel] == 0)
                    {
                        covered++;
                        if (pixels[j + 2] != 238) { pixels[j] = 210; pixels[j + 1] = 170; pixels[j + 2] = 34; }
                    }
                    else if (mask[pixel] == 1)
                    {
                        repeated++;
                        pixels[j] = 54; pixels[j + 1] = 113; pixels[j + 2] = 238;
                    }
                    if (mask[pixel] < 2) mask[pixel]++;
                }
            }
            rows.Add(new
            {
                node = o.Name, material = mesh.Material.Name, triangles = mesh.Indices.Length / 3,
                degenerate, outside = strays, overlapPixels = repeated, occupiedPixels = covered, partialSampling = budget < 0
            });
            triangles += mesh.Indices.Length / 3;
            empty += degenerate; outside += strays; overlap += repeated;
        }
        string json = JsonSerializer.Serialize(new { resolution = Size, meshes = rows }, new JsonSerializerOptions { WriteIndented = true });
        var report = ArtPipeline.Publish(destination, name + "-UV.json", path => File.WriteAllText(path, json));
        var png = ArtPipeline.Publish(destination, name + "-UV.png", path => File.WriteAllBytes(path, Images.Png(new("UV", Size, Size, pixels))));
        var summary = $"{triangles:N0} 个三角形，退化 {empty:N0}，越界 {outside:N0}，网格内重叠约 {overlap:N0} 像素\n" +
                      "蓝色为覆盖，橙色为重叠。按网格分别在 512 × 512 网格中采样，平铺或镜像可能有意重叠。";
        if (budget < 0) summary += "\n采样达到上限，覆盖及重叠统计仅包含部分三角形。";
        return new(summary, [png, report]);
    }
}
