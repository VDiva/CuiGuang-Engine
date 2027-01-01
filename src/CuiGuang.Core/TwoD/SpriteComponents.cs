using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json.Serialization;

namespace CuiGuang.Core;

/// <summary>XY graphics share the scene camera, transform and project asset index.</summary>
public abstract class Graphic2DComponent : GameComponent
{
    public string Texture { get; set; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NormalTexture { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Unlit { get; set; }
    public int AtlasColumns { get; set; } = 1;
    public int AtlasRows { get; set; } = 1;
    public int SortingOrder { get; set; }
    public Vector4 Tint { get; set; } = Vector4.One;
    internal int Columns => Math.Clamp(AtlasColumns, 1, 4096);
    internal int Rows => Math.Clamp(AtlasRows, 1, 4096);
    internal static readonly Material Surface = new("Sprite2D");
    internal abstract Mesh? Geometry { get; }
    internal virtual void ApplyUV(MaterialSlot slot)
    {
        slot.Tiling = Vector2.One;
        slot.Offset = default;
    }
    internal static void Quad(Span<Vertex> vertices, Vector2 min, Vector2 max, Vector2 uv, Vector2 size)
    {
        vertices[0] = new(new(min, 0), Vector3.UnitZ, Vector4.One, uv + new Vector2(0, size.Y));
        vertices[1] = new(new(max.X, min.Y, 0), Vector3.UnitZ, Vector4.One, uv + size);
        vertices[2] = new(new(max, 0), Vector3.UnitZ, Vector4.One, uv + new Vector2(size.X, 0));
        vertices[3] = new(new(min.X, max.Y, 0), Vector3.UnitZ, Vector4.One, uv);
    }
    internal Graphic2DComponent RenderCopy(Component? cached = null)
    {
        if (this is SpriteRendererComponent sprite && cached is SpriteRendererComponent target &&
            !ReferenceEquals(sprite,target))
        {
            target.CopyForRender(sprite);
            return target;
        }
        // Freeze the tile array as immutable geometry. A sprite only needs its copied dimensions.
        if (this is TilemapComponent) _ = Geometry;
        return (Graphic2DComponent)MemberwiseClone();
    }
}

[ComponentDiscriminator("spriteRenderer")]
public sealed class SpriteRendererComponent : Graphic2DComponent
{
    static readonly int[] indices = [0, 1, 2, 0, 2, 3];
    internal static readonly Mesh UnitQuad = CreateQuad(Vector2.One);
    internal Vector2 DrawSize => new(Math.Clamp(Width, .0001f, 100000f), Math.Clamp(Height, .0001f, 100000f));
    public float Width { get; set; } = 1;
    public float Height { get; set; } = 1;
    public bool FlipX { get; set; }
    public bool FlipY { get; set; }
    public int Frame { get; set; }
    public int FrameCount { get; set; } = 1;
    public float FramesPerSecond { get; set; } = 12;
    public bool Loop { get; set; } = true;
    public bool Playing { get; set; } = true;
    string sequence = "";
    (int Id, float Duration)[] frames = [];
    int cursor;
    double elapsed;
    Mesh? mesh;
    Vector2 size;

    // Unlike a prefab clone, a render copy keeps the sampled frame and elapsed
    // time. Sequences are immutable once parsed and replaced as a unit on edits.
    internal void CopyForRender(SpriteRendererComponent source)
    {
        CopySnapshotState(source);
        Started = source.Started;
        Texture = source.Texture;
        NormalTexture = source.NormalTexture;
        Unlit = source.Unlit;
        AtlasColumns = source.AtlasColumns;
        AtlasRows = source.AtlasRows;
        SortingOrder = source.SortingOrder;
        Tint = source.Tint;
        Width = source.Width;
        Height = source.Height;
        FlipX = source.FlipX;
        FlipY = source.FlipY;
        Frame = source.Frame;
        FrameCount = source.FrameCount;
        FramesPerSecond = source.FramesPerSecond;
        Loop = source.Loop;
        Playing = source.Playing;
        sequence = source.sequence;
        frames = source.frames;
        cursor = source.cursor;
        elapsed = source.elapsed;
        mesh = source.mesh;
        size = source.size;
    }

    /// <summary>Optional atlas index sequence, e.g. "0:0.1,2:0.4,1". Durations are in seconds.</summary>
    public string FrameSequence
    {
        get => sequence;
        set
        {
            value ??= "";
            if (sequence == value) return;
            var result = new List<(int, float)>();
            foreach (string step in value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                var pair = step.Split(':');
                float duration = 0;
                if (pair.Length > 2 || !int.TryParse(pair[0], out int id) || id < 0 || result.Count >= 65536 ||
                    pair.Length == 2 && (!float.TryParse(pair[1], NumberStyles.Float, CultureInfo.InvariantCulture, out duration) ||
                    !float.IsFinite(duration) || duration < .001f))
                    throw new InvalidDataException("请用帧号或帧号:秒数，如 0:0.1,2:0.4,1。");
                result.Add((id, duration));
            }
            sequence = value;
            frames = result.ToArray();
            ResetRuntimeState();
        }
    }
    int Count => frames.Length != 0 ? frames.Length :
        Math.Clamp(FrameCount, 1, Columns * Rows - Math.Clamp(Frame, 0, Columns * Rows - 1));
    [JsonIgnore] public int CurrentFrame => frames.Length == 0
        ? (int)Math.Clamp((long)Frame + Math.Min(cursor, Count - 1), 0, Columns * Rows - 1)
        : Math.Min(frames[cursor].Id, Columns * Rows - 1);
    public void Play(bool restart = false) { if (restart) ResetRuntimeState(); Playing = true; }
    public void Pause() => Playing = false;
    public void Stop() { Playing = false; ResetRuntimeState(); }
    public override void ResetRuntimeState() { cursor = 0; elapsed = 0; }
    public override void Update(GameObject owner, float dt)
    {
        if (!Playing || dt <= 0 || !float.IsFinite(dt) || Count < 2) return;
        cursor = Math.Min(cursor, Count - 1);
        elapsed += dt;
        double fps = Math.Min(FramesPerSecond, 1000);
        if (frames.Length == 0)
        {
            if (!(fps > 0)) { elapsed = 0; return; }
            double steps = Math.Floor((elapsed + 1e-8) * fps);
            elapsed = Math.Max(0, elapsed - steps / fps);
            if (!Loop && steps >= Count - cursor)
            {
                cursor = Count - 1;
                Playing = false;
                elapsed = 0;
            }
            else cursor = (cursor + (int)(steps % Count)) % Count;
            return;
        }
        // With a large frame delta, discard complete animation cycles after one traversal.
        int remaining = Count;
        double cycle = 0;
        while (true)
        {
            double duration = frames[cursor].Duration;
            if (duration == 0)
            {
                if (!(fps > 0)) { elapsed = 0; return; }
                duration = 1d / fps;
            }
            if (elapsed + 1e-8 < duration) return;
            elapsed = Math.Max(0, elapsed - duration);
            cycle += duration;
            if (--remaining == 0 && Loop) elapsed %= cycle;
            if (++cursor < Count) continue;
            if (!Loop) { cursor--; Playing = false; elapsed = 0; return; }
            cursor = 0;
        }
    }

    static Mesh CreateQuad(Vector2 size)
    {
        var vertices = new Vertex[4];
        Quad(vertices, -size / 2, size / 2, default, Vector2.One);
        return new Mesh(vertices, indices, Surface);
    }

    // Picking and WebGL still consume vertices in local coordinates.
    internal override Mesh Geometry
    {
        get
        {
            Vector2 next = DrawSize;
            if (next == Vector2.One) return UnitQuad;
            if (mesh != null && size == next) return mesh;
            size = next;
            return mesh = CreateQuad(size);
        }
    }
    internal override void ApplyUV(MaterialSlot slot)
    {
        var step = new Vector2(1f / Columns, 1f / Rows);
        var inset = slot.Albedo is { } map ? Vector2.Min(step * .499f, new(.5f / map.Width, .5f / map.Height)) : default;
        var span = step - 2 * inset;
        int frame = CurrentFrame;
        slot.Tiling = new(FlipX ? -span.X : span.X, FlipY ? -span.Y : span.Y);
        slot.Offset = new Vector2(frame % Columns, frame / Columns) * step + inset +
                      new Vector2(FlipX ? span.X : 0, FlipY ? span.Y : 0);
    }
}

[ComponentDiscriminator("tilemap")]
public sealed class TilemapComponent : Graphic2DComponent
{
    int width = 1, height = 1, layers = 1;
    int[] tiles = [0];
    string? layout;
    float tileSize = 1;
    Mesh? mesh;
    (int Columns, int Rows, float Size) meshKey;
    int version;
    internal int Version => version;
    Collider2DComponent? terrainCollider;
    internal Collider2DComponent TerrainCollider => terrainCollider ??= new() { Terrain = this };
    public override void ResetRuntimeState() => terrainCollider = null;
    public int Width { get => width; set => Resize(value, height, layers); }
    public int Height { get => height; set => Resize(width, value, layers); }
    public int Layers { get => layers; set => Resize(width, height, value); }
    public float TileSize
    {
        get => tileSize;
        set => tileSize = float.IsFinite(value) && value > 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }
    /// <summary>Zero-based layer whose occupied cells form solid terrain. -1 disables terrain.</summary>
    public int SolidLayer { get; set; } = -1;

    /// <summary>Bottom row first. Commas separate cells, / separates rows, | separates layers. -1 is empty.</summary>
    public string Tiles
    {
        get
        {
            if (layout != null) return layout;
            var text = new StringBuilder();
            for (int i = 0; i < tiles.Length; i++)
            {
                if (i > 0) text.Append(i % (width * height) == 0 ? '|' : i % width == 0 ? '/' : ',');
                text.Append(tiles[i].ToString(CultureInfo.InvariantCulture));
            }
            return layout = text.ToString();
        }
        set
        {
            var input = (value ?? "").Split('|').Select(layer => layer.Split('/').Select(row => row.Split(',')).ToArray()).ToArray();
            int w = Math.Max(width, input.Max(layer => layer.Max(row => row.Length)));
            int h = Math.Max(height, input.Max(layer => layer.Length));
            int d = Math.Max(layers, input.Length);
            var next = Empty(w, h, d);
            for (int z = 0; z < input.Length; z++)
                for (int y = 0; y < input[z].Length; y++)
                    for (int x = 0; x < input[z][y].Length; x++)
                    {
                        string raw = input[z][y][x];
                        if (string.IsNullOrWhiteSpace(raw)) continue;
                        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) || id < -1)
                            throw new InvalidDataException("瓦片编号应为非负整数，空格请填 -1。");
                        next[(z * h + y) * w + x] = id;
                    }
            (width, height, layers, tiles) = (w, h, d, next);
            Invalidate();
        }
    }

    static int[] Empty(int w, int h, int d)
    {
        if (w is < 1 or > 4096 || h is < 1 or > 4096 || d is < 1 or > 64 || (long)w * h * d > 262144)
            throw new ArgumentOutOfRangeException(nameof(w), "瓦片地图每边最多 4096 格、64 层，合计不超过 262144 格。");
        var result = new int[w * h * d];
        Array.Fill(result, -1);
        return result;
    }
    void Invalidate() { mesh = null; meshKey = default; layout = null; version++; }
    public void Resize(int columns, int rows, int depth = 1)
    {
        if ((columns, rows, depth) == (width, height, layers)) return;
        var next = Empty(columns, rows, depth);
        for (int z = 0; z < Math.Min(layers, depth); z++)
            for (int y = 0; y < Math.Min(height, rows); y++)
                Array.Copy(tiles, (z * height + y) * width, next, (z * rows + y) * columns, Math.Min(width, columns));
        (width, height, layers, tiles) = (columns, rows, depth, next);
        Invalidate();
    }
    public void Clear() { Array.Fill(tiles, -1); Invalidate(); }
    int Index(int x, int y, int layer)
    {
        if ((uint)x >= width || (uint)y >= height || (uint)layer >= layers) throw new ArgumentOutOfRangeException();
        return (layer * height + y) * width + x;
    }
    public int GetTile(int x, int y, int layer = 0) => tiles[Index(x, y, layer)];
    public void SetTile(int x, int y, int id, int layer = 0)
    {
        if (id < -1) throw new ArgumentOutOfRangeException(nameof(id));
        int i = Index(x, y, layer);
        if (tiles[i] == id) return;
        tiles[i] = id;
        Invalidate();
    }
    public override Component Clone()
    {
        var copy = (TilemapComponent)base.Clone();
        copy.tiles = (int[])tiles.Clone();
        return copy;
    }

    (int Version, int Layer) terrainKey = (-1, -1);
    (Vector2 Center, Vector2 Size)[] terrain = [];
    internal (Vector2 Center, Vector2 Size)[] SolidRuns()
    {
        if (terrainKey == (Version, SolidLayer)) return terrain;
        var result = new List<(Vector2, Vector2)>();
        for (int y = 0; y < height; y++)
        {
            int x = 0;
            while (x < width)
            {
                if (GetTile(x, y, SolidLayer) < 0) { x++; continue; }
                int from = x++;
                while (x < width && GetTile(x, y, SolidLayer) >= 0) x++;
                result.Add((new((from + x) * .5f, y + .5f), new(x - from, 1)));
            }
        }
        terrainKey = (Version, SolidLayer);
        return terrain = result.ToArray();
    }

    internal override Mesh? Geometry
    {
        get
        {
            var key = (Columns, Rows, TileSize);
            if (meshKey == key) return mesh;
            meshKey = key;
            int count = tiles.Count(id => id >= 0);
            if (count == 0) return mesh = null;
            var vertices = new Vertex[count * 4];
            var indices = new int[count * 6];
            var step = new Vector2(1f / Columns, 1f / Rows);
            int n = 0;
            for (int i = 0; i < tiles.Length; i++)
            {
                int id = tiles[i];
                if (id < 0) continue;
                id = Math.Min(id, Columns * Rows - 1);
                var min = new Vector2(i % width, i / width % height) * tileSize;
                var uv = new Vector2(id % Columns, id / Columns) * step;
                int v = n * 4, k = n * 6;
                Quad(vertices.AsSpan(v, 4), min, min + new Vector2(tileSize), uv, step);
                indices[k] = indices[k + 3] = v;
                indices[k + 1] = v + 1;
                indices[k + 2] = indices[k + 4] = v + 2;
                indices[k + 5] = v + 3;
                n++;
            }
            return mesh = new Mesh(vertices, indices, Surface);
        }
    }
}
