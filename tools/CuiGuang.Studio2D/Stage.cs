using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CuiGuang.Studio2D;

internal enum Tile : byte { Sky, Moss, Rock, Lantern, Crystal, Sprite }

internal sealed class Pose
{
    public int Sprite { get; set; }
    public int Millis { get; set; } = 160;
    // Angles in degrees relative to the parent, from downward.
    public int[] Angles { get; set; } = [0, 20, -40, -20, 40, 25, -25];
    public Pose Copy() => new() { Sprite = Sprite, Millis = Millis, Angles = [.. Angles] };
}

internal sealed class Picture
{
    public string Name { get; set; } = "";
    public byte[] Png { get; set; } = [];
    internal int Width, Height;
    internal int[] Pixels = [];

    public override string ToString() => $"{Name}  ·  {Width}×{Height}";

    internal static Picture Load(string name, byte[] png)
    {
        var picture = new Picture { Name = name, Png = png };
        picture.Decode();
        return picture;
    }

    internal void Decode()
    {
        if (string.IsNullOrWhiteSpace(Name) || Png == null || Png.Length > 4_194_304)
            throw new InvalidDataException("精灵名称无效或图片大于 4 MiB。");
        using var stream = new MemoryStream(Png);
        var bitmap = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat,
            BitmapCacheOption.OnDemand).Frames[0];
        Width = bitmap.PixelWidth;
        Height = bitmap.PixelHeight;
        if (Width is < 1 or > 512 || Height is < 1 or > 512)
            throw new InvalidDataException("请使用宽高不超过 512 像素的 PNG 精灵。");
        Pixels = new int[Width * Height];
        new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0).CopyPixels(Pixels, 4 * Width, 0);
    }

    internal static byte[] Encode(int width, int height, int[] pixels)
    {
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        var codec = new PngBitmapEncoder();
        codec.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        codec.Save(stream);
        return stream.ToArray();
    }

    internal static Picture PixelArt(string name, string[] rows, params int[] palette)
    {
        int w = rows[0].Length;
        int[] pixels = rows.SelectMany(line => line.Select(c => c == '.' ? 0 : palette[c-'0'] | (255 << 24))).ToArray();
        return Load(name, Encode(w, rows.Length, pixels));
    }
}

internal sealed class Stage
{
    public const int Columns = 56, Rows = 18, Unit = 16, W = Columns * Unit, H = Rows * Unit;
    const int Cells = Columns * Rows;
    public int Version { get; init; } = 1;
    public byte[] Tiles { get; set; } = new byte[Cells];
    public byte[] Decorations { get; set; } = new byte[Cells];
    public int SpawnX { get; set; } = 4;
    public int SpawnY { get; set; } = 13;
    public bool Lighting { get; set; } = true;
    public bool Parallax { get; set; } = true;
    public int LampRadius { get; set; } = 77;
    public int Gravity { get; set; } = 420;
    public int Jump { get; set; } = 216;
    public List<Picture> Library { get; set; } = [];
    public List<Pose> Frames { get; set; } = [];
    internal int Duration => Frames.Sum(p => p.Millis);

    internal Tile At(int x, int y) => (uint)x < Columns && (uint)y < Rows ? (Tile)Tiles[y * Columns + x] : Tile.Sky;
    internal bool Solid(int x, int y) => At(x,y) is Tile.Moss or Tile.Rock;
    internal int Neighbours(int x, int y) =>
        (Solid(x,y-1) ? 1 : 0) | (Solid(x+1,y) ? 2 : 0) | (Solid(x,y+1) ? 4 : 0) | (Solid(x-1,y) ? 8 : 0);
    internal void Put(int x, int y, Tile tile, int sprite = 0)
    {
        if ((uint)x >= Columns || (uint)y >= Rows) return;
        if (tile is Tile.Moss or Tile.Rock && x == SpawnX && y == SpawnY) return;
        int i = y * Columns + x;
        Tiles[i] = (byte)tile;
        Decorations[i] = (byte)(tile == Tile.Sprite ? sprite : 0);
    }

    internal (int index, float progress) Locate(double seconds)
    {
        double t = seconds * 1000 % Duration;
        for (int i = 0; i < Frames.Count; i++)
        {
            if (t < Frames[i].Millis) return (i, (float)(t / Frames[i].Millis));
            t -= Frames[i].Millis;
        }
        return (0,0);
    }

    internal Stage Copy() => new()
    {
        Tiles = [.. Tiles], Decorations = [.. Decorations], SpawnX = SpawnX, SpawnY = SpawnY,
        Lighting = Lighting, Parallax = Parallax, LampRadius = LampRadius, Gravity = Gravity,
        Jump = Jump, Library = [.. Library], Frames = Frames.Select(f => f.Copy()).ToList()
    };

    internal static Stage Read(string file)
    {
        if (new FileInfo(file).Length > 48_000_000) throw new InvalidDataException("工程超过 48 MB。");
        var s = JsonSerializer.Deserialize<Stage>(File.ReadAllBytes(file));
        if (s == null || s.Version != 1 || s.Tiles?.Length != Cells || s.Decorations?.Length != Cells ||
            (uint)s.SpawnX >= Columns || (uint)s.SpawnY >= Rows || s.Solid(s.SpawnX,s.SpawnY) ||
            s.Library is not {Count: >=1 and <=64} || s.Frames is not {Count: >=1 and <=128} ||
            s.LampRadius is < 32 or > 128 || s.Gravity is < 200 or > 800 || s.Jump is < 80 or > 240 ||
            s.Tiles.Any(t => t > (byte)Tile.Sprite) || s.Decorations.Any(n => n >= s.Library.Count) ||
            s.Frames.Any(p => p == null || (uint)p.Sprite >= s.Library.Count || p.Millis is < 40 or > 1000 ||
                p.Angles is not { Length:7 } || p.Angles.Any(a => Math.Abs((long)a) > 180)))
            throw new InvalidDataException("工程版本、地图或动画数据无效。");
        foreach (var picture in s.Library) picture.Decode();
        s.CheckBudget();
        return s;
    }

    internal void CheckBudget()
    {
        if (Library.Count > 64 || Library.Sum(p => p.Png.Length) > 32_000_000 ||
            Library.Sum(p => p.Pixels.Length) > 6_000_000)
            throw new InvalidDataException("最多 64 张精灵，PNG 合计 32 MB、解码后 600 万像素。");
    }

    internal static void Write(string file, byte[] bytes, bool overwrite = true)
    {
        string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllBytes(temp, bytes); File.Move(temp, file, overwrite); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal void Save(string path, bool overwrite = true) => Write(path, JsonSerializer.SerializeToUtf8Bytes(this), overwrite);

    internal static Stage Demo()
    {
        var s = new Stage();
        int[] colors = [0x222343, 0xff7157, 0xffb55a, 0xfff6dc, 0x51ddea, 0x344467, 0x157f91];
        foreach (var (name, visor) in new[] { ("巡游", "05445554450"), ("闪烁", "05345553450"), ("眨眼","05555555550") })
            s.Library.Add(Picture.PixelArt("小灯匠 · " + name,
                [".....2.....","....010....","..0000000..",".013333310.","01333333310","03300000330",
                 "03055555030", visor, "00555555500",".003333300.","..0111110..","..0221120..","...00000..."], colors));
        s.Library.Add(Picture.PixelArt("蓝铃草",
            ["...4......","..433.....","..644..4..","...6..434.",".4.6..644.","..466.6...","...666....","....6....."], colors));
        s.Library.Add(Picture.PixelArt("星冠花",
            [".1...1.",".21112.","..232..","...2...","...6.4.",".4.66..","..66...","...6..."], colors));
        foreach (var (sprite, stride, ms) in new[] { (0, -28, 150), (1, 0, 140), (0, 28, 150), (2, 0, 75) })
            s.Frames.Add(new Pose { Sprite=sprite, Millis=ms, Angles=[stride/8, 22+stride,-10,-22-stride,10,-stride,stride] });
        for (int x = 0; x < Columns; x++)
        {
            if (x is 14 or 15 or 31 or 32 or 33 or 47 or 48) continue;
            int top = x switch { >= 49 => 12, >= 36 and < 43 => 13, >= 21 and < 25 => 12, >= 16 and < 21 => 13, _ => 14 };
            for (int y = top; y < Rows; y++) s.Put(x,y,y > top+1 ? Tile.Rock : Tile.Moss);
            if (x % 4 == 1) s.Put(x,top-1,Tile.Sprite,3 + x%3%2);
            if (x is 2 or 11 or 18 or 28 or 39 or 51) s.Put(x,top-1,Tile.Lantern);
        }
        foreach (int x in new[]{7,21,28,35,44,51})
            for (int j=0;j<4;j++) s.Put(x+j, x is 21 or 35 or 51 ? 10 : 11, Tile.Moss);
        foreach(var (x,y) in new[]{(8,9),(13,7),(22,8),(29,8),(36,8),(45,9),(52,8)}) s.Put(x,y,Tile.Crystal);
        return s;
    }
}

internal sealed record Region(int Id, string Name, int X, int Y, int Width, int Height);
internal sealed record Atlas(int Width, int Height, Region[] Regions, int[] Pixels)
{
    internal static Atlas Pack(List<Picture> sprites)
    {
        int side=32;
        while (side < Math.Max(sprites.Max(p => p.Width + 2),
            Math.Sqrt(sprites.Sum(p => (p.Width+2)*(p.Height+2))))) side *= 2;
        var rects = new Region[sprites.Count];
        int x=0, y=0, row=0;
        foreach (int i in Enumerable.Range(0,sprites.Count).OrderByDescending(i => sprites[i].Height))
        {
            var p=sprites[i];
            if (x+p.Width+2 > side) { y+=row; row=0; x=0; }
            rects[i]=new(i,p.Name,x+1,y+1,p.Width,p.Height);
            x+=p.Width+2;
            row=Math.Max(row,p.Height+2);
        }
        int h=1;
        while (h < y+row) h*=2;
        var pixels=new int[side*h];
        foreach (var r in rects)
            for (int j=0;j<r.Height;j++)
                Array.Copy(sprites[r.Id].Pixels, j*r.Width,pixels,(r.Y+j)*side+r.X,r.Width);
        return new(side,h,rects,pixels);
    }

    internal void Export(string path, List<Pose> frames)
    {
        var metadata = new { Image = Path.GetFileName(path), Width, Height, Regions, Frames = frames };
        Stage.Write(path, Picture.Encode(Width,Height,Pixels));
        Stage.Write(Path.ChangeExtension(path,".json"), JsonSerializer.SerializeToUtf8Bytes(metadata, new JsonSerializerOptions { WriteIndented = true }));
    }
}
