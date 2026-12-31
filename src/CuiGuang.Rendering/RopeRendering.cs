using System.Numerics;
using CuiGuang.Core;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    readonly List<GameObject> _ropeStyles = [];
    int _ropeCount;

    // Use one instanced cylinder mesh, with no scene objects created during simulation.
    // The sag is visual only. The physical constraint acts between the two endpoints.
    void QueueRope(Scene scene, GameObject owner, RopeComponent rope)
    {
        if (!rope.TryGetAnchor(scene, owner, out var end)) return;
        var origin = owner.WorldPosition;
        float distance = Vector3.Distance(origin, end);
        if (!float.IsFinite(distance) || distance < .0001f || !float.IsFinite(rope.Length)) return;

        if (_ropeCount == _ropeStyles.Count)
        {
            if (_ropeCount == 0) _ropeStyles.Add(World.Primitive("圆柱体"));
            else _ropeStyles.Add(_ropeStyles[0].Clone());
        }
        var style = _ropeStyles[_ropeCount++];
        style.Tint = rope.RopeColor;
        var mesh = style.Meshes[0];
        if (!_uploaded.TryGetValue(mesh, out var gpu))
            _uploaded.Add(mesh, gpu = new GpuMesh(this, mesh));
        gpu.LastUsed = _frameNumber;
        float length = Math.Max(distance, rope.Length);
        float sag = .43f * MathF.Sqrt((length - distance) * (length + distance));
        int segments = sag > rope.RopeRadius ? 12 : 1;
        float diameter = 2 * rope.RopeRadius;
        var previous = origin;
        bool selected = IsSelected(owner);
        for (int i = 1; i <= segments; i++)
        {
            float t = i / (float)segments;
            var point = Vector3.Lerp(origin, end, t) - Vector3.UnitY * (4 * sag * t * (1 - t));
            var delta = point - previous;
            float span = delta.Length();
            if (span > .00001f)
            {
                var y = delta / span;
                var x = Vector3.Normalize(Vector3.Cross(y, Math.Abs(y.Z) < .95f ? Vector3.UnitZ : Vector3.UnitX));
                var z = Vector3.Cross(x, y);
                var mid = (previous + point) * .5f;
                var world = Matrix4x4.CreateScale(diameter, span * .5f + rope.RopeRadius * .15f, diameter) *
                    new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, mid.X, mid.Y, mid.Z, 1);
                if (Matrix4x4.Invert(world, out var inverse))
                {
                    TriangleCount += mesh.Indices.Length / 3;
                    QueueMesh(style, 0, gpu, selected, world, Matrix4x4.Transpose(inverse), null, 1u, null, SurfaceModel.Standard);
                }
            }
            previous = point;
        }
    }
}
