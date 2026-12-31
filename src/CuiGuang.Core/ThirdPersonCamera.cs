using System.Numerics;
using System.Text.Json.Serialization;
using CuiGuang.Core.PhysicsEngine;

namespace CuiGuang.Core;

/// <summary>Local orbit rig evaluated after gameplay and network poses. Angles use degrees.</summary>
[DisallowMultipleComponent, ComponentDiscriminator("thirdPersonCamera")]
public sealed class ThirdPersonCameraComponent : GameComponent
{
    public string Target { get; set; } = "玩家";
    public string LockTarget { get; set; } = "";
    public Vector3 PivotOffset { get; set; } = new(0, 1.2f, 0);
    public float Distance { get; set; } = 5;
    public float Yaw { get; set; }
    public float Pitch { get; set; } = 15;
    public float MouseSensitivity { get; set; } = .15f;
    public float StickSpeed { get; set; } = 150;
    public bool UseLocalInput { get; set; } = true;
    public float CollisionRadius { get; set; } = .22f;
    public int CollisionMask { get; set; } = -1;
    public float RecoverySpeed { get; set; } = 8;
    public float FieldOfView { get; set; } = 55;
    public float SpeedFov { get; set; } = 10;
    public float AimFov { get; set; } = 40;
    public float AimDistance { get; set; } = 3;
    public float Shoulder { get; set; } = .5f;
    public bool Aiming { get; set; }
    /// <summary>Seconds of horizontal velocity to anticipate. Zero disables look-ahead.</summary>
    public float LookAhead { get; set; }
    public float ReturnBlend { get; set; } = .25f;
    public float ShakeScale { get; set; } = 1;
    [JsonIgnore] public string? ActiveZone => zoneOwner?.Name;
    [JsonIgnore] public float CurrentDistance { get; private set; }
    [JsonIgnore] public bool Obstructed { get; private set; }

    GameObject? tracked;
    GameObject? zoneOwner;
    bool timeline, recovering;
    float blend, transition, duration, shake, shakeDuration, shakeAngle;
    Vector3 fromEye, fromLook, lead;

    /// <summary>Apply a decaying angular shake in degrees, scaled by the local preference.</summary>
    public void Shake(float degrees, float seconds)
    {
        if (!float.IsFinite(degrees) || !float.IsFinite(seconds)) throw new ArgumentOutOfRangeException();
        shakeAngle = Math.Clamp(degrees, 0, 30);
        shakeDuration = shake = Math.Max(0, seconds);
    }

    internal void YieldToTimeline() => timeline = true;

    public override void ResetRuntimeState()
    {
        zoneOwner = tracked = null;
        timeline = recovering = false;
        transition = shake = 0;
        lead = default;
        CurrentDistance = blend = 0;
        Obstructed = false;
    }

    public override void Start(GameObject owner) => ResetRuntimeState();

    public void Orbit(float yawDelta, float pitchDelta)
    {
        Yaw = MathF.IEEERemainder(Yaw + yawDelta, 360);
        Pitch = Math.Clamp(Pitch + pitchDelta, -80, 80);
    }

    internal void Resolve(PlaySession game, GameObject owner, float dt)
    {
        if (game.Find(Target) is not { ActiveInHierarchy: true } focus || focus == owner)
        {
            ResetRuntimeState();
            return;
        }
        var pivot = focus.WorldPosition + PivotOffset;
        var zone = CameraZoneComponent.Select(game.Scene, focus.WorldPosition, out var nextZone);
        if (timeline || nextZone != zoneOwner)
        {
            duration = transition = Math.Max(0, zone?.BlendSeconds ?? zoneOwner?.Get<CameraZoneComponent>()?.BlendSeconds ?? ReturnBlend);
            fromEye = owner.WorldPosition;
            fromLook = fromEye + Vector3.Transform(-Vector3.UnitZ, World.ViewRotation(owner)) * Math.Max(.1f, Vector3.Distance(fromEye, pivot));
            zoneOwner = nextZone;
            timeline = false;
        }
        var locked = string.IsNullOrEmpty(LockTarget) ? null : game.Find(LockTarget);
        if (locked is { ActiveInHierarchy: true } && locked != owner && locked != focus &&
            (locked.WorldPosition - pivot).LengthSquared() > .0001f)
        {
            var d = Vector3.Normalize(locked.WorldPosition - pivot);
            Yaw = MathF.Atan2(d.X, -d.Z) / GameObject.Rad;
            Pitch = -MathF.Asin(Math.Clamp(d.Y, -1, 1)) / GameObject.Rad;
        }
        else if (zone == null && UseLocalInput && dt > 0)
        {
            Orbit(Input.MouseDelta.X * MouseSensitivity + Input.GetAxis("LookHorizontal") * StickSpeed * dt,
                  Input.MouseDelta.Y * MouseSensitivity - Input.GetAxis("LookVertical") * StickSpeed * dt);
        }

        bool aim = zone == null && (Aiming || UseLocalInput && (Input.GetButton("Fire2") || Input.GetAxis("LeftTrigger") > .4f));
        bool cut = tracked != focus;
        tracked = focus;
        float ease = cut ? 1 : 1 - MathF.Exp(-12 * dt);
        blend += ((aim ? 1 : 0) - blend) * ease;
        float pitch = Math.Clamp(Pitch, -89, 89) * GameObject.Rad;
        float yaw = Yaw * GameObject.Rad;
        var forward = new Vector3(MathF.Sin(yaw) * MathF.Cos(pitch), -MathF.Sin(pitch), -MathF.Cos(yaw) * MathF.Cos(pitch));
        var right = new Vector3(MathF.Cos(yaw), 0, MathF.Sin(yaw));
        var offset = -forward * Math.Max(.05f, Distance + (AimDistance - Distance) * blend) + right * (Shoulder * blend);
        var velocity = focus.Get<RigidBodyComponent>()?.Velocity ?? default;
        var anticipation = new Vector3(velocity.X, 0, velocity.Z) * Math.Max(0, LookAhead);
        float limit = Math.Max(.05f, Distance * .45f);
        if (anticipation.LengthSquared() > limit * limit) anticipation = Vector3.Normalize(anticipation) * limit;
        lead = Vector3.Lerp(lead, anticipation, ease);
        var look = locked is { ActiveInHierarchy: true } && locked != focus && locked != owner
            ? locked.WorldPosition : pivot + lead + right * (Shoulder * blend);
        if (nextZone != null && zone != null)
        {
            offset = Vector3.Transform(zone.CameraOffset, nextZone.World) - pivot;
            look = pivot;
        }
        if (transition > 0)
        {
            transition = Math.Max(0, transition - dt);
            float t = 1 - transition / duration;
            t = t * t * (3 - 2 * t);
            offset = Vector3.Lerp(fromEye - pivot, offset, t);
            look = Vector3.Lerp(fromLook, look, t);
        }
        float length = offset.Length();
        if (length < .0001f) { offset = -forward * .05f; length = .05f; }
        var direction = offset / length;
        float allowed = length;
        Obstructed = false;
        if (CollisionRadius > 0 && CollisionMask != 0)
        {
            PhysicsHit hit;
            bool blocked = game.Physics.BepuBackend is { } bepu
                ? bepu.SphereCast(pivot, CollisionRadius, direction, length, out hit, CollisionMask, false, focus)
                : Physics.SphereCast(game.Scene, pivot, CollisionRadius, direction, out hit, length, CollisionMask, false, focus);
            if (blocked)
            {
                Obstructed = true;
                allowed = Math.Clamp(hit.Distance - .025f, 0, length);
            }
        }
        // Shorten immediately. Ease only the return so that no interpolated pose crosses a wall.
        CurrentDistance = cut || !recovering || allowed < CurrentDistance || RecoverySpeed <= 0
            ? allowed : CurrentDistance + (allowed - CurrentDistance) * (1 - MathF.Exp(-RecoverySpeed * dt));
        recovering = Obstructed || allowed - CurrentDistance > .001f;
        owner.TrySetWorldPosition(pivot + direction * CurrentDistance);
        var view = look - owner.WorldPosition;
        World.AimCamera(owner, view.LengthSquared() > 1e-8f ? view : forward);
        if (shake > 0)
        {
            shake = Math.Max(0, shake - dt);
            float phase = (shakeDuration - shake) * MathF.Tau;
            float amplitude = shakeAngle * Math.Clamp(ShakeScale, 0, 1) * shake / shakeDuration;
            owner.Rotation += new Vector3(MathF.Sin(phase * 11), MathF.Sin(phase * 17), 0) * amplitude;
        }
        if (owner.Get<CameraComponent>() is { Orthographic: false } camera)
        {
            float speed = velocity.Length();
            float fov = FieldOfView + SpeedFov * Math.Clamp(speed / 12, 0, 1);
            float desired = Math.Clamp(zone?.FieldOfView ?? (fov + (AimFov - fov) * blend), 1, 175);
            camera.FieldOfView += (desired - camera.FieldOfView) * ease;
        }
    }
}

/// <summary>Oriented box for an authored camera shot. Offset and size use zone-local coordinates.</summary>
[DisallowMultipleComponent, ComponentDiscriminator("cameraZone")]
public sealed class CameraZoneComponent : GameComponent
{
    public Vector3 Size { get; set; } = new(5, 4, 5);
    public Vector3 CameraOffset { get; set; } = new(4, 3, 5);
    public float FieldOfView { get; set; } = 50;
    public float BlendSeconds { get; set; } = .35f;
    public int Priority { get; set; }

    internal static CameraZoneComponent? Select(Scene scene, Vector3 position, out GameObject? owner)
    {
        owner = null;
        CameraZoneComponent? best = null;
        foreach (var obj in scene.Objects)
        {
            if (obj.Get<CameraZoneComponent>() is not { } zone || best != null && best.Priority >= zone.Priority ||
                !obj.ActiveInHierarchy || !Matrix4x4.Invert(obj.World, out var inverse)) continue;
            var local = Vector3.Abs(Vector3.Transform(position, inverse));
            if (local.X > zone.Size.X * .5f || local.Y > zone.Size.Y * .5f || local.Z > zone.Size.Z * .5f) continue;
            owner = obj;
            best = zone;
        }
        return best;
    }
}
