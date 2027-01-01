using System.Numerics;

namespace CuiGuang.Core;

public static partial class PortraitParts
{
    // Near the shoulder an inner sleeve edge can be only a few pixels
    // from a contrasting shirt pocket. Prefer a continuous costume line
    // there over independent per-pixel colour decisions.
    static void Refine(byte[] image, int width, int height, IReadOnlyDictionary<string, Vector2> points,
        Shape[] shapes, byte[] labels)
    {
        byte Id(string name) => (byte)Array.FindIndex(shapes, s => s.Name == name);
        byte body = Id("body");
        var middle = (points["shoulder.L"] + points["shoulder.R"]) * .5f;
        float span = Vector2.Distance(points["shoulder.L"], points["shoulder.R"]);
        if (span < 16) return;

        // End the pelvis where the silhouette separates. Otherwise a narrow
        // triangle between the moving thighs may stay attached to the belt.
        var left = points["hip.R"];
        var right = points["hip.L"];
        var pelvis = (left + right) * .5f;
        var knees = (points["knee.R"] + points["knee.L"]) * .5f;
        float leg = knees.Y - pelvis.Y;
        if (leg > 0 && right.X > left.X)
        {
            int radius = Math.Max(2, (int)((right.X - left.X) * .25f));
            int limit = Math.Min(height, (int)(pelvis.Y + leg * .5f));
            for (int y = Math.Max(0, (int)pelvis.Y); y < limit; y++)
            {
                float cx = float.Lerp(pelvis.X, knees.X, (y - pelvis.Y) / leg);
                if (cx - radius < 0 || cx + radius >= width) continue;
                int start = (int)cx - radius, end = (int)cx + radius;
                bool Solid(int x) => image[4 * (y * width + x) + 3] > 80;
                if (!Solid(start) || !Solid(end)) continue;
                int split = -1, gap = 0;
                for (int x = start; x <= end; x++)
                {
                    gap = Solid(x) ? 0 : gap + 1;
                    if (gap >= Math.Max(2, radius / 12)) { split = x - gap / 2; break; }
                }
                if (split < 0) continue;
                var belt = Id("hips");
                var rear = Id("thigh.R");
                var front = Id("thigh.L");
                for (int row = Math.Max(0, y - radius); row < limit; row++)
                    for (int x = 0; x < width; x++)
                        if (labels[row * width + x] == belt && Math.Abs(x - split) >= y - row)
                            labels[row * width + x] = x < split ? rear : front;
                break;
            }
        }
        foreach (int sign in new[] { -1, 1 })
        {
            string side = sign == 1 ? ".L" : ".R";
            byte arm = Id("arm" + side);
            var shoulder = points["shoulder" + side];
            var elbow = points["elbow" + side];
            float reach = elbow.Y - shoulder.Y;
            if (reach < span * .25f || sign * (elbow.X - shoulder.X) < -.1f * span ||
                sign * (shoulder.X - middle.X) <= 0) continue;

            int top = Math.Max(0, (int)(shoulder.Y - span * .18f));
            int bottom = Math.Min(height - 1, (int)elbow.Y);
            int margin = Math.Clamp((int)(span * .14f), 4, 80);
            int minX = Math.Max(1, (int)shoulder.X - margin * 2);
            int maxX = Math.Min(width - 2, (int)shoulder.X + margin * 2);
            if (maxX <= minX || bottom <= top) continue;
            int centre = Math.Clamp((int)middle.X, 0, width - 1);
            int[] seam = new int[bottom - top + 1];
            for (int y = top; y <= bottom; y++)
            {
                int start = y * width;
                int boundary = 0;
                bool connected = true, seenTorso = false;
                for (int x = centre; sign > 0 ? x <= maxX : x >= minX; x += sign)
                {
                    int q = start + x;
                    if (seenTorso && image[q * 4 + 3] < 160) connected = false;
                    if (labels[q] == body) seenTorso = true;
                    if (labels[q] == body && !connected && y > shoulder.Y && sign * (x - shoulder.X) > -span * .14f)
                        labels[q] = arm;
                    if (labels[q] == arm && boundary == 0 && seenTorso && connected && x >= minX && x <= maxX)
                        boundary = x;
                }
                seam[y - top] = boundary;
            }

            // Trace the cut through the contiguous run of touching sleeves.
            int a = (int)Math.Clamp(shoulder.Y, top, bottom), b = a;
            if (seam[a - top] == 0) continue;
            while (a > top && seam[a - 1 - top] != 0) a--;
            while (b < bottom && seam[b + 1 - top] != 0) b++;
            if (b - a < 4) continue;
            int count = maxX - minX + 1;
            var parent = new int[(b - a + 1) * count];
            var previous = new float[count];
            var next = new float[count];
            int half = Math.Clamp((int)(span * .013f), 1, 6);
            int Lum(int x, int y)
            {
                int i = 4 * (y * width + Math.Clamp(x, 0, width - 1));
                return (image[i] + 2 * image[i+1] + image[i+2]) / 4;
            }
            for (int y = a; y <= b; y++)
            {
                for (int i = 0; i < count; i++)
                {
                    int x = minX + i;
                    float best = float.MaxValue;
                    for (int j = Math.Max(0, i - 3); j <= Math.Min(count - 1, i + 3); j++)
                    {
                        float transition = previous[j] + .55f * Math.Abs(i - j);
                        if (transition >= best) continue;
                        best = transition;
                        parent[(y - a) * count + i] = j;
                    }
                    byte id = labels[y * width + x];
                    float delta = (x - seam[y - top]) / (float)margin;
                    float contour = Math.Min(Lum(x - half, y), Lum(x + half, y)) - Lum(x, y);
                    float edge = Difference(image, 4 * (y * width + x), image, 4 * (y * width + x - sign));
                    float reward = Math.Clamp(contour / 16f, 0, 3) + Math.Min(edge / 220f, 1);
                    next[i] = best + delta * delta + (id == body || id == arm ? 0 : 12) - reward;
                }
                (previous, next) = (next, previous);
            }
            int bestX = Array.IndexOf(previous, previous.Min());
            for (int y = b; y >= a; y--)
            {
                int target = minX + bestX;
                for (int x = minX; x <= maxX; x++)
                {
                    int q = y * width + x;
                    if (labels[q] == body || labels[q] == arm)
                        labels[q] = sign * (x - target) > 0 ? arm : body;
                }
                bestX = parent[(y - a) * count + bestX];
            }
        }
    }
}
