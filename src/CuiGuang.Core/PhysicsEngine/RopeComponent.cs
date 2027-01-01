using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using CuiGuang.Core.PhysicsEngine;

namespace CuiGuang.Core;

/// <summary>
/// Unilateral tether from this object's origin to a fixed point or moving scene object.
/// Solved once per fixed step on either backend. Rendering is independent of the constraint.
/// </summary>
[ComponentDiscriminator("rope")]
public sealed class RopeComponent : GameComponent
{
    /// <summary>Unique scene name. An empty name uses AnchorOffset as a world point.</summary>
    public string Anchor { get; set; } = "";
    public Vector3 AnchorOffset { get; set; }
    public bool Attached { get; set; } = true;
    public float Length { get; set; } = 5f;
    /// <summary>Metres per second. Positive reels in, negative pays out.</summary>
    public float ReelSpeed { get; set; }
    /// <summary>Compliance time in seconds. Zero gives a taut rope, larger values soften it.</summary>
    public float Elasticity { get; set; }
    public float LaunchSpeed { get; set; } = 10f;
    /// <summary>World-space visual radius. Zero hides the cable without disabling physics.</summary>
    public float RopeRadius { get; set; } = .025f;
    public Vector4 RopeColor { get; set; } = new(.95f, .08f, .04f, 1);
    [JsonIgnore] public float Tension { get; private set; }
    [JsonIgnore] public bool AnchorResolved { get; private set; }
    [JsonIgnore] public Vector3 AnchorPosition { get; private set; }

    public void Attach(Vector3 worldPoint, float length) => Attach("", worldPoint, length);

    public void Attach(string anchor, Vector3 offset, float length)
    {
        if (!float.IsFinite(offset.LengthSquared())) throw new ArgumentOutOfRangeException(nameof(offset));
        if (!float.IsFinite(length) || length <= 0) throw new ArgumentOutOfRangeException(nameof(length));
        Anchor = anchor;
        AnchorOffset = offset;
        Length = length;
        Attached = true;
        AnchorResolved = string.IsNullOrEmpty(Anchor);
        AnchorPosition = offset;
        Tension = 0;
    }

    /// <summary>Detach while retaining the full swing velocity.</summary>
    public void Release()
    {
        Attached = false;
        AnchorResolved = false;
        Tension = 0;
    }

    /// <summary>Detach and add a launch velocity without cancelling tangential momentum.</summary>
    public bool Launch(RigidBodyComponent body, Vector3 direction)
    {
        if (!TryLaunchVelocity(body, direction, out var velocity)) return false;
        body.Velocity = velocity;
        Release();
        return true;
    }

    bool TryLaunchVelocity(RigidBodyComponent body, Vector3 direction, out Vector3 velocity)
    {
        velocity = body.Velocity;
        float length = direction.Length();
        if (!Attached || !float.IsFinite(length) || length < 1e-6f || !float.IsFinite(LaunchSpeed)) return false;
        velocity += direction / length * Math.Max(0, LaunchSpeed);
        return float.IsFinite(velocity.LengthSquared());
    }

    /// <summary>Aim a slingshot at the midpoint of two anchors, biased towards the second by balance.</summary>
    public bool LaunchBetween(GameObject owner, Vector3 first, Vector3 second, float balance = .5f) =>
        owner.Get<RigidBodyComponent>() is { } body &&
        Launch(body, Vector3.Lerp(first, second, Math.Clamp(balance, 0, 1)) - owner.WorldPosition);

    /// <summary>
    /// Predict fixed-step positions, starting at the owner, until the first solid obstruction.
    /// Uses the current world snapshot, assumes unchanged controls and no subsequent impulses.
    /// </summary>
    public Vector3[] PreviewLaunch(PlaySession session, GameObject owner, Vector3 direction,
        int steps = 60, float radius = .1f, int layerMask = -1)
    {
        if (steps < 0 || steps >= Array.MaxLength) throw new ArgumentOutOfRangeException(nameof(steps));
        var points = new Vector3[steps + 1];
        int count = PreviewLaunch(session, owner, direction, points, out _, radius, layerMask);
        if (count != points.Length) Array.Resize(ref points, count);
        return points;
    }

    const int PreviewWidth = 16;
    [InlineArray(PreviewWidth)]
    struct PreviewBuffer<T> { T first; }

    /// <summary>Writes the trajectory into caller-owned storage and returns the number of points written.</summary>
    public int PreviewLaunch(PlaySession session, GameObject owner, Vector3 direction,
        Span<Vector3> points, out PhysicsHit hit, float radius = .1f, int layerMask = -1)
    {
        hit = default;
        if (!float.IsFinite(radius) || radius <= 0) throw new ArgumentOutOfRangeException(nameof(radius));
        if (points.IsEmpty || owner.Get<RigidBodyComponent>() is not { } body ||
            !TryLaunchVelocity(body, direction, out var velocity)) return 0;

        var physics = session.Physics;
        var collider = Physics.PrimaryCollider(owner);
        if (Physics.MovableBody(owner) == null) return 0;
        var center = collider == null ? default : Vector3.TransformNormal(collider.Center, owner.World);
        for (int i = 0; i < 32; i++)
            if (!physics.GetLayerCollision(owner.Layer, i)) layerMask &= ~(1 << i);
        points[0] = owner.WorldPosition;
        if (physics.BepuBackend == null && points.Length > 2)
            return PreviewScene(points, out hit);
        for (int i = 1; i < points.Length; i++)
        {
            velocity = physics.PredictVelocity(body, velocity, Time.fixedDeltaTime, physics.UseBepu3D && collider != null);
            var displacement = velocity * Time.fixedDeltaTime;
            var origin = points[i - 1] + center;
            float distance = displacement.Length();
            if (distance > 1e-8f)
            {
                bool blocked = physics.BepuBackend is { } backend
                    ? backend.SphereCast(origin, radius, displacement, distance, out hit, layerMask, false, owner)
                    : Physics.SphereCast(session.Scene, origin, radius, displacement, out hit, distance, layerMask, false, owner);
                if (blocked)
                {
                    points[i] = points[i - 1] + displacement * Math.Clamp(hit.Distance / distance, 0f, 1f);
                    return i + 1;
                }
            }
            points[i] = points[i - 1] + displacement;
        }
        return points.Length;

        int PreviewScene(Span<Vector3> output, out PhysicsHit firstHit)
        {
            // The free-flight steps are independent of obstacles up to first
            // contact. Stage a bounded window and publish only its valid prefix.
            PreviewBuffer<SphereCastRequest> queries = default;
            PreviewBuffer<PhysicsHit> results = default;
            bool bepuDrag = physics.UseBepu3D && collider != null;
            firstHit = default;
            for (int start = 1; start < output.Length;)
            {
                int count = Math.Min(PreviewWidth, output.Length - start);
                var position = output[start - 1];
                for (int j = 0; j < count; j++)
                {
                    velocity = physics.PredictVelocity(body, velocity, Time.fixedDeltaTime, bepuDrag);
                    var displacement = velocity * Time.fixedDeltaTime;
                    float distance = displacement.Length();
                    // Retain even a tiny step in the trajectory, but skip its
                    // sweep using the same threshold as the scalar prediction.
                    queries[j] = new(position + center, radius, displacement,
                        distance > 1e-8f ? distance : -1f, layerMask, false, owner);
                    position += displacement;
                }
                Physics.SphereCastBatch(session.Scene, queries[..count], results[..count]);
                for (int j = 0; j < count; j++)
                {
                    ref readonly var query = ref queries[j];
                    int i = start + j;
                    if (results[j].Object != null)
                    {
                        firstHit = results[j];
                        output[i] = output[i - 1] + query.Direction * Math.Clamp(firstHit.Distance / query.MaxDistance, 0f, 1f);
                        return i + 1;
                    }
                    output[i] = output[i - 1] + query.Direction;
                }
                start += count;
            }
            return output.Length;
        }
    }

    public override void ResetRuntimeState()
    {
        Tension = 0;
        AnchorPosition = default;
        AnchorResolved = false;
    }

    /// <summary>Resolve the current endpoint even before the first fixed step, e.g. in the editor.</summary>
    public bool TryGetAnchor(Scene scene, GameObject owner, out Vector3 position) =>
        TryGetAnchor(scene, owner, out position, out _);

    bool TryGetAnchor(Scene scene, GameObject owner, out Vector3 position, out GameObject? target)
    {
        position = default;
        target = null;
        if (!Attached) return false;
        if (!string.IsNullOrEmpty(Anchor))
        {
            foreach (var obj in scene.Objects)
            {
                if (obj.Name != Anchor || !obj.ActiveInHierarchy) continue;
                if (obj == owner || target != null) return false;
                target = obj;
            }
            if (target == null) return false;
        }
        position = target == null ? AnchorOffset : Vector3.Transform(AnchorOffset, target.World);
        return float.IsFinite(position.LengthSquared());
    }

    internal void Solve(Scene scene, GameObject owner, RigidBodyComponent body, Vector3 gravity, float step)
    {
        Tension = 0;
        AnchorResolved = false;
        if (!float.IsFinite(Length) || !float.IsFinite(ReelSpeed) || !float.IsFinite(Elasticity) ||
            !TryGetAnchor(scene, owner, out var anchor, out var target)) return;
        var other = target == null ? null : Physics.MovableBody(target);
        AnchorPosition = anchor;
        AnchorResolved = true;
        Length = Math.Max(.001f, Length - ReelSpeed * step);
        var relative = body.Velocity - (other?.Velocity ?? default);
        if (body.Gravity) relative += gravity * step;
        if (other?.Gravity == true) relative -= gravity * step;
        var predicted = owner.WorldPosition - AnchorPosition + relative * step;
        float distance = predicted.Length();
        if (!float.IsFinite(distance) || distance <= Length) return;

        // Only remove the outward component, allowing free swing and slack.
        // Mass-weighted equal and opposite impulses also let two players pull one another.
        var outward = predicted / distance;
        float blend = step / (step + Math.Max(0, Elasticity));
        float correction = (distance - Length) / step * blend * blend +
            Vector3.Dot(relative, outward) * blend * (1 - blend);
        if (correction <= 0) return;
        float invA = 1 / Math.Max(.001f, body.Mass);
        float invB = other == null ? 0 : 1 / Math.Max(.001f, other.Mass);
        float impulse = correction / (invA + invB);
        body.Velocity -= outward * (impulse * invA);
        if (other != null) other.Velocity += outward * (impulse * invB);
        Tension = impulse / step;
    }
}
