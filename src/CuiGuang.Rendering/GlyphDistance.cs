using System.Buffers;
using System.Numerics;

namespace CuiGuang.Rendering;

internal static class GlyphDistance
{
    // Seed a subpixel contour from grayscale coverage, then propagate the
    // nearest contour point. Keeping both coordinates avoids stair steps in
    // thick strokes that appear when only the scalar edge distance is stored.
    public static void Encode(Span<byte> mask,int width,int height)
    {
        var scratch = ArrayPool<Vector2>.Shared.Rent(mask.Length);
        try
        {
            var field = scratch.AsSpan(0,mask.Length);
            field.Fill(new Vector2(SdfGlyph.Range+1,0));
            for (int y=1;y<height-1;y++)
            for (int x=1;x<width-1;x++)
            {
                int i = y*width+x;
                int a = mask[i];
                if (a is 0 or 255 && mask[i-1] != 255-a && mask[i+1] != 255-a &&
                    mask[i-width] != 255-a && mask[i+width] != 255-a) continue;
                float tl = mask[i-width-1], tr = mask[i-width+1], bl = mask[i+width-1], br = mask[i+width+1];
                var gradient = new Vector2(tr+br-tl-bl + 2*(mask[i+1]-mask[i-1]),
                    bl+br-tl-tr + 2*(mask[i+width]-mask[i-width]));
                var normal = gradient == Vector2.Zero ? Vector2.UnitX : Vector2.Normalize(gradient);
                field[i] = normal*(.5f-a/255f);
            }

            for (int sign=1;sign>=-1;sign-=2)
            {
                for (int j=0;j<height;j++)
                {
                    int row = (sign > 0 ? j : height-1-j)*width;
                    for (int k=0;k<width;k++)
                    {
                        int i = row+(sign > 0 ? k : width-1-k);
                        ref var best = ref field[i];
                        if (best.LengthSquared() <= .25f) continue;
                        if (k > 0) Nearer(ref best,field[i-sign],-sign,0);
                        if (j == 0) continue;
                        int prev = i-width*sign;
                        Nearer(ref best,field[prev],0,-sign);
                        if (k > 0) Nearer(ref best,field[prev-sign],-sign,-sign);
                        if (k+1 < width) Nearer(ref best,field[prev+sign],sign,-sign);
                    }
                    for (int k=1;k<width;k++)
                    {
                        int i = row+(sign > 0 ? width-1-k : k);
                        Nearer(ref field[i],field[i+sign],sign,0);
                    }
                }
            }
            for (int i=0;i<mask.Length;i++)
            {
                float d = field[i].Length()*(mask[i] < 128 ? -1 : 1);
                mask[i] = (byte)Math.Clamp(MathF.Round(128+d*(127/SdfGlyph.Range)),0,255);
            }
        }
        finally { ArrayPool<Vector2>.Shared.Return(scratch); }
    }

    static void Nearer(ref Vector2 best,Vector2 neighbor,int dx,int dy)
    {
        if (neighbor.LengthSquared() > SdfGlyph.Range*SdfGlyph.Range) return;
        var candidate = neighbor+new Vector2(dx,dy);
        if (candidate.LengthSquared() < best.LengthSquared()) best = candidate;
    }
}
