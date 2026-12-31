using System.IO;
using System.Text.Json;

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

internal sealed partial class Picture
{
    public string Name { get; set; } = "";
    public byte[] Png { get; set; } = [];
    internal int Width, Height;
    internal int[] Pixels = [];

    public override string ToString() => $"{Name}  ·  {Width}×{Height}";
}

internal sealed partial class Stage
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

    internal static Stage Read(Stream stream)
    {
        if (stream.Length > 48_000_000) throw new InvalidDataException("工程超过 48 MB。");
        var s = JsonSerializer.Deserialize<Stage>(stream);
        if (s == null || s.Version != 1 || s.Tiles?.Length != Cells || s.Decorations?.Length != Cells ||
            (uint)s.SpawnX >= Columns || (uint)s.SpawnY >= Rows || s.Solid(s.SpawnX,s.SpawnY) ||
            s.Library is not {Count: >=1 and <=64} || s.Frames is not {Count: >=1 and <=128} ||
            s.LampRadius is < 32 or > 128 || s.Gravity is < 200 or > 800 || s.Jump is < 80 or > 240 ||
            s.Tiles.Any(t => t > (byte)Tile.Sprite) || s.Decorations.Any(n => n >= s.Library.Count) ||
            s.Frames.Any(p => p == null || (uint)p.Sprite >= s.Library.Count || p.Millis is < 40 or > 1000 ||
                p.Angles is not { Length:7 } || p.Angles.Any(a => Math.Abs((long)a) > 180)))
            throw new InvalidDataException("工程版本、地图或动画数据无效。");
        int pixels = 0;
        foreach (var picture in s.Library)
        {
            if (picture == null) throw new InvalidDataException("精灵记录为空。");
            picture.Decode();
            if ((pixels += picture.Pixels.Length) > 6_000_000) throw new InvalidDataException("解码后超过 600 万像素。");
        }
        s.CheckBudget();
        return s;
    }

    internal void CheckBudget()
    {
        if (Library.Count > 64 || Library.Sum(p => p.Png.Length) > 32_000_000 ||
            Library.Sum(p => p.Pixels.Length) > 6_000_000)
            throw new InvalidDataException("最多 64 张精灵，PNG 合计 32 MB、解码后 600 万像素。");
    }
}
