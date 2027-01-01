using System.Numerics;
using System.Text.Json.Serialization;

namespace CuiGuang.Core;

public sealed record SurfaceControl(float Min = 0, float Max = 16, float Step = 0, string Group = "")
{
    [JsonIgnore] public bool Valid => Min >= 0 && Max <= 16 && Min < Max && Step >= 0 && Step <= Max - Min
        && Group is { Length: <= 32 };

    public float Snap(float value)
    {
        if (!Valid || !float.IsFinite(value)) throw new InvalidDataException("实例参数范围或数值无效。");
        if (Step == 0 || value <= Min || value >= Max) return Math.Clamp(value, Min, Max);
        return (float)Math.Clamp(Min + Math.Round(((double)value - Min) / Step, MidpointRounding.AwayFromZero) * Step, Min, Max);
    }
}

public sealed record SurfaceVariantValue(string Parameter, SurfaceNodeKind Kind, float Value, uint Rgb);
public sealed record SurfaceVariant(string Name, float Metallic, float Roughness, float Emission, SurfaceVariantValue[] Values);
public sealed record SurfaceLayer(string Name, int Opacity, int Mask, int Color, int Metal, int Rough)
{
    internal bool Contains(int id) => id == Opacity || id == Mask || id == Color || id == Metal || id == Rough;
}

public sealed partial class SurfaceGraph
{
    void ValidateAuthoring()
    {
        static bool BadName(string name) => string.IsNullOrWhiteSpace(name) || name.Length > 64;
        if (Variants == null || Variants.Count > 32 || Variants.Any(v => v == null || BadName(v.Name)
            || !float.IsFinite(v.Metallic) || !float.IsFinite(v.Roughness) || !float.IsFinite(v.Emission)
            || v.Values == null || v.Values.Length > 64 || v.Values.Any(a => a == null || BadName(a.Parameter)
                || a.Kind is not (SurfaceNodeKind.Color or SurfaceNodeKind.Scalar) || !float.IsFinite(a.Value) || a.Rgb > 0xFFFFFF))
            || Variants.DistinctBy(v => v.Name).Count() != Variants.Count)
            throw new InvalidDataException("材质变体无效。每槽最多 32 个变体，名称不能重复。");
        if (Layers == null || Layers.Count > 64 || Layers.Any(l => l == null || BadName(l.Name) ||
            !Nodes.Any(n => n?.Id == l.Opacity && n.Kind == SurfaceNodeKind.Scalar) ||
            !Nodes.Any(n => n?.Id == l.Mask && n.Kind == SurfaceNodeKind.Multiply) ||
            Nodes.Count(n => n?.Kind == SurfaceNodeKind.Mix && l.Contains(n.Id)) != 3))
            throw new InvalidDataException("材质层引用了不存在的节点。");
        if (Surface is { } s && (!Enum.IsDefined(s.Model) || s.GrainScale is { } scale && !float.IsFinite(scale.LengthSquared())
            || s.Transmission is { } t && !float.IsFinite(t.LengthSquared())
            || !float.IsFinite(s.Reflection ?? 0) || !float.IsFinite(s.LampRadius ?? 0)
            || !float.IsFinite(s.GrainStrength ?? 0) || !float.IsFinite(s.WetLine ?? 0)))
            throw new InvalidDataException("高级表面参数无效。");
    }

    public void CaptureVariant(string name)
    {
        name = name.Trim();
        if (name.Length is < 1 or > 64 || Variants.Count >= 32 && Variants.All(v => v.Name != name))
            throw new InvalidDataException("请填写 1 到 64 字的名称，每槽最多 32 个变体。");
        var variant = new SurfaceVariant(name, Metallic, Roughness, Emission, Nodes
            .Where(n => n.Parameter != null).Select(n => new SurfaceVariantValue(n.Parameter!, n.Kind, n.Value, n.Rgb)).ToArray());
        int index = Variants.FindIndex(v => v.Name == name);
        if (index == -1) Variants.Add(variant);
        else Variants[index] = variant;
    }

    public int ApplyVariant(SurfaceVariant variant)
    {
        Metallic = variant.Metallic;
        Roughness = variant.Roughness;
        Emission = variant.Emission;
        int missing = 0;
        foreach (var entry in variant.Values)
        {
            var node = Nodes.Find(n => n.Parameter == entry.Parameter && n.Kind == entry.Kind);
            if (node == null) { ++missing; continue; }
            if (node.Kind == SurfaceNodeKind.Color) node.Rgb = entry.Rgb;
            else node.Value = node.Control?.Snap(entry.Value) ?? entry.Value;
        }
        return missing;
    }

    public HashSet<int> Reachable(bool protectParameters = false)
    {
        var used = new HashSet<int>();
        void Visit(int id)
        {
            if (id == 0 || !used.Add(id) || Nodes.Find(n => n.Id == id) is not { } node) return;
            int count = node.Kind.InputCount();
            if (count >= 1) Visit(node.A);
            if (count >= 2) Visit(node.B);
            if (count >= 3) Visit(node.Mask);
        }
        Visit(Output); Visit(MetallicInput); Visit(RoughnessInput); Visit(EmissionInput); Visit(EmissionMapInput);
        Visit(NormalInput); Visit(OcclusionInput); Visit(AlphaInput); Visit(VertexInput);
        if (protectParameters)
            foreach (var node in Nodes.Where(n => n.Parameter != null || n.Pinned || Layers.Any(l => l.Contains(n.Id)))) Visit(node.Id);
        return used;
    }

    public int RemoveUnused()
    {
        if (Output == 0) throw new InvalidDataException("请先连接底色，避免清理掉仍在编辑的节点。");
        var used = Reachable(true);
        var ids = Nodes.Select(n => n.Id).Where(id => !used.Contains(id)).ToArray();
        foreach (int id in ids) Remove(id);
        return ids.Length;
    }

    SurfaceNode CreateNode(SurfaceNodeKind kind, int a = 0, int b = 0)
    {
        if (Nodes.Count >= 64) throw new InvalidDataException("材质节点不足，请先清理未使用节点。每槽上限为 64 个。");
        var n = new SurfaceNode { Kind = kind, Id = Enumerable.Range(1, 64).First(i => Nodes.All(n => n.Id != i)), A = a, B = b };
        Nodes.Add(n);
        return n;
    }

    string UniqueParameter(string name)
    {
        string candidate = name;
        for (int i = 2; Nodes.Any(n => n.Parameter == candidate); i++) candidate = name + i;
        return candidate;
    }

    // Branches remain ordinary editable graph nodes. A single shared mask drives all three PBR channels.
    public SurfaceGraph WithLayer(string name, uint color, float metal, float roughness, int maskId = 0,
        TextureMap? original = null, TextureMap? orm = null)
    {
        var g = Copy();
        if (maskId != 0 && g.Nodes.All(n => n.Id != maskId)) throw new InvalidDataException("请选择有效的遮罩节点。");
        var prefix = g.UniqueParameter(name.Trim() + "覆盖");
        int begin = g.Nodes.Count;
        SurfaceNode Add(SurfaceNodeKind kind, int a = 0, int b = 0)
        {
            var node = g.CreateNode(kind, a, b);
            node.HeaderColor = 0x326051;
            return node;
        }
        int Scalar(float value, string? label = null)
        {
            var n = Add(SurfaceNodeKind.Scalar);
            n.Value = Math.Clamp(value, 0, 1);
            if (label != null)
            {
                n.Parameter = g.UniqueParameter(label);
                n.Control = new(0, 1, .01f, prefix);
            }
            return n.Id;
        }
        int baseColor = g.Output;
        if (g.TintSource != null && original != null)
        {
            var input = Add(SurfaceNodeKind.Texture);
            input.Texture = original;
            baseColor = Add(SurfaceNodeKind.Multiply, baseColor, input.Id).Id;
            if (g.AlphaInput == 0)
            {
                var alpha = Add(SurfaceNodeKind.Texture);
                alpha.Texture = original;
                alpha.SampleAlpha = true;
                g.AlphaInput = alpha.Id;
            }
        }
        int originalOrm = 0;
        int Source(int id, float fallback, SurfaceNodeKind channel)
        {
            if (id != 0) return id;
            int factor = Scalar(fallback);
            if (orm == null) return factor;
            if (originalOrm == 0)
            {
                var map = Add(SurfaceNodeKind.Texture);
                map.Texture = orm;
                originalOrm = map.Id;
            }
            return Add(SurfaceNodeKind.Multiply, Add(channel, originalOrm).Id, factor).Id;
        }
        int lowerMetal = Source(g.MetallicInput, g.Metallic, SurfaceNodeKind.Blue);
        int lowerRough = Source(g.RoughnessInput, g.Roughness, SurfaceNodeKind.Green);
        if (maskId == 0) maskId = Add(SurfaceNodeKind.Clouds, Scalar(0), Scalar(1)).Id;
        int opacity = Scalar(.8f, prefix);
        int mask = Add(SurfaceNodeKind.Multiply, maskId, opacity).Id;
        int Blend(int a, int b)
        {
            var mix = Add(SurfaceNodeKind.Mix, a, b);
            mix.Mask = mask;
            return mix.Id;
        }
        var coat = Add(SurfaceNodeKind.Color);
        coat.Rgb = color & 0xFFFFFF;
        coat.Parameter = g.UniqueParameter(name + "颜色");
        coat.Control = new(Group: prefix);
        g.Output = Blend(baseColor, coat.Id);
        g.MetallicInput = Blend(lowerMetal, Scalar(metal, name + "金属"));
        g.RoughnessInput = Blend(lowerRough, Scalar(roughness, name + "粗糙"));
        g.Layers.Add(new(name, opacity, mask, g.Output, g.MetallicInput, g.RoughnessInput));
        g.Comments.Add(new(name, g.Nodes.Skip(begin).Select(n => n.Id).ToArray(), 0x326051));
        g.BuildSlot(null, 1);
        return g;
    }

    // Only rewrite an intact stack. Manual edits to its output wires take priority.
    public SurfaceGraph ReorderLayer(int index, int destination)
    {
        if (index < 0 || index >= Layers.Count || destination < -1 || destination >= Layers.Count)
            throw new InvalidDataException("请选择有效的图层。");
        var g = Copy();
        SurfaceNode Node(int id) => g.Nodes.Single(n => n.Id == id);
        int[] outputs = [g.Output, g.MetallicInput, g.RoughnessInput];
        for (int i = g.Layers.Count - 1; i >= 0; i--)
        {
            var l = g.Layers[i];
            int[] ids = [l.Color, l.Metal, l.Rough];
            for (int channel = 0; channel < ids.Length; channel++)
            {
                if (outputs[channel] != ids[channel])
                    throw new InvalidDataException("图层的主干已重新接线，请在节点图里调整连接。");
                outputs[channel] = Node(ids[channel]).A;
            }
        }
        var moved = g.Layers[index];
        g.Layers.RemoveAt(index);
        if (destination >= 0) g.Layers.Insert(destination, moved);
        foreach (var layer in g.Layers)
        {
            int[] ids = [layer.Color, layer.Metal, layer.Rough];
            for (int channel = 0; channel < ids.Length; channel++)
            {
                Node(ids[channel]).A = outputs[channel];
                outputs[channel] = ids[channel];
            }
        }
        g.Output = outputs[0]; g.MetallicInput = outputs[1]; g.RoughnessInput = outputs[2];
        if (destination == -1 && g.Comments.Find(c => c.Members.Contains(moved.Opacity)) is { } comment)
        {
            var used = g.Reachable();
            foreach (var id in comment.Members.Where(id => !used.Contains(id))) g.Remove(id);
        }
        g.Validate();
        return g;
    }

    // Insert a controllable oscillator into every existing downstream reference.
    public SurfaceGraph WithMotion(int id, float seconds, bool linear, TextureMap? original = null)
    {
        var g = Copy();
        if (g.Nodes.FirstOrDefault(n => n.Id == id) is not { Kind: SurfaceNodeKind.Color or SurfaceNodeKind.Scalar } source
            || !(seconds >= .05f && seconds <= 600)) throw new InvalidDataException("请选择颜色或标量，周期应在 0.05 到 600 秒之间。");
        bool animateTint = g.TintSource?.Id == id && original != null;
        int begin = g.Nodes.Count;
        var target = g.CreateNode(source.Kind);
        target.Value = source.Value < .5f ? 1 : 0;
        target.Rgb = source.Rgb == 0xFFFFFF ? 0x202020u : 0xFFFFFF;
        target.Parameter = g.UniqueParameter("动画目标");
        target.Control = new(Group: "动画");
        var motion = g.CreateNode(SurfaceNodeKind.Custom);
        string period = SurfaceFormula.Literal(seconds);
        motion.Expression = linear ? $"lerp(a,b,1-abs(frac(time/{period})*2-1))" : $"lerp(a,b,0.5-0.5*cos(time*2*pi/{period}))";
        motion.HeaderColor = 0x365785;
        int Link(int existing) => existing == id ? motion.Id : existing;
        foreach (var node in g.Nodes)
        {
            node.A = Link(node.A); node.B = Link(node.B); node.Mask = Link(node.Mask);
        }
        motion.A = id; motion.B = target.Id;
        g.Output = Link(g.Output); g.EmissionMapInput = Link(g.EmissionMapInput); g.EmissionInput = Link(g.EmissionInput);
        g.MetallicInput = Link(g.MetallicInput); g.RoughnessInput = Link(g.RoughnessInput); g.AlphaInput = Link(g.AlphaInput);
        g.OcclusionInput = Link(g.OcclusionInput); g.NormalInput = Link(g.NormalInput); g.VertexInput = Link(g.VertexInput);
        if (animateTint)
        {
            var texture = g.CreateNode(SurfaceNodeKind.Texture);
            texture.Texture = original;
            g.Output = g.CreateNode(SurfaceNodeKind.Multiply, g.Output, texture.Id).Id;
            if (g.AlphaInput == 0)
            {
                var alpha = g.CreateNode(SurfaceNodeKind.Texture);
                alpha.Texture = original;
                alpha.SampleAlpha = true;
                g.AlphaInput = alpha.Id;
            }
        }
        g.Comments.Add(new("往返动画", g.Nodes.Skip(begin).Select(n => n.Id).ToArray(), 0x365785));
        g.BuildSlot(null, 1);
        return g;
    }
}
