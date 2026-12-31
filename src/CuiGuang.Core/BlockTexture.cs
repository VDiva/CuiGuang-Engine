using System.Buffers.Binary;

namespace CuiGuang.Core;

/// <summary>BC1 and BC3 texture storage, in D3D subresource order from mip 0 to 1×1.</summary>
internal static class BlockTexture
{
    internal static int Pitch(int width, TextureCompression mode) =>
        ((width + 3) / 4) * (mode == TextureCompression.BC1 ? 8 : 16);

    internal static int ByteCount(int width, int height, TextureCompression mode)
    {
        int total = 0;
        while (true)
        {
            total += Pitch(width, mode) * ((height + 3) / 4);
            if (width == 1 && height == 1) return total;
            width = Math.Max(1, width / 2);
            height = Math.Max(1, height / 2);
        }
    }

    // Integer lookups keep mip generation deterministic and avoid averaging
    // gamma-encoded albedo. Opacity and packed data channels are always linear.
    static readonly int[] linear = Enumerable.Range(0, 256).Select(i =>
    {
        double x = i / 255d;
        return (int)Math.Round(4095 * (x <= .04045 ? x / 12.92 : Math.Pow((x + .055) / 1.055, 2.4)));
    }).ToArray();
    static readonly byte[] srgb = Enumerable.Range(0, 4096).Select(i =>
    {
        double x = i / 4095d;
        return (byte)Math.Round(255 * (x <= .0031308 ? 12.92 * x : 1.055 * Math.Pow(x, 1 / 2.4) - .055));
    }).ToArray();

    static byte[] Downsample(byte[] source, int width, int height, bool color)
    {
        int w = Math.Max(1, width / 2), h = Math.Max(1, height / 2);
        var next = GC.AllocateUninitializedArray<byte>(w * h * 4);
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            // Include the last row/column on odd-sized intermediate mip levels.
            int left = 2*x, top = 2*y, right = x+1 == w ? width : left+2, bottom = y+1 == h ? height : top+2;
            int count = (right-left)*(bottom-top);
            for (int channel = 0; channel < 4; channel++)
            {
                bool gamma = color && channel < 3;
                int sum = 0;
                for (int j = top; j < bottom; j++)
                for (int i = left; i < right; i++)
                {
                    byte component = source[(j*width+i)*4+channel];
                    sum += gamma ? linear[component] : component;
                }
                int mean = (sum + count/2) / count;
                next[(y*w+x)*4+channel] = gamma ? srgb[mean] : (byte)mean;
            }
        }
        return next;
    }

    readonly record struct Rgb(int R, int G, int B)
    {
        public ushort Pack() => (ushort)(((R*31+127)/255 << 11) | ((G*63+127)/255 << 5) | (B*31+127)/255);
        public static Rgb Unpack(int p)
        {
            int r = p >> 11, g = (p >> 5) & 63, b = p & 31;
            return new((r << 3) | (r >> 2), (g << 2) | (g >> 4), (b << 3) | (b >> 2));
        }
        public int Distance(Rgb other)
        {
            int r = R-other.R, g = G-other.G, b = B-other.B;
            return 3*r*r + 6*g*g + 2*b*b;
        }
        public Rgb Mix(Rgb other, int weight) =>
            new((R*weight+other.R)/(weight+1), (G*weight+other.G)/(weight+1), (B*weight+other.B)/(weight+1));
    }

    static Rgb Farthest(ReadOnlySpan<Rgb> texels, Rgb from)
    {
        int farthest = -1;
        Rgb result = default;
        foreach (var rgb in texels)
        {
            int d = from.Distance(rgb);
            if (d > farthest) { result = rgb; farthest = d; }
        }
        return result;
    }

    static void Colors(Span<Rgb> palette, ushort a, ushort b, bool bc3)
    {
        palette[0] = Rgb.Unpack(a);
        palette[1] = Rgb.Unpack(b);
        bool four = bc3 || a > b;
        palette[2] = palette[0].Mix(palette[1], four ? 2 : 1);
        palette[3] = four ? palette[1].Mix(palette[0], 2) : default;
    }

    static void Opacity(Span<byte> palette, byte hi, byte lo)
    {
        palette[0] = hi;
        palette[1] = lo;
        int n = hi > lo ? 7 : 5;
        for (int j = 1; j < n; ++j) palette[j+1] = (byte)(((n-j)*hi + j*lo) / n);
        if (hi <= lo) { palette[6] = 0; palette[7] = 255; }
    }

    static void WriteBlock(ReadOnlySpan<Rgb> colors, ReadOnlySpan<byte> alpha, Span<byte> dest)
    {
        bool bc3 = dest.Length == 16;
        if (bc3)
        {
            byte hi = 0, lo = 255;
            foreach (byte value in alpha) { hi = Math.Max(hi, value); lo = Math.Min(lo, value); }
            Span<byte> values = stackalloc byte[8];
            Opacity(values, hi, lo);
            ulong packed = (uint)(hi | (lo << 8));
            for (int i = 0; i < 16; i++)
            {
                int nearest = 0, best = int.MaxValue;
                for (int j = 0; j < values.Length; j++)
                {
                    int d = Math.Abs(alpha[i]-values[j]);
                    if (d < best) { nearest = j; best = d; }
                }
                packed |= (ulong)nearest << (16+3*i);
            }
            BinaryPrimitives.WriteUInt64LittleEndian(dest, packed);
            dest = dest[8..];
        }

        // Endpoint selection via two passes over the 16 texels avoids collapsing
        // equally bright complementary colors to the same luminance endpoint.
        var first = Farthest(colors, colors[0]);
        ushort a = first.Pack(), b = Farthest(colors, first).Pack();
        if (a < b) (a, b) = (b, a);
        Span<Rgb> palette = stackalloc Rgb[4];
        Colors(palette, a, b, bc3);
        uint indices = 0;
        for (int i = 0; i < 16; i++)
        {
            int nearest = 0, best = int.MaxValue;
            for (int j = 0; j < (a == b ? 1 : 4); j++)
            {
                int d = colors[i].Distance(palette[j]);
                if (d < best) { nearest = j; best = d; }
            }
            indices |= (uint)nearest << (2*i);
        }
        BinaryPrimitives.WriteUInt16LittleEndian(dest, a);
        BinaryPrimitives.WriteUInt16LittleEndian(dest[2..], b);
        BinaryPrimitives.WriteUInt32LittleEndian(dest[4..], indices);
    }

    internal static byte[] Encode(byte[] source, int width, int height, TextureCompression mode, bool color)
    {
        var output = GC.AllocateUninitializedArray<byte>(ByteCount(width, height, mode));
        int size = mode == TextureCompression.BC1 ? 8 : 16, offset = 0;
        Span<Rgb> colors = stackalloc Rgb[16];
        Span<byte> alpha = stackalloc byte[16];
        while (true)
        {
            for (int y = 0; y < height; y += 4)
            for (int x = 0; x < width; x += 4)
            {
                for (int i = 0; i < 16; i++)
                {
                    int px = Math.Min(width-1, x + (i & 3)), py = Math.Min(height-1, y + i/4);
                    int p = (py*width+px)*4;
                    colors[i] = new(source[p+2], source[p+1], source[p]);
                    alpha[i] = source[p+3];
                }
                WriteBlock(colors, alpha, output.AsSpan(offset, size));
                offset += size;
            }
            if (width == 1 && height == 1) return output;
            source = Downsample(source, width, height, color);
            width = Math.Max(1, width / 2);
            height = Math.Max(1, height / 2);
        }
    }

    // The material editor and image export tools only need the highest resolution.
    internal static byte[] Decode(TextureMap map)
    {
        var output = GC.AllocateUninitializedArray<byte>(map.Width * map.Height * 4);
        bool bc3 = map.Compression == TextureCompression.BC3;
        ReadOnlySpan<byte> data = map.Blocks;
        Span<Rgb> colors = stackalloc Rgb[4];
        Span<byte> alpha = stackalloc byte[8];
        for (int y = 0; y < map.Height; y += 4)
        for (int x = 0; x < map.Width; x += 4)
        {
            ulong alphaBits = 0;
            if (bc3)
            {
                Opacity(alpha, data[0], data[1]);
                alphaBits = BinaryPrimitives.ReadUInt64LittleEndian(data) >> 16;
                data = data[8..];
            }
            ushort a = BinaryPrimitives.ReadUInt16LittleEndian(data);
            ushort b = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
            Colors(colors, a, b, bc3);
            uint indices = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
            data = data[8..];
            for (int i = 0; i < 16; i++)
            {
                int index = (int)(indices & 3);
                var rgb = colors[index];
                int p = ((y+i/4)*map.Width + x + (i & 3))*4;
                output[p] = (byte)rgb.B;
                output[p+1] = (byte)rgb.G;
                output[p+2] = (byte)rgb.R;
                output[p+3] = bc3 ? alpha[(int)(alphaBits & 7)] : a <= b && index == 3 ? (byte)0 : (byte)255;
                alphaBits >>= 3;
                indices >>= 2;
            }
        }
        return output;
    }
}
