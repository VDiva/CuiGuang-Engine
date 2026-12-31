using System.Text.Json;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace CuiGuang.Core;

public sealed partial class PrefabAsset
{
    // Public template objects can be edited between Instantiate and Save.
    // Keep the original revision shared and immutable for all its instances.
    PrefabAsset? baseline;
    PrefabAsset Baseline => baseline ??= Clone();

    // Old CGP1 templates have no component keys. Repeated reads of the same file
    // must produce the same scoped IDs until its next save makes them explicit.
    static void EnsureComponentIds(GameObject node, bool legacy = false, GameObject? template = null)
    {
        var used = new HashSet<Guid>();
        var ordinals = new Dictionary<Type,int>();
        foreach (var c in node.Components)
        {
            var type = c.GetType();
            int ordinal = ordinals.GetValueOrDefault(type);
            ordinals[type] = ordinal + 1;
            if (c.PrefabComponentId != Guid.Empty && used.Add(c.PrefabComponentId)) continue;
            Guid key = default;
            if (!node.PrefabComponentsKeyed)
            {
                if (template != null)
                    key = template.Components.Where(t=>t.GetType()==type).ElementAtOrDefault(ordinal)?.PrefabComponentId ?? default;
                else if (legacy)
                    key = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"{type.FullName}/{ordinal}")).AsSpan(0,16));
            }
            if (key == default || !used.Add(key)) used.Add(key = Guid.NewGuid());
            c.PrefabComponentId = key;
        }
        node.PrefabComponentsKeyed = true;
    }

    // The scene already serializes the component itself. Store only the delta's
    // ID in PrefabOverrides so large embedded data never needs a second copy.
    static void ReconcileComponents(GameObject next, GameObject prior, PrefabOverrides overrides)
    {
        if (overrides.ComponentChanges.Count == 0) return;
        var before = IndexNodesById(prior);
        var after = IndexNodesById(next);
        foreach (var change in overrides.ComponentChanges)
        {
            if (change.Id == default || !after.TryGetValue(change.TargetPath, out var target)) continue;
            if (!change.Added)
            {
                target.Components.RemoveAll(c => c.PrefabComponentId == change.Id);
                continue;
            }
            if (!before.TryGetValue(change.TargetPath, out var source) ||
                target.Components.Any(c => c.PrefabComponentId == change.Id)) continue;
            int index = source.Components.FindIndex(c => c.PrefabComponentId == change.Id);
            if (index < 0) continue;
            var original = source.Components[index];
            var copy = original.Clone();
            copy.Enabled = original.Enabled;
            copy.ScriptId = original.ScriptId;
            copy.CollaborationId = original.CollaborationId;
            copy.PrefabComponentId = change.Id;
            target.Components.Insert(Math.Min(index,target.Components.Count),copy);
        }
    }

    public sealed record OverrideReview(string Path, string Local, string Template, bool Conflict, bool Missing);

    public IReadOnlyList<OverrideReview> PreviewOverrides(PrefabOverrides changes)
    {
        var rows = new List<OverrideReview>();
        var byId = IndexNodesById(Root);
        static string Short(string? text) => text == null ? "缺失" : text.Length > 110 ? text[..110] + "…" : text;
        foreach (var prop in changes.Properties)
        {
            var node = ResolveTarget(Root, byId,prop.TargetPath);
            bool onObject = string.IsNullOrEmpty(prop.ComponentType);
            object? obj = node == null || onObject ? node :
                FindComponent(node,prop.ComponentType!,prop.ComponentIndex,prop.ComponentId);
            var field = obj?.GetType().GetProperty(prop.Property,BindingFlags.Public | BindingFlags.Instance);
            string? value = field is { CanRead:true } && field.GetIndexParameters().Length == 0
                ? JsonSerializer.Serialize(field.GetValue(obj),field.PropertyType,SceneFile.JsonOptions) : null;
            bool conflict = value == null || value != prop.ValueJson && value != prop.BaseJson;
            var kind = onObject ? "" : $" · {prop.ComponentType} #{prop.ComponentIndex + 1}";
            rows.Add(new($"{node?.Name ?? prop.TargetPath}{kind} · {prop.Property}",Short(prop.ValueJson),
                Short(value),conflict,value == null));
        }
        return rows;
    }
}
