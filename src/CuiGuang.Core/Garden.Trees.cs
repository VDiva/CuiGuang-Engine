using System;
using System.Numerics;
using static System.MathF;

namespace CuiGuang.Core;

public static partial class Garden
{
    private sealed partial class Builder
    {
        private static readonly Vector3[] Autumn =
        [
            C(0x91231A), C(0xBB2612), C(0xC62D0C), C(0xDE390D),
            C(0xEF570F), C(0xFD6810), C(0xEB400B), C(0xFF991A)
        ];

        private void Branch(float radius, float tip, params Vector3[] points)
        {
            Use(Bark);
            if (radius > .175f)
            {
                Trunk(points, radius, tip);
                return;
            }
            float previous = radius;
            for (int i = 1; i < points.Length; i++)
            {
                float r = radius + (tip - radius) * i / (points.Length - 1f);
                var color = Vary(C(0x48261B));
                Tube(points[i - 1], points[i], previous, r, color, 9);
                Mass(points[i], new(r * 1.088f), color, 7, .13f);
                previous = r;
            }
        }

        // Smooth the silhouette through each fork. Transport the cross-section
        // instead of overlapping disconnected cylindrical branch segments.
        private void Trunk(Vector3[] points, float radius, float tip)
        {
            const int sides = 16, rings = 4;
            var axis = Unit(Vector3.Cross(points[1] - points[0], Z));
            var steps = (points.Length - 1) * rings;
            for (int i = 0; i <= steps; ++i)
            {
                int seg = Math.Min(i / rings, points.Length - 2);
                Vector3 p = points[seg], q = points[seg + 1];
                var m = (q - points[Math.Max(0, seg - 1)]) * .5f;
                var n = (points[Math.Min(points.Length - 1, seg + 2)] - p) * .5f;
                float t = (float)i / rings - seg;
                var center = p + (q - p) * (t * t * (3 - 2 * t)) + (m * (1 - t) - n * t) * (t * (1 - t));
                var tangent = Unit((q - p) * (6 * t * (1 - t)) + m * ((1 - t) * (1 - 3 * t)) + n * (t * (3 * t - 2)));
                var across = Unit(Vector3.Cross(tangent, axis));
                axis = Unit(Vector3.Cross(across, tangent));
                float r = radius + (tip - radius) * i / steps;
                for (int side = 0; side < sides; side++)
                {
                    float a = side * Tau / sides + i * .069f;
                    var normal = Cos(a) * axis + Sin(a) * across;
                    var color = Vector3.Lerp(C(0x321D1B), C(0x5F3929), .5f + .5f * Cos(side * 37.81f));
                    VertexAt(center + r * normal * (1 + Sin(side * 4.22f) * .074f), normal, color, side / 16f, i / 4f);
                }
                if (i == 0) continue;
                int first = batch.Vertices.Count - sides;
                for (int side = 0; side < sides; side++)
                {
                    int a = first + side, b = first + (side + 1) % sides;
                    Indices(a - sides, b - sides, b); Indices(a - sides, b, a);
                }
            }
        }

        private void Roots(Vector3 p)
        {
            for (int i = 0; i < 8; ++i)
            {
                float a = i * PI / 4;
                var dir = new Vector3(Cos(a), 0, Sin(a));
                Branch(.229f, .055f, p + Y * .475f, p + dir * .478f + Y * .267f,
                       p + dir * Rand(.822f, 1.293f) - Y * .111f);
            }
        }

        private void Maple()
        {
            var root = new Vector3(-4.18f, .06f, 1.68f);
            Begin("霜枫", root, Bark);
            Roots(root);
            Vector3 a = new(-4.59f, 1.07f, 1.679f), b = new(-4.73f, 2.06f, 1.766f),
                    c = new(-4.422f, 3.20f, 1.956f), d = new(-4.581f, 4.053f, 2.231f),
                    e = new(-4.097f, 5.349f, 2.284f);
            Branch(.473f, .111f, root - Y * .24f, a, b, c, d, e);
            Branch(.201f, .065f, b, new(-5.39f, 2.71f, 1.695f), new(-5.72f, 3.72f, 1.757f));
            Branch(.192f, .047f, c, new(-3.772f, 3.569f, 2.28f), new(-3.201f, 4.179f, 2.824f), new(-2.29f, 4.487f, 2.954f));
            Branch(.128f, .046f, b, new(-4.04f, 2.578f, 1.793f), new(-3.553f, 3.137f, 1.527f));
            Vector3[] tips =
            [
                new(-5.93f, 3.578f, 1.871f), new(-5.29f, 3.861f, 1.37f),
                new(-5.463f, 4.624f, 2.473f), new(-5.22f, 5.639f, 2.112f),
                new(-4.234f, 5.323f, 2.84f), new(-4.149f, 4.529f, 1.763f),
                new(-3.629f, 5.245f, 2.419f), new(-3.116f, 5.391f, 3.479f),
                new(-3.29f, 4.705f, 3.181f), new(-2.566f, 4.439f, 3.139f),
                new(-2.092f, 4.748f, 3.065f), new(-3.624f, 3.303f, 1.641f),
                new(-4.713f, 4.653f, 2.894f), new(-5.861f, 3.145f, .143f),
                new(-3.943f, 4.02f, 2.335f), new(-5.675f, 3.172f, 2.527f)
            ];
            foreach (var tip in tips)
            {
                var origin = tip.Y > 4.3f ? d : tip.Y > 3.51f ? c : b;
                if (tip.X > -3.534f) origin = new(-3.201f, 4.179f, 2.824f);
                var elbow = Vector3.Lerp(origin, tip, .59f) - Y * .163f;
                Branch(.091f, .022f, origin, elbow, tip);
                for (int k = 0; k < 7; k++)
                {
                    float angle = k * .8976f + Rand(-.36f, .36f);
                    var p = tip + new Vector3(Cos(angle) * Rand(.225f, .602f), Rand(-.21f, .266f), Sin(angle) * .563f);
                    float size = Rand(.36f, .685f);
                    if (tip.X > -2.8f) size *= .743f;
                    Use(Bark);
                    Tube(elbow, p, .031f, .014f, C(0x4F2D26), 6);
                    Use(Leaf);
                    int baseHue = random.Next(0, 6);
                    var radius = new Vector3(size, .459f * size, size * .95f);
                    Mass(p, radius * .637f, Autumn[baseHue] * .778f, 8, .314f);
                    for (int j = 0; j < 128; j++)
                    {
                        float azimuth = Rand(0, Tau);
                        float q = Rand(-.955f, .995f);
                        float w = Sqrt(1 - q * q);
                        var normal = new Vector3(w * Cos(azimuth), q, w * Sin(azimuth));
                        var middle = p + radius * normal * Rand(.719f, 1.45f);
                        var warm = Autumn[Math.Clamp(baseHue + random.Next(-1, 3), 0, 7)] * (.93f + .18f * q);
                        var along = Unit(normal + Y * Rand(-.645f, .215f)) * Rand(.053f, .12f);
                        var across = Unit(Vector3.Cross(normal, new Vector3(.02f, 1, Rand(-.72f, .82f)))) * Rand(.037f, .073f);
                        Tri(middle - across, middle + across, middle + along, warm, Y + Z);
                        Tri(middle - across, middle + across, middle - along * .57f + Y * .012f, warm * .829f, Y + Z);
                    }
                }
            }
        }

        private void Pine()
        {
            var root = new Vector3(4.73f, 0, 2.137f);
            Begin("听风松", root, Bark);
            Roots(root);
            Vector3 a = new(5.059f, 1.204f, 2.231f), b = new(4.844f, 1.998f, 2.272f),
                    c = new(4.334f, 2.887f, 2.053f), d = new(4.375f, 3.63f, 1.873f),
                    e = new(3.766f, 4.527f, 2.02f), f = new(3.918f, 4.967f, 2.071f);
            Branch(.358f, .072f, root - Y * .211f, a, b, c, d, e, f);
            Bough(b, new(3.412f, 2.707f, 1.458f), .872f);
            Bough(b, new(5.584f, 2.422f, 2.575f), .907f);
            Bough(c, new(5.656f, 3.428f, 2.423f), 1.18f);
            Bough(d, new(3.169f, 4.013f, 1.986f), 1.02f);
            Bough(d, new(4.921f, 4.336f, 2.712f), 1.135f);
            Bough(e, new(2.874f, 5.012f, 2.236f), .817f);
            Bough(e, new(4.859f, 5.277f, 1.79f), 1.057f);
            Bough(f, new(3.335f, 5.623f, 1.878f), 1.036f);
        }

        private void Bough(Vector3 from, Vector3 p, float scale)
        {
            var joint = Vector3.Lerp(from, p, .577f) - Y * .177f;
            Branch(.094f, .036f, from, joint, p);
            for (int i = -4; i <= 4; i++)
            {
                var tip = p + new Vector3(i * .176f, .275f - Abs(i) * .061f + Rand(-.072f, .098f), Rand(-.492f, .452f)) * scale;
                var middle = Vector3.Lerp(joint, tip, .769f) - Y * .083f;
                Branch(.042f, .015f, joint, middle, tip);
                Use(Leaf);
                float r = Rand(.33f, .642f) * scale;
                var tone = Vector3.Lerp(C(0x132F36), C(0x4E6840), Rand(0, 1));
                Mass(tip, new(r * .879f, r * .278f, r * .879f), tone, 8, .301f);
                for (int j = 0; j < 156; j++)
                {
                    float a = Rand(0, Tau);
                    var direction = new Vector3(Cos(a), 0, Sin(a));
                    var center = tip + direction * (r * Rand(.275f, .988f));
                    bool lower = j % 3 != 1;
                    center += Y * Rand(-.089f, .075f);
                    var width = Vector3.Cross(direction, Y) * Rand(.043f, .116f);
                    var end = center + direction * Rand(.076f, .197f) + Y * Rand(.055f, .193f) * (lower ? -1 : 1);
                    var needleColor = Vary(tone * (lower ? .891f : 1.47f), .29f);
                    Tri(center - width, center + width, end, needleColor, Y + Z);
                    Tri(center, center - width * .647f, end - width * .625f, needleColor * .886f, Y + Z);
                }
            }
        }

        private void FallenLeaves()
        {
            Begin("落枫", new(0, .14f, 3.285f), Leaf);
            for (int i = 0; i < 298; i++)
            {
                bool air = i < 75;
                float x = air ? Rand(-4.361f, 3.31f) : Rand(-1.372f, 1.367f);
                if (Abs(x) < .774f && random.Next(4) != 0) continue;
                Vector3 p = new(x, air ? Rand(.473f, 5.057f) : .1365f, Rand(1.254f, 5.303f));
                if (air && x > -.7f && x < 1.39f) continue;
                float r = Rand(.021f, .057f);
                float a = Rand(0, Tau);
                var u = new Vector3(Cos(a), 0, Sin(a));
                var v = Unit(Vector3.Cross(u, Y) + Y * (air ? Rand(-2.81f, 2.376f) : .047f));
                var color = Autumn[random.Next(Autumn.Length)];
                for (int j = -2; j <= 2; j++)
                {
                    var d = (u * Cos(.774f * j) + v * Sin(.774f * j)) * (r * (1.2f - .187f * Abs(j)));
                    Tri(p - u * (.231f * r), p + d + v * (.284f * r), p + d - v * (.284f * r), color, Y);
                }
            }
        }
    }
}
