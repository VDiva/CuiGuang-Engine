using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;

namespace CuiGuang.Core;

public partial class GameObject
{
    public T? GetComponent<T>() where T : class
    {
        foreach (var component in Components)
        {
            if (component is T match) return match;
            if (component is ScriptComponent script && PlaySession.Current?.Scripts.Lookup(script) is T behaviour)
                return behaviour;
        }
        return null;
    }

    public T? AddComponent<T>() where T : class => ScriptRuntime.AddComponent(this, typeof(T)) as T;
    public T[] GetComponents<T>() where T : class
    {
        List<T> results = [];
        foreach (var component in Components)
        {
            if (component is T match) results.Add(match);
            else if (component is ScriptComponent script && PlaySession.Current?.Scripts.Lookup(script) is T behaviour)
                results.Add(behaviour);
        }
        return results.ToArray();
    }
    public T? Get<T>() where T : Component
    {
        foreach (var component in CollectionsMarshal.AsSpan(Components))
            if (component is T match && match.Enabled) return match;
        return null;
    }
    public T Add<T>(T component) where T : Component
    {
        Components.Add(component);
        BumpHierarchyStateVersion();
        if (component is HudComponent or UiControllerComponent or CanvasComponent or RectTransformComponent or VideoPlayerComponent)
            PlaySession.NotifyUIChanged();
        return component;
    }
}

public abstract class GameComponent : Component
{
    public override void Update(GameObject owner, float dt) { }
}

/// <summary>Optional controls for the meshes owned by this object. Disabling the renderer
/// leaves the object, its other components, and its children active.</summary>
[DisallowMultipleComponent]
public sealed class MeshRendererComponent : GameComponent
{
    /// <summary>Mask of local lighting channels received by the mesh. Zero disables direct local lights.</summary>
    public int LightingChannels { get; set; } = 1;
    public LightBakeMode BakeMode { get; set; }
    public bool ReceiveShadows { get; set; } = true;
    /// <summary>Allow surfaces eligible for shadow casting to enter the directional shadow passes.</summary>
    public bool CastShadows { get; set; } = true;
}

public enum CollisionShape { Box, Sphere, Capsule, Cylinder, ConvexHull, StaticMesh }
public sealed class ColliderComponent : GameComponent
{
    public CollisionShape Shape { get; set; }
    public Vector3 Size { get; set; } = Vector3.One;
    public Vector3 Center { get; set; }
    public bool Trigger { get; set; }
    public bool Static { get; set; }
    public float Bounce { get; set; }
}
public sealed class RigidBodyComponent : GameComponent
{
    public float Mass { get; set; } = 1;
    public bool Gravity { get; set; } = true;
    public float Drag { get; set; } = .08f;
    public Vector3 Velocity { get; set; }
    [JsonIgnore] public bool Grounded { get; internal set; }
    public void AddImpulse(Vector3 impulse) => Velocity += impulse / Math.Max(.001f, Mass);
    public override void ResetRuntimeState() => Grounded = false;
}

/// <summary>First-class scene camera supporting perspective/orthographic projection, depth ordering, and parenting.</summary>
public sealed class CameraComponent : GameComponent
{
    public int CullingMask { get; set; } = -1;
    float fieldOfView = 52f;
    float nearPlane = 0.045f;
    float farPlane = 350f;
    float orthographicSize = 5f;

    public float FieldOfView
    {
        get => fieldOfView;
        set => fieldOfView = float.IsFinite(value) && value > 0
            ? Math.Clamp(value, 1f, 179f) : throw new ArgumentOutOfRangeException(nameof(value));
    }
    public float NearPlane
    {
        get => nearPlane;
        set => nearPlane = float.IsFinite(value) && value > 0
            ? Math.Clamp(value, 0.001f, 1000f) : throw new ArgumentOutOfRangeException(nameof(value));
    }
    public float FarPlane
    {
        get => farPlane;
        set => farPlane = float.IsFinite(value) && value > 0
            ? Math.Clamp(value, 0.1f, 100000f) : throw new ArgumentOutOfRangeException(nameof(value));
    }
    public bool Orthographic { get; set; }
    public float OrthographicSize
    {
        get => orthographicSize;
        set => orthographicSize = float.IsFinite(value) && value > 0
            ? Math.Clamp(value, 0.0075f, 150f) : throw new ArgumentOutOfRangeException(nameof(value));
    }
    float depth;
    public float Depth
    {
        get => depth;
        set => depth = float.IsFinite(value) ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }
    static readonly Vector4 DefaultBackground = new(.11f, .13f, .17f, 1f);
    Vector4 clearColor = DefaultBackground;
    public Vector4 ClearColor
    {
        get => clearColor;
        set
        {
            if (!float.IsFinite(value.X + value.Y + value.Z + value.W))
                throw new ArgumentOutOfRangeException(nameof(value));
            clearColor = Vector4.Clamp(value, Vector4.Zero, Vector4.One);
            // Legacy scenes always wrote the default clear color even when they used a sky.
            if (clearColor != DefaultBackground) SolidBackground = true;
        }
    }
    [JsonPropertyOrder(1)]
    public bool SolidBackground { get; set; }
    public bool IsMain { get; set; } = true;
}

public enum LightKind { Directional, Point, Spot }

/// <summary>First-class scene light supporting directional, point, and spot emission.</summary>
public sealed class LightComponent : GameComponent
{
    float intensity = 1f;
    float range = 10f;
    float innerAngle = 24f;
    float outerAngle = 50f;

    public LightKind Kind { get; set; } = LightKind.Directional;
    // Used by local lights only. Directional sunlight always illuminates the whole scene.
    public int LightingChannels { get; set; } = 1;
    public bool AffectTranslucent { get; set; } = true;
    public float VolumetricScattering { get; set; } = 1;
    public bool CastVolumetricShadow { get; set; } = true;
    public float CookieRotationSpeed { get; set; }
    public float CookieScale { get; set; } = 1;
    public string CookiePath { get; set; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TextureMap? Cookie { get; set; }
    public Vector3 Color { get; set; } = Vector3.One;
    public float Intensity
    {
        get => intensity;
        set => intensity = float.IsFinite(value) && value >= 0
            ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }
    public float Range
    {
        get => range;
        set => range = float.IsFinite(value) && value > 0
            ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }
    public float InnerAngle
    {
        get => innerAngle;
        set => innerAngle = float.IsFinite(value)
            ? Math.Clamp(value, 0f, 179f) : throw new ArgumentOutOfRangeException(nameof(value));
    }
    public float OuterAngle
    {
        get => outerAngle;
        set => outerAngle = float.IsFinite(value)
            ? Math.Clamp(value, 0.1f, 179.5f) : throw new ArgumentOutOfRangeException(nameof(value));
    }
    public bool CastShadows { get; set; } = true;
}
public sealed partial class CharacterComponent : GameComponent
{
    public float Speed { get; set; } = 4;
    public float JumpSpeed { get; set; } = 6f;
    public bool FaceMovement { get; set; } = true;
}
public sealed class CameraFollowComponent : GameComponent
{
    public string Target { get; set; } = "玩家";
    public Vector3 Offset { get; set; } = new(0, 7, 7);
    public float Smoothing { get; set; } = 8f;
    public override void Update(GameObject owner, float dt)
    {
        if (PlaySession.Current?.Find(Target) is not { ActiveInHierarchy: true } focus || focus == owner) return;
        owner.TrySetWorldPosition(Vector3.Lerp(owner.WorldPosition, focus.WorldPosition + Offset,
            1 - MathF.Exp(-Math.Max(0, Smoothing) * dt)));
        World.AimCamera(owner, focus.WorldPosition - owner.WorldPosition);
    }
}
public sealed class PickupComponent : GameComponent
{
    public int Points { get; set; } = 1;
    public string Collector { get; set; } = "玩家";
}
public enum HudKind { Label, Button, Progress }
public enum GameAction
{
    None, Restart, Pause, AddScore, ToggleObject, Jump, PlaySound,
    PlayVideo, PauseVideo, ResumeVideo, StopVideo
}
public static class GameActions
{
    public static bool IsVideo(this GameAction action) =>
        action is GameAction.PlayVideo or GameAction.PauseVideo or GameAction.ResumeVideo or GameAction.StopVideo;
    public static bool UsesTarget(this GameAction action) =>
        action is GameAction.ToggleObject or GameAction.Jump or GameAction.PlaySound || action.IsVideo();
}
public sealed partial class HudComponent : GameComponent
{
    // Keep older, enabled HUD records byte-stable for replay fingerprints.
    [JsonInclude, JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    internal bool InputDisabled { get; set; }
    [JsonIgnore]
    public bool Interactable { get => !InputDisabled; set => InputDisabled=!value; }
    public HudKind Kind { get; set; }
    public string Text { get; set; } = "得分  {score} / {goal}";
    public float X { get; set; } = 3;
    public float Y { get; set; } = 4;
    public float FontSize { get; set; } = 18;
    public string Color { get; set; } = "#FFF5D8";
    public GameAction Click { get; set; }
    public string Target { get; set; } = "";
    public bool OnlyOnWin { get; set; }
}
public sealed class AudioSourceComponent : GameComponent
{
    public Audio.AudioBus Bus { get; set; } = Audio.AudioBus.Sfx;
    public string File { get; set; } = "";
    public float Volume { get; set; } = .7f;
    public bool Loop { get; set; }
    public bool PlayOnStart { get; set; } = true;
    public bool Spatial { get; set; }
    public float MinDistance { get; set; } = 1.5f;
    public float MaxDistance { get; set; } = 45f;
}
public sealed class ParticlesComponent : GameComponent
{
    PlayKit.Effects.FxGraph? graph;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PlayKit.Effects.FxGraph? Graph
    {
        get => graph;
        set { value?.Validate(); graph = value; }
    }
    public bool Loop { get; set; } = true;
    public override Component Clone()
    {
        var copy = (ParticlesComponent)base.Clone();
        if (graph != null) copy.Graph = PlayKit.Effects.FxGraph.Restore(graph.Snapshot());
        return copy;
    }
    public float Rate { get; set; } = 18;
    public float Lifetime { get; set; } = 1.2f;
    public float Speed { get; set; } = 1;
    public float Size { get; set; } = 4;
    public string Color { get; set; } = "#FFD484";
}
public enum EventKind { Start, KeyPress, Collision, Trigger, Timer }
public sealed class VisualLogicComponent : GameComponent
{
    [JsonInclude] public string GraphLayout = "";
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? FlowRoot;
    public EventKind Event { get; set; } = EventKind.KeyPress;
    public string Key { get; set; } = "F";
    public float Interval { get; set; } = 1;
    public GameAction Action { get; set; } = GameAction.ToggleObject;
    public string Target { get; set; } = "";
    float elapsed;
    public override void ResetRuntimeState() => elapsed = 0;
    public override void Start(GameObject owner)
    {
        elapsed = 0;
        if (Event == EventKind.Start) PlaySession.Current?.RunBlueprint(owner, this);
    }
    public override void Update(GameObject owner, float dt)
    {
        elapsed += dt;
        if ((Event == EventKind.KeyPress && Input.GetKeyDown(Key)) ||
            (Event == EventKind.Timer && elapsed >= Math.Max(.02f, Interval)))
        {
            elapsed = 0;
            PlaySession.Current?.RunBlueprint(owner, this);
        }
    }
}
