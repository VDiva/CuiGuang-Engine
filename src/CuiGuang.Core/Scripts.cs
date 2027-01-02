using System.Collections;
using System.Collections.Concurrent;
using System.Globalization;
using System.Linq.Expressions;
using CuiGuang.Runtime;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json;

namespace CuiGuang.Core;

public sealed class ScriptComponent : GameComponent
{
    public string ClassName { get; set; } = "";
    public string AssetPath { get; set; } = "";
    public Dictionary<string, string> Fields { get; set; } = [];
    public override Component Clone() => new ScriptComponent
    {
        Enabled = Enabled, ClassName = ClassName, AssetPath = AssetPath, Fields = new(Fields), ScriptId = ScriptId
    };
}

public sealed record ScriptField(string Name, Type Type, object Value);

public sealed class ScriptLibrary : IDisposable
{
    // Never cache user ALC types in a static JsonSerializerOptions instance.
    static readonly JsonSerializerOptions PrimitiveOptions = new()
    {
        IncludeFields = true, IgnoreReadOnlyProperties = true, PropertyNameCaseInsensitive = true
    };

    readonly AssemblyLoadContext loadContext = new("CuiGuang.Project", isCollectible: true);
    readonly Dictionary<string, Type> types = [];
    readonly Dictionary<string, string?> shortNames = new(StringComparer.Ordinal);
    JsonSerializerOptions? options = new()
    {
        IncludeFields = true, IgnoreReadOnlyProperties = true, PropertyNameCaseInsensitive = true
    };
    readonly List<(int Phase, MethodInfo Method)> initializers = [];
    readonly string[] pluginDirs;
    Assembly? projectAssembly;
    internal readonly Dictionary<string, Type> AssetTypes = new(StringComparer.Ordinal);

    public ScriptLibrary(byte[] assembly) : this(assembly, null, null) { }

    public ScriptLibrary(byte[] assembly, byte[]? symbols, IEnumerable<string>? pluginDirectories = null)
    {
        pluginDirs = pluginDirectories?.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() ?? [];
        try
        {
            loadContext.Resolving += ResolvePlugin;
            LoadProject(assembly, symbols);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    void LoadProject(byte[] assembly, byte[]? symbols)
    {
        using var stream = new MemoryStream(assembly, writable: false);
        Assembly loaded;
        if (symbols is { Length: > 0 })
        {
            using var pdbStream = new MemoryStream(symbols, writable: false);
            loaded = loadContext.LoadFromStream(stream, pdbStream);
        }
        else
        {
            loaded = loadContext.LoadFromStream(stream);
        }
        // GetTypes() can resolve base classes or interfaces from project dependencies.
        projectAssembly = loaded;
        foreach (var t in loaded.GetTypes())
        {
            if (typeof(DataAsset).IsAssignableFrom(t) && !t.IsAbstract && !t.ContainsGenericParameters)
                AssetTypes[t.FullName!] = t;
            foreach (var method in t.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                if (!method.ContainsGenericParameters && method.GetParameters().Length == 0 &&
                    method.GetCustomAttribute<RuntimeInitializeOnLoadMethodAttribute>() is { } attr)
                    initializers.Add(((int)attr.loadType, method));
            if (!t.IsVisible && !typeof(Behaviour).IsAssignableFrom(t)) continue;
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

    public static string PluginResourceName(string assemblyName) =>
        "CuiGuang.Plugins." + assemblyName.ToUpperInvariant() + ".dll";

    Assembly? ResolvePlugin(AssemblyLoadContext context, AssemblyName name)
    {
        if (string.IsNullOrEmpty(name.Name)) return null;
        using var embedded = projectAssembly?.GetManifestResourceStream(PluginResourceName(name.Name));
        if (embedded != null) return context.LoadFromStream(embedded);
        // Only explicit external hosts can additionally supply loose dependency directories.
        if (name.Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
        string fileName = name.Name + ".dll";
        foreach (var dir in pluginDirs)
        {
            string candidate = Path.Combine(dir, fileName);
            if (!File.Exists(candidate) || (File.GetAttributes(candidate) & FileAttributes.ReparsePoint) != 0)
                continue;
            try
            {
                using var ms = new MemoryStream(File.ReadAllBytes(candidate), writable: false);
                return context.LoadFromStream(ms);
            }
            catch (Exception ex) when (ex is BadImageFormatException or IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
        return null;
    }

    internal void Initialize(bool afterScene)
    {
        foreach (var (phase, method) in initializers.OrderBy(i => i.Phase))
        {
            if ((phase == (int)RuntimeInitializeLoadType.AfterSceneLoad) != afterScene) continue;
            try { method.Invoke(null, null); }
            catch (Exception e) { Debug.Log(ScriptRuntime.FormatError(e)); }
        }
    }
    public IEnumerable<string> Classes => types.Where(p => typeof(Behaviour).IsAssignableFrom(p.Value)).Select(p => p.Key);
    public IEnumerable<string> Plugins => types.Where(p => typeof(IGamePlugin).IsAssignableFrom(p.Value)).Select(p => p.Key);
    public static string Reference(GameObject target, bool transform = false)
        => (transform ? "@t:" : "@g:") + (target.ScriptId ??= Guid.NewGuid().ToString("N"));
    public static string Reference(Component target)
        => "@c:" + (target.ScriptId ??= Guid.NewGuid().ToString("N"));
    public bool Has(string name) => Resolve(name) != null;
    // Only these engine-owned behaviours may run when no project assembly was
    // loaded. This also covers a standalone scene and a script-free export.
    internal static Type? BuiltinType(string name) => name switch
    {
        "CuiGuang.LiveFlowPreset" or nameof(LiveFlowPreset) => typeof(LiveFlowPreset),
        "CuiGuang.LiveFlowBrush" or nameof(LiveFlowBrush) => typeof(LiveFlowBrush),
        "CuiGuang.LiveFlowDrift" or nameof(LiveFlowDrift) => typeof(LiveFlowDrift),
        _ => null
    };

    internal Type? ScriptType(string name) => Resolve(name) is { } key
        ? types.GetValueOrDefault(key) ?? BuiltinType(key) : null;
    internal static Type? ResolveType(ScriptLibrary? library, string name) =>
        library == null ? BuiltinType(name) : library.ScriptType(name);
    public string? Resolve(string name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        if (types.TryGetValue(name, out var type) && typeof(Behaviour).IsAssignableFrom(type)) return name;
        // A project may still ship the original package or a customized copy.
        if (shortNames.TryGetValue(name, out var project)) return project;
        return BuiltinType(name)?.FullName;
    }

    static JsonSerializerOptions OptionsForType(Type type) =>
        AssemblyLoadContext.GetLoadContext(type.Assembly)?.IsCollectible == true
            ? new JsonSerializerOptions { IncludeFields = true, IgnoreReadOnlyProperties = true, PropertyNameCaseInsensitive = true }
            : PrimitiveOptions;

    public static string Serialize(object? value) => value switch
    {
        null => "null",
        GameObject obj => Reference(obj),
        Transform transform => Reference(transform.Owner, true),
        Component component => Reference(component),
        Behaviour { Spec: { } spec } => Reference(spec),
        DataAsset { ResourcePath: { } path } => "@a:" + path,
        Behaviour or DataAsset => "null",
        Enum e => e.ToString("D"),
        _ when StructuredFields.Structured(value.GetType()) => StructuredFields.Write(value)!.ToJsonString(),
        _ => JsonSerializer.Serialize(value, value.GetType(), OptionsForType(value.GetType()))
    };
    internal IGamePlugin Plugin(string name) => (IGamePlugin)Activator.CreateInstance(types[name])!;

    // Runtime event sources outlive a script reload. Preserve callbacks from the host
    // and other libraries, but release both instance and static project callbacks.
    internal T? Detach<T>(T? callbacks) where T : Delegate
    {
        if (callbacks == null) return null;
        foreach (var item in callbacks.GetInvocationList())
            if (AssemblyLoadContext.GetLoadContext(item.Method.Module.Assembly) == loadContext ||
                item.Target is { } target && AssemblyLoadContext.GetLoadContext(target.GetType().Assembly) == loadContext)
                callbacks = (T?)Delegate.Remove(callbacks,item);
        return callbacks;
    }

    static IEnumerable<FieldInfo> Exposed(Type type) => StructuredFields.Fields(type);
    internal static Behaviour Instantiate(ScriptLibrary? library, ScriptComponent spec,
        List<ScriptReferences.Assignment>? pending = null)
    {
        if (ResolveType(library, spec.ClassName) is not { } t)
            throw new InvalidDataException("缺少脚本 " + spec.ClassName);
        var script = (Behaviour)Activator.CreateInstance(t)!;
        var serializerOptions = library?.options ?? PrimitiveOptions;
        foreach (var field in Exposed(t))
        {
            if (!spec.Fields.TryGetValue(field.Name, out var raw))
                foreach (var alias in field.GetCustomAttributes<FormerlySerializedAsAttribute>())
                    if (spec.Fields.TryGetValue(alias.oldName, out raw)) break;
            if (ScriptReferences.Supported(field.FieldType) || pending != null && StructuredFields.Structured(field.FieldType))
            {
                if (raw != null) pending?.Add(new(spec, field, raw.Trim()));
                continue;
            }
            if (raw != null)
                try
                {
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
                        using var parsed = JsonDocument.Parse(raw);
                        value = StructuredFields.Read(field.FieldType, parsed.RootElement);
                    }
                    else value = JsonSerializer.Deserialize(raw, field.FieldType, serializerOptions);
                    if (!StructuredFields.IsFinite(value)) throw new JsonException();
                    field.SetValue(script, value);
                }
                catch (Exception e) when (e is JsonException or FormatException or OverflowException or ArgumentException or InvalidOperationException)
                { Debug.Log("已恢复字段默认值  ·  " + spec.ClassName + "." + field.Name); }
        }
        return script;
    }
    public IEnumerable<ScriptField> Inspect(ScriptComponent spec) => Inspect(Instantiate(this, spec));

    internal static IEnumerable<ScriptField> Inspect(Behaviour script)
    {
        // The classic inspector edits values only, not scene references.
        return Exposed(script.GetType()).Where(f => !f.IsDefined(typeof(HideInInspector))
            && !ScriptReferences.Supported(f.FieldType)).Select(f =>
        {
            var value = f.GetValue(script) ?? "";
            // Reuse the inspector's existing XYZ editor and accept both x and X in scene JSON.
            return new ScriptField(f.Name, f.FieldType, value);
        });
    }
    public void Dispose()
    {
        loadContext.Resolving -= ResolvePlugin;
        projectAssembly = null;
        types.Clear();
        shortNames.Clear();
        initializers.Clear();
        AssetTypes.Clear();
        options = null;
        loadContext.Unload();
    }
}

public readonly record struct Collision(GameObject Other)
{
    public ColliderComponent? Collider => Other.Get<ColliderComponent>();
    public RigidBodyComponent? Body => Other.Get<RigidBodyComponent>();
}

public sealed partial class ScriptRuntime
{
    static readonly ConditionalWeakTable<Type, ScriptTypeHooks> typeHooks = new();
    static readonly MethodInfo startCoroutineMethod = typeof(ScriptRuntime).GetMethod(nameof(StartIfCoroutine), BindingFlags.Static | BindingFlags.NonPublic)!;
    static readonly MethodInfo startObjectCoroutineMethod = typeof(ScriptRuntime).GetMethod(nameof(StartIfObjectCoroutine), BindingFlags.Static | BindingFlags.NonPublic)!;
    static readonly MethodInfo wrapColliderMethod = typeof(ScriptRuntime).GetMethod(nameof(WrapCollider), BindingFlags.Static | BindingFlags.NonPublic)!;
    static readonly MethodInfo wrapCollisionMethod = typeof(ScriptRuntime).GetMethod(nameof(WrapCollision), BindingFlags.Static | BindingFlags.NonPublic)!;

    static void StartIfCoroutine(Behaviour script, IEnumerator? job)
    {
        if (job != null) script.StartCoroutine(job);
    }

    static void StartIfObjectCoroutine(Behaviour script, object? result)
    {
        if (result is IEnumerator job) script.StartCoroutine(job);
    }

    static ColliderComponent? WrapCollider(GameObject other) => other.Get<ColliderComponent>();
    static Collision WrapCollision(GameObject other) => new(other);
    static Collision2D WrapCollision2D(GameObject other, Collider2DComponent? collider) => new(other, collider);

    internal static string FormatError(Exception ex)
    {
        var root = ex is TargetInvocationException tie && tie.InnerException != null
            ? tie.InnerException
            : ex.GetBaseException();
        return string.IsNullOrWhiteSpace(root.StackTrace)
            ? $"{root.GetType().Name}: {root.Message}"
            : $"{root.GetType().Name}: {root.Message}\n{root.StackTrace}";
    }

    sealed class ScriptTypeHooks
    {
        readonly Type scriptType;
        public readonly Action<Behaviour>? Awake;
        public readonly Action<Behaviour>? OnEnable;
        public readonly Action<Behaviour>? Start;
        public readonly FrameHook FixedUpdate;
        public readonly FrameHook Update;
        public readonly FrameHook LateUpdate;
        public readonly Action<Behaviour>? OnDisable;
        public readonly Action<Behaviour>? OnDestroy;
        public readonly Action<Behaviour>? OnApplicationQuit;
        public readonly Action<Behaviour, GameObject>? OnCollisionEnter;
        public readonly Action<Behaviour, GameObject>? OnCollisionStay;
        public readonly Action<Behaviour, GameObject>? OnCollisionExit;
        public readonly Action<Behaviour, GameObject>? OnTriggerEnter;
        public readonly Action<Behaviour, GameObject>? OnTriggerStay;
        public readonly Action<Behaviour, GameObject>? OnTriggerExit;
        readonly ConcurrentDictionary<(string Name, bool Contact), Action<Behaviour, GameObject?, Collider2DComponent?>?> dynamicHooks = new();

        public ScriptTypeHooks(Type type)
        {
            scriptType = type;
            Awake = CompileNoArg(type, "Awake");
            OnEnable = CompileNoArg(type, "OnEnable");
            Start = CompileNoArg(type, "Start");
            FixedUpdate = CompileFrame(type, "FixedUpdate");
            Update = CompileFrame(type, "Update");
            LateUpdate = CompileFrame(type, "LateUpdate");
            OnDisable = CompileNoArg(type, "OnDisable");
            OnDestroy = CompileNoArg(type, "OnDestroy");
            OnApplicationQuit = CompileNoArg(type, "OnApplicationQuit");
            OnCollisionEnter = CompileContact(type, "OnCollisionEnter");
            OnCollisionStay = CompileContact(type, "OnCollisionStay");
            OnCollisionExit = CompileContact(type, "OnCollisionExit");
            OnTriggerEnter = CompileContact(type, "OnTriggerEnter");
            OnTriggerStay = CompileContact(type, "OnTriggerStay");
            OnTriggerExit = CompileContact(type, "OnTriggerExit");
        }

        static (MethodInfo? Method, Type? Arg) FindMethod(Type scriptType, string name, bool contact)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            bool trigger = name.StartsWith("OnTrigger", StringComparison.Ordinal);
            Type payload = name.EndsWith("2D", StringComparison.Ordinal)
                ? trigger ? typeof(Collider2DComponent) : typeof(Collision2D)
                : trigger ? typeof(ColliderComponent) : typeof(Collision);
            for (Type? type = scriptType; type != null && type != typeof(Behaviour); type = type.BaseType)
            {
                if (contact)
                    foreach (var arg in new[] { typeof(GameObject), payload })
                        if (type.GetMethod(name, flags, null, [arg], null) is { } method) return (method, arg);
                if (type.GetMethod(name, flags, null, Type.EmptyTypes, null) is { } empty) return (empty, null);
            }
            return (null, null);
        }

        static Expression WrapReturn(ParameterExpression target, MethodCallExpression call, Type returnType)
        {
            if (returnType == typeof(void)) return call;
            if (typeof(IEnumerator).IsAssignableFrom(returnType))
                return Expression.Call(startCoroutineMethod, target, Expression.Convert(call, typeof(IEnumerator)));
            if (returnType.IsValueType)
                return Expression.Block(call, Expression.Empty());
            return Expression.Call(startObjectCoroutineMethod, target, Expression.Convert(call, typeof(object)));
        }

        static FrameHook CompileFrame(Type type, string name)
        {
            var (method, _) = FindMethod(type, name, contact: false);
            if (method == null) return default;
            return Motion.From(method) is { } motion ? new(null, motion) :
                new(CompileNoArg(method), null, BehaviourKernelAttribute.Find(method));
        }

        static Action<Behaviour>? CompileNoArg(Type scriptType, string name) =>
            CompileNoArg(FindMethod(scriptType, name, contact: false).Method);

        internal static Action<Behaviour>? CompileNoArg(MethodInfo? method)
        {
            if (method == null) return null;
            var target = Expression.Parameter(typeof(Behaviour), "target");
            var call = Expression.Call(Expression.Convert(target, method.DeclaringType!), method);
            var body = WrapReturn(target, call, method.ReturnType);
            return Expression.Lambda<Action<Behaviour>>(body, target).Compile();
        }

        static Action<Behaviour, GameObject>? CompileContact(Type scriptType, string name)
        {
            var (method, argType) = FindMethod(scriptType, name, contact: true);
            if (method == null) return null;
            var target = Expression.Parameter(typeof(Behaviour), "target");
            var other = Expression.Parameter(typeof(GameObject), "other");
            var instance = Expression.Convert(target, method.DeclaringType!);
            MethodCallExpression call;
            if (argType == null)
            {
                call = Expression.Call(instance, method);
            }
            else
            {
                Expression converted = argType == typeof(GameObject) ? other
                    : argType == typeof(ColliderComponent) ? Expression.Call(wrapColliderMethod, other)
                    : Expression.Call(wrapCollisionMethod, other);
                call = Expression.Call(instance, method, converted);
            }
            var body = WrapReturn(target, call, method.ReturnType);
            return Expression.Lambda<Action<Behaviour, GameObject>>(body, target, other).Compile();
        }

        public Action<Behaviour, GameObject?, Collider2DComponent?>? ResolveDynamic(string name, bool hasOther) =>
            dynamicHooks.GetOrAdd((name, hasOther), key =>
            {
                var (method, argType) = FindMethod(scriptType, key.Name, key.Contact);
                if (method == null) return null;
                var target = Expression.Parameter(typeof(Behaviour), "target");
                var other = Expression.Parameter(typeof(GameObject), "other");
                var collider = Expression.Parameter(typeof(Collider2DComponent), "collider");
                var instance = Expression.Convert(target, method.DeclaringType!);
                MethodCallExpression call;
                if (argType == null)
                {
                    call = Expression.Call(instance, method);
                }
                else
                {
                    Expression converted = argType == typeof(GameObject) ? other
                        : argType == typeof(Collider2DComponent) ? collider
                        : argType == typeof(Collision2D) ? Expression.Call(typeof(ScriptRuntime), nameof(WrapCollision2D), null, other, collider)
                        : argType == typeof(ColliderComponent) ? Expression.Call(wrapColliderMethod, other)
                        : Expression.Call(wrapCollisionMethod, other);
                    call = Expression.Call(instance, method, converted);
                }
                var body = WrapReturn(target, call, method.ReturnType);
                return Expression.Lambda<Action<Behaviour, GameObject?, Collider2DComponent?>>(body, target, other, collider).Compile();
            });
    }

    sealed class Instance(Behaviour script, ScriptComponent spec)
    {
        public readonly Behaviour Script = script;
        public readonly ScriptComponent Spec = spec;
        public readonly ScriptTypeHooks Hooks = typeHooks.GetValue(script.GetType(), static t => new ScriptTypeHooks(t));
        public int Row;
        public ref Lifecycle State => ref Script.Runtime!.lifecycle[Row];
        public bool Ready => !Script.Destroyed && State.Active && State.Started && Spec.Enabled && Script.gameObject.ActiveInHierarchy;

        public void Fail(string method, Exception error)
        {
            if (!Script.Destroyed) State.Failed = true;
            Debug.Log($"{Spec.ClassName}.{method}  ·  {FormatError(error)}");
        }

        public void Call(string method, GameObject? other = null, Collider2DComponent? collider = null)
        {
            if (State.Failed && method is not ("OnDestroy" or "OnDisable")) return;
            var hooks = Hooks;
            try
            {
                if (other == null)
                {
                    switch (method)
                    {
                        case "Update": hooks.Update.Call(Script); return;
                        case "FixedUpdate": hooks.FixedUpdate.Call(Script); return;
                        case "LateUpdate": hooks.LateUpdate.Call(Script); return;
                        case "Awake": hooks.Awake?.Invoke(Script); return;
                        case "OnEnable": hooks.OnEnable?.Invoke(Script); return;
                        case "Start": hooks.Start?.Invoke(Script); return;
                        case "OnDisable": hooks.OnDisable?.Invoke(Script); return;
                        case "OnDestroy": hooks.OnDestroy?.Invoke(Script); return;
                        case "OnApplicationQuit": hooks.OnApplicationQuit?.Invoke(Script); return;
                    }
                }
                else
                {
                    switch (method)
                    {
                        case "OnCollisionEnter": hooks.OnCollisionEnter?.Invoke(Script, other); return;
                        case "OnCollisionStay": hooks.OnCollisionStay?.Invoke(Script, other); return;
                        case "OnCollisionExit": hooks.OnCollisionExit?.Invoke(Script, other); return;
                        case "OnTriggerEnter": hooks.OnTriggerEnter?.Invoke(Script, other); return;
                        case "OnTriggerStay": hooks.OnTriggerStay?.Invoke(Script, other); return;
                        case "OnTriggerExit": hooks.OnTriggerExit?.Invoke(Script, other); return;
                    }
                }
                hooks.ResolveDynamic(method, other != null)?.Invoke(Script, other, collider);
            }
            catch (Exception e) { Fail(method, e); }
        }
    }
    readonly List<Instance> instances = [];
    readonly Dictionary<ScriptComponent, Instance> lookup = [];
    readonly Dictionary<GameObject, List<Instance>> byOwner = [];
    readonly HashSet<GameObject> present = [];
    readonly List<IGamePlugin> plugins = [];
    readonly List<(object Target, float At)> pending = [];
    readonly List<ScriptReferences.Assignment> references = [];
    Scene? scene;
    internal Networking.NetworkManager? Network;
    ScriptLibrary? library;
    internal Type? AssetType(string name) => library?.AssetTypes.GetValueOrDefault(name);
    bool stopping;
    int syncedStructureVersion = -1;
    int syncedObjectCount = -1;
    long syncedHierarchyVersion = -1;
    bool structureDirty = true;
    internal bool HasScripts => instances.Count != 0;
    internal Behaviour? Lookup(ScriptComponent spec) => lookup.GetValueOrDefault(spec)?.Script;

    static FieldInfo? InspectorField(Behaviour script, string name) =>
        StructuredFields.Fields(script.GetType()).FirstOrDefault(f => f.Name == name && !f.IsDefined(typeof(HideInInspector)));

    /// <summary>Read the live value without constructing another behaviour or changing its serialized defaults.</summary>
    public bool TryReadField(ScriptComponent spec, string name, out string raw)
    {
        raw = "";
        if (Lookup(spec) is not { } script || InspectorField(script, name) is not { } field) return false;
        try
        {
            raw = ScriptLibrary.Serialize(field.GetValue(script));
            return true;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or NotSupportedException)
        {
            // A running script can produce non-finite values or cyclic data.
            return false;
        }
    }

    /// <summary>Apply one serialized inspector field in place, preserving other live values and lifecycle state.</summary>
    public void ApplyField(ScriptComponent spec, string name, string raw)
    {
        if (Lookup(spec) is { } script)
        {
            var field = InspectorField(script, name) ?? throw new InvalidDataException("脚本字段已改变。");
            ScriptReferences.Bind(scene!, this, [new(spec, field, raw.Trim())], strict: true);
        }
        spec.Fields[name] = raw;
    }

    Instance Attach(GameObject owner, ScriptComponent spec, Behaviour script)
    {
        script.Bind(scene!, owner, spec, this);
        var item = new Instance(script, spec);
        Register(item);
        lookup.Add(spec, item);
        if (!byOwner.TryGetValue(owner, out var list)) byOwner[owner] = list = [];
        list.Add(item);
        structureDirty = true;
        return item;
    }
    void AttachScripts(GameObject owner)
    {
        if (owner.Components.Count == 0) return;
        foreach (var spec in owner.Components.OfType<ScriptComponent>().ToArray())
        {
            if (lookup.ContainsKey(spec)) continue;
            if (ScriptLibrary.ResolveType(library, spec.ClassName) is { } type) new Installation(owner, this).Install(type, spec);
            else if (library != null) Debug.Log("缺少脚本 " + spec.ClassName);
        }
    }
    internal void AttachTree(GameObject root, Action? beforeAwake = null)
    {
        if (scene == null || stopping) return;
        AttachScripts(root);
        foreach (var child in scene.DescendantsOf(root).ToArray()) AttachScripts(child);
        ScriptReferences.Bind(scene, this, references);
        beforeAwake?.Invoke();
        RefreshTree(root);
        structureDirty = true;
    }
    internal void DetachScene(HashSet<GameObject> removed, bool compact = true)
    {
        foreach (var item in instances.ToArray())
            if (removed.Contains(item.Script.gameObject)) Detach(item);
        // A window can close inside a script callback. Preserve active iteration indices until SyncAll.
        if (compact) Compact();
        pending.RemoveAll(x => x.Target is GameObject g ? removed.Contains(g)
            : x.Target is Component c && removed.Any(owner => owner.Components.Contains(c)));
        structureDirty = true;
    }
    internal void AttachScene(GameObject[] added)
    {
        if (scene == null || stopping) return;
        int first = instances.Count;
        foreach (var obj in added) AttachScripts(obj);
        ScriptReferences.Bind(scene, this, references);
        for (int i = first; i < instances.Count; i++) Sync(instances[i], awakeOnly: true);
        for (int i = first; i < instances.Count; i++) Sync(instances[i]);
        structureDirty = true;
    }
    public void Bind(Scene scene, ScriptLibrary? library) => Bind(scene, library, configureNetwork: true);

    internal void Bind(Scene scene, ScriptLibrary? library, bool configureNetwork)
    {
        var network = configureNetwork && this.scene != null ? Network : null;
        network?.Reset();
        Stop();
        this.scene = scene;
        this.library = library;
        structureDirty = true;
        library?.Initialize(false);
        foreach (var owner in scene.Objects.ToArray()) AttachScripts(owner);
        if (library == null && instances.Count == 0) { network?.Configure(); return; }
        ScriptReferences.Bind(scene, this, references);
        foreach (var name in library?.Plugins ?? [])
            try
            {
                var plugin = library!.Plugin(name);
                plugin.OnLoad(scene); plugins.Add(plugin);
            }
            catch (Exception e) { Debug.Log(FormatError(e)); }
        for (int i = 0; i < instances.Count; i++) Sync(instances[i], awakeOnly: true);
        for (int i = 0; i < instances.Count; i++) Sync(instances[i]);
        library?.Initialize(true);
        if (PlaySession.Current?.Scene == scene) PlaySession.Current.Scenes?.Initial();
        StartReady();
        network?.Configure();
    }
    static void Sync(Instance item, bool awakeOnly = false)
    {
        if (item.Script.Destroyed || item.State.Syncing) return;
        item.State.Syncing = true;
        try
        {
            var owner = item.Script.gameObject;
            if (owner.ActiveInHierarchy && !item.State.Awake) { item.State.Awake = true; item.Call("Awake"); }
            if (awakeOnly || item.Script.Destroyed) return;
            bool active = item.Spec.Enabled && owner.ActiveInHierarchy;
            if (active && !item.State.Started) item.Script.Runtime!.startsPending = true;
            if (active != item.State.Active)
            {
                item.State.Active = active;
                item.Call(active ? "OnEnable" : "OnDisable");
            }
            if (!owner.ActiveInHierarchy) item.Script.StopAllCoroutines();
        }
        finally { if (!item.Script.Destroyed) item.State.Syncing = false; }
    }
    internal void RefreshTree(GameObject root)
    {
        if (stopping) return;
        for (int i = 0; i < instances.Count; i++)
        {
            var item = instances[i];
            for (var obj = item.Script.gameObject; obj != null; obj = obj.Parent)
                if (obj == root) { Sync(item); break; }
        }
    }
    internal void StartReady()
    {
        if (!startsPending) return;
        startsPending = false;
        for (int i = 0, count = instances.Count; i < count; i++)
        {
            var item = instances[i];
            if (!item.Script.Destroyed && item.State.Active && !item.State.Started && item.Spec.Enabled && item.Script.gameObject.ActiveInHierarchy)
            { item.State.Started = true; item.Call("Start"); }
        }
    }
    void Detach(Instance item)
    {
        var script = item.Script;
        if (script.Destroyed) return;
        script.Destroyed = true;
        if (item.State.Active) { item.State.Active = false; item.Call("OnDisable"); }
        script.StopAllCoroutines();
        if (item.State.Awake) item.Call("OnDestroy");
        lookup.Remove(item.Spec);
        if (byOwner.TryGetValue(script.gameObject, out var group))
        {
            group.Remove(item);
            if (group.Count == 0) byOwner.Remove(script.gameObject);
        }
        script.Runtime = null;
        structureDirty = true;
    }
    void SyncAll()
    {
        if (scene == null) return;
        int structVer = scene.StructureVersion;
        int objCount = scene.Objects.Count;
        long hierVer = GameObject.HierarchyStateVersion;
        bool structureChanged = structureDirty || structVer != syncedStructureVersion || objCount != syncedObjectCount;
        if (!structureChanged && hierVer == syncedHierarchyVersion) return;

        structureDirty = false;
        syncedStructureVersion = structVer;
        syncedObjectCount = objCount;
        syncedHierarchyVersion = hierVer;

        if (structureChanged)
        {
            bool index = instances.Count >= 8;
            if (index) { present.Clear(); present.UnionWith(scene.Objects); }
            for (int i = 0, count = instances.Count; i < count; i++)
            {
                var item = instances[i];
                var owner = item.Script.gameObject;
                if (!owner.Components.Contains(item.Spec) || !(index ? present.Contains(owner) : scene.Objects.Contains(owner)))
                    Detach(item);
                else
                    Sync(item);
            }
            Compact();
            if (present.Count > 0) present.Clear();
        }
        else
        {
            for (int i = 0, count = instances.Count; i < count; i++)
                Sync(instances[i]);
        }
    }
    public void Event(string name, GameObject? owner = null, GameObject? other = null) => Event(name, owner, other, null);
    internal void Event(string name, GameObject? owner, GameObject? other, Collider2DComponent? collider)
    {
        if (name == "FixedUpdate")
        {
            SyncAll();
        }
        else if (name == "Update")
        {
            SyncAll();
            StartReady();
            for (int i = plugins.Count - 1; i >= 0; i--)
                try { plugins[i].OnFrame(Time.deltaTime); }
                catch (Exception e) { Debug.Log(FormatError(e)); plugins.RemoveAt(i); }
        }
        if (owner == null && other == null)
        {
            switch (name)
            {
                case "FixedUpdate": fixedUpdate.Run(this); return;
                case "Update": update.Run(this); return;
                case "LateUpdate": lateUpdate.Run(this); return;
            }
        }
        var targets = instances;
        if (owner != null && !byOwner.TryGetValue(owner, out targets)) return;
        for (int i = 0, count = targets.Count; i < count; i++)
        {
            if (i >= targets.Count) break;
            var item = targets[i];
            if (item.Ready) item.Call(name, other, collider);
        }
    }
    internal void ScheduleDestroy(object obj, float delay)
    {
        if (!stopping) pending.Add((obj, Time.time + Math.Max(delay, 0)));
    }
    internal void EndFrame()
    {
        if (scene == null) return;
        Jobs("End");
        if (pending.Count == 0) return;
        bool mutated = false;
        for (int i = pending.Count - 1; i >= 0; i--)
        {
            var (target, at) = pending[i];
            if (at > Time.time) continue;
            pending.RemoveAt(i);
            if (target is GameObject game)
            {
                mutated |= scene.RemoveTree(game);
            }
            else if (target is Component component && scene.Objects.Any(o => o.Components.Remove(component)))
            {
                scene.NotifyStructureChanged();
                mutated = true;
            }
        }
        if (mutated)
        {
            structureDirty = true;
            SyncAll();
        }
    }
    public void Stop()
    {
        stopping = true;
        foreach (var item in instances.ToArray()) Detach(item);
        ClearSystems();
        BeginFrame();
        startsPending = false;
        instances.Clear(); lookup.Clear(); byOwner.Clear(); present.Clear(); pending.Clear(); references.Clear();
        foreach (var extension in plugins)
            try { extension.OnUnload(); } catch (Exception e) { Debug.Log(FormatError(e)); }
        plugins.Clear();
        if (library != null)
        {
            Input.RemoveListeners(library);
            SceneManager.RemoveListeners(library);
            Debug.Sink = library.Detach(Debug.Sink);
            if (scene != null)
            {
                if (PlaySession.Current is { } current && current.Scene == scene) current.RemoveListeners(library);
                foreach (var owner in scene.Objects)
                    foreach (var component in owner.Components)
                    {
                        if (component is HudComponent hud) hud.RemoveListeners(library);
                        if (component is VideoPlayerComponent video) video.RemoveListeners(library);
                    }
            }
        }
        if (scene != null && PlaySession.Current?.Scene == scene)
        {
            PlaySession.Current.ResetWindows();
            PlaySession.Current.Tweens.Clear();
            Resources.ClearScriptAssets();
        }
        library = null;
        scene = null;
        syncedStructureVersion = -1;
        syncedObjectCount = -1;
        syncedHierarchyVersion = -1;
        structureDirty = true;
        stopping = false;
    }
}
