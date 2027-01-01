using System.Numerics;
using CuiGuang.Core;

internal static class PortraitPartsTests
{
    static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    static void Invalid(Action operation)
    {
        try { operation(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("Invalid cutout accepted.");
    }

    internal static void Run(string scratch)
    {
        const int w = 216, h = 368;
        byte[] pixels = new byte[w * h * 4];
        var points = new Dictionary<string, Vector2>
        {
            ["head"] = new(108, 39), ["neck"] = new(108, 69), ["pelvis"] = new(108, 156)
        };
        void Paint(int x, int y, int rgb, byte alpha = 255)
        {
            int p = 4 * (x + w * y);
            for (int n = 0; n < 3; n++) pixels[p+n] = (byte)(rgb >> (8*n));
            pixels[p+3] = alpha;
        }
        void Region(string a, string b, float radius, int rgb)
        {
            var start = points[a];
            var v = points[b] - start;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    var p = new Vector2(x, y) - start;
                    var offset = p - v * Math.Clamp(Vector2.Dot(p, v) / Math.Max(1, v.LengthSquared()), 0, 1);
                    if (offset.LengthSquared() <= radius * radius) Paint(x, y, rgb);
                }
        }
        foreach (int sign in new[] { -1, 1 })
        {
            string side = sign > 0 ? ".L" : ".R";
            void At(string name, int x, int y) => points[name + side] = new(108 + sign*x, y);
            At("shoulder", 29, 84);
            At("elbow", 48, 118);
            At("wrist", sign > 0 ? -4 : 67, sign > 0 ? 111 : 161);
            At("hand", sign > 0 ? -19 : 75, sign > 0 ? 110 : 180);
            At("hip", 18, 159);
            At("knee", 26, 229);
            At("ankle", 33, 323);
            At("foot", 45, 340);
            Region("foot" + side, "ankle" + side, 8, 0x412E75);
            Region("ankle" + side, "knee" + side, 10, 0x20ABCC);
            Region("knee" + side, "hip" + side, 14, 0x208ECC);
        }
        Region("hip.R", "hip.L", 15, 0x203555);
        for (int y = 76; y <= 143; y++)
            for (int x = 82; x <= 134; x++) Paint(x, y, 0x0BC65C);
        Region("neck", "neck", 12, 0x0BC65C);
        Region("head", "head", 32, 0xF4B268);
        foreach (string side in new[] { ".R", ".L" })
        {
            Region("shoulder" + side, "elbow" + side, 10, 0xD96220);
            Region("elbow" + side, "wrist" + side, 7, 0xEC3337);
            Region("wrist" + side, "hand" + side, 6, 0xEFBC70);
        }
        Paint(108, 6, 0xFFFFCC, 120);
        var original = pixels.ToArray();
        var layers = PortraitParts.Split(pixels, w, h, points);
        var plain = PortraitParts.Split(pixels, w, h, points, false);
        Require(pixels.AsSpan().SequenceEqual(original), "Split changed source art.");
        Require(layers.Count == 15 && layers.Select(p => p.Name).SequenceEqual(plain.Select(p => p.Name)),
            "Missing anatomical parts or inconsistent ordering.");
        Require(plain.All(p => p.FilledPixels == 0) && layers.Sum(p => p.FilledPixels) > 100,
            "Missing filled pixels or inpainting disabled incorrectly.");

        foreach (var list in new[] { layers, plain })
        {
            byte[] restored = new byte[pixels.Length];
            int duplicates = 0;
            foreach (var part in list)
            {
                Require(part.Pixels.Length == part.Width * part.Height * 4, "Invalid cropped image.");
                for (int i = 0; i < part.Width * part.Height; i++)
                {
                    if (part.Pixels[4*i+3] == 0) continue;
                    int x = part.X + i % part.Width, y = part.Y + i / part.Width;
                    Require((uint)x < w && (uint)y < h, "Cutout spilled beyond the source image.");
                    int p = 4 * (x + w*y);
                    if (restored[p+3] != 0)
                    {
                        duplicates++;
                        Require(part.Pixels[4*i+3] == 255, "An overlap changed the alpha along a transparent edge.");
                    }
                    part.Pixels.AsSpan(4*i, 4).CopyTo(restored.AsSpan(p, 4));
                }
            }
            Require(duplicates == list.Sum(p => p.FilledPixels), "Repair pixel accounting.");
            Require(pixels.AsSpan().SequenceEqual(restored), "Composited portrait differs from its source.");
        }

        static int Channel(PortraitPiece p, int x, int y, int channel)
        {
            x -= p.X; y -= p.Y;
            return (uint)x < p.Width && (uint)y < p.Height ? p.Pixels[4 * (y * p.Width + x) + channel] : 0;
        }
        var body = layers.Single(p => p.Name == "body");
        var sleeve = layers.Single(p => p.Name == "forearm.L");
        var bare = plain.Single(p => p.Name == "body");
        // The red forearm crosses the green shirt. Moving it must reveal a
        // continuation of green fabric rather than another red sleeve or a hole.
        Require(Channel(sleeve, 122, 113, 2) == 0xEC && Channel(bare, 122, 113, 3) == 0, "Crossing arm ownership.");
        Require(Channel(body, 122, 113, 3) == 255 && Channel(body, 122, 113, 1) > 155 &&
            Channel(body, 122, 113, 2) < 65, "Torso behind moving arm.");
        foreach (string name in new[] { "shin.R", "shin.L", "thigh.R", "thigh.L", "arm.L", "arm.R" })
            Require(layers.Single(p => p.Name == name).FilledPixels > 8, $"Missing hidden joint {name}.");
        var head = layers.Single(p => p.Name == "head");
        Require(Channel(head, 108, 5, 3) == 0 && Channel(head, 108, 5, 1) > 0, "Transparent colour extrusion.");
        Invalid(() => PortraitParts.Split([], w, h, points));
        Invalid(() => PortraitParts.Split(new byte[w*h*4], w, h, points));
        points["elbow.R"] = new(float.NaN, 0);
        Invalid(() => PortraitParts.Split(pixels, w, h, points));
        points.Remove("elbow.R");
        Invalid(() => PortraitParts.Split(pixels, w, h, points));
        Console.WriteLine("PASS 15-part portrait cutout, exact alpha composite, windowed occlusion repairs and transparent gutter");
    }
}
