using System.Numerics;
using CuiGuang.Core;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    public sealed partial class ViewHandles
    {
        // Separate targets from the object-manipulation segments sent to the host.
        readonly record struct Arm(Vector2 Base, Vector2 End, Vector3 Axis);
        readonly Arm[] orientationArms = new Arm[6];
        int orientationCount;
        Vector2 orientationCenter;
        float orientationScale;

        public void PrepareScene(RenderFrame frame, string tool, int locked, UiView ui, Scene? scene, float dpi)
        {
            Prepare(frame, tool, locked, ui, scene);
            if (frame.Width < 200 * dpi || frame.Height < 160 * dpi || dpi <= 0) return;
            scale = new(2f / frame.Width, -2f / frame.Height);
            orientationScale = dpi;
            orientationCenter = new(frame.Width - 56 * dpi, 55 * dpi);
            Span<Vector3> basis = stackalloc Vector3[3];
            for (int i = 0; i < 3; i++)
                basis[i] = Vector3.TransformNormal(WorldAxis(i), frame.View);

            // The view's positive Z points toward the eye. Draw the rear cones,
            // then the visible faces of the cube, then the near cones.
            for (int layer = 0; layer < 2; layer++)
            {
                for (int i = 0; i < 3; i++)
                {
                    bool positive = (basis[i].Z >= 0) == (layer == 1);
                    Vector3 axis = positive ? basis[i] : -basis[i];
                    Vector2 projected = Screen(axis);
                    float length = projected.Length();
                    // An end-on cone would cover the central projection switch.
                    if (length < .25f) continue;
                    Vector2 direction = projected / length;
                    Vector2 start = orientationCenter + direction * (12 * dpi);
                    Vector2 tip = start + projected * (21 * dpi);
                    Vector4 color = !positive ? new(.81f, .81f, .81f, 1) : i switch
                    {
                        0 => new(1, .29f, .32f, 1),
                        1 => new(.58f, .92f, .18f, 1),
                        _ => new(.20f, .60f, 1, 1)
                    };
                    Cone(start, tip, axis, color);
                    Vector2 end = positive ? tip + direction * (8 * dpi) : tip;
                    orientationArms[orientationCount++] = new(start, end, positive ? WorldAxis(i) : -WorldAxis(i));
                }
                if (layer == 0)
                {
                    for (int i = 0; i < 3; i++)
                    {
                        var normal = basis[i].Z >= 0 ? basis[i] : -basis[i];
                        if (normal.Z < .001f) continue;
                        var center = orientationCenter + Screen(normal) * (7 * dpi);
                        var u = Screen(basis[(i + 1) % 3]) * (7 * dpi);
                        var v = Screen(basis[(i + 2) % 3]) * (7 * dpi);
                        float light = .75f + .18f * normal.Y - .14f * normal.X + .12f * normal.Z;
                        Vector4 face = new(light, light, light, 1);
                        Point(center - u - v, face); Point(center + u - v, face); Point(center + u + v, face);
                        Point(center - u - v, face); Point(center + u + v, face); Point(center - u + v, face);
                    }
                }
            }
            for (int i = 0; i < orientationCount; i++)
            {
                var arm = orientationArms[i];
                if (arm.Axis.X + arm.Axis.Y + arm.Axis.Z > 0)
                    AxisLetter(arm.End, arm.Axis);
            }
        }

        static Vector3 WorldAxis(int i) => i == 0 ? Vector3.UnitX : i == 1 ? Vector3.UnitY : Vector3.UnitZ;
        static Vector2 Screen(Vector3 direction) => new(direction.X, -direction.Y);

        void Cone(Vector2 start, Vector2 tip, Vector3 axis, Vector4 color)
        {
            // Project a circular base perpendicular to the axis. The side normal
            // gives both the silhouette and the highlight on the cone.
            var u = Vector3.Normalize(new Vector3(-axis.Y, axis.X, 0));
            var v = Vector3.Cross(axis, u);
            const int sides = 16;
            float radius = 5.5f * orientationScale;
            var previous = u;
            for (int k = 1; k <= sides; k++)
            {
                var (s, c) = MathF.SinCos(k * MathF.Tau / sides);
                var next = u * c + v * s;
                var normal = (previous + next) * .5f + axis * (5.5f / 21f);
                Vector2 a = start + Screen(previous) * radius;
                Vector2 b = start + Screen(next) * radius;
                if (normal.Z >= 0)
                {
                    float shade = .84f + .22f * normal.Y - .14f * normal.X + .1f * normal.Z;
                    var lit = new Vector4(color.X * shade, color.Y * shade, color.Z * shade, 1);
                    Point(a, lit); Point(b, lit); Point(tip, lit);
                }
                if (axis.Z < 0)
                {
                    var cap = Vector4.Lerp(color, Vector4.One, .25f);
                    Point(a, cap); Point(b, cap); Point(start, cap);
                }
                previous = next;
            }
        }

        void AxisLetter(Vector2 center, Vector3 axis)
        {
            float dpi = orientationScale;
            // Draw the shadow first so the axis names stay legible over bright sky.
            for (int layer = 0; layer < 2; layer++)
            {
                Vector4 ink = layer == 0 ? new(.18f, .18f, .18f, 1) : Vector4.One;
                var origin = center + new Vector2(0, layer == 0 ? dpi : 0);
                void Stroke(float x, float y, float a, float b) =>
                    Line(origin + new Vector2(x, y) * dpi, origin + new Vector2(a, b) * dpi, 1.6f * dpi, ink, -1);
                if (axis.X > 0) { Stroke(-3, -4, 3, 4); Stroke(3, -4, -3, 4); }
                if (axis.Y > 0) { Stroke(-3, -4, 0, 0); Stroke(3, -4, 0, 0); Stroke(0, 0, 0, 4); }
                if (axis.Z > 0) { Stroke(-3, -4, 3, -4); Stroke(3, -4, -3, 4); Stroke(-3, 4, 3, 4); }
            }
        }

        /// <summary>Zero selects the projection switch. The six other targets return the world-space camera side.</summary>
        public bool TryPickOrientation(Vector2 point, out Vector3 side)
        {
            side = default;
            if (orientationCount == 0) return false;
            if (Vector2.DistanceSquared(point, orientationCenter) <= 81 * orientationScale * orientationScale)
                return true;
            for (int i = orientationCount - 1; i >= 0; i--)
            {
                var arm = orientationArms[i];
                var delta = arm.End - arm.Base;
                float t = Math.Clamp(Vector2.Dot(point - arm.Base, delta) / delta.LengthSquared(), 0, 1);
                if (Vector2.DistanceSquared(point, arm.Base + t * delta) > 36 * orientationScale * orientationScale)
                    continue;
                side = arm.Axis;
                return true;
            }
            return false;
        }
    }
}
