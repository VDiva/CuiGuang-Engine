using System.Buffers.Binary;
using System.Text;

namespace CuiGuang.Core;

/// <summary>Only authoring and import open files. A saved scene carries its own font bytes.</summary>
public static class UiFontFile
{
    public const int MaxBytes = 24 * 1024 * 1024;

    public static byte[] Load(string path, string? assetsRoot = null)
    {
        path = Path.GetFullPath(path);
        path = ProjectDatabase.Inside(assetsRoot ?? Path.GetDirectoryName(path)!, path);
        if (Path.GetExtension(path).ToLowerInvariant() is not (".ttf" or ".otf"))
            throw new InvalidDataException("请选择 TTF 或 OTF 字体文件。");
        using var input = File.OpenRead(path);
        if (input.Length is < 28 or > MaxBytes) throw new InvalidDataException("字体文件无效或超过 24 MiB。");
        var bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        Validate(bytes);
        return bytes;
    }

    public static void Validate(ReadOnlySpan<byte> bytes)
    {
        if (ReadFamily(bytes) == null) throw new InvalidDataException("无效的 TTF 或 OTF 字体文件，请检查字体表与字体名称。");
    }

    // sfnt offsets in the directory are file-relative. Strings in the name table
    // instead use its own string storage base. Check both bounds before slicing.
    public static string? ReadFamily(ReadOnlySpan<byte> font)
    {
        static uint U32(ReadOnlySpan<byte> s) => BinaryPrimitives.ReadUInt32BigEndian(s);
        static int U16(ReadOnlySpan<byte> s) => BinaryPrimitives.ReadUInt16BigEndian(s);
        if (font.Length is < 12 or > MaxBytes) return null;
        uint version = U32(font);
        int count = U16(font[4..]);
        if (version is not (0x00010000 or 0x4f54544f or 0x74727565) || count is < 1 or > 256 ||
            12+16*count > font.Length) return null;
        ReadOnlySpan<byte> name = default, head = default;
        var tables = new HashSet<uint>();
        for (int i=0;i<count;i++)
        {
            var row = font[(12+i*16)..];
            uint tag = U32(row), start = U32(row[8..]), length = U32(row[12..]);
            if (start > font.Length || start < 12+count*16 || length > font.Length-start || !tables.Add(tag))
                return null;
            var table = font.Slice((int)start,(int)length);
            if (row.StartsWith("name"u8)) name = table;
            if (row.StartsWith("head"u8)) head = table;
        }
        if (head.Length < 54 || U32(head[12..]) != 0x5f0f3cf5 || U16(head[18..]) is < 16 or > 16384 ||
            !tables.Contains(U32("cmap"u8)) || !tables.Contains(U32("hhea"u8)) ||
            !tables.Contains(U32("hmtx"u8)) || !tables.Contains(U32("maxp"u8)) ||
            !(tables.Contains(U32("glyf"u8)) && tables.Contains(U32("loca"u8)) ||
              tables.Contains(U32("CFF "u8)) || tables.Contains(U32("CFF2"u8)))) return null;
        if (name.Length < 6 || U16(name) > 1) return null;
        int records = U16(name[2..]), storage = U16(name[4..]);
        if (storage < 6+records*12 || storage > name.Length) return null;
        string? family = null;
        int best = -1;
        for (int i=0;i<records;i++)
        {
            var r = name[(6+12*i)..];
            int platform = U16(r), encoding = U16(r[2..]), language = U16(r[4..]), id = U16(r[6..]);
            int length = U16(r[8..]), start = storage + U16(r[10..]);
            if (start+length > name.Length) return null;
            if (id is not (1 or 16) || length is < 2 or > 62 || (length & 1) != 0 ||
                !(platform == 0 || platform == 3 && encoding is 0 or 1 or 10)) continue;
            // GDI selects the legacy family name (1), not the font's full style name.
            int score = (id == 1 ? 8 : 0) + (platform == 3 ? 4 : 0) + (language == 0x409 ? 1 : 0);
            if (score <= best) continue;
            var text = Encoding.BigEndianUnicode.GetString(name.Slice(start,length)).Trim();
            if (text.Length == 0 || text.Contains('\uFFFD') || text.Any(char.IsControl)) continue;
            best = score;
            family = text;
        }
        return family;
    }
}
