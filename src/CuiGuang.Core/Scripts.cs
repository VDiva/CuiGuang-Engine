using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;

namespace CuiGuang.Core;

public sealed class ScriptComponent : GameComponent
{
    public string ClassName { get; set; } = "";
    public string AssetPath { get; set; } = "";
    public Dictionary<string,string> Fields { get; set; } = [];
    public override Component Clone() => new ScriptComponent
    {
        Enabled = Enabled, ClassName = ClassName, AssetPath = AssetPath, Fields = new(Fields)
    };
}

public sealed record ScriptField(string Name, Type Type, object Value);

public sealed class ScriptLibrary : IDisposable
{
    readonly AssemblyLoadContext loadContext = new("CuiGuang.Project", true);
    readonly Dictionary<string,Type> types = [];
    static readonly JsonSerializerOptions Options = new() { IncludeFields = true };

    public ScriptLibrary(byte[] assembly)
    {
        using var stream = new MemoryStream(assembly);
        var loaded = loadContext.LoadFromStream(stream);
        foreach (var t in loaded.GetExportedTypes())
        {
            if (t.IsAbstract || t.GetConstructor(Type.EmptyTypes) == null || t.ContainsGenericParameters) continue;
            if (typeof(Behaviour).IsAssignableFrom(t) || typeof(IGamePlugin).IsAssignableFrom(t))
                types[t.FullName!] = t;
        }
    }
    public IEnumerable<string> Classes => types.Where(p => typeof(Behaviour).IsAssignableFrom(p.Value)).Select(p => p.Key);
    public IEnumerable<string> Plugins => types.Where(p => typeof(IGamePlugin).IsAssignableFrom(p.Value)).Select(p => p.Key);
    public bool Has(string name) => types.ContainsKey(name);
    public static string Serialize(object value) => JsonSerializer.Serialize(value, value.GetType(), Options);
    internal IGamePlugin Plugin(string name) => (IGamePlugin)Activator.CreateInstance(types[name])!;

    static IEnumerable<FieldInfo> Exposed(Type type)
    {
        foreach (var f in type.GetFields(BindingFlags.Instance | BindingFlags.Public))
            if (!f.IsInitOnly && (f.FieldType == typeof(string) || f.FieldType == typeof(int) || f.FieldType == typeof(float)
                || f.FieldType == typeof(bool) || f.FieldType == typeof(Vector3))) yield return f;
    }
    internal Behaviour Instantiate(ScriptComponent spec)
    {
        if (!types.TryGetValue(spec.ClassName, out var t) || !typeof(Behaviour).IsAssignableFrom(t))
            throw new InvalidDataException("缺少脚本 " + spec.ClassName);
        var script = (Behaviour)Activator.CreateInstance(t)!;
        foreach (var field in Exposed(t))
            if (spec.Fields.TryGetValue(field.Name, out var raw))
                try { field.SetValue(script, JsonSerializer.Deserialize(raw, field.FieldType, Options)); }
                catch (JsonException) { Debug.Log("已恢复字段默认值  ·  " + field.Name); }
        return script;
    }
    public IEnumerable<ScriptField> Inspect(ScriptComponent spec)
    {
        var script = Instantiate(spec);
        return Exposed(script.GetType()).Select(f => new ScriptField(f.Name, f.FieldType, f.GetValue(script) ?? ""));
    }
    public void Dispose() => loadContext.Unload();
}

public sealed class ScriptRuntime
{
    sealed class Instance(Behaviour script, ScriptComponent spec)
    {
        readonly Dictionary<string,MethodInfo?> methods = [];
        public readonly Behaviour Script = script;
        public readonly ScriptComponent Spec = spec;
        public bool Active, Started;
        bool failed;
        public void Call(string method, GameObject? other = null)
        {
            if (failed && method != "OnDestroy") return;
            try
            {
                if (!methods.TryGetValue(method, out var fn))
                {
                    fn = Script.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                        null, other == null ? Type.EmptyTypes : [typeof(GameObject)], null);
                    methods.Add(method, fn);
                }
                fn?.Invoke(Script, other == null ? null : [other]);
                if (method == "Update") Script.StepJobs();
            }
            catch (Exception e)
            {
                failed = true;
                Debug.Log($"{Spec.ClassName}.{method}  ·  {e.GetBaseException().Message}");
            }
        }
    }
    readonly List<Instance> instances = [];
    readonly List<IGamePlugin> plugins = [];
    public void Bind(Scene scene, ScriptLibrary? library)
    {
        Stop();
        if (library == null) return;
        foreach (var owner in scene.Objects.ToArray())
            foreach (var spec in owner.Components.OfType<ScriptComponent>().ToArray())
                try
                {
                    var behaviour = library.Instantiate(spec);
                    behaviour.Bind(scene, owner);
                    instances.Add(new(behaviour, spec));
                }
                catch (Exception e) { Debug.Log(e.GetBaseException().Message); }
        foreach (var name in library.Plugins)
            try
            {
                var plugin = library.Plugin(name);
                plugin.OnLoad(scene); plugins.Add(plugin);
            }
            catch (Exception e) { Debug.Log(e.GetBaseException().Message); }
        foreach (var item in instances) item.Call("Awake");
        Sync();
    }
    void Sync()
    {
        foreach (var item in instances)
        {
            var owner = item.Script.gameObject;
            bool active = item.Spec.Enabled && owner.ActiveInHierarchy && owner.Components.Contains(item.Spec)
                && item.Script.scene.Objects.Contains(owner);
            if (active == item.Active) continue;
            item.Active = active;
            item.Call(active ? "OnEnable" : "OnDisable");
            if (active && !item.Started) { item.Started = true; item.Call("Start"); }
        }
    }
    public void Event(string name, GameObject? owner = null, GameObject? other = null)
    {
        if (name == "Update")
        {
            Sync();
            for (int i = plugins.Count - 1; i >= 0; i--)
                try { plugins[i].OnFrame(Time.deltaTime); }
                catch (Exception e) { Debug.Log(e.GetBaseException().Message); plugins.RemoveAt(i); }
        }
        foreach (var item in instances)
            if (item.Active && (owner == null || item.Script.gameObject == owner)) item.Call(name, other);
    }
    public void Stop()
    {
        foreach (var item in instances)
        {
            if (item.Active) item.Call("OnDisable");
            item.Call("OnDestroy");
            item.Script.StopAllCoroutines();
        }
        instances.Clear();
        foreach (var extension in plugins)
            try { extension.OnUnload(); } catch (Exception e) { Debug.Log(e.Message); }
        plugins.Clear();
    }
}
