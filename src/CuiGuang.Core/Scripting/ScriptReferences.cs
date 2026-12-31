using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using CuiGuang.Runtime;

namespace CuiGuang.Core;

public partial class GameObject
{
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ScriptId { get; internal set; }
}

// Object IDs belong to the serialized scene. A component ID identifies an
// exact instance even when multiple components have the same type and owner.
internal static class ScriptReferences
{
    internal readonly record struct Assignment(ScriptComponent Spec, FieldInfo Field, string Raw);
    readonly record struct Target(GameObject Owner, Component? Component);

    internal static bool Supported(Type type) => type == typeof(GameObject) || type == typeof(Transform)
        || typeof(Component).IsAssignableFrom(type) || typeof(Behaviour).IsAssignableFrom(type)
        || typeof(DataAsset).IsAssignableFrom(type);

    static bool Marker(string raw) => raw.Length > 3 && raw[0] == '@' && raw[1] is 'g' or 't' or 'c' && raw[2] == ':';

    static Dictionary<string, Target?> Targets(Scene scene)
    {
        var targets = new Dictionary<string, Target?>(StringComparer.Ordinal);
        void Add(string? id, GameObject obj, Component? component)
        {
            if (string.IsNullOrEmpty(id)) return;
            if (!targets.TryAdd(id, new Target(obj, component))) targets[id] = null;
        }
        foreach (var obj in scene.Objects)
        {
            Add(obj.ScriptId, obj, null);
            foreach (var item in obj.Components) Add(item.ScriptId, obj, item);
        }
        return targets;
    }

    // All scripts must be attached before the first reference is resolved. This
    // lets Awake access forward references, including two scripts pointing at each other.
    internal static void Bind(Scene scene, ScriptRuntime runtime, List<Assignment> pending, bool strict = false)
    {
        // An inspector edit of a scalar or vector need not scan the scene.
        Dictionary<string, Target?>? targets = null;
        foreach (var (spec, field, raw) in pending)
        {
            var script = runtime.Lookup(spec);
            if (script == null) continue;
            object? Resolve(string key, Type type)
            {
                object? value = Marker(key) && (targets ??= Targets(scene)).GetValueOrDefault(key[3..]) is { } target
                    ? View(runtime,target,key[1],type) : Resources.Resolve(key,type);
                if (value == null && key != "null")
                {
                    var message = $"脚本引用缺失、重复或类型不符 · {spec.ClassName}.{field.Name}";
                    if (strict) throw new InvalidDataException(message);
                    Debug.Log(message);
                }
                return value;
            }
            try
            {
                if (Supported(field.FieldType)) field.SetValue(script,Resolve(raw,field.FieldType));
                else
                {
                    using var doc=JsonDocument.Parse(raw);
                    field.SetValue(script,StructuredFields.Read(field.FieldType,doc.RootElement,Resolve));
                }
            }
            catch(Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException or FormatException or OverflowException or IOException)
            {
                if (strict) throw new InvalidDataException($"脚本字段值无效 · {spec.ClassName}.{field.Name}", ex);
                Debug.Log($"已恢复字段默认值  ·  {spec.ClassName}.{field.Name}");
            }
        }
        pending.Clear();
    }

    static object? View(ScriptRuntime runtime, Target target, char kind, Type type)
    {
        var obj = target.Owner;
        var component = target.Component;
        object? value = kind switch
        {
            'g' when component == null && type == typeof(GameObject) => obj,
            't' when component == null && type == typeof(Transform) => new Transform(obj),
            'c' when component != null && type.IsInstanceOfType(component) => component,
            'c' when component is ScriptComponent spec => runtime.Lookup(spec),
            _ => null
        };
        return type.IsInstanceOfType(value) ? value : null;
    }

    internal static void Remap(ICollection<GameObject> copies, GameObject? root = null, string? rootId = null,
        Dictionary<GameObject, GameObject>? previous = null)
    {
        Dictionary<string,string?>? ids = null;
        string? Replace(string? prior, string? keep = null)
        {
            if (string.IsNullOrEmpty(prior)) return keep;
            ids ??= new(StringComparer.Ordinal);
            var next = keep ?? Guid.NewGuid().ToString("N");
            if (!ids.TryAdd(prior, next)) ids[prior] = null;
            return next;
        }
        foreach (var obj in copies)
        {
            var old = previous?.GetValueOrDefault(obj);
            obj.ScriptId = Replace(obj.ScriptId, obj == root ? rootId : old?.ScriptId);
            var keyed = old?.PrefabComponentsKeyed == true
                ? old.Components.Where(c=>c.PrefabComponentId != Guid.Empty).GroupBy(c => (c.GetType(),c.PrefabComponentId))
                    .ToDictionary(g=>g.Key, g=>g.First().ScriptId) : null;
            var idsByType = keyed != null ? null : old?.Components.GroupBy(c => c.GetType())
                .ToDictionary(g => g.Key, g => new Queue<string?>(g.Select(c => c.ScriptId)));
            foreach (var component in obj.Components)
            {
                var queue = idsByType?.GetValueOrDefault(component.GetType());
                component.ScriptId = Replace(component.ScriptId, queue is { Count: > 0 } ? queue.Dequeue() :
                    keyed?.GetValueOrDefault((component.GetType(),component.PrefabComponentId)));
            }
        }
        if (ids == null) return;
        foreach (var obj in copies)
        foreach (var component in obj.Components)
        {
            if (component is HudComponent hud) hud.RemapUiReferences(ids);
            if (component is UiControllerComponent ui) ui.RemapUiReferences(ids);
            if (component is CanvasComponent canvas && canvas.CameraId is { } camera && ids.TryGetValue(camera,out var cameraId))
                canvas.CameraId = cameraId;
            if (component is not ScriptComponent script) continue;
            foreach (var (field, raw) in script.Fields)
                if (raw != null && Marker(raw) && ids.TryGetValue(raw[3..], out var id))
                    script.Fields[field] = id == null ? "null" : raw[..3] + id;
                else if(raw is { Length: > 0 } && raw[0] is '[' or '{')
                    script.Fields[field]=StructuredFields.Remap(raw,ids);
        }
    }
}
