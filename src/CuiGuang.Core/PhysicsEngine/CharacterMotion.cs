using System.Numerics;
using System.Text.Json.Serialization;

namespace CuiGuang.Core;

public sealed partial class CharacterComponent
{
    /// <summary>Use the local Horizontal, Vertical and Jump actions. SetInput switches to per-actor input.</summary>
    public bool UseLocalInput { get; set; } = true;
    /// <summary>Interpret movement in the main camera's horizontal frame.</summary>
    public bool CameraRelative { get; set; }
    /// <summary>Metres per second squared. Zero preserves the original instantaneous response.</summary>
    public float Acceleration { get; set; }
    public float Deceleration { get; set; }
    public float AirControl { get; set; } = 1f;
    public float JumpBufferTime { get; set; } = .1f;
    public float CoyoteTime { get; set; } = .1f;
    /// <summary>Maximum automatic rise onto a flat solid step, in metres. Zero disables stepping.</summary>
    public float StepHeight { get; set; }
    public float MaxSlopeAngle { get; set; } = 56.6f;
    public bool InheritPlatformVelocity { get; set; } = true;

    [JsonIgnore] public Vector3 MoveVelocity { get; private set; }
    [JsonIgnore] public Vector3 ExternalVelocity { get; private set; }
    [JsonIgnore] public Vector3 PlatformVelocity { get; private set; }
    [JsonIgnore] public Vector3 GroundNormal { get; private set; } = Vector3.UnitY;
    [JsonIgnore] public GameObject? GroundObject { get; private set; }
    [JsonIgnore] public bool Jumped { get; private set; }

    Vector2 input;
    float jumpBuffer, coyote;
    bool jumpRequested;
    Vector3 previousDrive, requestedVelocity;
    Matrix4x4 platformTransform;

    /// <summary>By default positive Y moves towards world -Z. Movement persists, jump is a one-shot press.</summary>
    public void SetInput(Vector2 move, bool jump = false)
    {
        UseLocalInput = false;
        input = float.IsFinite(move.LengthSquared()) ? move : default;
        if (jump) RequestJump();
    }

    public void RequestJump() => jumpRequested = true;

    public override void ResetRuntimeState()
    {
        input = default;
        jumpBuffer = coyote = 0;
        jumpRequested = Jumped = false;
        previousDrive = requestedVelocity = MoveVelocity = ExternalVelocity = PlatformVelocity = default;
        GroundObject = null;
        GroundNormal = Vector3.UnitY;
        platformTransform = default;
    }

    internal void BeginMotion(GameObject owner, RigidBodyComponent body, float step, GameObject? camera)
    {
        var move = UseLocalInput ? new Vector2(Input.GetAxis("Horizontal"), Input.GetAxis("Vertical")) : input;
        if (move.LengthSquared() > 1) move = Vector2.Normalize(move);
        if (CameraRelative && camera != null)
        {
            var forward = Vector3.Transform(-Vector3.UnitZ, World.ViewRotation(camera));
            var flat = new Vector2(forward.X, -forward.Z);
            if (flat.LengthSquared() > 1e-8f)
            {
                flat = Vector2.Normalize(flat);
                move = new Vector2(flat.Y, -flat.X) * move.X + flat * move.Y;
            }
        }
        if (FaceMovement && move.LengthSquared() > .01f)
            owner.Rotation = new(0, MathF.Atan2(-move.X, move.Y) / GameObject.Rad, 0);

        var target = new Vector3(move.X, 0, -move.Y) * Speed;
        float rate = target.LengthSquared() < MoveVelocity.LengthSquared() ? Deceleration : Acceleration;
        float control = body.Grounded ? 1f : Math.Clamp(AirControl, 0, 1);
        var delta = target - MoveVelocity;
        if (rate > 0 && delta.LengthSquared() > 1e-10f)
            MoveVelocity += delta * Math.Min(1, rate * control * step / delta.Length());
        else
            MoveVelocity += delta * control;

        // Replace only the part of the previous command that survived the solver.
        // Changes from AddImpulse, native impulses and script velocity edits are retained.
        ExternalVelocity = body.Velocity - previousDrive;
        PlatformVelocity = body.Grounded && InheritPlatformVelocity ? SupportVelocity(owner, step) : default;
        var velocity = ExternalVelocity + MoveVelocity;
        velocity.X += PlatformVelocity.X;
        velocity.Z += PlatformVelocity.Z;

        if (body.Grounded) coyote = Math.Max(0, CoyoteTime);
        if (jumpRequested) jumpBuffer = Math.Max(0, JumpBufferTime);
        Jumped = (body.Grounded || coyote > 0) && (jumpRequested || jumpBuffer > 0);
        if (Jumped)
        {
            velocity.Y = Math.Max(velocity.Y, JumpSpeed + PlatformVelocity.Y);
            jumpBuffer = coyote = 0;
        }
        else
        {
            if (!body.Grounded) coyote = Math.Max(0, coyote - step);
            jumpBuffer = Math.Max(0, jumpBuffer - step);
            // A transform-driven lift has already moved before the simulation starts.
            if (PlatformVelocity.Y != 0 && GroundObject is { } lift && Physics.MovableBody(lift) == null)
                owner.TrySetWorldPosition(owner.WorldPosition + Vector3.UnitY * (PlatformVelocity.Y * step));
        }
        jumpRequested = false;
        GroundObject = null;
        GroundNormal = Vector3.UnitY;
        body.Velocity = requestedVelocity = velocity;
    }

    Vector3 SupportVelocity(GameObject owner, float step)
    {
        if (GroundObject is not { ActiveInHierarchy: true } support) return default;
        for (var parent = owner.Parent; parent != null; parent = parent.Parent)
            if (parent == support) return default;
        if (Physics.PrimaryCollider(support) == null) return default;
        if (Physics.MovableBody(support) is { } moving) return moving.Velocity;
        if (support.World == platformTransform || !Matrix4x4.Invert(platformTransform, out var inverse)) return default;
        var local = Vector3.Transform(owner.WorldPosition, inverse);
        return (Vector3.Transform(local, support.World) - owner.WorldPosition) / step;
    }

    internal bool TryStandOn(GameObject support, Vector3 normal, Vector3 relativeVelocity, float tolerance)
    {
        if (Jumped || normal.Y < MathF.Cos(Math.Clamp(MaxSlopeAngle, 0f, 89f) * GameObject.Rad) ||
            Vector3.Dot(relativeVelocity, normal) > tolerance) return false;
        if (GroundObject == null || normal.Y > GroundNormal.Y)
        {
            GroundNormal = normal;
            GroundObject = support;
            platformTransform = support.World;
        }
        return true;
    }

    internal void EndMotion(RigidBodyComponent body)
    {
        // Drag and collisions may have cancelled some or all of a command. Subtracting
        // the original command next tick would kick the actor backwards off a wall.
        static float Retained(float request, float actual) =>
            Math.Abs(request) < 1e-6f ? 1f : Math.Clamp(actual / request, 0, 1);
        var retained = new Vector3(Retained(requestedVelocity.X, body.Velocity.X), 0,
            Retained(requestedVelocity.Z, body.Velocity.Z));
        previousDrive = (MoveVelocity + (body.Grounded ? PlatformVelocity : default)) * retained;
        MoveVelocity *= retained;
        ExternalVelocity = body.Velocity - previousDrive;
    }
}
