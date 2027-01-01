using System.Text.Json;
using System.Text.Json.Nodes;

namespace CuiGuang.Core;

public partial class GameObject
{
    // Only external meshes participate in automatic reimport. CGS files can
    // also contain a private, edited mesh with the same original AssetId.
    internal sealed record ModelBaseline(Mesh[] Meshes, Dictionary<int,MaterialSlot> Slots, byte[]? Motion,
        MaterialGraphComponent? Graphs);
    internal ModelBaseline? ImportedModel { get; set; }

    internal void RememberModel()
    {
        ImportedModel = new([.. Meshes], MaterialSlots.ToDictionary(p=>p.Key,p=>p.Value.Clone()),
            GetComponent<AnimatorComponent>()?.Data, GetComponent<MaterialGraphComponent>()?.Clone() as MaterialGraphComponent);
    }

    // Serialization-only view. Do not duplicate the scene graph, run scripts or
    // reset components just to omit verified external buffers from CGS2.
    internal GameObject ForModelReference()
    {
        var view = (GameObject)MemberwiseClone();
        view.Components = [.. Components];
        view.MaterialSlots = MaterialSlots.ToDictionary(p => p.Key, p => p.Value.Clone());
        return view;
    }
}

public sealed partial class AnimatorComponent
{
    internal AnimatorComponent ForModelReference()
    {
        var view = (AnimatorComponent)MemberwiseClone();
        view.data = [];
        return view;
    }
}

public static partial class SceneFile
{
    // Compare the bytes separately instead of allocating two base64 strings per
    // texture, per instance. Edited slots can still reference unmodified maps.
    internal static bool SameMap(TextureMap? a, TextureMap? b) =>
        a != null && b != null && a.Name == b.Name && a.Width == b.Width && a.Height == b.Height &&
        a.Compression == b.Compression && a.Radiance == b.Radiance &&
        (a.Blocks ?? a.Pixels).AsSpan().SequenceEqual(b.Blocks ?? b.Pixels);

    // Compare the maps by content. Keep the serializer authoritative for
    // every other slot property, including fields added in future versions.
    internal static bool SameMaterialSlots(Dictionary<int,MaterialSlot> local, Dictionary<int,MaterialSlot> disk,
        JsonSerializerOptions options, Dictionary<TextureMap,TextureMap> verified)
    {
        if (local.Count != disk.Count) return false;
        foreach (var (slot,a) in local)
        {
            if (!disk.TryGetValue(slot,out var b) ||
                !Same(a.Albedo,b.Albedo) || !Same(a.Normal,b.Normal) || !Same(a.Orm,b.Orm) ||
                !Same(a.EmissionMap,b.EmissionMap) || !Same(a.Finish?.Height,b.Finish?.Height) ||
                !Same(a.GraphNormalSource?.Original,b.GraphNormalSource?.Original) ||
                !Same(a.GraphOrmSource?.Original,b.GraphOrmSource?.Original) ||
                !Same(a.GraphEmissionSource?.Original,b.GraphEmissionSource?.Original)) return false;
            if (!JsonSerializer.SerializeToUtf8Bytes(WithoutMaps(a),options).AsSpan()
                .SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(WithoutMaps(b),options))) return false;
        }
        return true;

        bool Same(TextureMap? a, TextureMap? b)
        {
            if (ReferenceEquals(a,b)) return true;
            if (a == null || b == null) return false;
            if (verified.TryGetValue(a,out var prior) && ReferenceEquals(b,prior)) return true;
            if (!SameMap(a,b)) return false;
            verified[a]=b;
            return true;
        }
        static MaterialSlot WithoutMaps(MaterialSlot original)
        {
            var slot = original.Clone();
            slot.Albedo = slot.Normal = slot.Orm = slot.EmissionMap = null;
            if (slot.Finish?.Height != null) slot.Finish = slot.Finish with { Height = null };
            // A graph that originally had no texture is distinct from no graph.
            if (original.GraphNormalSource != null) slot.GraphNormalSource = new(null);
            if (original.GraphOrmSource != null) slot.GraphOrmSource = new(null);
            if (original.GraphEmissionSource != null) slot.GraphEmissionSource = new(null);
            return slot;
        }
    }

    internal static bool SameModelGraph(MaterialGraphComponent? local, MaterialGraphComponent? source, int index)
    {
        static bool Same(TextureMap? a, TextureMap? b) => ReferenceEquals(a,b) || SameMap(a,b);
        if (!Same(local?.OriginalAlbedo.GetValueOrDefault(index), source?.OriginalAlbedo.GetValueOrDefault(index)))
            return false;
        var a = local?.Graphs.GetValueOrDefault(index);
        var b = source?.Graphs.GetValueOrDefault(index);
        if (ReferenceEquals(a,b)) return true;
        if (a == null || b == null || a.Nodes.Count != b.Nodes.Count || !Same(a.Finish?.Height,b.Finish?.Height))
            return false;
        // Graphs are editable and get copied on undo. Compare the serialized
        // node values, leaving large immutable image buffers out of the JSON.
        a = a.Copy();
        b = b.Copy();
        if (a.Finish != null) a.Finish = a.Finish with { Height = null };
        if (b.Finish != null) b.Finish = b.Finish with { Height = null };
        for (int i = 0; i < a.Nodes.Count; ++i)
        {
            if (!Same(a.Nodes[i].Texture,b.Nodes[i].Texture)) return false;
            a.Nodes[i].Texture = b.Nodes[i].Texture = null;
        }
        return JsonSerializer.SerializeToUtf8Bytes(a,JsonOptions).AsSpan()
            .SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(b,JsonOptions));
    }

    static JsonObject SerializeLinkedModel(GameObject obj, GameObject source, JsonSerializerOptions options)
    {
        var view = obj.ForModelReference();
        if (source.GetComponent<AnimatorComponent>() is { } original)
        {
            for (int i = 0; i < obj.Components.Count; i++)
                if (obj.Components[i] is AnimatorComponent animator && animator.Data.AsSpan().SequenceEqual(original.Data))
                    view.Components[i] = animator.ForModelReference();
        }
        else
        {
            // A static target gets its animation from another asset. The
            // original target still owns the bind skeleton, even with no clips.
            for (int i = 0; i < obj.Components.Count; i++)
                if (obj.Components[i] is AnimatorComponent { MotionLibrary: not null } animator)
                    view.Components[i] = animator.ForModelReference();
        }

        var maps = new Dictionary<int,int>();
        bool same = string.IsNullOrEmpty(obj.MaterialId) && view.MaterialSlots.Count > 0 &&
            source.MaterialSlots.Count == view.MaterialSlots.Count;
        if (string.IsNullOrEmpty(obj.MaterialId))
        {
            foreach (var (index, slot) in view.MaterialSlots)
            {
                if (!source.MaterialSlots.TryGetValue(index, out var imported)) { same = false; continue; }
                int mask = 0;
                var reference = imported.Clone();
                if (SameMap(slot.Albedo, imported.Albedo)) { slot.Albedo = reference.Albedo = null; mask |= 1; }
                // Clearing a map normally disconnects its graph source. Here
                // the baked pixels are only being elided for serialization.
                if (SameMap(slot.Normal, imported.Normal))
                {
                    var originalMap = slot.GraphNormalSource;
                    slot.Normal = reference.Normal = null;
                    slot.GraphNormalSource = originalMap;
                    reference.GraphNormalSource = imported.GraphNormalSource;
                    mask |= 2;
                }
                if (SameMap(slot.Orm, imported.Orm))
                {
                    var originalMap = slot.GraphOrmSource;
                    slot.Orm = reference.Orm = null;
                    slot.GraphOrmSource = originalMap;
                    reference.GraphOrmSource = imported.GraphOrmSource;
                    mask |= 4;
                }
                if (mask != 0) maps[index] = mask;
                if (slot.Albedo != null || slot.Normal != null || slot.Orm != null ||
                    reference.Albedo != null || reference.Normal != null || reference.Orm != null) same = false;
                if (same) same = JsonNode.DeepEquals(JsonSerializer.SerializeToNode(slot,options),
                    JsonSerializer.SerializeToNode(reference,options));
            }
        }

        // Keep component identity and order, but inherit unchanged nodes and
        // source textures from the linked model just like its baked slots.
        bool externalGraphs = false;
        if (string.IsNullOrEmpty(obj.MaterialId) && source.GetComponent<MaterialGraphComponent>() is { } originalGraphs)
        {
            var graphs = obj.GetComponent<MaterialGraphComponent>();
            if (graphs != null && graphs.Graphs.Count == originalGraphs.Graphs.Count &&
                graphs.OriginalAlbedo.Count == originalGraphs.OriginalAlbedo.Count &&
                originalGraphs.Graphs.Keys.Union(originalGraphs.OriginalAlbedo.Keys)
                    .All(i => SameModelGraph(graphs, originalGraphs, i)))
            {
                var reference = new MaterialGraphComponent();
                reference.CopySnapshotState(graphs);
                view.Components[view.Components.IndexOf(graphs)] = reference;
                externalGraphs = true;
            }
            else same = false;
        }
        var node = JsonSerializer.SerializeToNode(view, options)!.AsObject();
        if (externalGraphs) node["ExternalModelGraphs"] = true;
        if (same)
        {
            node.Remove("MaterialSlots");
            node["ExternalModelSlots"] = true;
        }
        else if (maps.Count > 0) node["ExternalModelMaps"] = JsonSerializer.SerializeToNode(maps,options);
        if (node["Components"] is JsonArray components)
            for (int i = 0; i < view.Components.Count; i++)
                if (view.Components[i] is AnimatorComponent && !ReferenceEquals(view.Components[i], obj.Components[i]))
                {
                    var properties = components[i]!.AsObject();
                    properties.Remove("Data");
                    properties["ExternalAnimation"] = true;
                }
        return node;
    }

    static void RestoreModelSlots(JsonElement elem, GameObject obj, GameObject model)
    {
        if (elem.TryGetProperty("ExternalModelGraphs", out var graphs) && graphs.ValueKind == JsonValueKind.True &&
            obj.GetComponent<MaterialGraphComponent>() is { } local && model.GetComponent<MaterialGraphComponent>() is { } sourceGraphs)
        {
            local.Graphs = sourceGraphs.Graphs.ToDictionary(p => p.Key, p => p.Value.Copy());
            local.OriginalAlbedo = new(sourceGraphs.OriginalAlbedo);
        }
        if (elem.TryGetProperty("ExternalModelSlots", out var external) && external.ValueKind == JsonValueKind.True)
            obj.MaterialSlots = model.MaterialSlots.ToDictionary(p => p.Key, p => p.Value.Clone());
        if (!elem.TryGetProperty("ExternalModelMaps", out var maps)) return;
        foreach (var pair in maps.EnumerateObject())
        {
            if (!int.TryParse(pair.Name, out int index) || !obj.MaterialSlots.TryGetValue(index, out var slot) ||
                !model.MaterialSlots.TryGetValue(index, out var source) || !pair.Value.TryGetInt32(out var mask) ||
                mask is < 1 or > 7) throw new InvalidDataException("无效的外链模型贴图槽。");
            if ((mask & 1) != 0) slot.Albedo = source.Albedo;
            if ((mask & 2) != 0) slot.Normal = source.Normal;
            if ((mask & 4) != 0) slot.Orm = source.Orm;
        }
    }
}
