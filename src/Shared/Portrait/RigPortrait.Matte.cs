using System.IO;
using System.Numerics;

namespace CuiGuang.Editor;

internal static partial class RigPortrait
{
    static Box Bounds(byte[] pixels, int w, int h)
    {
        int l = w, r = -1, t = h, b = -1, count = 0;
        for (int i = 0; i < w * h; i++)
        {
            if (pixels[i*4 + 3] < 64) continue;
            count++;
            int x = i % w, y = i / w;
            l = Math.Min(l, x); r = Math.Max(r, x);
            t = Math.Min(t, y); b = Math.Max(b, y);
        }
        if (count < 96 || b - t < 18 || r - l < 8)
            throw new InvalidDataException("没有足够的角色前景。请使用单人全身立绘，或更换背景处理方式。");
        return new(l, t, r, b);
    }

    static (string Matte, bool RequiresMask) Prepare(byte[] pixels, int w, int h, string background)
    {
        if (background == "keep") return ("原始透明度", false);
        if (background is not ("auto" or "remove")) throw new InvalidDataException("背景处理可选 auto、keep 或 remove。");
        int clear = 0;
        for (int i = 3; i < pixels.Length; i += 4) if (pixels[i] < 8) clear++;
        if (clear > w*h/50 && background == "auto")
        {
            // Some art tools export the entire opaque interior at 99% alpha.
            for (int i = 3; i < pixels.Length; i += 4)
            {
                if (pixels[i] >= 244) pixels[i] = 255;
                else if (pixels[i] < 8) pixels[i] = 0;
            }
            return ("透明通道", false);
        }
        Vector3 Color(int n) => new(pixels[n*4], pixels[n*4+1], pixels[n*4+2]);
        var border = new List<int>();
        for (int x = 0; x < w; x++) { border.Add(x); border.Add((h-1)*w+x); }
        for (int y = 1; y < h-1; y++) { border.Add(y*w); border.Add(y*w+w-1); }
        if (border.Count(i => pixels[i*4+3] < 32) > border.Count / 2)
            return ("人体前景分割", true);
        float Median(int c) => border.Select(i => pixels[i*4+c]).Order().ElementAt(border.Count / 2);
        Vector3 bg = new(Median(0), Median(1), Median(2));
        bool gradient = border.Count(i => Vector3.DistanceSquared(bg, Color(i)) < 32*32) < .82f * border.Count;
        Vector3 tl = Color(0), tr = Color(w-1), bl = Color(w*(h-1)), br = Color(w*h-1);
        Vector3 Backdrop(int n)
        {
            if (!gradient) return bg;
            float x = (n % w) / (w-1f), y = (n / w) / (h-1f);
            return Vector3.Lerp(Vector3.Lerp(tl, tr, x), Vector3.Lerp(bl, br, x), y);
        }
        if (gradient)
        {
            if (background == "remove" ||
                border.Count(i => Vector3.DistanceSquared(Backdrop(i), Color(i)) < 18*18) < .95f * border.Count)
                return ("人体前景分割", true);
            // A frame with a smooth border can still contain a busy interior.
            int samples = 0, matches = 0;
            for (int i = 0; i < w*h; i += 37)
            {
                if (Vector3.DistanceSquared(Backdrop(i), Color(i)) < 18*18) matches++;
                samples++;
            }
            if (matches < samples * .35f) return ("人体前景分割", true);
        }

        // Flood from the frame only. A white shirt surrounded by a dark outline
        // is retained against a white background.
        var queue = new int[w*h];
        var seen = new bool[w*h];
        int front = 0, end = 0;
        void Flood(int n)
        {
            if (seen[n]) return;
            seen[n] = true;
            float delta = Vector3.Distance(Backdrop(n), Color(n));
            if (delta > 52) return;
            queue[end++] = n;
            pixels[n*4+3] = (byte)(pixels[n*4+3] * Math.Clamp((delta - 14) / 38, 0, 1));
        }
        foreach (int n in border) Flood(n);
        while (front < end)
        {
            int n = queue[front++];
            if (n >= w) Flood(n-w);
            if (n < w*(h-1)) Flood(n+w);
            if (n % w != 0) Flood(n-1);
            if (n % w != w-1) Flood(n+1);
        }
        return (gradient ? "渐变底色" : "边缘底色", false);
    }

    static void ApplyMask(byte[] pixels, int w, int h, Detection detection)
    {
        // Upsample the neural silhouette and refine edges using a local linear
        // guide from the original artwork. Coefficients are smoothed in a second pass.
        var prob = new float[w*h];
        var lum = new float[w*h];
        var a = new float[w*h];
        var b = new float[w*h];
        var mask = detection.Mask;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                var uv = (new Vector2(x+.5f, y+.5f) - detection.Origin) / detection.Scale - new Vector2(.5f);
                int i = y*w+x;
                if (uv.X < 0 || uv.X >= 255 || uv.Y < 0 || uv.Y >= 255) continue;
                int k = (int)uv.Y*256 + (int)uv.X;
                float dx = uv.X % 1, dy = uv.Y % 1;
                float logit = float.Lerp(float.Lerp(mask[k], mask[k+1], dx), float.Lerp(mask[k+256], mask[k+257], dx), dy);
                prob[i] = 1 / (1 + MathF.Exp(-logit * .7f));
                lum[i] = (pixels[i*4] + pixels[i*4+1]*2 + pixels[i*4+2]) / 1020f;
            }
        int radius = Math.Clamp(Math.Max(w,h)/105, 2, 18);
        // Sliding sums take O(width * height) work even on tall portraits.
        var row = new Vector4[w];
        for (int pass = 0; pass < 2; pass++)
        {
            Vector4 Value(int i) => pass == 0 ? new(lum[i], prob[i], lum[i]*lum[i], prob[i]*lum[i]) : new(a[i], b[i], 0, 0);
            Array.Clear(row);
            for (int y = -radius; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    if (y + radius < h) row[x] += Value((y+radius)*w+x);
                    if (y > radius) row[x] -= Value((y-radius-1)*w+x);
                }
                if (y < 0) continue;
                int rows = Math.Min(h-1, y+radius) - Math.Max(0, y-radius) + 1;
                var sum = Vector4.Zero;
                for (int x = -radius; x < w; x++)
                {
                    if (x+radius < w) sum += row[x+radius];
                    if (x > radius) sum -= row[x-radius-1];
                    if (x < 0) continue;
                    int i = y*w+x;
                    var m = sum / (rows * (Math.Min(w-1, x+radius) - Math.Max(0, x-radius) + 1));
                    if (pass == 0)
                    {
                        a[i] = (m.W - m.X*m.Y) / (Math.Max(0, m.Z - m.X*m.X) + .0025f);
                        b[i] = m.Y - a[i]*m.X;
                    }
                    else
                    {
                        var alpha = Math.Clamp((m.X * lum[i] + m.Y - .32f) / .31f, 0, 1);
                        pixels[i*4+3] = (byte)MathF.Round(alpha * pixels[i*4+3]);
                    }
                }
            }
        }
    }
}
