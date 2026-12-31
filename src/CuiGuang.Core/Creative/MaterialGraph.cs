using System.Numerics;

namespace CuiGuang.Core;

public enum SurfaceNodeKind { Color, Checker, Stripe, Gradient, Noise, Add, Multiply, Mix }

public sealed class SurfaceNode
{
    public int Id { get; set; }
    public SurfaceNodeKind Kind { get; set; }
    public Vector2 Position { get; set; }
    public uint Rgb { get; set; } = 0xF4B975;
    public float Frequency { get; set; } = 6;
    public float Weight { get; set; } = .5f;
    public int A { get; set; }
    public int B { get; set; }
    public SurfaceNode Copy() => (SurfaceNode)MemberwiseClone();
}

/// <summary>Compiles the reachable portion of a UV color graph into a bounded, ordered bake.</summary>
public sealed class SurfaceGraph
{
    public List<SurfaceNode> Nodes { get; set; } = [];
    public int Output { get; set; }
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
        }
        if (Output == id) Output = 0;
    }

    readonly record struct Op(SurfaceNodeKind Kind, int A, int B, Vector3 Color, float Frequency, float Weight);

    public void Validate() => Compile();

    Op[] Compile()
    {
        if (Nodes == null || Nodes.Count > 64) throw new InvalidDataException("每张材质图最多支持 64 个节点。");
        var byId = new Dictionary<int, SurfaceNode>();
        foreach (var node in Nodes)
            if (node == null || node.Id <= 0 || !byId.TryAdd(node.Id, node) || !Enum.IsDefined(node.Kind))
                throw new InvalidDataException("材质节点编号重复或无效。");
        Dictionary<int, int> visited = [];
        List<Op> ops = [];
        int Visit(int id)
        {
            if (!byId.TryGetValue(id, out var n)) throw new InvalidDataException("请连接输出和所有参与计算的输入端口。");
            if (visited.TryGetValue(id, out int found))
                return found >= 0 ? found : throw new InvalidDataException($"节点 {id} 存在循环连接。");
            if (!Enum.IsDefined(n.Kind) || !float.IsFinite(n.Frequency) || !float.IsFinite(n.Weight))
                throw new InvalidDataException("材质节点参数无效。");
            visited[id] = -1;
            int a = 0, b = 0;
            if (n.Kind != SurfaceNodeKind.Color) { a = Visit(n.A); b = Visit(n.B); }
            var color = new Vector3((n.Rgb >> 16) & 255, (n.Rgb >> 8) & 255, n.Rgb & 255) / 255f;
            ops.Add(new Op(n.Kind, a, b, color, Math.Clamp(n.Frequency, 1, 128), Math.Clamp(n.Weight, 0, 1)));
            return visited[id] = ops.Count - 1;
        }
        Visit(Output);
        return ops.ToArray();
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

    public TextureMap Bake(int size = 256)
    {
        if (size is < 1 or > 512) throw new ArgumentOutOfRangeException(nameof(size));
        var ops = Compile();
        var values = new Vector3[ops.Length];
        var bgra = new byte[size * size * 4];
        for (int y = 0, dst = 0; y < size; y++)
        for (int x = 0; x < size; x++, dst += 4)
        {
            float u = (x + .5f) / size, v = (y + .5f) / size;
            for (int i = 0; i < ops.Length; i++)
            {
                ref readonly var op = ref ops[i];
                var a = values[op.A]; var b = values[op.B];
                float f = op.Frequency;
                values[i] = op.Kind switch
                {
                    SurfaceNodeKind.Color => op.Color,
                    SurfaceNodeKind.Checker => (((int)(u * f) + (int)(v * f)) & 1) == 0 ? a : b,
                    SurfaceNodeKind.Stripe => (u * f) % 1 < .5f ? a : b,
                    SurfaceNodeKind.Gradient => Vector3.Lerp(a, b, (u * f) % 1),
                    SurfaceNodeKind.Noise => Vector3.Lerp(a, b, Noise(u * f, v * f, (int)f)),
                    SurfaceNodeKind.Add => Vector3.Min(a + b, Vector3.One),
                    SurfaceNodeKind.Multiply => a * b,
                    _ => Vector3.Lerp(a, b, op.Weight)
                };
            }
            Vector3 c = values[^1] * 255 + new Vector3(.5f);
            bgra[dst] = (byte)c.Z; bgra[dst + 1] = (byte)c.Y; bgra[dst + 2] = (byte)c.X; bgra[dst + 3] = 255;
        }
        return new("节点图 · 底色", size, size, bgra);
    }

    public MaterialSlot BuildSlot(MaterialSlot? prior)
    {
        var slot = prior?.Clone() ?? new();
        if (TintOutput && Nodes.FirstOrDefault(n => n.Id == Output) is { Kind: SurfaceNodeKind.Color } node)
        {
            Validate();
            slot.Tint = new((node.Rgb >> 16 & 255) / 255f, (node.Rgb >> 8 & 255) / 255f,
                (node.Rgb & 255) / 255f, slot.Tint?.W ?? 1);
        }
        else
        {
            slot.Albedo = Bake();
            slot.Tint = Vector4.One;
        }
        slot.Roughness = Math.Clamp(Roughness, 0, 1);
        slot.Metallic = Math.Clamp(Metallic, 0, 1);
        slot.Emission = Math.Clamp(Emission, 0, 16);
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
