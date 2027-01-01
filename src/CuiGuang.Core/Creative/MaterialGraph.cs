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
    Screen, Overlay, Red, Green, Blue, Texture,
    UV, WorldPosition, WorldNormal, ViewDirection, Time, DepthFade, Fresnel,
    TextureUV, Panner, Rotator, Sine, Cosine, Abs, Floor, Fract, Saturate, Normalize,
    Length, Distance, Dot, Cross, Step, SmoothStep, SignedSubtract, Reroute, Custom, Function,
    ParticleAge, ParticleColor, ParticleSpeed, ParticleRandom, ParticlePosition, ParticleDirection,
    ParticleSize, ParticleData, CameraDistance, SceneDepth, KeyTrack
}

public static class SurfaceNodeKinds
{
    public static int InputCount(this SurfaceNodeKind kind) => kind switch
    {
        >= SurfaceNodeKind.ParticleAge and <= SurfaceNodeKind.SceneDepth => 0,
        SurfaceNodeKind.Color or SurfaceNodeKind.Scalar or SurfaceNodeKind.Texture or SurfaceNodeKind.UV
            or SurfaceNodeKind.WorldPosition or SurfaceNodeKind.WorldNormal or SurfaceNodeKind.ViewDirection
            or SurfaceNodeKind.Time or SurfaceNodeKind.DepthFade or SurfaceNodeKind.Fresnel => 0,
        SurfaceNodeKind.TextureUV or SurfaceNodeKind.Panner or SurfaceNodeKind.Rotator or SurfaceNodeKind.Sine
            or SurfaceNodeKind.Cosine or SurfaceNodeKind.Abs or SurfaceNodeKind.Floor or SurfaceNodeKind.Fract
            or SurfaceNodeKind.Saturate or SurfaceNodeKind.Normalize or SurfaceNodeKind.Length
            or SurfaceNodeKind.SmoothStep or SurfaceNodeKind.Reroute => 1,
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
        SurfaceNodeKind.Time => (-10, 10, 1, false),
        SurfaceNodeKind.Fresnel => (.1f, 16, 4, false),
        SurfaceNodeKind.Rotator => (-4, 4, .1f, false),
        SurfaceNodeKind.SmoothStep => (.01f, 1, .5f, false),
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
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Parameter { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SurfaceControl? Control { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Pinned { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Collapsed { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public uint? HeaderColor { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Expression { get; set; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public SurfaceTrack? Track {get;set;}
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FunctionName { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TextureMap? Texture { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool SampleAlpha { get; set; }
    public Vector2 UVScale { get; set; } = Vector2.One;
    public Vector2 UVOffset { get; set; }
    public int A { get; set; }
    public int B { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Mask { get; set; }
    public SurfaceNode Copy() => (SurfaceNode)MemberwiseClone();
}

public sealed record SurfaceComment(string Text, int[] Members, uint? Color = null);

/// <summary>Compiles all connected surface outputs into one bounded, ordered bake.</summary>
public sealed partial class SurfaceGraph
{
    public List<SurfaceNode> Nodes { get; set; } = [];
    public List<SurfaceComment> Comments { get; set; } = [];
    public List<SurfaceFunction> Functions { get; set; } = [];
    public List<SurfaceVariant> Variants { get; set; } = [];
    public List<SurfaceLayer> Layers { get; set; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SurfaceSettings? Surface { get; set; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public MaterialFinish? Finish {get;set;}
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? DoubleSided { get; set; }
    public int VertexInput { get; set; }
    public bool LiveShader { get; set; }
    public int Output { get; set; }
    // Zero leaves the channel's scalar parameter and imported texture data in effect.
    public int MetallicInput { get; set; }
    public int RoughnessInput { get; set; }
    public int EmissionInput { get; set; }
    public int EmissionMapInput { get; set; }
    public int NormalInput { get; set; }
    public int OcclusionInput { get; set; }
    public int AlphaInput { get; set; }
    public int BakeSize { get; set; } = 256;
    public MaterialAlphaMode? AlphaMode { get; set; }
    public float? AlphaCutoff { get; set; }
    public SurfaceAnimation? Animation { get; set; }
    public float Metallic { get; set; } = .18f;
    public float Roughness { get; set; } = .48f;
    public float Emission { get; set; }
    public Vector2? Tiling { get; set; }
    public Vector2? Offset { get; set; }
    public float? NormalStrength { get; set; }
    // A single tint node can represent an imported surface without replacing its original bitmap.
    public bool TintOutput { get; set; }

    // Wire routing is visual only. Inserting a reroute must not replace an imported texture.
    [JsonIgnore] public SurfaceNode? TintSource
    {
        get
        {
            if (!TintOutput) return null;
            int id = Output;
            for (int count = 0; count < Nodes.Count; count++)
            {
                var node = Nodes.FirstOrDefault(n => n.Id == id);
                if (node?.Kind != SurfaceNodeKind.Reroute) return node?.Kind == SurfaceNodeKind.Color ? node : null;
                id = node.A;
            }
            return null;
        }
    }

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
            Emission = Math.Max(0, slot?.Emission ?? 0), Animation = slot?.Animation,
            Surface = slot?.Surface, Finish=slot?.Finish, DoubleSided = slot?.DoubleSided,
            AlphaMode = slot?.AlphaMode, AlphaCutoff = slot?.AlphaCutoff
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
        Comments = Comments.Select(c => c with { Members = [.. c.Members] }).ToList(),
        Functions = [.. Functions], VertexInput = VertexInput, LiveShader = LiveShader,
        Variants = Variants.Select(v => v with { Values = [.. v.Values] }).ToList(),
        Layers = [.. Layers], Surface = Surface, Finish=Finish, DoubleSided = DoubleSided,
        MetallicInput = MetallicInput, RoughnessInput = RoughnessInput, EmissionInput = EmissionInput,
        NormalInput = NormalInput, AlphaInput = AlphaInput, OcclusionInput = OcclusionInput,
        EmissionMapInput = EmissionMapInput, BakeSize = BakeSize, Animation = Animation,
        AlphaMode = AlphaMode, AlphaCutoff = AlphaCutoff,
        Tiling = Tiling, Offset = Offset, NormalStrength = NormalStrength,
        Roughness = Roughness, Metallic = Metallic, Emission = Emission, TintOutput = TintOutput
    };

    public void Remove(int id)
    {
        Layers.RemoveAll(layer => layer.Contains(id));
        Nodes.RemoveAll(n => n.Id == id);
        Unframe([id]);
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
        if (EmissionMapInput == id) EmissionMapInput = 0;
        if (NormalInput == id) NormalInput = 0;
        if (OcclusionInput == id) OcclusionInput = 0;
        if (AlphaInput == id) AlphaInput = 0;
        if (VertexInput == id) VertexInput = 0;
    }

    public void Unframe(IEnumerable<int> ids)
    {
        var removed = ids.ToHashSet();
        Comments = Comments.Select(c => c with { Members = c.Members.Where(id => !removed.Contains(id)).ToArray() })
            .Where(c => c.Members.Length > 0).ToList();
    }

    // A new tint must not change a color already shared by roughness, masks or other outputs.
    public void RestoreAlbedo(uint tint, Vector2 position)
    {
        var color = Nodes.FirstOrDefault(n => n.Kind == SurfaceNodeKind.Color && n.Rgb == tint && n.Parameter == null);
        if (color == null)
        {
            if (Nodes.Count >= 64) throw new InvalidDataException("恢复底色需要一个空节点，请先移除未使用的节点。");
            color = new() { Id = Enumerable.Range(1, 65).First(id => Nodes.All(n => n.Id != id)), Position = position, Rgb = tint };
            Nodes.Add(color);
        }
        TintOutput = true;
        Output = color.Id;
    }

    sealed record Sampler(byte[] Data, int Width, int Height, Vector2 Scale, Vector2 Offset, bool Alpha)
    {
        Vector3 Read(int x, int y)
        {
            int i = (y * Width + x) * 4;
            return Alpha ? new Vector3(Data[i + 3]) : new(Data[i + 2], Data[i + 1], Data[i]);
        }

        public Vector3 Sample(float u, float v)
        {
            if (!float.IsFinite(u) || !float.IsFinite(v)) return Vector3.Zero;
            static float Wrap(float t) => float.IsFinite(t) ? t - MathF.Floor(t) : 0;
            float x = Wrap(u * Scale.X + Offset.X) * Width - .5f;
            float y = Wrap(v * Scale.Y + Offset.Y) * Height - .5f;
            int x0 = (int)MathF.Floor(x), y0 = (int)MathF.Floor(y);
            x -= x0; y -= y0;
            x0 = (x0 + Width) % Width; y0 = (y0 + Height) % Height;
            int x1 = (x0 + 1) % Width, y1 = (y0 + 1) % Height;
            return Vector3.Lerp(Vector3.Lerp(Read(x0, y0), Read(x1, y0), x),
                Vector3.Lerp(Read(x0, y1), Read(x1, y1), x), y) / 255;
        }
    }

    readonly record struct Op(SurfaceNodeKind Kind, int A, int B, int Mask, Vector3 Color, float Frequency, float Weight, float Value,
        bool Spatial, bool HasScalar, Sampler? Texture, SurfaceNode Node, SurfaceFormula? Formula, bool Dynamic);
    sealed record Plan(Op[] Ops, int Color, int Metal, int Rough, int Glow, int Emissive, int Normal, int AO, int Alpha,
        int Vertex = -1);

    public void Validate() => Compile();

    // The strength port is uniform. Use the independent RGB port for spatial emission.
    public bool CanDriveEmission(int id)
    {
        try { var op = Compile(id).Ops[^1]; return !op.Spatial || op.Dynamic; }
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
        if (BakeSize is not (64 or 128 or 256 or 512 or 1024 or 2048))
            throw new InvalidDataException("烘焙尺寸应为 64、128、256、512、1024 或 2048。");
        if (AlphaMode is { } mode && !Enum.IsDefined(mode) ||
            AlphaCutoff is { } cutoff && (!float.IsFinite(cutoff) || cutoff is < 0 or > 1))
            throw new InvalidDataException("透明模式或裁剪阈值无效。");
        Animation?.Validate();
        if (Nodes == null || Nodes.Count > 64) throw new InvalidDataException("每张材质图最多支持 64 个节点。");
        Finish?.Validate();
        ValidateAuthoring();
        var byId = new Dictionary<int, SurfaceNode>();
        var parameters = new HashSet<string>(StringComparer.Ordinal);
        if (Functions == null || Functions.Count > 64 || Functions.Any(f => f == null || string.IsNullOrWhiteSpace(f.Name)
            || f.Name.Length > 64 || string.IsNullOrWhiteSpace(f.Expression) || f.Expression.Length > 512)
            || Functions.DistinctBy(f => f.Name).Count() != Functions.Count)
            throw new InvalidDataException("材质函数名必须唯一且非空，最多 64 个函数。");
        foreach (var node in Nodes)
        {
            if (node == null || node.Id <= 0 || !byId.TryAdd(node.Id, node) || !Enum.IsDefined(node.Kind))
                throw new InvalidDataException("材质节点编号重复或无效。");
            if (node.HeaderColor > 0xFFFFFF || node.Expression?.Length > 512 || node.FunctionName?.Length > 64 ||
                !float.IsFinite(node.Position.LengthSquared())) throw NodeError(node.Id, "标题颜色、位置或公式无效。");
            if (node.Control is { Valid: false }) throw NodeError(node.Id, "参数范围、步长或分类无效。");
            if (node.Parameter is { } name && (node.Kind is not (SurfaceNodeKind.Color or SurfaceNodeKind.Scalar)
                || string.IsNullOrWhiteSpace(name) || name.Length > 64 || !parameters.Add(name)))
                throw NodeError(node.Id, "实例参数名需在槽内唯一，限 64 字。");
            if (node.Texture?.Valid == false || !float.IsFinite(node.UVScale.LengthSquared()) ||
                !float.IsFinite(node.UVOffset.LengthSquared()))
                throw NodeError(node.Id, "贴图或 UV 参数无效。");
        }
        var framed = new HashSet<int>();
        if (Comments == null || Comments.Count > 64 || Comments.Any(c => c == null ||
            string.IsNullOrWhiteSpace(c.Text) || c.Text.Length > 120 || c.Color > 0xFFFFFF || c.Members == null || c.Members.Length == 0 ||
            c.Members.Any(id => !byId.ContainsKey(id) || !framed.Add(id))))
            throw new InvalidDataException("材质注释框包含空标题、重复或丢失的节点。");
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
            bool formula = n.Kind is SurfaceNodeKind.Custom or SurfaceNodeKind.Function;
            int a = count >= 1 && (!formula || n.A != 0) ? Visit(n.A, id, " A ") : -1;
            int b = count >= 2 ? (formula && n.B == 0 ? -1 : Visit(n.B, id, " B ")) : a;
            int mask = count == 3 && n.Mask != 0 ? Visit(n.Mask, id, "遮罩") : -1;
            SurfaceFormula? expression = null;
            if (formula)
            {
                string? text = n.Expression ?? "a";
                if (n.Kind == SurfaceNodeKind.Function && n.FunctionName != null)
                    text = Functions.FirstOrDefault(f => f.Name == n.FunctionName)?.Expression
                        ?? throw NodeError(id, "找不到函数「" + n.FunctionName + "」。");
                try { expression = new(text); }
                catch (InvalidDataException e) { throw NodeError(id, e.Message); }
            }
            if(n.Kind==SurfaceNodeKind.KeyTrack)n.Track?.Validate();
            bool dynamic = n.Kind is >= SurfaceNodeKind.ParticleAge and <= SurfaceNodeKind.KeyTrack
                or SurfaceNodeKind.WorldPosition or SurfaceNodeKind.WorldNormal or SurfaceNodeKind.ViewDirection
                or SurfaceNodeKind.Time or SurfaceNodeKind.DepthFade or SurfaceNodeKind.Fresnel or SurfaceNodeKind.Panner
                or SurfaceNodeKind.Rotator || expression?.Dynamic == true ||
                a >= 0 && ops[a].Dynamic || b >= 0 && ops[b].Dynamic || mask >= 0 && ops[mask].Dynamic;
            bool spatial = dynamic || expression?.UsesUV == true || n.Kind is SurfaceNodeKind.Texture or SurfaceNodeKind.TextureUV or SurfaceNodeKind.UV
                || n.Kind.IsPattern() || a >= 0 && ops[a].Spatial || b >= 0 && ops[b].Spatial
                || mask >= 0 && ops[mask].Spatial;
            bool hasScalar = n.Kind == SurfaceNodeKind.Scalar || a >= 0 && ops[a].HasScalar || b >= 0 && ops[b].HasScalar;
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
            var sampler = n.Kind is SurfaceNodeKind.Texture or SurfaceNodeKind.TextureUV && n.Texture is { } map
                ? new Sampler(map.Bgra, map.Width, map.Height, n.UVScale, n.UVOffset, n.SampleAlpha) : null;
            var op = new Op(n.Kind, a, b, mask, color, Math.Clamp(n.Frequency, 1, 128), Math.Clamp(weight, 0, 1),
                value, spatial, hasScalar, sampler, n, expression, dynamic);
            if (!spatial && expression != null)
                op = op with { Color = expression.Evaluate(a >= 0 ? ops[a].Color : default, b >= 0 ? ops[b].Color : default, default) };
            else if (!spatial && count > 0)
                op = op with { Color = Evaluate(op, ops[a].Color, ops[b].Color, op.Weight, 0, 0) };
            ops.Add(op);
            return visited[id] = ops.Count - 1;
        }
        int Optional(int id,string port) => id == 0 ? -1 : Visit(id,0,port);
        int color = Visit(singleNode ?? Output);
        if (singleNode.HasValue) return new(ops.ToArray(), color, -1, -1, -1, -1, -1, -1, -1);
        int metal = Optional(MetallicInput,"金属度"), rough = Optional(RoughnessInput,"粗糙度"), glow = Optional(EmissionInput,"自发光");
        if (glow >= 0 && ops[glow].Spatial && !ops[glow].Dynamic)
            throw NodeError(EmissionInput,"发光强度需要常量或实时运算。请将静态图案连接到发光颜色。");
        if (!float.IsFinite(Metallic) || !float.IsFinite(Roughness) || !float.IsFinite(Emission))
            throw new InvalidDataException("材质表面参数无效。");
        int emissive = Optional(EmissionMapInput, "发光颜色"), normal = Optional(NormalInput, "法线"),
            ao = Optional(OcclusionInput, "环境遮蔽"), alpha = Optional(AlphaInput, "不透明度");
        int vertex = Optional(VertexInput, "顶点偏移");
        return new(ops.ToArray(), color, metal, rough, glow, emissive, normal, ao, alpha, vertex);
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
                new(MathF.Pow(Math.Max(a.X, 0), value), MathF.Pow(Math.Max(a.Y, 0), value), MathF.Pow(Math.Max(a.Z, 0), value))),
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
            SurfaceNodeKind.Sine => SurfaceFormula.Sin(a),
            SurfaceNodeKind.Cosine => SurfaceFormula.Cos(a),
            SurfaceNodeKind.Abs => Vector3.Abs(a),
            SurfaceNodeKind.Floor => SurfaceFormula.Floor(a),
            SurfaceNodeKind.Fract => a - SurfaceFormula.Floor(a),
            SurfaceNodeKind.Saturate => Unit(a),
            SurfaceNodeKind.Normalize => SurfaceFormula.Normalize(a),
            SurfaceNodeKind.Length => new(a.Length()),
            SurfaceNodeKind.Distance => new(Vector3.Distance(a, b)),
            SurfaceNodeKind.Dot => new(Vector3.Dot(a, b)),
            SurfaceNodeKind.Cross => Vector3.Cross(a, b),
            SurfaceNodeKind.Step => SurfaceFormula.Step(a, b),
            SurfaceNodeKind.SmoothStep => SurfaceFormula.Smooth(Vector3.Zero, new(value), a),
            SurfaceNodeKind.SignedSubtract => a - b,
            SurfaceNodeKind.Reroute => a,
            _ => throw new InvalidDataException("无效的材质运算。")
        };

        static Vector3 OverlayColor(Vector3 x, Vector3 y) => new(Overlay(x.X, y.X), Overlay(x.Y, y.Y), Overlay(x.Z, y.Z));
    }

    static float Luminance(Vector3 c) => c.X == c.Y && c.X == c.Z
        ? c.X : Vector3.Dot(c, new Vector3(.2126f, .7152f, .0722f));
    static byte Byte(float value) => (byte)(Math.Clamp(value, 0, 1) * 255 + .5f);

    public TextureMap Bake() => Bake(BakeSize);
    public TextureMap Bake(int size)
    {
        if (size is < 1 or > 2048) throw new ArgumentOutOfRangeException(nameof(size));
        var plan = Compile();
        var bgra = new byte[size * size * 4];
        Rasterize(plan, size, bgra, null, null);
        return new("节点图 · 底色", size, size, bgra);
    }

    static void Rasterize(Plan plan, int size, byte[]? bgra, byte[]? metal, byte[]? rough,
        byte[]? ao = null, byte[]? normal = null, byte[]? emissive = null, byte[]? alpha = null)
    {
        static void Write(byte[] pixels, int index, Vector3 color, byte opacity = 255)
        {
            int dst = index * 4;
            pixels[dst] = Byte(color.Z); pixels[dst + 1] = Byte(color.Y);
            pixels[dst + 2] = Byte(color.X); pixels[dst + 3] = opacity;
        }
        void Rows(int start, int end)
        {
            var values = new Vector3[plan.Ops.Length];
            for (int y = start, pixel = start * size; y < end; y++)
            for (int x = 0; x < size; x++, pixel++)
            {
                float u = (x + .5f) / size, v = (y + .5f) / size;
                var context = new SurfaceContext(new(u, v), new(u, 0, v), Vector3.UnitZ, Vector3.UnitZ);
                EvaluatePlan(plan, values, context);
                byte opacity = plan.Alpha >= 0 ? Byte(Luminance(values[plan.Alpha])) : (byte)255;
                if (bgra != null) Write(bgra, pixel, values[plan.Color], opacity);
                if (alpha != null) alpha[pixel] = opacity;
                if (normal != null) Write(normal, pixel, values[plan.Normal]);
                if (emissive != null) Write(emissive, pixel, values[plan.Emissive]);
                if (ao != null) ao[pixel] = Byte(Luminance(values[plan.AO]));
                if (metal != null) metal[pixel] = Byte(Luminance(values[plan.Metal]));
                if (rough != null) rough[pixel] = Byte(Luminance(values[plan.Rough]));
            }
        }
        if (size < 256) Rows(0, size);
        else Parallel.For(0, (size + 15) / 16, block => Rows(block * 16, Math.Min((block + 1) * 16, size)));
    }

    // Packed ORM is sampled in linear space. Preserve AO, alpha and every unconnected
    // channel at the imported resolution. A connected constant needs a neutral map byte.
    internal static TextureMap? ReplaceOrmChannels(TextureMap? original, bool metal, bool rough,
        byte[]? metalMask = null, byte[]? roughMask = null, byte[]? occlusion = null, int size = 256)
    {
        if (!metal && !rough && occlusion == null) return original;
        if (metalMask == null && roughMask == null && occlusion == null) size = 0;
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
                bytes[dst + 2] = occlusion?[mask] ?? source?[src + 2] ?? 255;
                bytes[dst + 3] = source?[src + 3] ?? 255;
            }
        }
        return new("节点图 · ORM", width, height, bytes);
    }

    static TextureMap WithAlpha(TextureMap? original, byte[] alpha, int size)
    {
        int w = original?.Width ?? size, h = original?.Height ?? size;
        int width = Math.Max(w, size), height = Math.Max(h, size);
        var source = original?.Bgra;
        var bytes = new byte[width * height * 4];
        for (int y = 0, dst = 0; y < height; y++)
        for (int x = 0; x < width; x++, dst += 4)
        {
            int src = ((2 * y + 1) * h / (2 * height) * w + (2 * x + 1) * w / (2 * width)) * 4;
            int mask = (2 * y + 1) * size / (2 * height) * size + (2 * x + 1) * size / (2 * width);
            bytes[dst] = source?[src] ?? 255;
            bytes[dst + 1] = source?[src + 1] ?? 255;
            bytes[dst + 2] = source?[src + 2] ?? 255;
            bytes[dst + 3] = alpha[mask];
        }
        return new("节点图 · 透明度", width, height, bytes);
    }

    public MaterialSlot BuildSlot(MaterialSlot? prior) => BuildSlot(prior, BakeSize);
    public MaterialSlot BuildSlot(MaterialSlot? prior, int size)
    {
        if (size is < 1 or > 2048) throw new ArgumentOutOfRangeException(nameof(size));
        var plan = Compile();
        var slot = prior?.Clone() ?? new();
        slot.Shader = RequiresShader(plan) ? Emit(plan) : null;
        byte[]? Mask(int index) => index >= 0 && plan.Ops[index].Spatial ? new byte[size * size] : null;
        float Factor(int index, float fallback, float max = 1) => index < 0 ? Math.Clamp(fallback, 0, max)
            : plan.Ops[index].Spatial ? 1 : Math.Clamp(Luminance(plan.Ops[index].Color), 0, max);

        byte[]? bgra = null;
        if (TintSource != null)
            slot.Tint = new(plan.Ops[plan.Color].Color, slot.Tint?.W ?? 1);
        else
        {
            bgra = new byte[size * size * 4];
            slot.Tint = Vector4.One;
        }
        var metal = Mask(plan.Metal);
        var rough = Mask(plan.Rough);
        var ao = plan.AO >= 0 ? new byte[size * size] : null;
        var alpha = bgra == null && plan.Alpha >= 0 ? new byte[size * size] : null;
        var normal = plan.Normal >= 0 ? new byte[size * size * 4] : null;
        var emissive = plan.Emissive >= 0 ? new byte[size * size * 4] : null;
        if (bgra != null || metal != null || rough != null || ao != null || normal != null || emissive != null || alpha != null)
            Rasterize(plan, size, bgra, metal, rough, ao, normal, emissive, alpha);
        if (bgra != null) slot.Albedo = new("节点图 · 底色", size, size, bgra);
        else if (alpha != null) slot.Albedo = WithAlpha(slot.Albedo, alpha, size);

        var original = slot.GraphOrmSource is { } previous ? previous.Original : slot.Orm;
        slot.Orm = ReplaceOrmChannels(original, plan.Metal >= 0, plan.Rough >= 0, metal, rough, ao, size);
        slot.GraphOrmSource = ReferenceEquals(original, slot.Orm) ? null : new(original);
        var priorNormal = slot.GraphNormalSource is { } n ? n.Original : slot.Normal;
        var priorEmission = slot.GraphEmissionSource is { } e ? e.Original : slot.EmissionMap;
        slot.Normal = normal == null ? priorNormal : new("节点图 · 法线", size, size, normal);
        slot.EmissionMap = emissive == null ? priorEmission : new("节点图 · 发光颜色", size, size, emissive);
        slot.GraphNormalSource = normal == null ? null : new(priorNormal);
        slot.GraphEmissionSource = emissive == null ? null : new(priorEmission);
        slot.Animation = Animation;
        slot.Surface = Surface ?? slot.Surface;
        slot.Finish = Finish ?? slot.Finish;
        slot.DoubleSided = DoubleSided ?? slot.DoubleSided;
        slot.AlphaMode = AlphaMode ?? slot.AlphaMode;
        slot.AlphaCutoff = AlphaCutoff ?? slot.AlphaCutoff;
        slot.Roughness = Factor(plan.Rough, Roughness);
        slot.Metallic = Factor(plan.Metal, Metallic);
        slot.Emission = Factor(plan.Glow, Emission, 16);
        slot.Tiling = Tiling ?? slot.Tiling;
        slot.Offset = Offset ?? slot.Offset;
        slot.NormalStrength = NormalStrength ?? slot.NormalStrength;
        return slot;
    }
}

// Static graphs retain a baked slot. Live graphs also rebuild their shader program from editable nodes.
public sealed class MaterialGraphComponent : GameComponent
{
    public Dictionary<int, SurfaceGraph> Graphs { get; set; } = [];
    public Dictionary<int, TextureMap> OriginalAlbedo { get; set; } = [];
    public override Component Clone() => new MaterialGraphComponent
    {
        Enabled = Enabled, Graphs = Graphs.ToDictionary(p => p.Key, p => p.Value.Copy()), OriginalAlbedo = new(OriginalAlbedo)
    };
}
