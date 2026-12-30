using System;
using System.Numerics;
using static System.MathF;

namespace CuiGuang.Core;

public static partial class Garden
{
    private sealed partial class Builder
    {
        private static readonly Vector3 Vermilion = C(0xDA3922), Lacquer = C(0x9F231E),
            Gold = C(0xE7AD4A), Bronze = C(0xA66E35), Slate = C(0x314352), Ink = C(0x182831);
        private const float GateZ = -1.50f;

        private void Gate()
        {
            Begin("朱漆山门", new(0, .63f, GateZ), Wood);
            foreach (var s in new[] { -1, 1 })
            {
                var column = new Vector3(2.23f * s, .63f, GateZ);
                var wing = new Vector3(4.02f * s, .63f, GateZ);
                Pillar(column, .244f, 4.67f);
                Pillar(wing, .158f, 3.21f);
                Use(Wood);
                Box(wing - X * (.97f * s) + Y * 2.49f, 2.42f, .22f, .32f, Vermilion);
                Box(wing - X * (.97f * s) + Y * 2.84f, 2.45f, .35f, .28f, Ink);
                Box(wing + Y * 2.95f, .66f, .14f, .9f, Lacquer);
                for (int k = 0; k < 7; k++)
                    Box(wing - X * ((.28f + k * .203f) * s) + Y * 2.83f, .056f, .37f, .33f, Vermilion);
                Use(Brass);
                Box(wing - X * (.97f * s) + Y * 2.56f, 2.45f, .03f, .335f, Gold);
                Box(wing - X * (.97f * s) + Y * 2.985f, 2.45f, .042f, .352f, Gold);

                // Layered dougong blocks supporting the deep front and rear eaves.
                Use(Wood);
                for (int i = 0; i < 4; ++i)
                    Box(column + Y * (3.785f + i * .181f), .75f + i * .265f, .16f,
                         1.05f + i * .294f, i % 2 == 0 ? Vermilion : Ink);
                foreach (int facing in new[] { -1, 1 })
                {
                    float offset = .249f * facing;
                    Rail(column + Y * 2.852f + Z * offset, column - s * X * .744f + Y * 3.57f + Z * offset,
                         .12f, .108f, Lacquer);
                    Use(Brass);
                    Rail(column + Y * 2.902f + Z * (offset + facing * .055f),
                         column - s * X * .708f + Y * 3.57f + Z * (offset + facing * .055f), .035f, .015f, Gold);
                    Use(Wood);
                }
            }
            Use(Wood);
            var center = new Vector3(0, 4.61f, GateZ);
            Box(center, 5.61f, .845f, .43f, Ink);
            Box(center - .445f * Y, 5.83f, .204f, .73f, Vermilion);
            Box(center + .41f * Y, 6.14f, .205f, .82f, Lacquer);
            Box(center + .64f * Y, 6.50f, .234f, 1.13f, Vermilion);
            Use(Brass);
            foreach (int s in new[] { -1, 1 })
            {
                Box(center + s * Y * .283f, 5.48f, .044f, .49f, Gold);
                Box(center + s * Y * .387f, 5.84f, .03f, .76f, Gold);
                Box(center + s * Y * .541f, 6.05f, .047f, .87f, Bronze);
                for (int i = 0; i < 3; ++i)
                {
                    var medallion = center + X * (s * (1.105f + i * .372f)) + Z * .235f;
                    for (int j = 0; j < 4; ++j)
                    {
                        var a = j * PI * .5f;
                        var v = X * Cos(a) + Y * Sin(a);
                        var w = Y * Cos(a) - X * Sin(a);
                        Rail(medallion + .166f * v, medallion + .166f * w, .028f, .04f, Gold);
                    }
                    Tube(medallion, medallion + .05f * Z, .048f, .042f, Gold, 6, true);
                }
            }
            Plaque(center + Z * .485f);

            Begin("飞檐 · 琉璃瓦", new(0, 5.07f, GateZ), Tile);
            Roof(new(0, 5.15f, GateZ), 3.46f, 1.265f, .875f, .655f, 42);
            foreach (int s in new[] { -1, 1 })
                Roof(new(s * 3.318f, 3.635f, GateZ), 1.422f, .77f, .47f, .367f, 18);
        }

        private void Pillar(Vector3 basePoint, float r, float height)
        {
            Use(Stone);
            Box(basePoint + Y * (r * .35f), r * 3.8f, r * .7f, r * 3.8f, C(0x706C66));
            Box(basePoint + Y * (r * .85f), r * 3.15f, r * .35f, r * 3.15f, C(0xAB9C84));
            Tube(basePoint + Y * r, basePoint + Y * (r * 1.985f), r * 1.42f, r * 1.1f, C(0x657077), 12);
            Tube(basePoint + Y * (r * 1.76f), basePoint + Y * (r * 2.19f), r * 1.2f, r * 1.35f, C(0x948987), 12, true);
            Use(Wood);
            Tube(basePoint + Y * (r * 2.13f), basePoint + Y * height, r, r * .94f, Vermilion, 24);
            Use(Brass);
            foreach (float level in new[] { 2.23f * r, 2.8f * r, height - r * 5.94f, height - r * 5.5f })
                Tube(basePoint + Y * level, basePoint + Y * (level + r * .208f), r * 1.06f, r * 1.06f, Gold, 20, true);
            // Gilded lotus tips sit just above the stone post plinth.
            for (int j = 0; j < 12; j++)
            {
                float a = Tau * j / 12;
                var dir = new Vector3(Cos(a), 0, Sin(a));
                var edge = Vector3.Cross(Y, dir) * (.217f * r);
                var p = basePoint + r * (dir + Y * 2.85f);
                Tri(p - edge, p + edge, p + r * Y * (j % 2 == 0 ? .67f : .427f), Bronze, dir);
            }
        }

        private void Plaque(Vector3 p)
        {
            Use(Wood);
            Box(p, 1.72f, .807f, .185f, Lacquer);
            Use(Brass);
            Box(p + Z * .106f, 1.64f, .75f, .062f, Gold);
            Use(Tile);
            Box(p + Z * .137f, 1.561f, .671f, .036f, Ink);
            Use(Brass);
            // "淬光" in an inset cartouche. Coordinates in hundredths of a metre.
            void Stroke(int x, int y, int u, int v)
            {
                Vector3 a = p + new Vector3(.01f * x, .01f * y, .168f);
                Vector3 b = p + new Vector3(.01f * u, .01f * v, .168f);
                var l = Unit(b - a) * .016f;
                Rail(a - l, b + l, .041f, .027f, C(0xFFCF71));
            }
            Stroke(-58, 20, -51, 15); Stroke(-60, 5, -53, 0); Stroke(-58, -20, -50, -9);
            Stroke(-30, 24, -28, 18); Stroke(-44, 15, -13, 15);
            Stroke(-36, 11, -43, 1); Stroke(-38, 7, -33, 2);
            Stroke(-21, 11, -27, 1); Stroke(-23, 7, -15, 0);
            Stroke(-46, -6, -11, -6); Stroke(-29, -1, -29, -24);
            Stroke(15, 17, 24, 7); Stroke(48, 18, 41, 8); Stroke(32, 23, 32, 1);
            Stroke(8, 0, 55, 0); Stroke(25, -1, 21, -14); Stroke(21, -14, 10, -23);
            Stroke(37, -1, 37, -21); Stroke(37, -21, 55, -21); Stroke(55, -21, 56, -14);
        }

        // A curved hip roof. Each row has a small overhang, every rib follows
        // the fall to the eave and the tips sweep up at the four corners.
        private void Roof(Vector3 origin, float w, float d, float rise, float sweep, int columns)
        {
            const int rows = 6;
            float trim = d / 1.26f;
            foreach (int facing in new[] { 1, -1 })
            {
                Vector3 Point(float u, float t) => origin + new Vector3(
                    w * u * (.731f + .269f * t),
                    (1 - t) * (1 - t * .733f) * rise + Pow(Abs(u), 4) * sweep * (.32f + .68f * t),
                    t * d * facing);
                for (int i = 0; i < columns; ++i)
                {
                    float u = -1 + i * 2f / columns, u2 = u + 2f / columns;
                    Use(Tile);
                    for (int j = 0; j < rows; ++j)
                    {
                        float t = (float)j / rows, t2 = (float)(j + 1) / rows;
                        var a = Point(u, t); var b = Point(u2, t);
                        var c = Point(u2, t2); var e = Point(u, t2);
                        Quad(a, b, c, e, Vary(Slate, .14f), Y);
                        Tube(a, e, .037f * trim, .047f * trim, C(0x435664), 5);
                    }
                    var left = Point(u, 1); var right = Point(u2, 1);
                    var drop = .146f * trim * Y;
                    Quad(left, right, right - drop, left - drop, Ink, facing * Z);
                    Tube(left + Z * (facing * .03f * trim), left - Z * (facing * .025f * trim), .058f * trim, .058f * trim, Slate * 1.35f, 8, true);
                    if (facing > 0) Tube(Point(u, 0), Point(u2, 0), .089f * trim, .089f * trim, Ink, 8);
                    Use(Brass);
                    Rail(left - drop * .85f, right - drop * .85f, trim * .041f, trim * .04f, Gold);
                    if (facing > 0)
                    {
                        Rail(Point(u, 0) + Y * .091f * trim, Point(u2, 0) + Y * .091f * trim, trim * .042f, trim * .08f, Gold);
                        Tube(left + Z * (.028f * trim), left + Z * (.043f * trim), .022f * trim, .019f * trim, Bronze, 6, true);
                    }
                    Use(Wood);
                    Rail(left - drop * 1.43f, right - drop * 1.43f, trim * .103f, trim * .208f, Lacquer);
                    Quad(left - drop, right - drop, Point(u2, 0) - drop, Point(u, 0) - drop, C(0x5B2821), -Y);
                }
                foreach (int side in new[] { -1, 1 })
                {
                    for (int i = 0; i < rows; i++)
                    {
                        var a = Point(side, (float)i / rows);
                        var b = Point(side, (float)(i + 1) / rows);
                        Use(Tile);
                        Tube(a, b, trim * .094f, trim * .093f, Ink, 8);
                        Tri(a, b, origin + side * X * w * .8f, Slate, side * X);
                        Use(Brass);
                        Tube(a + Y * .089f * trim, b + Y * .089f * trim, trim * .027f, trim * .028f, Gold, 6);
                    }
                    var tip = Point(side, 1);
                    var next = tip + trim * new Vector3(side * .184f, .075f, facing * .048f);
                    Tube(tip, next, .111f * trim, .064f * trim, Bronze, 8);
                    Tube(next, next + trim * new Vector3(side * .111f, .227f, 0), .064f * trim, .008f, Gold, 8);
                    Tube(tip, tip - Y * (.335f * trim), .014f, .014f, Bronze, 5);
                    Tube(tip - Y * (.31f * trim), tip - Y * (.435f * trim), .046f * trim, .095f * trim, Gold, 7, true);
                    Use(Wood);
                    Tube(tip - Y * (.43f * trim), tip - Y * (.71f * trim), .019f, .036f, Vermilion, 6);
                }
            }
        }

        private void HangingLight(Vector3 p, int side)
        {
            Begin(side > 0 ? "绛纱灯 · 右" : "绛纱灯 · 左", p, Brass);
            Tube(p + Y * .32f, p + Y * .927f, .019f, .019f, Bronze, 7);
            Box(p + Y * .908f - Z * .239f, .09f, .087f, .58f, Bronze);
            foreach (int s in new[] { 1, -1 })
                Tube(p + s * Y * .334f, p + s * Y * .414f, .155f, .135f, Gold, 12, true);
            Tube(p - Y * .40f, p - Y * .565f, .013f, .022f, Bronze, 6);
            Tube(p - Y * .52f, p - Y * .58f, .048f, .033f, Gold, 8);
            Use(Wood);
            Tube(p - Y * .58f, p - Y * .835f, .031f, .063f, Vermilion, 9);
            Use(Silk);
            float[] radii = { .144f, .231f, .273f, .296f, .301f, .296f, .273f, .231f, .144f };
            for (int k = 0; k < 8; k++)
            {
                float y = (k - 4) * .088f;
                var c = Abs(k - 3.5f) switch
                {
                    < 1 => C(0xFF9F39),
                    < 2 => C(0xFF7028),
                    < 3 => C(0xFF4C17),
                    _ => C(0xF8350E)
                };
                Tube(p + Y * y, p + Y * (y + .088f), radii[k], radii[k + 1], c, 24);
                Use(Wood);
                Tube(p + Y * y, p + Y * (y + .008f), radii[k] + .004f, radii[k] + .004f, Lacquer, 24);
                Use(Silk);
            }
            Use(Brass);
            foreach (int s in new[] { -1, 1 })
            {
                Tube(p + Y * (s * .252f), p + Y * (s * .277f), .239f, .227f, Gold, 24);
                Tube(p + Y * (s * .237f), p + Y * (s * .254f), .25f, .246f, Bronze, 24);
            }
        }

        private void StoneLight(Vector3 p, string name)
        {
            Begin(name, p, Stone);
            var baseColor = C(0x57606A);
            Box(p + Y * .05f, .56f, .116f, .56f, baseColor);
            Box(p + Y * .146f, .466f, .095f, .466f, C(0x868172));
            Tube(p + Y * .185f, p + Y * .62f, .164f, .109f, baseColor, 8);
            Tube(p + Y * .572f, p + Y * .682f, .135f, .235f, baseColor, 8);
            Box(p + Y * .705f, .463f, .10f, .463f, baseColor * 1.3f);
            Box(p + Y * .826f, .565f, .144f, .565f, baseColor);
            Use(Paper);
            Box(p + Y * .99f, .319f, .318f, .319f, C(0xFFCE75));
            Use(Tile);
            foreach (var x in new[] { -1, 1 })
                foreach (var z in new[] { -1, 1 })
                    Box(p + new Vector3(x * .164f, 1, z * .164f), .055f, .358f, .055f, Ink);
            Box(p + Y * .924f, .357f, .025f, .357f, Ink);
            Box(p + Y * 1.079f, .357f, .025f, .357f, Ink);
            foreach (int s in new[] { -1, 1 })
            {
                Box(p + Y + s * X * .077f, .019f, .32f, .336f, Ink);
                Box(p + Y + s * Z * .077f, .336f, .32f, .019f, Ink);
            }
            Box(p + Y * 1.17f, .507f, .07f, .507f, Slate);
            foreach (int s in new[] { -1, 1 })
            {
                var ridge = p + Y * 1.39f;
                var a = p + new Vector3(-.36f, 1.206f, s * .36f);
                var b = p + new Vector3(.36f, 1.206f, s * .36f);
                var c = p + new Vector3(s * .36f, 1.206f, -.36f);
                var d = p + new Vector3(s * .36f, 1.206f, .36f);
                Tri(a, b, ridge, Slate, Y); Tri(c, d, ridge, Slate, Y);
                Tube(a, ridge, .024f, .018f, Slate * 1.4f, 6);
                Tube(b, ridge, .024f, .018f, Slate * 1.4f, 6);
            }
            Use(Brass);
            Tube(p + Y * 1.351f, p + Y * 1.45f, .083f, .043f, Bronze, 8);
            Tube(p + Y * 1.45f, p + Y * 1.526f, .053f, .009f, Gold, 8);
            Tube(p + Y * .755f, p + Y * .785f, .358f, .358f, Gold, 8, true);
        }
    }
}
