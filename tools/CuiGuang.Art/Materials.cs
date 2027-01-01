using System.Numerics;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CuiGuang.Core;

namespace CuiGuang.Art;

internal static class Images
{
    public static (byte[]? Bgra, int Width, int Height) Decode(ReadOnlyMemory<byte> bytes)
    {
        using var stream = new MemoryStream(bytes.ToArray(), false);
        var source = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile,
            BitmapCacheOption.OnDemand).Frames[0];
        int w = source.PixelWidth, h = source.PixelHeight;
        if (w is < 1 or > 8192 || h is < 1 or > 8192) throw new InvalidDataException("贴图宽高上限为 8192。");
        var decoded = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        byte[] bgra = new byte[w * h * 4];
        decoded.CopyPixels(bgra, w * 4, 0);
        return (bgra, w, h);
    }

    public static byte[] Png(TextureMap map)
    {
        if (!map.Valid) throw new InvalidDataException("贴图尺寸无效。");
        var bitmap = BitmapSource.Create(map.Width, map.Height, 96, 96, PixelFormats.Bgra32, null, map.Bgra, map.Width * 4);
        using var stream = new MemoryStream();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        encoder.Save(stream);
        return stream.ToArray();
    }
}

internal static class Materials
{
    static readonly Dictionary<string, string> Kinds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["basecolor"] = "base", ["base_color"] = "base", ["albedo"] = "base", ["diffuse"] = "base", ["底色"] = "base",
        ["normal"] = "n", ["normalgl"] = "n", ["normaldx"] = "n", ["法线"] = "n",
        ["ao"] = "a", ["occlusion"] = "a", ["ambientocclusion"] = "a", ["roughness"] = "r", ["rough"] = "r",
        ["粗糙度"] = "r", ["metallic"] = "m", ["metalness"] = "m", ["金属度"] = "m", ["orm"] = "orm"
    };

    public static ArtResult Generate(string source, string destination, bool flip)
    {
        if (!Directory.Exists(source)) throw new DirectoryNotFoundException("请选择散装贴图所在的文件夹。");
        var groups = new SortedDictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            if (Path.GetExtension(file).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg" or ".bmp" or ".tif" or ".tiff")) continue;
            var stem = Path.GetFileNameWithoutExtension(file);
            foreach (var (suffix, channel) in Kinds)
            {
                if (!stem.EndsWith("_" + suffix, StringComparison.OrdinalIgnoreCase)) continue;
                var name = stem[..^(suffix.Length + 1)];
                if (string.IsNullOrWhiteSpace(name)) continue;
                if (!groups.TryGetValue(name, out var group)) groups.Add(name, group = []);
                if (!group.TryAdd(channel, file)) throw new InvalidDataException($"{name} 同一通道重复，请保留其中一张。");
                break;
            }
        }
        if (groups.Count == 0) throw new InvalidDataException("未识别到贴图组。示例为 石墙_BaseColor.png、石墙_Normal.png、石墙_Roughness.png。");
        var results = new List<string>();
        var errors = new List<string>();
        foreach (var (name, files) in groups)
        {
            try
            {
                TextureMap? Read(string key)
                {
                    if (!files.TryGetValue(key, out var path)) return null;
                    var (pixels, w, h) = Images.Decode(File.ReadAllBytes(path));
                    return new(Path.GetFileName(path), w, h, pixels!);
                }
                var slot = new MaterialSlot { Albedo = Read("base"), Normal = Read("n"), Metallic = 1, Roughness = 1 };
                if (flip && slot.Normal is { } normal)
                    for (int i = 1; i < normal.Bgra.Length; i += 4) normal.Bgra[i] = (byte)(255 - normal.Bgra[i]);
                var orm = Read("orm"); var ao = Read("a"); var rough = Read("r"); var metal = Read("m");
                if ((orm ?? rough ?? metal ?? ao) is { } reference)
                {
                    int w = reference.Width, h = reference.Height;
                    var pixels = new byte[w * h * 4];
                    for (int y = 0, i = 0; y < h; y++)
                    for (int x = 0; x < w; x++, i += 4)
                    {
                        byte Sample(TextureMap? image, int channel, byte fallback) =>
                            image != null ? image.Bgra[((y * image.Height / h) * image.Width + x * image.Width / w) * 4 + 2]
                                          : orm?.Bgra[i + channel] ?? fallback;
                        pixels[i] = Sample(metal, 0, 0);
                        pixels[i + 1] = Sample(rough, 1, 166);
                        pixels[i + 2] = Sample(ao, 2, 255);
                        pixels[i + 3] = 255;
                    }
                    slot.Orm = new("ORM", w, h, pixels);
                }
                else { slot.Metallic = 0; slot.Roughness = .65f; }
                var material = new MaterialAsset(Vector4.One, slot.Metallic, slot.Roughness, new() { [0] = slot });
                results.Add(ArtPipeline.Publish(destination, name + ".cgmat", material.Save));
            }
            catch (Exception ex) { errors.Add(name + "  ·  " + ex.Message); }
        }
        if (results.Count == 0) throw new InvalidDataException(string.Join("\n", errors));
        return new($"已生成 {results.Count} 份材质，失败 {errors.Count} 份\n" + string.Join("\n", errors), results);
    }
}
