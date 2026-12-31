using System.Numerics;

namespace CuiGuang.Core;

public sealed partial class Physics
{
    // This is a pre-solve vertical adjustment only. The solver still handles the
    // full horizontal move, so the step cannot teleport an actor through a wall.
    void TryStepUp(Scene scene, GameObject owner, RigidBodyComponent body, CharacterComponent actor, float step)
    {
        if (!float.IsFinite(actor.StepHeight) || PrimaryCollider(owner) is not { Trigger: false } shape) return;
        var travel = new Vector3(body.Velocity.X, 0, body.Velocity.Z) * step;
        if (Vector3.Dot(travel, actor.MoveVelocity) <= 1e-6f) return;

        var bounds = Bounds.From(owner, shape);
        var half = bounds.Half;
        bool round = shape.Shape == CollisionShape.Sphere;
        if (UseBepu3D && shape.Shape == CollisionShape.Capsule)
        {
            ExtractColliderTransform(owner, shape, out _, out var size, out _, out _);
            half.X = half.Z = Math.Min(size.Y, Math.Max(size.X, size.Z));
            round = true;
        }

        const float skin = .002f;
        float foot = bounds.Center.Y - half.Y;
        float rise = 0;
        var next = bounds.Center + travel;
        foreach (var obj in scene.Objects)
        {
            if (!Solid(obj) || PrimaryCollider(obj) is not { Trigger: false, Shape: CollisionShape.Box } box ||
                (!box.Static && obj.Get<RigidBodyComponent>() != null)) continue;
            var surface = Bounds.From(obj, box);
            float height = surface.Center.Y + surface.Half.Y - foot;
            if (height <= Math.Max(skin, rise) || height > actor.StepHeight + skin ||
                surface.Center.Y - surface.Half.Y > foot + skin) continue;
            // Only a flat top can serve as a stair tread. Use its local footprint
            // to avoid lifting near an empty corner of a rotated bounding box.
            ExtractColliderTransform(obj, box, out var center, out var ext, out var rotation, out _);
            if (Math.Abs(Vector3.Transform(Vector3.UnitY, rotation).Y) < .99999f) continue;
            var inverse = Quaternion.Conjugate(rotation);
            var local = Vector3.Transform(next - center, inverse);
            var advance = Vector3.Transform(travel, inverse);
            var gap = local - Vector3.Clamp(local, -ext, ext);
            gap.Y = 0;
            if (Vector3.Dot(gap, advance) >= 0) continue;
            if (round)
            {
                if (gap.LengthSquared() > half.X * half.X) continue;
            }
            else
            {
                var footprint = Vector3.Abs(Vector3.Transform(Vector3.UnitX * half.X, inverse))
                              + Vector3.Abs(Vector3.Transform(Vector3.UnitZ * half.Z, inverse));
                if (Math.Abs(gap.X) > footprint.X || Math.Abs(gap.Z) > footprint.Z) continue;
            }
            rise = height;
        }
        if (rise == 0) return;

        // Reserve headroom over both the current and destination footprints.
        // Include high risers, overhangs and dynamic bodies in the clearance check.
        var sweptCenter = bounds.Center + travel * .5f;
        var sweptHalf = half + Vector3.Abs(travel) * .5f;
        foreach (var obj in scene.Objects)
        {
            if (!Solid(obj) || PrimaryCollider(obj) is not { Trigger: false } obstacle) continue;
            var blocked = Bounds.From(obj, obstacle);
            if (blocked.Center.Y + blocked.Half.Y <= foot + rise + skin ||
                blocked.Center.Y - blocked.Half.Y >= foot + rise + 2 * half.Y - skin) continue;
            var distance = Vector3.Abs(sweptCenter - blocked.Center) - (sweptHalf + blocked.Half);
            if (distance.X < -skin && distance.Z < -skin) return;
        }
        owner.TrySetWorldPosition(owner.WorldPosition + Vector3.UnitY * rise);

        bool Solid(GameObject obj) => obj.Components.Count != 0 && obj.ActiveInHierarchy &&
            !Ignored(owner, obj) && !InIgnoredHierarchy(obj, owner);
    }
}
