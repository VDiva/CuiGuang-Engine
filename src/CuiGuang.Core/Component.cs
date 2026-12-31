using System.Numerics;
using System.Text.Json.Serialization;

namespace CuiGuang.Core;

/// <summary>
/// A behaviour attached to one object. Scene files use explicit type names
/// so opening a document never resolves arbitrary .NET types.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$component")]
[JsonDerivedType(typeof(RotateComponent), "rotate")]
[JsonDerivedType(typeof(BobComponent), "bob")]
[JsonDerivedType(typeof(ScriptComponent), "script")]
[JsonDerivedType(typeof(ColliderComponent), "collider")]
[JsonDerivedType(typeof(RigidBodyComponent), "body")]
[JsonDerivedType(typeof(CharacterComponent), "character")]
[JsonDerivedType(typeof(NavAgentComponent), "navigation")]
[JsonDerivedType(typeof(PickupComponent), "pickup")]
[JsonDerivedType(typeof(HudComponent), "hud")]
[JsonDerivedType(typeof(RectTransformComponent), "uiRect")]
[JsonDerivedType(typeof(CanvasComponent), "uiCanvas")]
[JsonDerivedType(typeof(UiControllerComponent), "uiController")]
[JsonDerivedType(typeof(AudioSourceComponent), "audio")]
[JsonDerivedType(typeof(VideoPlayerComponent), "video")]
[JsonDerivedType(typeof(ParticlesComponent), "particles")]
[JsonDerivedType(typeof(CameraFollowComponent), "follow")]
[JsonDerivedType(typeof(CameraProjectionComponent), "projection")]
[JsonDerivedType(typeof(AnimatorComponent), "animator")]
[JsonDerivedType(typeof(PointLightComponent), "point")]
[JsonDerivedType(typeof(SpotLightComponent), "spot")]
[JsonDerivedType(typeof(EnvironmentComponent), "environment")]
[JsonDerivedType(typeof(LodGroupComponent), "lod")]
[JsonDerivedType(typeof(VisualLogicComponent), "logic")]
[JsonDerivedType(typeof(LogicAssetsComponent), "logicAssets")]
[JsonDerivedType(typeof(CuiGuang.Gameplay.AdventureComponent), "adventure")]
[JsonDerivedType(typeof(TimelineComponent), "timeline")]
[JsonDerivedType(typeof(MaterialGraphComponent), "materialGraph")]
[JsonDerivedType(typeof(WorldKitComponent), "worldKit")]
[JsonDerivedType(typeof(RouteComponent), "splineRoute")]
[JsonDerivedType(typeof(ClimateComponent), "climate")]
[JsonDerivedType(typeof(Networking.NetworkIdentity), "netIdentity")]
[JsonDerivedType(typeof(Networking.NetworkTransform), "netTransform")]
[JsonDerivedType(typeof(Networking.NetworkAnimator), "netAnimator")]
[JsonDerivedType(typeof(Networking.NetworkRoomComponent), "netRoom")]
public abstract class Component
{
    // Assigned only when a script references this specific component.
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ScriptId { get; internal set; }
    public bool Enabled { get; set; } = true;
    internal bool Started { get; set; }

    public virtual void Start(GameObject owner) { }
    public abstract void Update(GameObject owner, float dt);

    // The built-in behaviours contain only value state. Override when adding
    // a behaviour that owns mutable reference types.
    public virtual Component Clone() => (Component)MemberwiseClone();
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
