using System.Globalization;
using System.Text;

namespace CuiGuang.Core;

/// <summary>Read a Radiance latitude/longitude panorama, retaining its shared RGB exponent.</summary>
public static class RadiancePanorama
{
    public static TextureMap Read(Stream stream, string name)
    {
        using var reader = new BinaryReader(stream, Encoding.ASCII, leaveOpen: true);
        static InvalidDataException Invalid() => new("无法读取这张 HDR 全景图，请使用 RGBE 格式，最大 4096 × 2048。");
        string Line()
        {
            var line = new StringBuilder();
            while (line.Length < 1024)
            {
                byte b = reader.ReadByte();
                if (b == '\n') return line.ToString().Trim();
                if (b != '\r') line.Append((char)b);
            }
            throw Invalid();
        }

        if (Line() is not ("#?RADIANCE" or "#?RGBE")) throw Invalid();
        bool rgbe = false;
        for (int i = 0; ; i++)
        {
            if (i == 256) throw Invalid();
            string line = Line();
            if (line.Length == 0) break;
            if (line == "FORMAT=32-bit_rle_rgbe") rgbe = true;
        }
        string[] dimensions = Line().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (!rgbe || dimensions.Length != 4 || dimensions[0] is not ("-Y" or "+Y") || dimensions[2] is not ("+X" or "-X")
            || !int.TryParse(dimensions[1], CultureInfo.InvariantCulture, out int height) || height is < 1 or > 2048
            || !int.TryParse(dimensions[3], CultureInfo.InvariantCulture, out int width) || width is < 1 or > 4096)
            throw Invalid();

        byte[] data = new byte[width * height * 4];
        byte[] row = new byte[width * 4];
        for (int y = 0; y < height; ++y)
        {
            stream.ReadExactly(row.AsSpan(0, 4));
            if (width >= 8 && row[0] == 2 && row[1] == 2 && (row[2] & 128) == 0)
            {
                if ((row[2] * 256 + row[3]) != width) throw Invalid();
                for (int channel = 0; channel < 4; ++channel)
                {
                    int x = 0;
                    while (x < width)
                    {
                        byte run = reader.ReadByte();
                        bool repeated = run > 128;
                        int count = repeated ? run - 128 : run;
                        if (count == 0 || count > width - x) throw Invalid();
                        byte value = repeated ? reader.ReadByte() : (byte)0;
                        for (int n = 0; n < count; ++n)
                            row[4 * x++ + channel] = repeated ? value : reader.ReadByte();
                    }
                }
            }
            else stream.ReadExactly(row.AsSpan(4));

            int outputY = dimensions[0] == "-Y" ? y : height - 1 - y;
            for (int x = 0; x < width; x++)
            {
                int outputX = dimensions[2] == "+X" ? x : width - 1 - x;
                int at = 4 * (outputY * width + outputX);
                data[at] = row[4 * x + 2];
                data[at + 1] = row[4 * x + 1];
                data[at + 2] = row[4 * x];
                data[at + 3] = row[4 * x + 3];
            }
        }
        return new TextureMap(name, width, height, data) { Radiance = true };
    }
}
