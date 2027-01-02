using System.Numerics;
using System.Runtime.CompilerServices;
using BepuPhysics.Collidables;
using BepuUtilities.Memory;

namespace CuiGuang.Core;

public sealed partial class Physics
{
    // Store only managed geometry in the cache. A replacement mesh invalidates it
    // without binding the lifetime of a scene or an animation to a native buffer.
    sealed class MeshGeometry
    {
        static readonly ConditionalWeakTable<GameObject, MeshGeometry> cache = new();
        Mesh[] sources = [];
        public Vector3[] Vertices = [];
        public Vector3 Center, Half;
        int[] triangles = [];
        int[]? hull;
        World.PickBox[]? blocks;

        public static MeshGeometry For(GameObject owner)
        {
            var item = cache.GetValue(owner, _ => new());
            if (!System.Runtime.InteropServices.CollectionsMarshal.AsSpan(owner.Meshes).SequenceEqual(item.sources))
                item.Build(owner);
            return item;
        }

        void Build(GameObject owner)
        {
            sources = owner.Meshes.ToArray();
            hull = null;
            blocks = null;
            var points = new List<Vector3>();
            var indices = new List<int>();
            var min = new Vector3(float.PositiveInfinity);
            var max = new Vector3(float.NegativeInfinity);
            foreach (var mesh in sources)
            {
                int start = points.Count;
                foreach (var vertex in mesh.Vertices)
                {
                    points.Add(vertex.Position);
                    min = Vector3.Min(min, vertex.Position);
                    max = Vector3.Max(max, vertex.Position);
                }
                for (int i = 0; i + 2 < mesh.Indices.Length; i += 3)
                {
                    int a = mesh.Indices[i], b = mesh.Indices[i + 1], c = mesh.Indices[i + 2];
                    if ((uint)a >= mesh.VertexCount || (uint)b >= mesh.VertexCount || (uint)c >= mesh.VertexCount) continue;
                    indices.Add(start + a); indices.Add(start + b); indices.Add(start + c);
                }
            }
            Vertices = points.ToArray();
            triangles = indices.ToArray();
            Center = (min + max) * .5f;
            Half = Vector3.Max((max - min) * .5f, new(.001f));
        }

        int[] BuildHull()
        {
            if (!HasVolume(Vertices)) return [];
            var pool = new BufferPool();
            try
            {
                ConvexHullHelper.ComputeHull(Vertices.AsSpan(), pool, out var data);
                var indices = new List<int>();
                for (int face = 0; face < data.FaceStartIndices.Length; face++)
                {
                    data.GetFace(face, out var f);
                    for (int i = 2; i < f.VertexCount; i++)
                    {
                        indices.Add(f[0]); indices.Add(f[i - 1]); indices.Add(f[i]);
                    }
                }
                return indices.ToArray();
            }
            finally { pool.Clear(); }
        }

        public int[] Indices(bool convex) => convex ? hull ??= BuildHull() : triangles;

        // Build only on a ray entering a large triangle mesh. Contiguous
        // blocks preserve source order, including the normal at a shared edge.
        public World.PickBox[]? Blocks(int[] indices)
        {
            const int stride = 32 * 3;
            if (indices != triangles || indices.Length < 4 * stride) return null;
            if (blocks != null) return blocks;
            var result = new World.PickBox[1 + (indices.Length - 1) / stride];
            for (int i = 0; i < result.Length; i++)
            {
                int start = i * stride;
                int end = start + Math.Min(stride, indices.Length - start);
                var min = Vertices[indices[start]];
                var max = min;
                for (int j = start + 1; j < end; j++)
                {
                    var point = Vertices[indices[j]];
                    min = Vector3.Min(min, point);
                    max = Vector3.Max(max, point);
                }
                var pad = (Vector3.Max(Vector3.Abs(min), Vector3.Abs(max)) + Vector3.One) * 1e-5f;
                result[i] = new(min - pad, max + pad, start, end);
            }
            return blocks = result;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static Cylinder RayCylinder(Vector3 half) =>
        new(Math.Max(.001f, Math.Max(half.X, half.Z)), half.Y * 2);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static Capsule RayCapsule(Vector3 half)
    {
        float radius = Math.Min(half.Y, Math.Max(.001f, Math.Max(half.X, half.Z)));
        return new(radius, Math.Max(.002f, 2 * (half.Y - radius)));
    }

    static bool RayHitShape(GameObject obj, ColliderComponent col, Vector3 origin, Vector3 direction,
        out float distance, out Vector3 normal)
    {
        ExtractColliderTransform(obj, col, out var center, out var half, out var rotation, out bool sphere);
        if (col.Shape is CollisionShape.Capsule or CollisionShape.Cylinder)
        {
            var pose = new BepuPhysics.RigidPose(center, obj.WorldRotation);
            if (col.Shape == CollisionShape.Cylinder)
                return RayCylinder(half).RayTest(pose, origin, direction, out distance, out normal);
            return RayCapsule(half).RayTest(pose, origin, direction, out distance, out normal);
        }
        if (col.Shape is CollisionShape.StaticMesh or CollisionShape.ConvexHull &&
            Matrix4x4.Invert(obj.World, out var inverse))
        {
            var geometry = MeshGeometry.For(obj);
            var indices = geometry.Indices(col.Shape == CollisionShape.ConvexHull);
            if (indices.Length != 0)
            {
                var o = Vector3.TransformNormal(origin - center, inverse);
                var d = Vector3.TransformNormal(direction, inverse);
                distance = float.PositiveInfinity;
                normal = default;
                if (!RayHitCollider(o, d, geometry.Center, geometry.Half, Quaternion.Identity, false, 0, out _, out _)) return false;
                var points = geometry.Vertices;
                var blocks = geometry.Blocks(indices);
                var error = Vector3.Abs(o) * 1e-5f;
                for (int block = 0; block < (blocks?.Length ?? 1); block++)
                {
                    int start = 0, end = indices.Length;
                    if (blocks != null)
                    {
                        var box = blocks[block];
                        // Allow for cancellation when the ray starts far from a small surface.
                        box = box with { Min = box.Min - error, Max = box.Max + error };
                        if (!box.Intersects(o, d, 0, float.PositiveInfinity)) continue;
                        start = box.Start;
                        end = box.End;
                    }
                    for (int i = start; i < end; i += 3)
                    {
                        var a = points[indices[i]];
                        var b = points[indices[i + 1]];
                        var c = points[indices[i + 2]];
                        if (!Triangle.RayTest(a, b, c, o, d, out var t, out var n) &&
                            !Triangle.RayTest(c, b, a, o, d, out t, out n)) continue;
                        if (t >= distance) continue;
                        distance = t;
                        normal = n;
                    }
                }
                if (!float.IsFinite(distance)) return false;
                normal = Vector3.Normalize(Vector3.TransformNormal(normal, Matrix4x4.Transpose(inverse)));
                return true;
            }
        }
        return RayHitCollider(origin, direction, center, half, rotation, sphere, 0, out distance, out normal);
    }
}
