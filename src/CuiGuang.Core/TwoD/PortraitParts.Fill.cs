using System.Numerics;

namespace CuiGuang.Core;

public static partial class PortraitParts
{
    static PortraitPiece? Extract(byte[] pixels, int width, int height, byte[] labels, byte id, Shape[] shapes, bool fill)
    {
        var shape = shapes[id];
        int x0 = width, y0 = height, x1 = -1, y1 = -1;
        for (int i = 0; i < labels.Length; i++)
        {
            if (labels[i] != id) continue;
            int x = i % width, y = i / width;
            x0 = Math.Min(x0, x);
            y0 = Math.Min(y0, y);
            x1 = Math.Max(x1, x);
            y1 = Math.Max(y1, y);
        }
        if (x1 == -1) return null;
        int amount = 0;
        int extent = (int)Math.Ceiling(shape.Radius * 1.32f);
        int left = Math.Max(0, x0 - extent), top = Math.Max(0, y0 - extent);
        int w = Math.Min(width, x1 + extent + 1) - left, h = Math.Min(height, y1 + extent + 1) - top;
        int Source(int n) => (top + n / w) * width + left + n % w;
        var buffer = new byte[w * h * 4];
        var distance = new short[w * h];
        var queue = new Queue<int>();
        // -1 is forbidden space, -2 a candidate for underpainting. A visible
        // pixel belongs to exactly one piece. Only a later opaque pixel may
        // conceal a repair, so alpha-composition at rest reproduces the input.
        for (int i = 0; i < distance.Length; i++)
        {
            int source = Source(i);
            if (labels[source] == id)
            {
                pixels.AsSpan(source * 4, 4).CopyTo(buffer.AsSpan(i * 4, 4));
                continue;
            }
            distance[i] = fill && labels[source] > id && pixels[source * 4 + 3] == 255 ? (short)-2 : (short)-1;
        }

        if (fill)
        {
            int skirt = Math.Clamp((int)(shape.Radius * .1f), 2, 7);
            // Propagate a thin overlap all along cut seams and a larger curved
            // cap around each moving joint. Restrict expansion to contiguous
            // regions with visible donors on this piece, never a neighbouring one.
            void Extend(int from, int to)
            {
                if (distance[to] != -2) return;
                int depth = distance[from] + 1;
                if (depth > extent) return;
                int x = to % w + left, y = to / w + top;
                if (depth > skirt && shape.Score(new(x + .5f, y + .5f), cap: true) > 1.08f) return;
                if (shape.Name == "body" && shapes[labels[y * width + x]].Name is "arm.L" or "arm.R" &&
                    depth > Math.Max(1, shape.OverlapAt(x, y))) return;
                distance[to] = (short)depth;
                x0 = Math.Min(x0, x);
                y0 = Math.Min(y0, y);
                x1 = Math.Max(x1, x);
                y1 = Math.Max(y1, y);
                amount++;
                queue.Enqueue(to);
            }
            void Grow(int i)
            {
                if (i % w > 0) Extend(i, i - 1);
                if (i % w < w - 1) Extend(i, i + 1);
                if (i >= w) Extend(i, i - w);
                if (i < w * (h - 1)) Extend(i, i + w);
            }
            for (int i = 0; i < distance.Length; i++) if (distance[i] == 0) Grow(i);

            // March into the gap in increasing depth order. Average the closer
            // neighbours and preferentially sample just inside the visible
            // region to avoid dragging a dark cut outline across the repair.
            while (queue.TryDequeue(out int i))
            {
                int b = 0, g = 0, r = 0, sum = 0;
                int cx = i % w, cy = i / w;
                for (int y = Math.Max(cy - 1, 0); y <= Math.Min(cy + 1, h - 1); y++)
                    for (int x = Math.Max(cx - 1, 0); x <= Math.Min(cx + 1, w - 1); x++)
                    {
                        int n = y * w + x;
                        if (distance[n] < 0 || distance[n] >= distance[i]) continue;
                        int weight = x == cx || y == cy ? 2 : 1;
                        if (distance[n] == 0)
                        {
                            int u = x + (x - cx) * skirt, v = y + (y - cy) * skirt;
                            if ((uint)u < w && (uint)v < h && distance[v * w + u] == 0)
                                n = v * w + u;
                        }
                        weight *= buffer[n * 4 + 3];
                        b += buffer[n * 4] * weight;
                        g += buffer[n * 4 + 1] * weight;
                        r += buffer[n * 4 + 2] * weight;
                        sum += weight;
                    }
                buffer[4 * i] = (byte)((b + sum / 2) / sum);
                buffer[4 * i + 1] = (byte)((g + sum / 2) / sum);
                buffer[4 * i + 2] = (byte)((r + sum / 2) / sum);
                buffer[4 * i + 3] = 255;
                Grow(i);
            }
            if (amount > 0) Soften(buffer, distance, w, h);
        }

        // Keep straight RGB in the transparent gutter for bilinear filtering.
        const int padding = 2;
        int cw = x1 - x0 + 1 + 2 * padding, ch = y1 - y0 + 1 + 2 * padding;
        byte[] crop = new byte[cw * ch * 4];
        for (int y = y0; y <= y1; y++)
            buffer.AsSpan(4 * ((y - top) * w + x0 - left), 4 * (x1 - x0 + 1))
                .CopyTo(crop.AsSpan(4 * ((y - y0 + padding) * cw + padding)));
        var guard = new byte[cw * ch];
        for (int pass = 1; pass <= padding; pass++)
            for (int i = 0; i < guard.Length; i++)
            {
                if (crop[4 * i + 3] != 0 || guard[i] != 0) continue;
                int x = i % cw, y = i / cw;
                for (int v = Math.Max(y - 1, 0); v <= Math.Min(y + 1, ch - 1) && guard[i] == 0; v++)
                    for (int u = Math.Max(x - 1, 0); u <= Math.Min(x + 1, cw - 1); u++)
                    {
                        int from = v * cw + u;
                        if (crop[4 * from + 3] == 0 && (guard[from] == 0 || guard[from] == pass)) continue;
                        crop.AsSpan(4 * from, 3).CopyTo(crop.AsSpan(4 * i, 3));
                        guard[i] = (byte)pass;
                        break;
                    }
            }
        return new(shape.Name, x0 - padding, y0 - padding, cw, ch, crop, amount);
    }

    // Damp the long streaks that straight extrapolation of a button, line or
    // seam would leave deep inside a repair. The overlap right at the cut
    // stays sharp, and visible source pixels are never filtered.
    static void Soften(byte[] buffer, short[] distance, int w, int h)
    {
        var frozen = new byte[buffer.Length];
        foreach (int scale in new[] { 3, 6, 12 })
        {
            buffer.CopyTo(frozen, 0);
            for (int i = 0; i < distance.Length; i++)
            {
                int stride = distance[i] / scale;
                if (stride < 1) continue;
                int x = i % w, y = i / w;
                int b = 0, g = 0, r = 0, count = 0;
                for (int v = y - stride; v <= y + stride; v += stride)
                    for (int u = x - stride; u <= x + stride; u += stride)
                    {
                        if ((uint)u >= w || (uint)v >= h) continue;
                        int q = v * w + u;
                        if (distance[q] < 0) continue;
                        b += frozen[4 * q];
                        g += frozen[4 * q + 1];
                        r += frozen[4 * q + 2];
                        count++;
                    }
                buffer[4 * i] = (byte)((b + count / 2) / count);
                buffer[4 * i + 1] = (byte)((g + count / 2) / count);
                buffer[4 * i + 2] = (byte)((r + count / 2) / count);
            }
        }
    }
}
