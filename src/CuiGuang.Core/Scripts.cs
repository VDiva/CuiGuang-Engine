using System.Collections;
using System.Globalization;
using U = UnityEngine;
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
        Enabled = Enabled, ClassName = ClassName, AssetPath = AssetPath, Fields = new(Fields), ScriptId = ScriptId
    };
}

public sealed record ScriptField(string Name, Type Type, object Value);

public sealed class ScriptLibrary : IDisposable
{
    readonly AssemblyLoadContext loadContext = new("CuiGuang.Project", true);
    readonly Dictionary<string,Type> types = [];
    readonly Dictionary<string,string?> shortNames = new(StringComparer.Ordinal);
    static readonly JsonSerializerOptions Options = new() { IncludeFields = true, IgnoreReadOnlyProperties = true, PropertyNameCaseInsensitive = true };
    readonly List<(int Phase, MethodInfo Method)> initializers = [];
    internal readonly Dictionary<string,Type> AssetTypes = new(StringComparer.Ordinal);

    public ScriptLibrary(byte[] assembly)
    {
        using var stream = new MemoryStream(assembly);
        var loaded = loadContext.LoadFromStream(stream);
        foreach (var t in loaded.GetTypes())
        {
            if (typeof(U.ScriptableObject).IsAssignableFrom(t) && !t.IsAbstract && !t.ContainsGenericParameters)
                AssetTypes[t.FullName!]=t;
            foreach (var method in t.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                if (!method.ContainsGenericParameters && method.GetParameters().Length == 0 &&
                    method.GetCustomAttribute<U.RuntimeInitializeOnLoadMethodAttribute>() is { } attr)
                    initializers.Add(((int)attr.loadType,method));
            if (!t.IsVisible && !typeof(U.MonoBehaviour).IsAssignableFrom(t)) continue;
            if (t.IsAbstract || t.GetConstructor(Type.EmptyTypes) == null || t.ContainsGenericParameters) continue;
            if (typeof(Behaviour).IsAssignableFrom(t) || typeof(IGamePlugin).IsAssignableFrom(t))
                types[t.FullName!] = t;
            if (typeof(Behaviour).IsAssignableFrom(t))
            {
                var name = t.FullName!;
                string shortName = name[(name.LastIndexOf('.') + 1)..];
                if (!shortNames.TryAdd(shortName, name)) shortNames[shortName] = null;
            }
        }
    }
    internal void Initialize(bool afterScene)
    {
        foreach (var (phase, method) in initializers.OrderBy(i=>i.Phase))
        {
            if ((phase == (int)U.RuntimeInitializeLoadType.AfterSceneLoad) != afterScene) continue;
            try { method.Invoke(null, null); }
            catch (Exception e) { Debug.Log(e.GetBaseException().Message); }
        }
    }
    public IEnumerable<string> Classes => types.Where(p => typeof(Behaviour).IsAssignableFrom(p.Value)).Select(p => p.Key);
    public IEnumerable<string> Plugins => types.Where(p => typeof(IGamePlugin).IsAssignableFrom(p.Value)).Select(p => p.Key);
    public static string Reference(GameObject target, bool transform = false)
        => (transform ? "@t:" : "@g:") + (target.ScriptId ??= Guid.NewGuid().ToString("N"));
    public static string Reference(Component target)
        => "@c:" + (target.ScriptId ??= Guid.NewGuid().ToString("N"));
    public bool Has(string name) => Resolve(name) != null;
    internal Type? ScriptType(string name) => Resolve(name) is { } key ? types[key] : null;
    public string? Resolve(string name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        return types.TryGetValue(name, out var type) && typeof(Behaviour).IsAssignableFrom(type)
            ? name : shortNames.GetValueOrDefault(name);
    }
    public static string Serialize(object? value) => value switch
    {
        null => "null",
        GameObject obj => Reference(obj),
        Transform transform => Reference(transform.Owner,true),
        Component component => Reference(component),
        U.GameObject obj => Reference(obj.Raw),
        U.Transform transform => Reference(transform.gameObject.Raw,true),
        U.Camera camera => Reference(camera.gameObject.Raw),
        U.Component { Backing: { } backing } => Reference(backing),
        Behaviour { Spec: { } spec } => Reference(spec),
        U.ScriptableObject { ResourcePath: {} path } => "@a:"+path,
        U.Object => "null",
        Enum e => e.ToString("D"),
        _ when StructuredFields.Structured(value.GetType()) => StructuredFields.Write(value)!.ToJsonString(),
        _ => JsonSerializer.Serialize(value, value.GetType(), Options)
    };
    internal IGamePlugin Plugin(string name) => (IGamePlugin)Activator.CreateInstance(types[name])!;

    static IEnumerable<FieldInfo> Exposed(Type type) => StructuredFields.Fields(type);
    internal Behaviour Instantiate(ScriptComponent spec, List<ScriptReferences.Assignment>? pending = null)
    {
        if (Resolve(spec.ClassName) is not { } key || !types.TryGetValue(key, out var t))
            throw new InvalidDataException("缺少脚本 " + spec.ClassName);
        var script = (Behaviour)Activator.CreateInstance(t)!;
        foreach (var field in Exposed(t))
        {
            if (!spec.Fields.TryGetValue(field.Name, out var raw))
                foreach (var alias in field.GetCustomAttributes<U.Serialization.FormerlySerializedAsAttribute>())
                    if (spec.Fields.TryGetValue(alias.oldName,out raw)) break;
            if (ScriptReferences.Supported(field.FieldType) || pending!=null && StructuredFields.Structured(field.FieldType))
            {
                if (raw != null) pending?.Add(new(spec, field, raw.Trim()));
                continue;
            }
            if (raw != null)
                try
                {
                    // Unity text scenes encode checkbox values as 0 and 1.
                    object? value;
                    raw = raw.Trim();
                    if (field.FieldType == typeof(bool) && raw is "0" or "1") value = raw == "1";
                    else if (field.FieldType == typeof(string) && double.TryParse(raw, NumberStyles.Float,
                        CultureInfo.InvariantCulture, out double number) && double.IsFinite(number)) value = raw;
                    else if (field.FieldType == typeof(int) && decimal.TryParse(raw, NumberStyles.Float,
                        CultureInfo.InvariantCulture, out var integer) && integer == decimal.Truncate(integer) &&
                        integer is >= int.MinValue and <= int.MaxValue) value = (int)integer;
                    else if (field.FieldType.IsEnum)
                    {
                        if (!Enum.TryParse(field.FieldType, raw.Trim('"'), out value)) throw new JsonException();
                    }
                    else if (StructuredFields.Structured(field.FieldType))
                    {
                        using var parsed=JsonDocument.Parse(raw);
                        value=StructuredFields.Read(field.FieldType,parsed.RootElement);
                    }
                    else value = JsonSerializer.Deserialize(raw, field.FieldType, Options);
                    if (value is U.Vector3 unityVector) value = (Vector3)unityVector;
                    if (value is float f && !float.IsFinite(f) || value is Vector3 v &&
                        !(float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z))) throw new JsonException();
                    if (field.FieldType == typeof(U.Vector3) && value is Vector3 vec) value = (U.Vector3)vec;
                    field.SetValue(script, value);
                }
                catch (Exception e) when (e is JsonException or FormatException or OverflowException or ArgumentException)
                { Debug.Log("已恢复字段默认值  ·  " + spec.ClassName + "." + field.Name); }
        }
        return script;
    }
    public IEnumerable<ScriptField> Inspect(ScriptComponent spec)
    {
        var script = Instantiate(spec);
        // This inspector has no scene context and edits value types only.
        return Exposed(script.GetType()).Where(f=>!f.IsDefined(typeof(U.HideInInspector))
            && !ScriptReferences.Supported(f.FieldType)).Select(f =>
        {
            var value = f.GetValue(script) ?? "";
            // Reuse the inspector's existing XYZ editor and accept both x and X in scene JSON.
            return new ScriptField(f.Name, f.FieldType, value is U.Vector3 v ? (Vector3)v : value);
        });
    }
    public void Dispose() => loadContext.Unload();
}

public sealed partial class ScriptRuntime
{
    sealed class Instance(Behaviour script, ScriptComponent spec)
    {
        readonly Dictionary<string,(MethodInfo? Method,Type? Arg)> methods = [];
        public readonly Behaviour Script = script;
        public readonly ScriptComponent Spec = spec;
        public bool Active, Started, Awake, Syncing;
        bool failed;

        (MethodInfo?,Type?) Resolve(string name, bool contact)
        {
            var flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            Type? payload = name.StartsWith("OnTrigger",StringComparison.Ordinal) ? typeof(U.Collider) : typeof(U.Collision);
            for (Type? type=Script.GetType(); type!=null && type!=typeof(Behaviour); type=type.BaseType)
            {
                if (contact)
                    foreach (var arg in new[] { typeof(GameObject), payload, typeof(U.GameObject) })
                        if (type.GetMethod(name,flags,null,[arg],null) is { } method) return (method,arg);
                if (type.GetMethod(name,flags,null,Type.EmptyTypes,null) is { } empty) return (empty,null);
            }
            return (null,null);
        }

        public void Call(string method, GameObject? other = null)
        {
            if (failed && method is not ("OnDestroy" or "OnDisable")) return;
            try
            {
                if (!methods.TryGetValue(method, out var info))
                    methods[method] = info = Resolve(method,other!=null);
                if (info.Method == null) return;
                object?[]? args = null;
                if (info.Arg != null && other != null)
                {
                    object? arg = other;
                    if (info.Arg == typeof(U.GameObject)) arg = U.GameObject.Wrap(other);
                    if (info.Arg == typeof(U.Collider)) arg = U.GameObject.Wrap(other).GetComponent<U.Collider>();
                    if (info.Arg == typeof(U.Collision)) arg = new U.Collision(U.GameObject.Wrap(other));
                    args = [arg];
                }
                if (info.Method.Invoke(Script,args) is IEnumerator job) Script.StartCoroutine(job);
            }
            catch (Exception e)
            {
                failed = true;
                Debug.Log($"{Spec.ClassName}.{method}  ·  {e.GetBaseException().Message}");
            }
        }
    }
    readonly List<Instance> instances = [];
    readonly Dictionary<ScriptComponent, Instance> lookup = [];
    readonly Dictionary<GameObject,List<Instance>> byOwner = [];
    readonly HashSet<GameObject> present = [];
    readonly List<IGamePlugin> plugins = [];
    readonly List<(U.Object Target, float At)> pending = [];
    readonly List<ScriptReferences.Assignment> references = [];
    Scene? scene;
    internal Networking.NetworkManager? Network;
    ScriptLibrary? library;
    internal Type? AssetType(string name) => library?.AssetTypes.GetValueOrDefault(name);
    bool stopping;
    internal bool HasScripts => instances.Count != 0;
    internal Behaviour? Lookup(ScriptComponent spec) => lookup.GetValueOrDefault(spec)?.Script;

    Instance Attach(GameObject owner, ScriptComponent spec, Behaviour script)
    {
        script.Bind(scene!, owner, spec, this);
        var item = new Instance(script, spec);
        instances.Add(item); lookup.Add(spec,item);
        if (!byOwner.TryGetValue(owner,out var list)) byOwner[owner] = list = [];
        list.Add(item);
        return item;
    }
    void AttachScripts(GameObject owner)
    {
        if (library == null) return;
        foreach (var spec in owner.Components.OfType<ScriptComponent>().ToArray())
        {
            if (lookup.ContainsKey(spec)) continue;
            if (library.ScriptType(spec.ClassName) is { } type) new Installation(owner,this).Install(type, spec);
            else Debug.Log("缺少脚本 " + spec.ClassName);
        }
    }
    internal void AttachTree(GameObject root, Action? beforeAwake = null)
    {
        if (scene == null || stopping) return;
        AttachScripts(root);
        foreach (var child in scene.DescendantsOf(root).ToArray()) AttachScripts(child);
        ScriptReferences.Bind(scene,this,references);
        beforeAwake?.Invoke();
        RefreshTree(root);
    }
    internal void DetachScene(HashSet<GameObject> removed)
    {
        foreach (var item in instances.ToArray())
            if (removed.Contains(item.Script.gameObject)) Detach(item);
        instances.RemoveAll(item => item.Script.Destroyed);
        pending.RemoveAll(x => x.Target is U.GameObject g ? removed.Contains(g.Raw)
            : x.Target is U.Component c && removed.Contains(c.gameObject.Raw));
    }
    internal void AttachScene(GameObject[] added)
    {
        if (scene == null || stopping) return;
        int first = instances.Count;
        foreach (var obj in added) AttachScripts(obj);
        ScriptReferences.Bind(scene,this,references);
        for (int i=first; i<instances.Count; i++) Sync(instances[i],awakeOnly:true);
        for (int i=first; i<instances.Count; i++) Sync(instances[i]);
    }
    public void Bind(Scene scene, ScriptLibrary? library)
    {
        var network = this.scene != null ? Network : null;
        network?.Reset();
        Stop();
        this.scene = scene;
        this.library = library;
        if (library == null) { network?.Configure(); return; }
        library.Initialize(false);
        foreach (var owner in scene.Objects.ToArray()) AttachScripts(owner);
        ScriptReferences.Bind(scene,this,references);
        foreach (var name in library.Plugins)
            try
            {
                var plugin = library.Plugin(name);
                plugin.OnLoad(scene); plugins.Add(plugin);
            }
            catch (Exception e) { Debug.Log(e.GetBaseException().Message); }
        for (int i=0; i<instances.Count; i++) Sync(instances[i],awakeOnly:true);
        for (int i=0; i<instances.Count; i++) Sync(instances[i]);
        library.Initialize(true);
        if (PlaySession.Current?.Scene == scene) PlaySession.Current.Scenes?.Initial();
        StartReady();
        network?.Configure();
    }
    static void Sync(Instance item, bool awakeOnly=false)
    {
        if (item.Syncing || item.Script.Destroyed) return;
        item.Syncing = true;
        try
        {
            var owner = item.Script.gameObject;
            if (owner.ActiveInHierarchy && !item.Awake) { item.Awake = true; item.Call("Awake"); }
            if (awakeOnly) return;
            bool active = item.Spec.Enabled && owner.ActiveInHierarchy;
            if (active != item.Active)
            {
                item.Active = active;
                item.Call(active ? "OnEnable" : "OnDisable");
            }
            if (!owner.ActiveInHierarchy) item.Script.StopAllCoroutines();
        }
        finally { item.Syncing = false; }
    }
    internal void RefreshTree(GameObject root)
    {
        if (stopping) return;
        for (int i=0; i<instances.Count; i++)
        {
            var item = instances[i];
            for (var obj=item.Script.gameObject; obj!=null; obj=obj.Parent)
                if (obj==root) { Sync(item); break; }
        }
    }
    internal void StartReady()
    {
        for (int i=0, count=instances.Count; i<count; i++)
        {
            var item = instances[i];
            if (item.Active && !item.Started && item.Spec.Enabled && item.Script.gameObject.ActiveInHierarchy)
            { item.Started = true; item.Call("Start"); }
        }
    }
    void Detach(Instance item)
    {
        var script = item.Script;
        if (script.Destroyed) return;
        script.Destroyed = true;
        if (item.Active) { item.Active = false; item.Call("OnDisable"); }
        script.StopAllCoroutines();
        if (item.Awake) item.Call("OnDestroy");
        lookup.Remove(item.Spec);
        var group = byOwner[script.gameObject];
        group.Remove(item);
        if (group.Count == 0) byOwner.Remove(script.gameObject);
        script.Runtime = null;
    }
    void SyncAll()
    {
        bool index = instances.Count >= 8;
        if (index) { present.Clear(); present.UnionWith(scene!.Objects); }
        for (int i=0,count=instances.Count; i<count; i++)
        {
            var item = instances[i];
            var owner = item.Script.gameObject;
            if (!owner.Components.Contains(item.Spec) || !(index ? present.Contains(owner) : scene!.Objects.Contains(owner))) Detach(item);
            else Sync(item);
        }
        instances.RemoveAll(static i=>i.Script.Destroyed);
        if (present.Count > 0) present.Clear();
    }
    public void Event(string name, GameObject? owner=null, GameObject? other=null)
    {
        if (name == "Update")
        {
            SyncAll();
            StartReady();
            for (int i = plugins.Count - 1; i >= 0; i--)
                try { plugins[i].OnFrame(Time.deltaTime); }
                catch (Exception e) { Debug.Log(e.GetBaseException().Message); plugins.RemoveAt(i); }
        }
        var targets = instances;
        if (owner != null && !byOwner.TryGetValue(owner,out targets)) return;
        for (int i=0, count=targets.Count; i<count; i++)
        {
            var item=targets[i];
            if (item.Active && item.Started && item.Spec.Enabled &&
                item.Script.gameObject.ActiveInHierarchy) item.Call(name,other);
        }
    }
    internal void Jobs(string phase)
    {
        for (int i=0,count=instances.Count;i<count;i++)
        {
            var script=instances[i].Script;
            if (!script.Destroyed && script.gameObject.ActiveInHierarchy)
                try { script.StepJobs(phase); }
                catch (Exception ex) { Debug.Log(ex.GetBaseException().Message); }
        }
    }
    internal void ScheduleDestroy(U.Object obj, float delay)
    {
        if (!stopping) pending.Add((obj,Time.time + Math.Max(delay,0)));
    }
    internal void EndFrame()
    {
        if (scene==null) return;
        Jobs("End");
        if (pending.Count==0) return;
        for (int i=pending.Count-1;i>=0;i--)
        {
            var (target,at)=pending[i];
            if (at>Time.time) continue;
            pending.RemoveAt(i);
            if (target is U.GameObject game && scene.Objects.Contains(game.Raw))
            {
                var children=scene.DescendantsOf(game.Raw).ToArray();
                if (scene.RemoveTree(game.Raw))
                {
                    game.Removed=true;
                    foreach (var child in children) U.GameObject.Wrap(child).Removed=true;
                }
            }
            else if (target is U.Component component && (component.Backing ?? component.Spec) is { } spec)
                component.gameObject.Raw.Components.Remove(spec);
        }
        SyncAll();
    }
    public void Stop()
    {
        stopping=true;
        foreach (var item in instances) Detach(item);
        instances.Clear(); lookup.Clear(); byOwner.Clear(); present.Clear(); pending.Clear(); references.Clear();
        foreach (var extension in plugins)
            try { extension.OnUnload(); } catch (Exception e) { Debug.Log(e.Message); }
        plugins.Clear(); library=null; scene=null; stopping=false;
    }
}
