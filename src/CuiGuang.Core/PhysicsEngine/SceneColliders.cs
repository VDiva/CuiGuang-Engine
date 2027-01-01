using System.Numerics;
using CuiGuang.Core.PhysicsEngine;

namespace CuiGuang.Core;

public sealed partial class Physics
{
    // A rigid body owns one transform. Solids determine mobility even when a sensor
    // precedes them in the component list. A triangle mesh is always a fixed surface.
    internal static ColliderComponent? PrimaryCollider(GameObject obj) => PrimaryCollider(obj, out _);

    static ColliderComponent? PrimaryCollider(GameObject obj, out bool multiple)
    {
        multiple = false;
        ColliderComponent? primary = null;
        foreach (var component in obj.Components)
            if (component is ColliderComponent { Enabled: true } col)
            {
                if (primary != null) multiple = true;
                if (primary == null || primary.Trigger && !col.Trigger) primary = col;
                if (multiple && !primary.Trigger) break;
            }
        return primary;
    }

    internal static RigidBodyComponent? MovableBody(GameObject obj)
    {
        var body = obj.Get<RigidBodyComponent>();
        if (body == null) return null;
        bool solid = false, movingSensor = false, sensor = false;
        foreach (var component in obj.Components)
        {
            if (component is not ColliderComponent { Enabled: true } col) continue;
            if (col.Shape == CollisionShape.StaticMesh) return null;
            if (col.Trigger) { sensor = true; movingSensor |= !col.Static; continue; }
            if (col.Static) return null;
            solid = true;
        }
        return solid || !sensor || movingSensor ? body : null;
    }

    static int ShapeRevision(GameObject obj)
    {
        var hash = new HashCode();
        bool mesh = false;
        foreach (var component in obj.Components)
        {
            if (component is not ColliderComponent { Enabled: true } col) continue;
            hash.Add(col);
            hash.Add(col.Shape);
            hash.Add(col.Center);
            hash.Add(col.Size);
            hash.Add(col.Trigger);
            hash.Add(col.Static);
            hash.Add(col.Bounce);
            mesh |= col.Shape is CollisionShape.StaticMesh or CollisionShape.ConvexHull;
        }
        if (mesh)
            foreach (var geometry in obj.Meshes) hash.Add(geometry);
        return hash.ToHashCode();
    }

    static PhysicsBodyDesc DescribeShape(GameObject obj, ColliderComponent col)
    {
        ExtractColliderTransform(obj, col, out var center, out var half, out _, out _);
        half = Vector3.Max(half, new(.001f));
        float radius = Math.Max(half.X, half.Z);
        if (col.Shape == CollisionShape.Capsule) radius = Math.Min(half.Y, radius);
        var desc = new PhysicsBodyDesc
        {
            Position = center,
            Rotation = obj.WorldRotation,
            Shape = col.Shape switch
            {
                CollisionShape.Sphere => PhysicsShapeKind.Sphere,
                CollisionShape.Capsule => PhysicsShapeKind.Capsule,
                CollisionShape.Cylinder => PhysicsShapeKind.Cylinder,
                CollisionShape.ConvexHull => PhysicsShapeKind.ConvexHull,
                CollisionShape.StaticMesh => PhysicsShapeKind.StaticMesh,
                _ => PhysicsShapeKind.Box
            },
            Size = half * 2,
            Radius = radius,
            Length = col.Shape == CollisionShape.Capsule ? Math.Max(.002f, 2 * (half.Y - radius)) : half.Y * 2,
            IsStatic = !col.Trigger,
            IsKinematic = col.Trigger,
            IsTrigger = col.Trigger,
            AllowSleep = false,
            Layer = obj.Layer,
            Owner = obj,
            Collider = col,
            UserData = obj,
            Material = new PhysicsMaterial(Restitution: Math.Clamp(col.Bounce, 0, 1))
        };
        if (col.Shape is CollisionShape.ConvexHull or CollisionShape.StaticMesh)
            AttachGeometry(obj, desc);
        return desc;
    }

    // Imported vertices are already in object space. Bake scale (including parent
    // transforms) into the points once, preserving the separate rigid body pose.
    static void AttachGeometry(GameObject owner, PhysicsBodyDesc desc)
    {
        var local = owner.World * Matrix4x4.CreateFromQuaternion(Quaternion.Conjugate(desc.Rotation));
        var vertices = new List<Vector3>();
        var indices = new List<int>();
        foreach (var geometry in owner.Meshes)
        {
            int start = vertices.Count;
            foreach (var vertex in geometry.Vertices)
                vertices.Add(Vector3.TransformNormal(vertex.Position, local));
            if (desc.Shape != PhysicsShapeKind.StaticMesh) continue;
            var source = geometry.Indices;
            for (int i = 0; i + 2 < source.Length; i += 3)
            {
                int a = source[i], b = source[i + 1], c = source[i + 2];
                if ((uint)a >= geometry.VertexCount || (uint)b >= geometry.VertexCount || (uint)c >= geometry.VertexCount) continue;
                // Bepu accepts clockwise triangles. Duplicate the back face so that
                // two-sided surfaces and mirrored transforms also block motion.
                indices.Add(start + a); indices.Add(start + b); indices.Add(start + c);
                indices.Add(start + c); indices.Add(start + b); indices.Add(start + a);
            }
        }
        if (desc.Shape == PhysicsShapeKind.StaticMesh ? indices.Count == 0 : !HasVolume(vertices))
        {
            Debug.Log($"{owner.Name} · 碰撞网格无效，临时使用盒碰撞体。");
            desc.Shape = PhysicsShapeKind.Box;
            return;
        }
        desc.MeshVertices = vertices.ToArray();
        if (indices.Count != 0) desc.MeshIndices = indices.ToArray();
    }

    static bool HasVolume(IReadOnlyList<Vector3> points)
    {
        if (points.Count < 4) return false;
        Vector3 edge = default, normal = default;
        foreach (var p in points)
        {
            var v = p - points[0];
            if (edge == default) { if (v.LengthSquared() > 1e-12f) edge = Vector3.Normalize(v); }
            else if (normal == default)
            {
                var cross = Vector3.Cross(edge, v);
                if (cross.LengthSquared() > 1e-12f) normal = Vector3.Normalize(cross);
            }
            else if (MathF.Abs(Vector3.Dot(v, normal)) > 1e-6f) return true;
        }
        return false;
    }

    static PhysicsBodyHandle RegisterShapes(BepuWorld world, GameObject obj, ColliderComponent primary, RigidBodyComponent? rb)
    {
        bool character = obj.Get<CharacterComponent>() != null;
        var root = DescribeShape(obj, primary);
        List<PhysicsBodyDesc>? solids = null, extras = null;
        foreach (var component in obj.Components)
        {
            if (component is not ColliderComponent { Enabled: true } col || col == primary) continue;
            var child = DescribeShape(obj, col);
            if (rb == null || col.Trigger)
            {
                (extras ??= []).Add(child);
                continue;
            }
            solids ??= [DescribeShape(obj, primary)];
            solids.Add(child);
        }
        if (rb != null)
        {
            root.IsStatic = root.IsKinematic = false;
            root.LockRotation = character;
            root.Mass = rb.Mass;
            root.ContinuousDetection = true;
            root.UseGravity = rb.Gravity;
            root.LinearDamping = rb.Drag;
            root.LinearVelocity = rb.Velocity;
            if (character) root.Material = root.Material with { Friction = .1f };
            if (solids != null)
            {
                var inverse = Quaternion.Conjugate(root.Rotation);
                foreach (var part in solids)
                {
                    part.Position = Vector3.Transform(part.Position - root.Position, inverse);
                    part.Rotation = Quaternion.Identity;
                }
                root.Parts = solids.ToArray();
            }
        }
        var handle = world.AddBody(root);
        if (extras != null)
            foreach (var extra in extras)
                world.AttachShape(handle, world.AddBody(extra));
        return handle;
    }
}
