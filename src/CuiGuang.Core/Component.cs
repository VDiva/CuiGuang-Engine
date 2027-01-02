using System.Numerics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace CuiGuang.Core;

[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ComponentDiscriminatorAttribute(string name) : Attribute
{
    public string Name { get; } = name;
}

/// <summary>
/// Dynamic polymorphic registry for <see cref="Component"/> subclasses.
/// Discovers all trusted engine components automatically while preserving every
/// legacy discriminator string and never resolving arbitrary .NET types.
/// </summary>
public static class ComponentRegistry
{
    static readonly object gate = new();
    static readonly Dictionary<Type, string> typeToName = new();
    static readonly Dictionary<string, Type> nameToType = new(StringComparer.Ordinal);
    static readonly HashSet<Assembly> scanned = new();
    static bool initialized;
    internal static int Version { get; private set; }

    static readonly Dictionary<string, string> LegacyNames = new(StringComparer.Ordinal)
    {
        ["CuiGuang.Core.RotateComponent"] = "rotate",
        ["CuiGuang.Core.BobComponent"] = "bob",
        ["CuiGuang.Core.ScriptComponent"] = "script",
        ["CuiGuang.Core.ColliderComponent"] = "collider",
        ["CuiGuang.Core.RigidBodyComponent"] = "body",
        ["CuiGuang.Core.CharacterComponent"] = "character",
        ["CuiGuang.Core.NavAgentComponent"] = "navigation",
        ["CuiGuang.Core.PickupComponent"] = "pickup",
        ["CuiGuang.Core.HudComponent"] = "hud",
        ["CuiGuang.Core.RectTransformComponent"] = "uiRect",
        ["CuiGuang.Core.CanvasComponent"] = "uiCanvas",
        ["CuiGuang.Core.UiControllerComponent"] = "uiController",
        ["CuiGuang.Core.AudioSourceComponent"] = "audio",
        ["CuiGuang.Core.VideoPlayerComponent"] = "video",
        ["CuiGuang.Core.ParticlesComponent"] = "particles",
        ["CuiGuang.Core.CameraFollowComponent"] = "follow",
        ["CuiGuang.Core.CameraProjectionComponent"] = "projection",
        ["CuiGuang.Core.AnimatorComponent"] = "animator",
        ["CuiGuang.Core.PointLightComponent"] = "point",
        ["CuiGuang.Core.SpotLightComponent"] = "spot",
        ["CuiGuang.Core.EnvironmentComponent"] = "environment",
        ["CuiGuang.Core.LodGroupComponent"] = "lod",
        ["CuiGuang.Core.VisualLogicComponent"] = "logic",
        ["CuiGuang.Core.LogicAssetsComponent"] = "logicAssets",
        ["CuiGuang.Core.TimelineComponent"] = "timeline",
        ["CuiGuang.Core.MaterialGraphComponent"] = "materialGraph",
        ["CuiGuang.Core.WorldKitComponent"] = "worldKit",
        ["CuiGuang.Core.RouteComponent"] = "splineRoute",
        ["CuiGuang.Core.ClimateComponent"] = "climate",
        ["CuiGuang.Networking.NetworkIdentity"] = "netIdentity",
        ["CuiGuang.Networking.NetworkTransform"] = "netTransform",
        ["CuiGuang.Networking.NetworkAnimator"] = "netAnimator",
        ["CuiGuang.Networking.NetworkRoomComponent"] = "netRoom",
        ["CuiGuang.Core.CameraComponent"] = "camera",
        ["CuiGuang.Core.LightComponent"] = "light",
        ["CuiGuang.Core.MeshRendererComponent"] = "meshRenderer",
    };

    static void EnsureInitialized()
    {
        if (initialized) return;
        lock (gate)
        {
            if (initialized) return;
            ScanAssemblyLocked(typeof(Component).Assembly);
            initialized = true;
        }
    }

    static string DefaultDiscriminator(Type type)
    {
        if (type.GetCustomAttribute<ComponentDiscriminatorAttribute>() is { } attr && !string.IsNullOrWhiteSpace(attr.Name))
            return attr.Name;
        if (type.FullName is { } full && LegacyNames.TryGetValue(full, out var legacy))
            return legacy;
        string name = type.Name;
        if (name.Length > "Component".Length && name.EndsWith("Component", StringComparison.Ordinal))
            name = name[..^"Component".Length];
        return char.ToLowerInvariant(name[0]) + name[1..];
    }

    static void RegisterLocked(Type type, string? discriminator)
    {
        if (type.IsAbstract || type.ContainsGenericParameters || !typeof(Component).IsAssignableFrom(type))
            return;
        if (typeToName.ContainsKey(type)) return;
        string key = string.IsNullOrWhiteSpace(discriminator) ? DefaultDiscriminator(type) : discriminator;
        if (nameToType.ContainsKey(key))
            key = type.FullName ?? type.Name;
        if (nameToType.TryAdd(key, type))
        {
            typeToName[type] = key;
            Version++;
        }
    }

    static void ScanAssemblyLocked(Assembly assembly)
    {
        if (!scanned.Add(assembly)) return;
        Type?[] types;
        try { types = assembly.GetTypes(); }
        catch (ReflectionTypeLoadException ex) { types = ex.Types; }
        // Register legacy-named types first so short names stay deterministic.
        foreach (var type in types)
            if (type is { IsAbstract: false, ContainsGenericParameters: false } &&
                typeof(Component).IsAssignableFrom(type) &&
                type.FullName is { } full && LegacyNames.ContainsKey(full))
                RegisterLocked(type, null);
        foreach (var type in types)
            if (type is { IsAbstract: false, ContainsGenericParameters: false } &&
                typeof(Component).IsAssignableFrom(type))
                RegisterLocked(type, null);
    }

    public static void Register<T>(string? discriminator = null) where T : Component =>
        Register(typeof(T), discriminator);

    public static void Register(Type type, string? discriminator = null)
    {
        ArgumentNullException.ThrowIfNull(type);
        // Mono/WASM reports Type.IsCollectible even for application assemblies in the default context.
        if (type.IsCollectible && (!OperatingSystem.IsBrowser() ||
            System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(type.Assembly) != System.Runtime.Loader.AssemblyLoadContext.Default))
            throw new ArgumentException("临时脚本组件不能注册为永久场景类型。", nameof(type));
        EnsureInitialized();
        lock (gate) RegisterLocked(type, discriminator);
    }

    public static void RegisterAssembly(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        if (assembly.IsCollectible) throw new ArgumentException("不能永久注册临时脚本程序集。", nameof(assembly));
        EnsureInitialized();
        lock (gate) ScanAssemblyLocked(assembly);
    }

    public static bool TryGetDiscriminator(Type type, out string? discriminator)
    {
        EnsureInitialized();
        lock (gate) return typeToName.TryGetValue(type, out discriminator);
    }

    public static bool TryResolveType(string discriminator, out Type? type)
    {
        EnsureInitialized();
        lock (gate)
        {
            if (nameToType.TryGetValue(discriminator, out type)) return true;
            foreach (var candidate in typeToName.Keys)
            {
                if (string.Equals(candidate.Name, discriminator, StringComparison.Ordinal) ||
                    string.Equals(candidate.FullName, discriminator, StringComparison.Ordinal))
                {
                    type = candidate;
                    return true;
                }
            }
            type = null;
            return false;
        }
    }

    internal static (Type Type, string Discriminator)[] Snapshot()
    {
        EnsureInitialized();
        lock (gate)
        {
            var result = new (Type, string)[typeToName.Count];
            int i = 0;
            foreach (var (t, name) in typeToName) result[i++] = (t, name);
            return result;
        }
    }

    public static DefaultJsonTypeInfoResolver CreateResolver() => new ComponentTypeInfoResolver();

    sealed class ComponentTypeInfoResolver : DefaultJsonTypeInfoResolver
    {
        public override JsonTypeInfo GetTypeInfo(Type type, JsonSerializerOptions options)
        {
            var info = base.GetTypeInfo(type, options);
            // An unbound texture must not change existing UI scenes or their recorded input fingerprints.
            if (type == typeof(VideoPlayerComponent) || type == typeof(UiWidget))
                foreach (var property in info.Properties)
                    if (property.Name is nameof(VideoPlayerComponent.TargetTexture) or nameof(UiWidget.RenderTexture))
                        property.ShouldSerialize = static (_, value) => value is string { Length: > 0 };
            // Keep existing controllers and their replay fingerprints unchanged.
            if (type == typeof(UiControllerComponent))
                foreach (var property in info.Properties)
                    if (property.Name is "Horizontal" or "Vertical" or "ContentSize" or "ScrollOffset" or "ScrollSensitivity"
                        or "ChildAlignment" or "ReverseArrangement" or "ChildControlWidth" or "ChildControlHeight"
                        or "Rows" or "StartAxis" or "StartCorner" or "HorizontalFit" or "VerticalFit" or "IgnoreLayout"
                        or "MinWidth" or "MinHeight" or "PreferredWidth" or "PreferredHeight" or "FlexibleWidth" or "FlexibleHeight")
                        property.ShouldSerialize = (component, _) =>
                            SceneObjectFactory.ShowUIProperty((UiControllerComponent)component, property.Name, true);
            // On .NET 8 browser Mono the generated open setter delegate for a
            // Vector4 can drop the first two lanes. PropertyInfo keeps all four.
            if (OperatingSystem.IsBrowser())
                foreach (var property in info.Properties)
                    if (property.Set != null && property.AttributeProvider is PropertyInfo member &&
                        (member.PropertyType == typeof(Vector4) || member.PropertyType == typeof(Vector4?)))
                        property.Set = member.SetValue;
            if (type == typeof(Component))
            {
                var poly = info.PolymorphismOptions ??= new JsonPolymorphismOptions
                {
                    TypeDiscriminatorPropertyName = "$component",
                    IgnoreUnrecognizedTypeDiscriminators = false,
                    UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FailSerialization
                };
                var existing = new HashSet<Type>(poly.DerivedTypes.Select(d => d.DerivedType));
                foreach (var (derived, discriminator) in Snapshot())
                    if (existing.Add(derived))
                        poly.DerivedTypes.Add(new JsonDerivedType(derived, discriminator));
            }
            return info;
        }
    }
}

/// <summary>
/// A behaviour attached to one object. Scene files use explicit type names
/// so opening a document never resolves arbitrary .NET types.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$component")]
public abstract class Component
{
    bool enabled = true;
    // Assigned only when a script references this specific component.
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ScriptId { get; internal set; }
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public Guid CollaborationId { get; internal set; }
    // Scoped to a node in a template. Unlike ScriptId this survives instantiation.
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public Guid PrefabComponentId { get; internal set; }
    public bool Enabled
    {
        get => enabled;
        set
        {
            if (enabled == value) return;
            enabled = value;
            GameObject.BumpHierarchyStateVersion();
        }
    }
    internal bool Started { get; set; }

    // Snapshot components have no live owner. Copy Enabled without invalidating
    // hierarchy caches, and reset Started just as Clone does.
    internal void CopySnapshotState(Component source)
    {
        enabled = source.enabled;
        ScriptId = source.ScriptId;
        CollaborationId = source.CollaborationId;
        PrefabComponentId = source.PrefabComponentId;
        Started = false;
    }

    public virtual void Start(GameObject owner) { }
    public abstract void Update(GameObject owner, float dt);

    /// <summary>Clear transient playback state on a cloned component instance.</summary>
    public virtual void ResetRuntimeState() { }

    // The built-in behaviours contain only value state. Override when adding
    // a behaviour that owns mutable reference types.
    public virtual Component Clone()
    {
        var copy = (Component)MemberwiseClone();
        copy.Started = false;
        copy.ResetRuntimeState();
        return copy;
    }
}

public sealed class RotateComponent : Component
{
    public float DegreesPerSecond { get; set; } = 30f;

    public override void Update(GameObject owner, float dt)
    {
        var rotation = owner.Rotation;
        rotation.Y = (rotation.Y + DegreesPerSecond * dt) % 360f;
        owner.Rotation = rotation;
    }
}

public sealed class BobComponent : Component
{
    public float Height { get; set; } = .25f;
    /// <summary>Angular frequency in radians per second.</summary>
    public float Speed { get; set; } = 1f;

    private float initialY;
    private double phase;

    public override void ResetRuntimeState()
    {
        initialY = 0;
        phase = 0;
    }

    public override void Start(GameObject owner)
    {
        initialY = owner.Position.Y;
        phase = 0;
    }

    public override void Update(GameObject owner, float dt)
    {
        phase = (phase + Speed * (double)dt) % Math.Tau;
        Vector3 position = owner.Position;
        position.Y = initialY + Height * (float)Math.Sin(phase);
        owner.Position = position;
    }
}
