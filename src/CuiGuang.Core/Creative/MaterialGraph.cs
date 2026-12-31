using System.Numerics;
using System.Text.Json.Serialization;

namespace CuiGuang.Core;

// Graphs in material assets and scenes store these numeric values. Append new kinds.
public enum SurfaceNodeKind
{
    Color, Checker, Stripe, Gradient, Noise, Add, Multiply, Mix, Scalar,
    Radial, Rings, Dots, Bricks, Clouds,
    Subtract, Divide, Minimum, Maximum, Difference, Power, Threshold,
    Invert, Grayscale, Saturation, Contrast, Posterize, Hue,
    Screen, Overlay, Red, Green, Blue
}

public static class SurfaceNodeKinds
{
    public static int InputCount(this SurfaceNodeKind kind) => kind switch
    {
        SurfaceNodeKind.Color or SurfaceNodeKind.Scalar => 0,
        SurfaceNodeKind.Power or SurfaceNodeKind.Threshold or SurfaceNodeKind.Invert or SurfaceNodeKind.Grayscale
            or SurfaceNodeKind.Saturation or SurfaceNodeKind.Contrast or SurfaceNodeKind.Posterize or SurfaceNodeKind.Hue
            or SurfaceNodeKind.Red or SurfaceNodeKind.Green or SurfaceNodeKind.Blue => 1,
        SurfaceNodeKind.Mix => 3, // Optional mask substitutes for the mix slider.
        _ => 2
    };

    public static bool IsPattern(this SurfaceNodeKind kind) => kind is SurfaceNodeKind.Checker or SurfaceNodeKind.Stripe
        or SurfaceNodeKind.Gradient or SurfaceNodeKind.Noise or SurfaceNodeKind.Radial or SurfaceNodeKind.Rings
        or SurfaceNodeKind.Dots or SurfaceNodeKind.Bricks or SurfaceNodeKind.Clouds;

    public static (float Min, float Max, float Default, bool Whole)? ValueRange(this SurfaceNodeKind kind) => kind switch
    {
        SurfaceNodeKind.Scalar => (0, 16, .5f, false),
        SurfaceNodeKind.Dots => (0, 1, .7f, false),
        SurfaceNodeKind.Bricks => (0, .5f, .06f, false),
        SurfaceNodeKind.Power => (.05f, 8, 2, false),
        SurfaceNodeKind.Threshold => (0, 1, .5f, false),
        SurfaceNodeKind.Saturation or SurfaceNodeKind.Contrast => (0, 3, 1.5f, false),
        SurfaceNodeKind.Posterize => (2, 32, 5, true),
        SurfaceNodeKind.Hue => (-180, 180, 45, true),
        _ => null
    };
}

public sealed class SurfaceNode
{
    public int Id { get; set; }
    public SurfaceNodeKind Kind { get; set; }
    public Vector2 Position { get; set; }
    public uint Rgb { get; set; } = 0xF4B975;
    public float Value { get; set; } = .5f;
    public float Frequency { get; set; } = 6;
    public float Weight { get; set; } = .5f;
    public int A { get; set; }
    public int B { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Mask { get; set; }
    public SurfaceNode Copy() => (SurfaceNode)MemberwiseClone();
}

/// <summary>Compiles all connected surface outputs into one bounded, ordered bake.</summary>
public sealed class SurfaceGraph
{
    public List<SurfaceNode> Nodes { get; set; } = [];
    public int Output { get; set; }
    // Zero leaves the channel's scalar parameter and imported texture data in effect.
    public int MetallicInput { get; set; }
    public int RoughnessInput { get; set; }
    public int EmissionInput { get; set; }
    public float Metallic { get; set; } = .18f;
    public float Roughness { get; set; } = .48f;
    public float Emission { get; set; }
    public Vector2? Tiling { get; set; }
    public Vector2? Offset { get; set; }
    public float? NormalStrength { get; set; }
    // A single tint node can represent an imported surface without replacing its original bitmap.
    public bool TintOutput { get; set; }

    public static SurfaceGraph FromSlot(MaterialAsset source, int index)
    {
        var slot = source.Slots.GetValueOrDefault(index);
        var tint = slot?.Tint ?? source.Tint;
        static uint Byte(float n) => (uint)MathF.Round(Math.Clamp(n, 0, 1) * 255);
        return new()
        {
            TintOutput = true, Output = 1,
            Nodes = [new() { Id = 1, Position = new(220, 150), Rgb = Byte(tint.X) << 16 | Byte(tint.Y) << 8 | Byte(tint.Z) }],
            Metallic = slot is { Metallic: >= 0 } ? slot.Metallic : Math.Max(0, source.Metallic),
            Roughness = slot is { Roughness: >= 0 } ? slot.Roughness : source.Roughness >= 0 ? source.Roughness : .65f,
            Emission = Math.Max(0, slot?.Emission ?? 0)
        };
    }

    public static SurfaceGraph Create() => new()
    {
        Nodes =
        [
            new() { Id = 1, Position = new(38, 56), Rgb = 0x22646C },
            new() { Id = 2, Position = new(38, 258), Rgb = 0xF4B975 },
            new() { Id = 3, Position = new(275, 143), A = 1, B = 2, Kind = SurfaceNodeKind.Checker }
        ],
        Output = 3
    };

    public SurfaceGraph Copy() => new()
    {
        Nodes = Nodes.Select(node => node.Copy()).ToList(), Output = Output,
        MetallicInput = MetallicInput, RoughnessInput = RoughnessInput, EmissionInput = EmissionInput,
        Tiling = Tiling, Offset = Offset, NormalStrength = NormalStrength,
        Roughness = Roughness, Metallic = Metallic, Emission = Emission, TintOutput = TintOutput
    };

    public void Remove(int id)
    {
        Nodes.RemoveAll(n => n.Id == id);
        foreach (var node in Nodes)
        {
            if (node.A == id) node.A = 0;
            if (node.B == id) node.B = 0;
            if (node.Mask == id) node.Mask = 0;
        }
        if (Output == id) Output = 0;
        if (MetallicInput == id) MetallicInput = 0;
        if (RoughnessInput == id) RoughnessInput = 0;
        if (EmissionInput == id) EmissionInput = 0;
    }

    readonly record struct Op(SurfaceNodeKind Kind, int A, int B, int Mask, Vector3 Color, float Frequency, float Weight, float Value,
        bool Spatial, bool HasScalar);
    sealed record Plan(Op[] Ops, int Color, int Metal, int Rough, int Glow);

    public void Validate() => Compile();

    // The renderer multiplies base color by one emission factor per slot.
    public bool CanDriveEmission(int id)
    {
        try { return !Compile(id).Ops[^1].Spatial; }
        catch (InvalidDataException) { return false; }
    }

    static InvalidDataException NodeError(int node, string message)
    {
        var error = new InvalidDataException(node>0 ? $"节点 #{node} · {message}" : message);
        error.Data["SurfaceNode"] = node;
        return error;
    }

    Plan Compile(int? singleNode = null)
    {
        if (Nodes == null || Nodes.Count > 64) throw new InvalidDataException("每张材质图最多支持 64 个节点。");
        var byId = new Dictionary<int, SurfaceNode>();
        foreach (var node in Nodes)
            if (node == null || node.Id <= 0 || !byId.TryAdd(node.Id, node) || !Enum.IsDefined(node.Kind))
                throw new InvalidDataException("材质节点编号重复或无效。");
        Dictionary<int, int> visited = [];
        List<Op> ops = [];
        int Visit(int id, int parent=0, string port="底色")
        {
            if (!byId.TryGetValue(id, out var n)) throw NodeError(parent,$"请连接{port}输入端口。");
            if (visited.TryGetValue(id, out int found))
                return found >= 0 ? found : throw NodeError(id,"存在循环连接。");
            if (!float.IsFinite(n.Frequency) || !float.IsFinite(n.Weight) || !float.IsFinite(n.Value))
                throw NodeError(id,"材质节点参数无效。");
            visited[id] = -1;
            int count = n.Kind.InputCount();
            int a = count >= 1 ? Visit(n.A, id, " A ") : 0;
            int b = count >= 2 ? Visit(n.B, id, " B ") : a;
            int mask = count == 3 && n.Mask != 0 ? Visit(n.Mask, id, "遮罩") : -1;
            bool spatial = n.Kind.IsPattern() || count > 0 && (ops[a].Spatial || ops[b].Spatial)
                || mask >= 0 && ops[mask].Spatial;
            bool hasScalar = n.Kind == SurfaceNodeKind.Scalar || count > 0 && (ops[a].HasScalar || ops[b].HasScalar);
            float value = n.Value;
            if (n.Kind.ValueRange() is { } range)
            {
                value = Math.Clamp(value, range.Min, range.Max);
                if (range.Whole) value = MathF.Round(value);
            }
            var color = n.Kind == SurfaceNodeKind.Scalar ? new Vector3(value)
                : new Vector3((n.Rgb >> 16) & 255, (n.Rgb >> 8) & 255, n.Rgb & 255) / 255f;
            float weight = n.Weight;
            if (mask >= 0 && !ops[mask].Spatial)
            {
                weight = Luminance(ops[mask].Color);
                mask = -1;
            }
            var op = new Op(n.Kind, a, b, mask, color, Math.Clamp(n.Frequency, 1, 128), Math.Clamp(weight, 0, 1), value, spatial, hasScalar);
            if (!spatial && count > 0)
                op = op with { Color = Evaluate(op, ops[a].Color, ops[b].Color, op.Weight, 0, 0) };
            ops.Add(op);
            return visited[id] = ops.Count - 1;
        }
        int Optional(int id,string port) => id == 0 ? -1 : Visit(id,0,port);
        int color = Visit(singleNode ?? Output);
        if (singleNode.HasValue) return new(ops.ToArray(), color, -1, -1, -1);
        int metal = Optional(MetallicInput,"金属度"), rough = Optional(RoughnessInput,"粗糙度"), glow = Optional(EmissionInput,"自发光");
        if (glow >= 0 && ops[glow].Spatial)
            throw NodeError(EmissionInput,"自发光强度只支持常量或常量运算，不能连接随 UV 变化的图案。");
        if (!float.IsFinite(Metallic) || !float.IsFinite(Roughness) || !float.IsFinite(Emission))
            throw new InvalidDataException("材质表面参数无效。");
        return new(ops.ToArray(), color, metal, rough, glow);
    }

    // Periodic value noise keeps the texture seamless at integer frequencies.
    static float Noise(float u, float v, int n)
    {
        float Hash(int x, int y)
        {
            uint h = unchecked((uint)((x % n) * 374761393 + (y % n) * 668265263));
            h = unchecked((h ^ (h >> 13)) * 1274126177);
            return (h ^ (h >> 16)) / (float)uint.MaxValue;
        }
        int x = (int)u, y = (int)v;
        float fx = u - x, fy = v - y;
        fx *= fx * (3 - 2 * fx); fy *= fy * (3 - 2 * fy);
        return (1 - fy) * ((1 - fx) * Hash(x, y) + fx * Hash(x + 1, y)) +
                    fy * ((1 - fx) * Hash(x, y + 1) + fx * Hash(x + 1, y + 1));
    }

    static float Clouds(float x, float y, int n) =>
        (8 * Noise(x, y, n) + 4 * Noise(2 * x, 2 * y, 2 * n)
        + 2 * Noise(4 * x, 4 * y, 4 * n) + Noise(8 * x, 8 * y, 8 * n)) / 15;

    static float CellRadius(float x, float y)
    {
        float dx = (x % 1) * 2 - 1, dy = (y % 1) * 2 - 1;
        return MathF.Sqrt(dx * dx + dy * dy);
    }

    static bool InsideBrick(float x, float y, float gap)
    {
        // Two rows per repeat keep the stagger seamless. The mortar has equal width on both axes.
        float row = y * 2;
        float dx = MathF.Abs(((x + ((int)row & 1) * .5f) % 1) * 2 - 1);
        float dy = MathF.Abs((row % 1) * 2 - 1);
        return dx < 1 - gap * .5f && dy < 1 - gap;
    }

    static Vector3 RotateHue(Vector3 c, float degrees)
    {
        float high = Math.Max(c.X, Math.Max(c.Y, c.Z)), low = Math.Min(c.X, Math.Min(c.Y, c.Z));
        float delta = high - low;
        if (delta == 0 || degrees == 0) return c;
        float hue = high == c.X ? (c.Y - c.Z) / delta : high == c.Y ? 2 + (c.Z - c.X) / delta : 4 + (c.X - c.Y) / delta;
        hue = (hue + degrees / 60 + 6) % 6;
        float middle = low + delta * (1 - MathF.Abs(hue % 2 - 1));
        return (int)hue switch
        {
            0 => new(high, middle, low), 1 => new(middle, high, low),
            2 => new(low, high, middle), 3 => new(low, middle, high),
            4 => new(middle, low, high), _ => new(high, low, middle)
        };
    }

    static Vector3 Unit(Vector3 c) => Vector3.Clamp(c, Vector3.Zero, Vector3.One);
    static float Divide(float a, float b) => b == 0 ? 0 : Math.Min(float.MaxValue, a / b);
    static float Overlay(float a, float b) => a < .5f ? 2 * a * b : 1 - 2 * (1 - a) * (1 - b);

    static Vector3 Evaluate(in Op op, Vector3 a, Vector3 b, float weight, float u, float v)
    {
        float f = op.Frequency;
        float value = op.Value;
        return op.Kind switch
        {
            SurfaceNodeKind.Checker => (((int)(u * f) + (int)(v * f)) & 1) == 0 ? a : b,
            SurfaceNodeKind.Stripe => (u * f) % 1 < .5f ? a : b,
            SurfaceNodeKind.Gradient => Vector3.Lerp(a, b, (u * f) % 1),
            SurfaceNodeKind.Noise => Vector3.Lerp(a, b, Noise(u * f, v * f, (int)f)),
            SurfaceNodeKind.Radial => Vector3.Lerp(a, b, Math.Min(1, CellRadius(u * f, v * f))),
            SurfaceNodeKind.Rings => Vector3.Lerp(a, b, .5f - .5f * MathF.Cos(CellRadius(u, v) * f * MathF.Tau)),
            SurfaceNodeKind.Dots => CellRadius(u * f, v * f) < value ? a : b,
            SurfaceNodeKind.Bricks => InsideBrick(u * f, v * f, value) ? a : b,
            SurfaceNodeKind.Clouds => Vector3.Lerp(a, b, Clouds(u * f, v * f, (int)f)),
            // Keep the old saturating color add. Clamp HDR arithmetic to the
            // destination range only at output, allowing e.g. (8 × 4) × 0.25.
            SurfaceNodeKind.Add => Vector3.Min(a + b, op.HasScalar ? new Vector3(float.MaxValue) : Vector3.One),
            SurfaceNodeKind.Multiply => Vector3.Min(a * b, new Vector3(float.MaxValue)),
            SurfaceNodeKind.Mix => Vector3.Lerp(a, b, weight),
            SurfaceNodeKind.Subtract => Vector3.Max(Vector3.Zero, a - b),
            SurfaceNodeKind.Divide => new(Divide(a.X, b.X), Divide(a.Y, b.Y), Divide(a.Z, b.Z)),
            SurfaceNodeKind.Minimum => Vector3.Min(a, b),
            SurfaceNodeKind.Maximum => Vector3.Max(a, b),
            SurfaceNodeKind.Difference => Vector3.Abs(a - b),
            SurfaceNodeKind.Power => Vector3.Min(new Vector3(float.MaxValue),
                new(MathF.Pow(a.X, value), MathF.Pow(a.Y, value), MathF.Pow(a.Z, value))),
            SurfaceNodeKind.Threshold => Luminance(a) >= value ? Vector3.One : Vector3.Zero,
            SurfaceNodeKind.Invert => Vector3.One - Unit(a),
            SurfaceNodeKind.Grayscale => new(Luminance(a)),
            SurfaceNodeKind.Saturation => Unit(Vector3.Lerp(new Vector3(Luminance(Unit(a))), Unit(a), value)),
            SurfaceNodeKind.Contrast => Unit((Unit(a) - new Vector3(.5f)) * value + new Vector3(.5f)),
            SurfaceNodeKind.Posterize => Vector3.Round(Unit(a) * (value - 1)) / (value - 1),
            SurfaceNodeKind.Hue => RotateHue(Unit(a), value),
            SurfaceNodeKind.Screen => Vector3.One - (Vector3.One - Unit(a)) * (Vector3.One - Unit(b)),
            SurfaceNodeKind.Overlay => OverlayColor(Unit(a), Unit(b)),
            SurfaceNodeKind.Red => new(a.X),
            SurfaceNodeKind.Green => new(a.Y),
            SurfaceNodeKind.Blue => new(a.Z),
            _ => throw new InvalidDataException("无效的材质运算。")
        };

        static Vector3 OverlayColor(Vector3 x, Vector3 y) => new(Overlay(x.X, y.X), Overlay(x.Y, y.Y), Overlay(x.Z, y.Z));
    }

    static float Luminance(Vector3 c) => c.X == c.Y && c.X == c.Z
        ? c.X : Vector3.Dot(c, new Vector3(.2126f, .7152f, .0722f));
    static byte Byte(float value) => (byte)(Math.Clamp(value, 0, 1) * 255 + .5f);

    const int BakeSize = 256;
    public TextureMap Bake(int size = BakeSize)
    {
        if (size is < 1 or > 512) throw new ArgumentOutOfRangeException(nameof(size));
        var plan = Compile();
        var bgra = new byte[size * size * 4];
        Rasterize(plan, size, bgra, null, null);
        return new("节点图 · 底色", size, size, bgra);
    }

    static void Rasterize(Plan plan, int size, byte[]? bgra, byte[]? metal, byte[]? rough)
    {
        var values = new Vector3[plan.Ops.Length];
        for (int y = 0, pixel = 0; y < size; y++)
        for (int x = 0; x < size; x++, pixel++)
        {
            float u = (x + .5f) / size, v = (y + .5f) / size;
            for (int i = 0; i < plan.Ops.Length; i++)
            {
                ref readonly var op = ref plan.Ops[i];
                if (!op.Spatial) { values[i] = op.Color; continue; }
                float weight = op.Mask >= 0 ? Math.Clamp(Luminance(values[op.Mask]), 0, 1) : op.Weight;
                values[i] = Evaluate(op, values[op.A], values[op.B], weight, u, v);
            }
            if (bgra != null)
            {
                var c = values[plan.Color];
                int dst = pixel * 4;
                bgra[dst] = Byte(c.Z); bgra[dst + 1] = Byte(c.Y); bgra[dst + 2] = Byte(c.X); bgra[dst + 3] = 255;
            }
            if (metal != null) metal[pixel] = Byte(Luminance(values[plan.Metal]));
            if (rough != null) rough[pixel] = Byte(Luminance(values[plan.Rough]));
        }
    }

    // Packed ORM is sampled in linear space. Preserve AO, alpha and every unconnected
    // channel at the imported resolution. A connected constant needs a neutral map byte.
    internal static TextureMap? ReplaceOrmChannels(TextureMap? original, bool metal, bool rough,
        byte[]? metalMask = null, byte[]? roughMask = null)
    {
        if (!metal && !rough) return original;
        int size = metalMask != null || roughMask != null ? BakeSize : 0;
        if (original == null && size == 0) return null;
        if (original?.Valid == false) throw new InvalidDataException("原始 ORM 贴图无效。");
        int w = original?.Width ?? 0, h = original?.Height ?? 0;
        int width = Math.Max(w, size), height = Math.Max(h, size);
        var source = original?.Bgra;
        if (size == 0)
        {
            var copy = (byte[])source!.Clone();
            for (int i = 0; i < copy.Length; i += 4)
            {
                if (metal) copy[i] = 255;
                if (rough) copy[i + 1] = 255;
            }
            return new("节点图 · ORM", width, height, copy);
        }
        var bytes = new byte[width * height * 4];
        for (int y = 0, dst = 0; y < height; y++)
        {
            int line = (2 * y + 1) * h / (2 * height) * w;
            int maskLine = (2 * y + 1) * size / (2 * height) * size;
            for (int x = 0; x < width; x++, dst += 4)
            {
                int src = (line + (2 * x + 1) * w / (2 * width)) * 4;
                int mask = maskLine + (2 * x + 1) * size / (2 * width);
                bytes[dst] = metal ? metalMask?[mask] ?? 255 : source?[src] ?? 255;
                bytes[dst + 1] = rough ? roughMask?[mask] ?? 255 : source?[src + 1] ?? 255;
                bytes[dst + 2] = source?[src + 2] ?? 255;
                bytes[dst + 3] = source?[src + 3] ?? 255;
            }
        }
        return new("节点图 · ORM", width, height, bytes);
    }

    public MaterialSlot BuildSlot(MaterialSlot? prior)
    {
        var plan = Compile();
        var slot = prior?.Clone() ?? new();
        byte[]? Mask(int index) => index >= 0 && plan.Ops[index].Spatial ? new byte[BakeSize * BakeSize] : null;
        float Factor(int index, float fallback, float max = 1) => index < 0 ? Math.Clamp(fallback, 0, max)
            : plan.Ops[index].Spatial ? 1 : Math.Clamp(Luminance(plan.Ops[index].Color), 0, max);

        byte[]? bgra = null;
        if (TintOutput && Nodes.First(n => n.Id == Output).Kind == SurfaceNodeKind.Color)
            slot.Tint = new(plan.Ops[plan.Color].Color, slot.Tint?.W ?? 1);
        else
        {
            bgra = new byte[BakeSize * BakeSize * 4];
            slot.Tint = Vector4.One;
        }
        var metal = Mask(plan.Metal);
        var rough = Mask(plan.Rough);
        if (bgra != null || metal != null || rough != null) Rasterize(plan, BakeSize, bgra, metal, rough);
        if (bgra != null) slot.Albedo = new("节点图 · 底色", BakeSize, BakeSize, bgra);

        var original = slot.GraphOrmSource is { } previous ? previous.Original : slot.Orm;
        slot.Orm = ReplaceOrmChannels(original, plan.Metal >= 0, plan.Rough >= 0, metal, rough);
        slot.GraphOrmSource = ReferenceEquals(original, slot.Orm) ? null : new(original);
        slot.Roughness = Factor(plan.Rough, Roughness);
        slot.Metallic = Factor(plan.Metal, Metallic);
        slot.Emission = Factor(plan.Glow, Emission, 16);
        slot.Tiling = Tiling ?? slot.Tiling;
        slot.Offset = Offset ?? slot.Offset;
        slot.NormalStrength = NormalStrength ?? slot.NormalStrength;
        return slot;
    }
}

// The authored graph remains editable. Play and export only need the baked MaterialSlot.
public sealed class MaterialGraphComponent : GameComponent
{
    public Dictionary<int, SurfaceGraph> Graphs { get; set; } = [];
    public Dictionary<int, TextureMap> OriginalAlbedo { get; set; } = [];
    public override Component Clone() => new MaterialGraphComponent
    {
        Enabled = Enabled, Graphs = Graphs.ToDictionary(p => p.Key, p => p.Value.Copy()), OriginalAlbedo = new(OriginalAlbedo)
    };
}
