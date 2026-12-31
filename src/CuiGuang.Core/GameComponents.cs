using System.Numerics;
using System.Text.Json.Serialization;

namespace CuiGuang.Core;

public partial class GameObject
{
    public T? Get<T>() where T : Component
    {
        foreach (var component in Components)
            if (component is T match && match.Enabled) return match;
        return null;
    }
    public T Add<T>(T component) where T : Component { Components.Add(component); return component; }
}

public abstract class GameComponent : Component
{
    public override void Update(GameObject owner, float dt) { }
}

public enum CollisionShape { Box, Sphere }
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
}
public sealed class CharacterComponent : GameComponent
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
        if (PlaySession.Current?.Find(Target) is not { } focus) return;
        owner.TrySetWorldPosition(Vector3.Lerp(owner.WorldPosition, focus.WorldPosition + Offset,
            1 - MathF.Exp(-Math.Max(0, Smoothing) * dt)));
        var delta = focus.WorldPosition - owner.WorldPosition;
        owner.Rotation = new(MathF.Atan2(delta.Y, new Vector2(delta.X, delta.Z).Length()) / GameObject.Rad,
            MathF.Atan2(delta.X, -delta.Z) / GameObject.Rad, 0);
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
    public string File { get; set; } = "";
    public float Volume { get; set; } = .7f;
    public bool Loop { get; set; }
    public bool PlayOnStart { get; set; } = true;
}
public sealed class ParticlesComponent : GameComponent
{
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
    public EventKind Event { get; set; } = EventKind.KeyPress;
    public string Key { get; set; } = "F";
    public float Interval { get; set; } = 1;
    public GameAction Action { get; set; } = GameAction.ToggleObject;
    public string Target { get; set; } = "";
    float elapsed;
    public override void Start(GameObject owner)
    {
        elapsed = 0;
        if (Event == EventKind.Start) PlaySession.Current?.Act(Action, Target, owner);
    }
    public override void Update(GameObject owner, float dt)
    {
        elapsed += dt;
        if ((Event == EventKind.KeyPress && Input.GetKeyDown(Key)) ||
            (Event == EventKind.Timer && elapsed >= Math.Max(.02f, Interval)))
        {
            elapsed = 0;
            PlaySession.Current?.Act(Action, Target, owner);
        }
    }
}
