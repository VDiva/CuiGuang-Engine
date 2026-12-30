using System.Numerics;

namespace CuiGuang.Rendering;

internal readonly struct Frustum
{
    private readonly Vector4 _left, _right, _bottom, _top, _near, _far;

    public Frustum(Matrix4x4 viewProjection)
    {
        // Row vectors multiply the matrix columns. Direct3D clips x,y to ±w and z to [0,w].
        var m = viewProjection;
        var x = new Vector4(m.M11, m.M21, m.M31, m.M41);
        var y = new Vector4(m.M12, m.M22, m.M32, m.M42);
        var z = new Vector4(m.M13, m.M23, m.M33, m.M43);
        var w = new Vector4(m.M14, m.M24, m.M34, m.M44);
        _left = w + x;
        _right = w - x;
        _bottom = w + y;
        _top = w - y;
        _near = z;
        _far = w - z;
    }

    public bool Intersects(Vector3 localCenter, Vector3 localExtents, in Matrix4x4 world)
    {
        var center = new Vector4(Vector3.Transform(localCenter, world), 1);
        var x = new Vector4(world.M11, world.M12, world.M13, 0) * localExtents.X;
        var y = new Vector4(world.M21, world.M22, world.M23, 0) * localExtents.Y;
        var z = new Vector4(world.M31, world.M32, world.M33, 0) * localExtents.Z;

        // Project the three transformed half-axes. Reflections preserve their absolute contributions.
        bool Outside(Vector4 plane)
        {
            float radius = MathF.Abs(Vector4.Dot(plane, x)) + MathF.Abs(Vector4.Dot(plane, y))
                + MathF.Abs(Vector4.Dot(plane, z));
            return Vector4.Dot(plane, center) + radius < -1e-5f;
        }

        return !Outside(_left) && !Outside(_right) && !Outside(_bottom) && !Outside(_top)
            && !Outside(_near) && !Outside(_far);
    }
}
