using System.Numerics;

namespace CuiGuang.Core;

/// <summary>Pose-guided cutout for a single de-matted portrait. Input and pieces
/// use straight BGRA, top-left origin. Pieces are returned back to front.</summary>
public static partial class PortraitParts
{
    const byte Empty = 255;

    public static List<PortraitPiece> Split(byte[] pixels, int width, int height,
        IReadOnlyDictionary<string, Vector2> joints, bool fill = true)
    {
        if (width is < 1 or > 2048 || height is < 1 or > 2048 || pixels?.Length != width * height * 4)
            throw new InvalidDataException("拆图需要边长不超过 2048 的 BGRA 图像。");
        ArgumentNullException.ThrowIfNull(joints);
        var shapes = Describe(pixels, width, height, joints);
        var labels = Segment(pixels, width, height, shapes);
        Refine(pixels, width, height, joints, shapes, labels);
        var pieces = new List<PortraitPiece>(shapes.Length);
        for (byte id = 0; id < shapes.Length; id++)
        {
            var part = Extract(pixels, width, height, labels, id, shapes, fill);
            if (part != null) pieces.Add(part);
        }
        if (pieces.Count == 0) throw new InvalidDataException("拆图前景为空，请检查透明度和背景设置。");
        return pieces;
    }

    // Tapered capsules. A stronger axial penalty stops a wide limb from
    // swallowing the next segment at an elbow; the hidden joint cap is round.
    readonly struct Shape(string name, Vector2 start, Vector2 end, float a, float b, float bias,
        float capDepth = 1, Vector2 neck = default)
    {
        public readonly string Name = name;
        public readonly float Radius = Math.Max(a, b);
        public float OverlapAt(int x, int y)
        {
            // The torso needs room to pivot beside the shoulder, but a
            // broad duplicated armpit would hang loose when the arm lifts.
            float t = Vector2.Dot(new Vector2(x, y) - start, axis) * inverse;
            return Radius * Math.Clamp(.20f - t * .39f, .018f, .20f);
        }
        readonly Vector2 axis = end - start;
        readonly float inverse = 1 / Math.Max(.001f, (end - start).LengthSquared());
        public float Score(Vector2 p, bool cap = false)
        {
            var offset = p - start;
            float t = Math.Clamp(Vector2.Dot(offset, axis) * inverse, 0, 1);
            var gap = offset - axis * t;
            float r = float.Lerp(a, b, t);
            float d2 = gap.LengthSquared();
            float outside = Vector2.Dot(gap, axis);
            if (cap)
            {
                float value = (d2 + (capDepth - 1) * outside * outside * inverse) / (r * r);
                if (Name == "body" && outside < 0)
                {
                    var line = neck - start;
                    var d = offset - line * Math.Clamp(Vector2.Dot(offset, line) / Math.Max(1, line.LengthSquared()), 0, 1);
                    value = Math.Min(value, d.LengthSquared() / (a * a * .075f));
                }
                return value;
            }
            return bias * (d2 + 3 * outside * outside * inverse) / (r * r);
        }
    }

    static Shape[] Describe(byte[] pixels, int width, int height, IReadOnlyDictionary<string, Vector2> joints)
    {
        Vector2 Joint(string name)
        {
            if (!joints.TryGetValue(name, out var p) || !(Math.Abs(p.X) <= width * 2 && Math.Abs(p.Y) <= height * 2))
                throw new InvalidDataException($"缺少有效立绘关节 {name}。");
            return p;
        }
        Vector2 Center(string name) => (Joint(name + ".L") + Joint(name + ".R")) / 2;
        float Span(string name) => Vector2.Distance(Joint(name + ".L"), Joint(name + ".R"));
        var head = Joint("head");
        var neck = Joint("neck");
        var pelvis = Joint("pelvis");
        var shoulders = Center("shoulder");
        var waist = Vector2.Lerp(pelvis, neck, .28f);
        float torso = Math.Max(6, Vector2.Distance(neck, pelvis));
        float chest = Math.Clamp(Span("shoulder") * .51f, torso * .19f, torso * .65f);
        float hip = Math.Clamp(Span("hip") * .78f, chest * .68f, chest * 1.24f);
        float unit = Math.Max(2, (chest + hip) * .22f);

        // Sample both silhouette edges along the limb normal. A robust
        // median and bounded range ignore intersections or missing outlines.
        float Width(Vector2 start, Vector2 end, float expected)
        {
            expected = Math.Max(1, expected);
            var tangent = end - start;
            if (tangent.LengthSquared() < 1) return expected;
            var n = Vector2.Normalize(new(-tangent.Y, tangent.X));
            int Side(Vector2 p, Vector2 step)
            {
                int d = 0;
                for (; d <= expected * 2; d++, p += step)
                    if ((uint)(int)p.X >= width || (uint)(int)p.Y >= height ||
                        pixels[4 * ((int)p.Y * width + (int)p.X) + 3] < 48) break;
                return d;
            }
            Span<float> samples = stackalloc float[5];
            for (int i = 0; i < samples.Length; i++)
            {
                var p = Vector2.Lerp(start, end, .2f + .15f * i);
                float l = Side(p, n), r = Side(p, -n);
                samples[i] = Math.Min(l, r) * .7f + Math.Max(l, r) * .3f;
            }
            samples.Sort();
            return Math.Clamp(samples[2], expected * .58f, expected * 1.5f);
        }

        var shapes = new List<Shape>();
        foreach (string part in new[] { "foot", "shin", "thigh" })
            foreach (string side in new[] { ".R", ".L" })
            {
                var heel = Joint("ankle" + side);
                var knee = Joint("knee" + side);
                var (p, q, scale) = part switch
                {
                    "foot" => (heel, Joint("foot" + side), .84f),
                    "shin" => (knee, heel, .9f),
                    _ => (Joint("hip" + side), knee, 1.19f)
                };
                float r = Width(p, q, scale * unit);
                shapes.Add(new(part + side, p, q, r * 1.11f, r * .91f, 1));
            }
        shapes.Add(new("hips", waist, pelvis + .07f * (pelvis - neck), hip * .93f, hip * 1.1f, 1, 4));
        shapes.Add(new("body", Vector2.Lerp(shoulders, neck, .15f), waist, chest, hip * .92f, 1, 3.6f, neck));
        foreach (string side in new[] { ".R", ".L" })
        {
            var shoulder = Joint("shoulder" + side);
            var elbow = Joint("elbow" + side);
            var wrist = Joint("wrist" + side);
            var hand = Joint("hand" + side);
            float up = Width(shoulder, elbow, unit * .86f);
            float lower = Width(elbow, wrist, unit * .76f);
            float palm = Width(wrist, hand, unit * .78f);
            // Shoulder landmarks lie close to the armhole. Bias an outward
            // hanging sleeve away from the chest as the two surfaces meet.
            var radial = shoulder - shoulders;
            if (Vector2.Dot(elbow - shoulder, radial) > 0 && radial.LengthSquared() > 1)
                shoulder += Vector2.Normalize(radial) * (.25f * up);
            shapes.Add(new("arm" + side, shoulder, elbow, up * .85f, up, 1.35f));
            shapes.Add(new("forearm" + side, elbow, wrist, lower * 1.07f, lower * .93f, .75f));
            shapes.Add(new("hand" + side, wrist, hand, palm, palm * .92f, .7f));
        }
        float skull = Math.Clamp(Vector2.Distance(head, neck), torso * .18f, torso * 1.25f);
        shapes.Add(new("head", head + (head - neck) * .6f, Vector2.Lerp(head, neck, .39f),
            skull * 1.07f, skull * .9f, .82f));
        return shapes.ToArray();
    }

    static int Difference(byte[] pixels, int p, byte[] image, int q) =>
        Math.Abs(pixels[p] - image[q]) + Math.Abs(pixels[p + 1] - image[q + 1]) +
        Math.Abs(pixels[p + 2] - image[q + 2]) + Math.Abs(pixels[p + 3] - image[q + 3]);

    // An alpha-weighted guide keeps antialiased lines on the foreground side.
    static byte[] Guide(byte[] image, int width, int height, int w, int h, int step)
    {
        if (step == 1) return image;
        byte[] guide = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int b = 0, g = 0, r = 0, sum = 0, peak = 0;
                for (int v = y * step; v < Math.Min(height, y * step + step); v++)
                    for (int u = x * step; u < Math.Min(width, x * step + step); u++)
                    {
                        int n = (v * width + u) * 4;
                        int a = image[n + 3];
                        peak = Math.Max(peak, a);
                        sum += a;
                        b += image[n] * a;
                        g += image[n + 1] * a;
                        r += image[n + 2] * a;
                    }
                if (sum == 0) continue;
                int i = (y * w + x) * 4;
                guide[i] = (byte)(b / sum);
                guide[i + 1] = (byte)(g / sum);
                guide[i + 2] = (byte)(r / sum);
                guide[i + 3] = (byte)peak;
            }
        return guide;
    }

    static byte[] Segment(byte[] image, int width, int height, Shape[] parts)
    {
        // Run the multi-source shortest path on a bounded grid. No per-part
        // full-resolution probability maps, including on 4-megapixel portraits.
        int step = (Math.Max(width, height) + 799) / 800;
        int w = (width + step - 1) / step, h = (height + step - 1) / step;
        byte[] guide = Guide(image, width, height, w, h, step);
        var label = new byte[w * h];
        Array.Fill(label, Empty);
        var prior = new float[label.Length];
        var cost = new float[label.Length];
        Array.Fill(cost, float.PositiveInfinity);
        var seed = new int[parts.Length];
        Array.Fill(seed, -1);
        for (int i = 0; i < label.Length; i++)
        {
            if (guide[i * 4 + 3] == 0) continue;
            var p = new Vector2(i % w + .5f, i / w + .5f) * step;
            float best = float.MaxValue, other = float.MaxValue;
            byte winner = 0;
            for (byte j = 0; j < parts.Length; j++)
            {
                float score = parts[j].Score(p);
                if (score < best) { other = best; best = score; winner = j; }
                else other = Math.Min(score, other);
            }
            prior[i] = best;
            label[i] = winner;
            if (seed[winner] < 0 || best < prior[seed[winner]]) seed[winner] = i;
            if (best < .48f && other > best * 1.45f + .45f && guide[i * 4 + 3] >= 96) cost[i] = 0;
        }
        foreach (int n in seed) if (n >= 0 && prior[n] < 1.5f) cost[n] = 0;

        // Grow outwards from confident interior pixels. Strong colour changes
        // and implausible excursions from the candidate bone are expensive.
        var frontier = new PriorityQueue<int, float>();
        void Grow(int from, int to, float stepCost = 1)
        {
            if (label[to] == Empty || cost[to] <= cost[from]) return;
            int edge = Difference(guide, from * 4, guide, to * 4);
            var p = new Vector2(to % w + .5f, to / w + .5f) * step;
            float penalty = Math.Max(0, parts[label[from]].Score(p) - prior[to]);
            float next = cost[from] + stepCost * (1 + Math.Min(32, penalty * 1.6f) + edge * edge * .00027f);
            if (next >= cost[to]) return;
            cost[to] = next;
            label[to] = label[from];
            frontier.Enqueue(to, next);
        }
        void Visit(int i)
        {
            if (i % w != 0)
            {
                Grow(i, i - 1);
                if (i >= w) Grow(i, i - w - 1, 1.414f);
                if (i < w * (h - 1)) Grow(i, i + w - 1, 1.414f);
            }
            if (i % w < w - 1)
            {
                Grow(i, i + 1);
                if (i >= w) Grow(i, i - w + 1, 1.414f);
                if (i < w * (h - 1)) Grow(i, i + w + 1, 1.414f);
            }
            if (i >= w) Grow(i, i - w);
            if (i < w * (h - 1)) Grow(i, i + w);
        }
        for (int i = 0; i < cost.Length; i++) if (cost[i] == 0) Visit(i);
        while (frontier.TryDequeue(out int i, out float at)) if (cost[i] == at) Visit(i);
        if (step == 1) return label;

        // Joint bilateral upsampling resolves boundaries against full-resolution
        // colours, without introducing pixels outside the input silhouette.
        var result = new byte[width * height];
        var votes = new float[parts.Length];
        for (int n = 0; n < result.Length; n++)
        {
            if (image[4 * n + 3] == 0) { result[n] = Empty; continue; }
            int x = n % width, y = n / width, cx = x / step, cy = y / step;
            byte owner = label[cy * w + cx];
            float best = 0;
            Array.Clear(votes);
            for (int v = Math.Max(0, cy - 1); v <= Math.Min(h - 1, cy + 1); v++)
                for (int u = Math.Max(0, cx - 1); u <= Math.Min(w - 1, cx + 1); u++)
                {
                    int q = v * w + u;
                    byte id = label[q];
                    if (id == Empty) continue;
                    int dx = 2 * x + 1 - step * (2 * u + 1), dy = 2 * y + 1 - step * (2 * v + 1);
                    int diff = Difference(image, n * 4, guide, q * 4);
                    votes[id] += 1f / ((step * step + dx * dx + dy * dy) * (1 + .00012f * diff * diff));
                    if (votes[id] > best) { best = votes[id]; owner = id; }
                }
            result[n] = owner;
        }
        return result;
    }
}
