using System.IO;
using System.Numerics;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace CuiGuang.Editor;

internal static partial class RigPortrait
{
    // Converted OpenCV Zoo BlazePose model. The network expects square 256 RGB
    // floats, NHWC, [0,1]. Never accept an executable model from a game project.
    static readonly Lazy<InferenceSession> model = new(() =>
    {
        using var stream = typeof(RigPortrait).Assembly.GetManifestResourceStream("Portrait.Pose")
            ?? throw new InvalidOperationException("缺少内置人体识别模型。");
        byte[] bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        using var options = new SessionOptions { IntraOpNumThreads = 2, InterOpNumThreads = 1 };
        return new InferenceSession(bytes, options);
    });

    readonly record struct Box(int Left, int Top, int Right, int Bottom)
    {
        internal int W => Right - Left + 1;
        internal int H => Bottom - Top + 1;
        internal float X => (Right + Left) * .5f;
        internal float Y => (Top + Bottom) * .5f;
    }

    sealed record Detection(Vector2[] Points, float Score, float[] Mask, Vector2 Origin, float Scale);

    static Detection Detect(byte[] pixels, int w, int h, Box box)
    {
        var session = model.Value;
        Detection? best = null;
        foreach (var (margin, shade) in new[] { (1.21f, .72f), (1.08f, .1f), (1.38f, .42f) })
        {
            float scale = Math.Max(box.W, box.H) * margin / 256;
            Vector2 origin = new(box.X - scale * 128, box.Y - scale * 128);
            var input = new DenseTensor<float>(new[] { 1, 256, 256, 3 });
            var dst = input.Buffer.Span;
            // Four subpixel samples keep thin outlines in reduced illustrations.
            for (int y = 0; y < 256; y++)
                for (int x = 0; x < 256; x++)
                {
                    int index = (y * 256 + x) * 3;
                    for (int sample = 0; sample < 4; sample++)
                    {
                        int ix = (int)MathF.Floor(origin.X + (x + .25f + (sample & 1) * .5f) * scale);
                        int iy = (int)MathF.Floor(origin.Y + (y + .25f + (sample >> 1) * .5f) * scale);
                        int at = 4 * (iy * w + ix);
                        float alpha = (uint)ix < w && (uint)iy < h ? pixels[at + 3] / 255f : 0;
                        for (int c = 0; c < 3; c++)
                            dst[index+c] += .25f * (alpha > 0 ? pixels[at+2-c] * (alpha / 255) + shade * (1 - alpha) : shade);
                    }
                }
            using var outputs = session.Run([NamedOnnxValue.CreateFromTensor("input_1", input)]);
            var data = outputs.First(o => o.Name == "Identity").AsTensor<float>();
            float confidence = outputs.First(o => o.Name == "Identity_1").AsTensor<float>().GetValue(0);
            var points = new Vector2[33];
            float visible = 0;
            for (int i = 0; i < points.Length; i++)
            {
                points[i] = origin + scale * new Vector2(data.GetValue(i*5), data.GetValue(i*5+1));
                if (i is 11 or 12 or 13 or 14 or 15 or 16 or 23 or 24 or 25 or 26 or 27 or 28)
                {
                    float score = Math.Min(data.GetValue(i*5+3), data.GetValue(i*5+4));
                    if (points[i].X >= 0 && points[i].X < w && points[i].Y >= 0 && points[i].Y < h)
                        visible += 1 / (1 + MathF.Exp(-score));
                }
            }
            float value = confidence * visible / 12;
            if (!float.IsFinite(value) || points.Any(p => !float.IsFinite(p.LengthSquared()))) continue;
            if (best == null || value > best.Score)
                best = new(points, value, outputs.First(o => o.Name == "Identity_2").AsTensor<float>().ToArray(), origin, scale);
            if (value > .975f) break;
        }
        return best ?? throw new InvalidDataException("姿态识别输出无效，请检查立绘。");
    }

    static bool Reliable(Detection prediction, Box box)
    {
        var p = prediction.Points;
        Vector2 hip = (p[23] + p[24]) * .5f, shoulder = (p[11] + p[12]) * .5f;
        return prediction.Score >= .48f && hip.Y - shoulder.Y > .10f * box.H &&
            Math.Max(p[27].Y, p[28].Y) - p[0].Y > .40f * box.H &&
            Vector2.Distance(p[11], p[12]) > box.H * .035f;
    }

    static Dictionary<string, Vector2> Locate(byte[] pixels, int width, int height, Box box, Detection? prediction)
    {
        var points = new Dictionary<string, Vector2>(StringComparer.Ordinal);
        float h = box.H;
        var p = prediction?.Points;
        Vector2 At(float u, float v) => new(box.Left + box.W * u, box.Top + h * v);
        Vector2 Clip(Vector2 pos) => Vector2.Clamp(pos, Vector2.Zero, new(width - 1, height - 1));
        bool Solid(int x, int y) => x >= 0 && x < width && y >= 0 && y < height && pixels[4 * (x + y * width) + 3] >= 96;

        // Use the centre of the nearby opaque run only when the silhouette
        // separates this joint from its neighbours. Wide runs may include torso.
        Vector2 Centre(Vector2 pos, float maxWidth, bool outer = false)
        {
            int y = (int)MathF.Round(Clip(pos).Y);
            int near = -1;
            float distance = h * .065f;
            for (int x = 0; x < width; )
            {
                if (!Solid(x, y)) { x++; continue; }
                int first = x++;
                while (x < width && Solid(x, y)) x++;
                if (x - first > h * maxWidth || x - first < 2) continue;
                float score = MathF.Abs((first + x - 1) * .5f - pos.X);
                if (outer && pos.X < box.X && first > box.X || outer && pos.X > box.X && x < box.X) continue;
                if (score < distance) { near = (first + x - 1) / 2; distance = score; }
            }
            return near < 0 ? pos : new Vector2(float.Lerp(pos.X, near, p == null ? 1 : .76f), pos.Y);
        }

        Vector2 Tip(Vector2 hinge, Vector2 end, float limit)
        {
            if ((end - hinge).LengthSquared() < .01f) return hinge + new Vector2(0, h * .045f);
            var dir = Vector2.Normalize(end - hinge);
            Vector2 last = end;
            var normal = new Vector2(-dir.Y, dir.X);
            // Long fingers need not lie exactly on the predicted index knuckle ray.
            // Follow an opaque corridor while tolerating narrow gaps between digits.
            int missed = 0;
            for (float d = h * .012f; d <= h * limit; d += 1)
            {
                var candidate = hinge + dir * d;
                bool found = false;
                for (int j = 0; j <= h * .034f; j++)
                {
                    var test = candidate + normal * (((j + 1) / 2) * ((j & 1) == 0 ? -1 : 1));
                    if (!Solid((int)MathF.Round(test.X), (int)MathF.Round(test.Y))) continue;
                    if (d > h * .024f) last = test;
                    found = true;
                    break;
                }
                if (found) missed = 0;
                else if (++missed > Math.Max(1, h * .004f) && d > h * .03f) break;
            }
            return Vector2.Lerp(hinge, last, .91f);
        }

        var center = At(.5f, .225f);
        var hips = At(.5f, .455f);
        if (p != null)
        {
            center = (p[11] + p[12]) * .5f;
            hips = (p[23] + p[24]) * .5f;
        }
        else
        {
            // Narrowest central span between head and upper torso adapts to
            // different head sizes when the neural prediction is unusable.
            float min = float.MaxValue, neck = .176f;
            for (int y = (int)(box.Top + h * .11f); y < box.Top + h * .34f; y++)
            {
                int start = (int)box.X, stop = start;
                if (!Solid(start, y)) continue;
                while (Solid(start - 1, y)) start--;
                while (Solid(stop + 1, y)) stop++;
                float cost = stop - start + Math.Abs(y - (box.Top + h * .185f)) * .24f;
                if (cost < min) { min = cost; neck = (y - box.Top) / h; }
            }
            center.Y = box.Top + h * (neck + .045f);
            hips.Y = center.Y + (box.Bottom - center.Y) * .31f;
        }
        Vector2 neckPoint = p == null ? center - new Vector2(0, .045f*h) : Vector2.Lerp(center, p[0], .44f);
        points["neck"] = neckPoint;
        points["head"] = new(p?[0].X ?? box.X, float.Lerp(box.Top, neckPoint.Y, .54f));
        points["pelvis"] = Vector2.Lerp(hips, center, .07f);
        for (int side = 0; side < 2; side++)
        {
            int k = p == null || p[11].X >= p[12].X ? side : 1 - side;
            float sign = side == 0 ? 1 : -1;
            string suffix = side == 0 ? ".L" : ".R";
            var upper = p?[11+k] ?? new Vector2(center.X + sign * box.W * .215f, center.Y);
            var elbow = p?[13+k] ?? new Vector2(center.X + sign * box.W * .335f, float.Lerp(center.Y, hips.Y, .50f));
            var wrist = p?[15+k] ?? new Vector2(center.X + sign * box.W * .41f, hips.Y + .01f*h);
            var thigh = p?[23+k] ?? new Vector2(hips.X + sign * box.W * .115f, hips.Y);
            var knee = p?[25+k] ?? new Vector2(hips.X + sign * box.W * .16f, float.Lerp(hips.Y, box.Bottom, .44f));
            var ankle = p?[27+k] ?? new Vector2(hips.X + sign * box.W * .215f, box.Bottom - .10f*h);
            upper = Vector2.Lerp(upper, center, .06f);
            elbow = Centre(elbow, .114f, true);
            wrist = Centre(wrist, .074f, true);
            thigh = Vector2.Lerp(thigh, upper, .085f);
            knee = Centre(knee, .16f);
            ankle = Centre(ankle, .13f);
            var hand = p == null ? wrist + (wrist - elbow) * .51f
                : wrist + ((p[19+k] + p[17+k]) * .5f - p[15+k]) * .68f + (wrist - elbow) * .12f;
            var foot = p?[31+k] ?? ankle + new Vector2(sign * h * .03f, h * .084f);
            points["shoulder"+suffix] = upper;
            points["elbow"+suffix] = elbow;
            points["wrist"+suffix] = wrist;
            points["hand"+suffix] = Centre(Tip(wrist, hand, .105f), .065f, true);
            points["hip"+suffix] = thigh;
            points["knee"+suffix] = knee;
            points["ankle"+suffix] = ankle;
            points["foot"+suffix] = Tip(ankle, foot, .12f);
        }
        return points.ToDictionary(item => item.Key, item => Clip(item.Value));
    }
}
