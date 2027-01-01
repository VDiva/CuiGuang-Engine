using System.Numerics;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class FoxModel
{
    void Limbs()
    {
        foreach (int side in new[] { -1, 1 })
        {
            string name = side > 0 ? "左" : "右";
            Part(name + "臂", () => Ball(new(129 * side, 503, 5), new(33, 77, 33), Fur, 28, 18, -.72f * side));
            Part(name + "手套", () => Mitten(side));
            Part(name + "腿", () => Patch(32, 12, (u, v) =>
            {
                var (sin, cos) = MathF.SinCos(MathF.Tau * (u - .5f));
                float radius = 49 - 7 * v + 2 * MathF.Sin(MathF.PI * v);
                float x = 51 + 39 * v + 4 * MathF.Sin(MathF.PI * v);
                return new(side * x + sin * radius, 583 + 154 * v, 6 + 12 * v + cos * radius);
            }, Fur));
            Part(name + "靴", () => HikingBoot(side));
        }
    }

    void Mitten(int side)
    {
        float angle = -.66f * side;
        Ball(new(186 * side, 567, 6), new(32, 47, 33), Cocoa, 28, 18, angle);
        Ball(new(158 * side, 570, 28), new(14, 22, 15), Cocoa, 20, 12, -.35f * side);

        // The rolled cuff shares the palm's tilted axis.
        var (sin, cos) = MathF.SinCos(angle);
        Vector3 wrist = new(164 * side, 540, 8);
        Patch(28, 12, (u, v) =>
        {
            var (s, c) = MathF.SinCos(MathF.Tau * (u - .5f));
            var (height, width) = MathF.SinCos(MathF.Tau * v);
            return wrist + 8 * height * new Vector3(-sin, cos, 0)
                + (29 + 5 * width) * new Vector3(s * cos, s * sin, c);
        }, Boot);
    }

    readonly record struct BootSection(float Y, float Width, float Depth, float Offset);

    void HikingBoot(int side)
    {
        // Cross sections grow towards the toe. Skew the whole last outwards,
        // including the sole and its stitching, while keeping the heel planted.
        Vector3 Point(BootSection section, float angle)
        {
            var (s, c) = MathF.SinCos(angle);
            float low = Math.Clamp((section.Y - 750) / 40, 0, 1);
            float rounding = 1 + .46f * low * s * s * c * c;
            float x = section.Width * s * rounding * (1 + .055f * c * low);
            float z = section.Offset + section.Depth * c * rounding;
            float y = section.Y - (1 - low) * (4.5f * side * s + 1.5f * c);
            return new(side * (89 + .27f * z) + x, y, 19 + z - side * .16f * x);
        }
        void Leather(int slot, params BootSection[] profile) =>
            Patch(40, profile.Length - 1, (u, v) =>
                Point(profile[(int)MathF.Round(v * (profile.Length - 1))], (u - .5f) * MathF.Tau), slot);
        Vector3[] Loop(BootSection section) =>
            Enumerable.Range(0, 41).Select(i => Point(section, (i / 40f - .5f) * MathF.Tau)).ToArray();

        BootSection[] upper =
        [
            new(717, 38, 38, 0), new(709, 46, 47, 0), new(711, 49, 50, 0),
            new(718, 48, 49, 0), new(734, 45, 47, 0), new(751, 45, 48, 0),
            new(760, 46, 52, 2), new(767, 47, 58, 7), new(774, 49, 65, 14),
            new(783, 51, 71, 20), new(794, 53, 76, 25), new(805, 54, 77, 27),
            new(818, 53, 76, 27)
        ];
        Leather(Boot, upper);

        // Follow the upper's own surface for the curved seam over the toe.
        var toe = new List<Vector3>();
        var stitches = new List<Vector3>();
        for (int i = 0; i <= 40; ++i)
        {
            float t = (i / 40f - .5f) * MathF.PI;
            float row = 11.7f - 4.9f * MathF.Cos(t);
            float a = 1.68f * MathF.Sin(t);
            int j = (int)row;
            Vector3 p = Vector3.Lerp(Point(upper[j], a), Point(upper[j + 1], a), row - j);
            Vector3 tangent = Point(upper[j], a + .01f) - Point(upper[j], a - .01f);
            Vector3 outward = Vector3.Normalize(Vector3.Cross(tangent, Point(upper[j + 1], a) - Point(upper[j], a)));
            toe.Add(p - .8f * outward);
            stitches.Add(p + 3.3f * outward);
        }
        Tube(toe, 4.5f, Hide);
        Stitch(stitches, Flax, 5, 6, .95f);

        // Rounded, layered welt and recessed rubber outsole.
        Leather(Dark, new(825, 54, 77, 27), new(831, 54, 77, 27), new(834, 51, 74, 27),
            new(834, .1f, .1f, 27));
        Leather(Boot, new(812, 52, 75, 27), new(814, 56, 79, 27), new(819, 57, 80, 27),
            new(828, 56, 79, 27), new(831, 54, 77, 27));
        Tube(Loop(new(818, 56, 79, 27)), 1.9f, Hide);
        Stitch(Loop(new(814, 56, 79, 27)), Flax, 12, 5, 1.45f);

        // A bowed tongue tucked underneath the two rolled edges of the strap.
        Vector3 Tongue(float u, float v)
        {
            float t = 2 * u - 1;
            float y = 701 + 42 * v + 7 * t * t;
            return Point(new(y, 53, 56 - 5 * v, 1), .72f * t);
        }
        Patch(20, 6, Tongue, Boot);
        var edge = new List<Vector3> { Tongue(0, 1) };
        for (int i = 0; i <= 20; i++) edge.Add(Tongue(i / 20f, 0));
        edge.Add(Tongue(1, 1));
        Tube(edge, 4, Boot);
        Leather(Boot, new(729, 46, 50, 0), new(731, 50, 58, 0), new(751, 50, 57, 0),
            new(757, 49, 55, 0), new(758, 46, 52, 0));
        foreach (float y in new[] { 733f, 752f })
        {
            Tube(Loop(new(y, 48, 55, 0)), 5, Hide);
            Stitch(Loop(new(y, 53, 60, 0)), Flax, 7, 7, 1);
        }
    }
}
