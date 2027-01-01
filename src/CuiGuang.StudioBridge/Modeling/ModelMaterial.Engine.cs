using System.Numerics;
using CuiGuang.Core;
using AlphaMode = SharpGLTF.Schema2.AlphaMode;

namespace CuiGuang.StudioBridge.Modeling;

// Only an explicit editor action resolves this reference. Opening a model never
// reads another file on the strength of a path supplied by the model.
internal sealed record MaterialSource(Guid Id, int Slot);

internal sealed partial record ModelMaterial
{
    internal static (MaterialAsset Asset, Guid? Id) LoadAsset(string path, string? root)
    {
        var db = root == null ? null : ProjectDatabase.Open(root);
        if (db?.At(path) is { IsFolder: false })
        {
            var (id, asset) = ResourceFiles.LoadSurface(db, path);
            return (asset, Guid.Parse(id));
        }
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".cgmat" => (MaterialAsset.Load(path), null),
            ".cgmi" => (MaterialInstanceAsset.Load(path).Resolve(db), null),
            _ => throw new InvalidDataException("请选择 .cgmat 材质或 .cgmi 材质实例。")
        };
    }

    internal static int[] SlotIds(MaterialAsset asset) =>
        asset.Slots.Keys.Union(asset.Graphs.Keys).DefaultIfEmpty(0).Order().ToArray();

    internal static ModelMaterial FromAsset(string path, string? root, int? index = null)
    {
        var (asset, id) = LoadAsset(path, root);
        return FromEngine(Path.GetFileNameWithoutExtension(path), asset, index ?? SlotIds(asset)[0], id);
    }

    // A model slot is independent of the mesh index in the source project asset.
    // Resolve its inherited defaults once, and keep editable nodes and their
    // original textures together when remapping the slot to index zero.
    internal static ModelMaterial FromEngine(string name, MaterialAsset source, int index = 0, Guid? id = null)
    {
        if (!SlotIds(source).Contains(index)) throw new InvalidDataException($"源材质中没有槽 {(long)index+1}。");
        var graph = source.Graphs.GetValueOrDefault(index);
        var slot = source.Slots.GetValueOrDefault(index)?.Clone() ?? graph?.BuildSlot(null) ?? new MaterialSlot();
        slot.Tint ??= source.Tint;
        if (slot.Metallic < 0) slot.Metallic = Math.Max(0, source.Metallic);
        if (slot.Roughness < 0) slot.Roughness = source.Roughness >= 0 ? source.Roughness : .65f;
        if (slot.Emission < 0) slot.Emission = 0;
        // Secondary UVs belong to the original mesh's vertex order.
        slot.SecondaryUV = null;
        slot.UseSecondaryUV = 0;
        var engine = new MaterialAsset(source.Tint, source.Metallic, source.Roughness, new() { [0] = slot });
        if (graph != null) engine.Graphs[0] = graph.Copy();
        if (source.OriginalAlbedo.TryGetValue(index, out var original)) engine.OriginalAlbedo[0] = original;

        var tint = Vector4.Clamp(slot.Tint.Value, Vector4.Zero, Vector4.One);
        // Inverse of ModelLoader's vertex gamma. Keep the exact slot for the engine.
        var color = new Vector4(MathF.Pow(tint.X, 2.2f), MathF.Pow(tint.Y, 2.2f), MathF.Pow(tint.Z, 2.2f), tint.W);
        var orm = ModelTexture.Encode(slot.Orm);
        var alpha = slot.AlphaMode switch
        {
            MaterialAlphaMode.Mask => AlphaMode.MASK,
            MaterialAlphaMode.Blend => AlphaMode.BLEND,
            MaterialAlphaMode.Auto when tint.W < .999f || slot.Surface?.Model == SurfaceModel.Water => AlphaMode.BLEND,
            MaterialAlphaMode.Auto when slot.Albedo != null && slot.AlphaCutoff > 0 => AlphaMode.MASK,
            _ => AlphaMode.OPAQUE
        };
        return new(name, color, slot.Metallic, slot.Roughness, ModelTexture.Encode(slot.Albedo),
            ModelTexture.Encode(slot.Normal), orm, orm, slot.DoubleSided == true, alpha, slot.AlphaCutoff,
            slot.NormalStrength, Emission: Math.Clamp(slot.Emission, 0, 16), Toon: slot.Toon)
        {
            Engine = engine,
            Source = id.HasValue ? new(id.Value, index) : null
        };
    }

    static Vector4 Gamma(Vector4 c) => new(MathF.Pow(c.X, 1 / 2.2f), MathF.Pow(c.Y, 1 / 2.2f),
        MathF.Pow(c.Z, 1 / 2.2f), c.W);

    static MaterialAlphaMode Mode(AlphaMode mode) => mode switch
    {
        AlphaMode.BLEND => MaterialAlphaMode.Blend,
        AlphaMode.MASK => MaterialAlphaMode.Mask,
        _ => MaterialAlphaMode.Opaque
    };

    // Legacy/imported surfaces stay encoded until the preview or editor needs them.
    // Both use this adapter, so a graph starts from the same values as the viewport.
    internal MaterialSlot CreateSlot(Func<ModelTexture?, TextureMap?> decode, Func<TextureMap?> orm) =>
        Engine?.Slots[0].Clone() ?? new MaterialSlot
        {
            Tint = Gamma(BaseColor), Metallic = Metallic, Roughness = Roughness, Emission = Emission,
            AlphaMode = Mode(Alpha), AlphaCutoff = AlphaCutoff, DoubleSided = DoubleSided, Toon = Toon,
            Albedo = decode(Albedo), Normal = decode(Normal), NormalStrength = NormalScale, Orm = orm()
        };

    static TextureMap? Decode(ModelTexture? texture)
    {
        if (texture == null) return null;
        var pixels = ImageDecoder.Decode(texture.Data, out int w, out int h, 8192, resize: true)
            ?? throw new InvalidDataException("无法解码贴图 · " + texture.Name);
        return new(texture.Name, w, h, pixels);
    }

    TextureMap? PackedMap()
    {
        var mr = Decode(MetallicRoughness);
        if (MetallicRoughness == Occlusion && OcclusionStrength == 1) return mr;
        var ao = Decode(Occlusion);
        return mr == null && ao == null ? null : ModelLoader.CombineOrm(mr, ao, OcclusionStrength);
    }

    internal MaterialAsset ToAsset() =>
        Engine ?? new MaterialAsset(Vector4.One, -1, -1, new() { [0] = CreateSlot(Decode, PackedMap) });

    internal ModelMaterial AsEngine() => Engine != null ? this : this with { Engine = ToAsset() };

    internal float FiberScatter => Engine?.Slots[0].Finish?.FiberScatter ?? 0;
    internal MaterialFinish Finish => Engine?.Slots[0].Finish??new();
    internal ModelMaterial WithNormalScale(float value)=>ApplyEdits(this with {NormalScale=value});

    // Keep the graph and the evaluated slot in sync, without mutating a shared
    // history snapshot. A legacy material needs no engine payload at zero.
    internal ModelMaterial WithFiberScatter(float value)
    {
        if (value==FiberScatter) return this;
        return WithFinish(Finish with { FiberScatter=value });
    }

    internal ModelMaterial WithFinish(MaterialFinish finish)
    {
        if(finish==Finish) return this;
        finish.Validate();
        return UpdateSurface(slot=>slot.Finish=finish,graph=>graph.Finish=finish);
    }

    internal ModelMaterial WithTiling(Vector2 tiling)
    {
        if(tiling==(Engine?.Slots[0].Tiling??Vector2.One))return this;
        return UpdateSurface(slot=>slot.Tiling=tiling,graph=>graph.Tiling=tiling);
    }

    ModelMaterial UpdateSurface(Action<MaterialSlot> update,Action<SurfaceGraph> updateGraph)
    {
        var source=ToAsset();
        var slot=source.Slots[0].Clone();
        update(slot);
        var asset=source with { Slots=new() { [0]=slot } };
        if (source.Graphs.TryGetValue(0,out var original))
        {
            var graph=original.Copy();
            updateGraph(graph);
            asset=asset with { Graphs=new() { [0]=graph } };
        }
        return this with { Engine=asset };
    }

    // Brush, bake, toon and MCP edits override only the touched channels. Never
    // mutate shared slots, disconnect unrelated graph outputs or rebake on rename.
    internal ModelMaterial ApplyEdits(ModelMaterial next)
    {
        if (Engine == null || !ReferenceEquals(Engine, next.Engine) || next == this) return next;
        if (next with { Name = Name, Paint = Paint } == this) return next;
        var slot = Engine.Slots[0].Clone();
        var asset = Engine with { Slots = new() { [0] = slot } };
        bool orm = next.MetallicRoughness != MetallicRoughness;
        bool ao = next.Occlusion != Occlusion || next.OcclusionStrength != OcclusionStrength;
        if (next.BaseColor != BaseColor)
        {
            var tint = Gamma(next.BaseColor);
            slot.Tint = BaseColor with { W = next.BaseColor.W } == next.BaseColor && slot.Tint is { } prior
                ? prior with { W = next.BaseColor.W } : tint;
        }
        if (next.Normal != Normal) slot.Normal = Decode(next.Normal);
        if (next.NormalScale != NormalScale) slot.NormalStrength = next.NormalScale;
        if (orm || ao) slot.Orm = next.PackedMap();
        if (next.Albedo != Albedo)
        {
            slot.Albedo = Decode(next.Albedo);
            asset = asset with { OriginalAlbedo = [] };
        }
        if (next.Metallic != Metallic) slot.Metallic = next.Metallic;
        if (next.Roughness != Roughness) slot.Roughness = next.Roughness;
        if (next.Emission != Emission) slot.Emission = next.Emission;
        if (next.Alpha != Alpha) slot.AlphaMode = Mode(next.Alpha);
        if (next.AlphaCutoff != AlphaCutoff) slot.AlphaCutoff = next.AlphaCutoff;
        if (next.DoubleSided != DoubleSided) slot.DoubleSided = next.DoubleSided;
        slot.Toon = next.Toon;

        if (Engine.Graphs.TryGetValue(0, out var original) &&
            (orm || ao || next.Albedo != Albedo || next.Normal != Normal || next.NormalScale != NormalScale || next.Metallic != Metallic ||
             next.Roughness != Roughness || next.Emission != Emission || next.Alpha != Alpha ||
             next.AlphaCutoff != AlphaCutoff || next.DoubleSided != DoubleSided))
        {
            var graph = original.Copy();
            if (next.Albedo != Albedo)
            {
                graph.RestoreAlbedo(SurfaceGraph.FromSlot(asset, 0).Nodes[0].Rgb, new(220, 150));
                if (graph.AlphaInput != 0 && slot.Albedo != null) asset.OriginalAlbedo[0] = slot.Albedo;
            }
            if (next.Normal != Normal) graph.NormalInput = 0;
            if (next.NormalScale != NormalScale) graph.NormalStrength = next.NormalScale;
            if (ao) graph.OcclusionInput = 0;
            if (orm || next.Metallic != Metallic) { graph.MetallicInput = 0; graph.Metallic = next.Metallic; }
            if (orm || next.Roughness != Roughness) { graph.RoughnessInput = 0; graph.Roughness = next.Roughness; }
            if (next.Emission != Emission) { graph.EmissionInput = 0; graph.Emission = next.Emission; }
            if (next.Alpha != Alpha) graph.AlphaMode = slot.AlphaMode;
            if (next.AlphaCutoff != AlphaCutoff) graph.AlphaCutoff = slot.AlphaCutoff;
            if (next.DoubleSided != DoubleSided) graph.DoubleSided = slot.DoubleSided;
            asset = asset with { Graphs = new() { [0] = graph } };
            slot.Shader = graph.UsesShader ? graph.CompileShader() : null;
        }
        return next with { Engine = asset };
    }
}
