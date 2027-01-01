using System.Text.Json;
using System.Text.Json.Nodes;

namespace CuiGuang.Core;

public partial class GameObject
{
    // Only external meshes participate in automatic reimport. CGS files can
    // also contain a private, edited mesh with the same original AssetId.
    internal sealed record ModelBaseline(Mesh[] Meshes, Dictionary<int,MaterialSlot> Slots, byte[]? Motion);
    internal ModelBaseline? ImportedModel { get; set; }

    internal void RememberModel()
    {
        ImportedModel = new([.. Meshes], MaterialSlots.ToDictionary(p=>p.Key,p=>p.Value.Clone()),
            GetComponent<AnimatorComponent>()?.Data);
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
    static bool SameMap(TextureMap? a, TextureMap? b) =>
        a != null && b != null && a.Name == b.Name && a.Width == b.Width && a.Height == b.Height &&
        a.Compression == b.Compression && a.Radiance == b.Radiance &&
        (a.Blocks ?? a.Pixels).AsSpan().SequenceEqual(b.Blocks ?? b.Pixels);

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
                if (SameMap(slot.Normal, imported.Normal)) { slot.Normal = reference.Normal = null; mask |= 2; }
                if (SameMap(slot.Orm, imported.Orm)) { slot.Orm = reference.Orm = null; mask |= 4; }
                if (mask != 0) maps[index] = mask;
                if (slot.Albedo != null || slot.Normal != null || slot.Orm != null ||
                    reference.Albedo != null || reference.Normal != null || reference.Orm != null) same = false;
                if (same) same = JsonNode.DeepEquals(JsonSerializer.SerializeToNode(slot,options),
                    JsonSerializer.SerializeToNode(reference,options));
            }
        }

        var node = JsonSerializer.SerializeToNode(view, options)!.AsObject();
        if (same)
        {
            node.Remove("MaterialSlots");
            node["ExternalModelSlots"] = true;
        }
        else if (maps.Count > 0) node["ExternalModelMaps"] = JsonSerializer.SerializeToNode(maps,options);
        if (node["Components"] is JsonArray components)
            for (int i = 0; i < view.Components.Count; i++)
                if (!ReferenceEquals(view.Components[i], obj.Components[i]))
                {
                    var properties = components[i]!.AsObject();
                    properties.Remove("Data");
                    properties["ExternalAnimation"] = true;
                }
        return node;
    }

    static void RestoreModelSlots(JsonElement elem, GameObject obj, GameObject model)
    {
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
