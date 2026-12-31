using System.Numerics;
using System.Runtime.InteropServices;
using CuiGuang.Core;

namespace CuiGuang.Rendering;

/// <summary>For a screen pixel (x,y), X*x + Y*y + Offset gives
/// (u/W, v/W, 1/W, Z/W) on the projected scroll viewport.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct UiClipProjection(Vector4 X, Vector4 Y, Vector4 Offset)
{
    public static bool TryCreate(UiQuad quad, out UiClipProjection projection)
    {
        projection = default;
        if (!quad.Visible) return false;
        // Invert the plane's homogeneous pixel transform before dividing by W.
        // This also works for mirrored canvases and corners behind the camera.
        var size = quad.Viewport * .5f;
        Vector3 Pixel(Vector4 p) => new((p.X+p.W)*size.X,(p.W-p.Y)*size.Y,p.W);
        var origin = quad.TopLeft;
        var right = quad.TopRight - origin;
        var down = quad.BottomLeft - origin;
        var o = Pixel(origin);
        var r = Pixel(right);
        var d = Pixel(down);
        var u = Vector3.Cross(d,o);
        float det = Vector3.Dot(r,u);
        if (det == 0 || !float.IsFinite(det)) return false;
        u /= det;
        var v = Vector3.Cross(o,r) / det;
        var w = Vector3.Cross(r,d) / det;
        var z = right.Z*u + down.Z*v + origin.Z*w;
        projection = new(new(u.X,v.X,w.X,z.X),new(u.Y,v.Y,w.Y,z.Y),new(u.Z,v.Z,w.Z,z.Z));
        return true;
    }
}
