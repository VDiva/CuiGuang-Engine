using System;
using System.Numerics;
using static System.MathF;

namespace CuiGuang.Core;

public static partial class Garden
{
    private sealed partial class Builder
    {
        private void Terrace()
        {
            Begin("石阶 · 望湖台", new(0, .63f, -1.45f), Stone);
            Box(new(0, -.047f, -1.488f), 9.052f, 1.152f, 2.688f, C(0x37404A));
            for (int z = 0; z < 4; ++z)
                for (int x = 0; x < 9; ++x)
                    Slab(new((x - 4) * 1.032f, .63f, -2.56f + z * .701f), 1.026f, .693f, .174f, Vary(C(0x938D84)));
            for (int k = 0; k < 4; ++k)
            {
                float z = .027f + k * .345f;
                float top = .632f - k * .125f;
                for (int j = -1; j <= 1; ++j)
                    Slab(new Vector3(j * 1.045f, top, z), 1.038f, .393f, .197f + .07f * (3 - k), Vary(C(0x9B978B), .055f));
            }
            foreach (int s in new[] { -1, 1 })
            {
                var face = new Vector3(s * 1.648f, .569f, .514f);
                var forward = new Vector3(0, -.34f, .94f);
                Solid(face, X * .11f, Vector3.Cross(forward, X) * .117f, forward * .74f, C(0x918E83));
                Box(new(3.157f * s, .316f, -.056f), 2.849f, .534f, .32f, C(0x54585B));
            }

            Begin("青石甬道", new(0, .125f, 4.2f), Stone);
            Box(new(0, -.258f, 6.1f), 3.969f, .693f, 10.2f, C(0x373F42));
            float start = 1.19f;
            for (int row = 0; row < 17; ++row)
            {
                float size = Rand(.468f, .71f);
                float across = -1.395f;
                while (across < 1.38f)
                {
                    float end = across + Rand(.721f, 1.199f);
                    if (end > .917f) end = 1.395f;
                    var tone = Vector3.Lerp(C(0x7D8790), C(0xAC9F91), Rand(0, 1));
                    Slab(new((across + end) * .5f, Rand(.119f, .133f), start + .5f * size),
                        end - across - .009f, size - .009f, .078f, Vary(tone));
                    across = end;
                }
                start += size;
            }
            for (int j = -1; j < 2; j += 2)
            {
                Box(new Vector3(j * 1.643f, .10f, 5.79f), .482f, .06f, 10.269f, C(0x585C62));
                for (int i = 0; i < 17; ++i)
                    Slab(new(j * 1.452f, .154f, 1.595f + i * .59f), .099f, .585f, .079f, Vary(C(0xA59D8E)));
            }
        }

        // Paving cut from rough stone. Tiny chamfers catch the low sun.
        private void Slab(Vector3 top, float width, float depth, float height, Vector3 color)
        {
            float x = width * .5f, z = depth * .5f;
            float bevel = Min(.016f, x * .21f);
            float c = Min(x * .42f, Rand(.022f, .054f));
            Span<Vector3> polygon =
            [
                new(-x+c,0,z), new(x-c,0,z), new(x,0,z-c), new(x,0,-z+c),
                new(x-c,0,-z), new(-x+c,0,-z), new(-x,0,-z+c), new(-x,0,z-c)
            ];
            for (int j = 0; j < 8; j++)
            {
                var a = polygon[j];
                var b = polygon[(j + 1) % 8];
                var shrink = new Vector3((x - bevel) / x, 1, (z - bevel) / z);
                var u = top + a * shrink;
                var v = top + b * shrink;
                var p = top + a - Y * bevel;
                var q = top + b - Y * bevel;
                Tri(top, u, v, color, Y);
                Quad(u, v, q, p, color * 1.089f, Y);
                Quad(p, q, top + b - height * Y, top + a - height * Y, color * .782f, a + b);
            }
        }

        // Irregular ring mesh shared by boulders and clumps of leaves. The
        // changing outline and per-face value shifts keep silhouettes organic.
        private void Mass(Vector3 p, Vector3 size, Vector3 color, int n, float rough = .18f)
        {
            Span<Vector3> lower = stackalloc Vector3[n];
            Span<Vector3> upper = stackalloc Vector3[n];
            float seed = Rand(0, Tau);
            for (int i = 0; i < n; i++)
            {
                float a = seed + Tau * i / n, b = a + PI / n;
                float r0 = Rand(1 - rough, 1 + rough);
                float r1 = Rand(.745f - rough, .805f + rough);
                lower[i] = p + size * new Vector3(r0 * Cos(a), -.35f + Rand(-rough, rough), r0 * Sin(a));
                upper[i] = p + size * new Vector3(r1 * Cos(b), .50f + Rand(-rough, rough), r1 * Sin(b));
            }
            var high = p + size * new Vector3(Rand(-.35f, .35f), Rand(.771f, 1.088f), Rand(-.35f, .35f));
            var low = p - size * Y;
            for (int i = 0; i < n; i++)
            {
                int next = (i + 1) % n;
                Tri(low, lower[i], lower[next], Vary(color * .675f), -Y);
                Tri(lower[i], lower[next], upper[i], Vary(color * .883f), lower[i] - p);
                Tri(upper[i], upper[next], lower[next], Vary(color), lower[next] - p);
                Tri(high, upper[i], upper[next], Vary(color * 1.16f), Y);
            }
        }

        private void FarShore()
        {
            Vector3 shore = new(-10.52f, 0, -26.5f);
            Begin("烟岚古塔", shore, new Material("远景", .98f, Kind: 7));
            var tone = C(0x34505A);
            Mass(shore - X - Y * .72f, new(6.07f, 1.65f, 2.522f), tone, 14);
            Mass(shore - Y * .085f, new(1.93f, .718f, 1.818f), tone, 8);
            for (int i = 0; i < 21; i++)
            {
                float x = Rand(-5.879f, 4.129f);
                var p = shore + new Vector3(x, -.42f, Rand(-1.202f, 1.278f));
                Mass(p, new(Rand(.635f, 1.68f), Rand(.495f, 1.08f), 1.432f), tone, 6);
                if (Abs(x) < 1.343f) continue;
                float h = Rand(.94f, 2.207f);
                float lean = Rand(-.271f, .258f);
                Tube(p, p + Y * h + X * lean, .07f, .031f, tone, 4);
                for (int j = 0; j < 4; ++j)
                {
                    var center = p + Y * (h * (.534f + .147f * j)) + X * (lean + Rand(-.091f, .091f));
                    var radius = (h * .294f) * (1 - j * .171f);
                    Tube(center, center + Y * (h * .262f), radius, radius * .167f, tone, 6);
                }
            }
            for (int k = 0; k < 4; k++)
            {
                float r = 1.03f - .124f * k;
                var center = shore + Y * (1.34f + .68f * k);
                Box(center - Y * .318f, r, .862f, r, tone);
                Vector3 Tip(int step) => center + new Vector3(step * r / 6f, Pow(Abs(step / 6f), 4) * .124f, r);
                for (int i = -6; i < 6; i++)
                {
                    var a = Tip(i); var b = Tip(i + 1);
                    Rail(a, b, .111f, 2 * r, tone);
                    Tri(a, b, center + Y * .409f, tone, Y);
                    Tri(a - 2 * r * Z, b - 2 * r * Z, center + Y * .409f, tone, Y);
                }
                foreach (int s in new[] { -1, 1 })
                    Tri(Tip(6 * s), Tip(6 * s) - 2 * r * Z, center + Y * .409f, tone, Y);
            }
            Tube(shore + Y * 3.53f, shore + Y * 4.461f, .087f, .012f, tone, 6);
        }

        private void Shore(int side)
        {
            Begin(side > 0 ? "湖岸 · 东" : "湖岸 · 西", new(side * 3.66f, 0, 2.15f), Rock);
            for (int i = 0; i < 12; ++i)
            {
                float z = -1.7f + i * 1.099f;
                float w = 1.724f + .84f * Sin(i * 1.42f) + Rand(.34f, .656f);
                Mass(new(side * (1.715f + w), -.507f, z), new(w + .644f, .736f, 1.624f), C(0x525546), 9, .131f);
            }
            for (int i = 0; i < 172; ++i)
            {
                float x = Rand(1.977f, 6.311f), z = Rand(-1.933f, 8.16f);
                if (z < .63f && x < 4.883f) continue;
                float scale = Rand(.121f, .714f) * Math.Clamp((x - 1.543f) * 1.18f, .46f, 1.25f);
                float h = scale * Rand(.38f, .917f);
                Vector3 center = new(side * x, x < 4.5f ? -.027f : -.295f, z);
                Vector3 size = new(scale, h * .82f, scale * Rand(.562f, 1.42f));
                var color = Vector3.Lerp(C(0x283848), C(0x836856), Rand(0, 1));
                Use(Rock);
                Mass(center, size, color, 8, .15f);
                if (i % 3 == 0)
                {
                    Use(Leaf);
                    var moss = Vary(C(0x43532A), .217f);
                    for (int part = 0; part < 3; ++part)
                    {
                        var p = center + size * new Vector3(Rand(-.386f, .36f), .693f, Rand(-.34f, .331f));
                        Mass(p, size * new Vector3(.5f, .291f, .471f), moss, 6, .25f);
                    }
                }
            }
            Use(Leaf);
            for (int index = 0; index < 233; index++)
            {
                float x = Rand(1.584f, 4.831f);
                float z = Rand(.23f, 7.046f);
                if (x < 2.126f && (Abs(z - 1.4f) < .32f || Abs(z - 4.38f) < .32f)) continue;
                float h = Rand(.184f, .611f);
                var stem = new Vector3(side * x, x < 1.98f ? .123f : .012f, z);
                var color = index % 5 == 0 ? C(0xEBA43D) : Vector3.Lerp(C(0x79652D), C(0xB3A744), Rand(0, 1));
                for (int i = 0; i < 12; ++i)
                {
                    float a = Rand(0, Tau);
                    var dir = new Vector3(Cos(a), 0, Sin(a));
                    var p = stem + dir * Rand(.013f, .101f);
                    var width = Vector3.Cross(dir, Y) * Rand(.008f, .034f);
                    var blade = dir * (h * Rand(.21f, .76f)) + Y * (h * Rand(.511f, 1.1f));
                    var middle = p + blade * .503f + Y * (.13f * h);
                    var rootColor = Vary(color, .25f);
                    Quad(p - width, p + width, middle + width, middle - width, rootColor * .735f, Y);
                    Tri(middle - width, middle + width, p + blade, rootColor * 1.22f, Y);
                    if (i == 1 && index % 3 == 0)
                    {
                        var plume = p + (blade + Y * .162f) * 1.18f;
                        Tube(p, plume, .006f, .003f, rootColor, 3);
                        Tri(plume - width, plume + width, plume + Unit(blade) * .196f, C(0xFFDD83), Z);
                    }
                }
            }
        }
    }
}
