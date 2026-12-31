using System.Numerics;

namespace CuiGuang.Rendering;

/// <summary>CPU counterpart to the signed-distance text shader for WPF surfaces.</summary>
public static class UiTextBitmap
{
    /// <summary>Returns tightly packed, premultiplied BGRA in display pixels.</summary>
    public static byte[] Render(UiTextLayout layout,int width,int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if ((long)width*height > 4*1024*1024) throw new ArgumentOutOfRangeException(nameof(width));
        byte[] pixels = new byte[width*height*4];
        float sx = layout.Key.Width/width, sy = layout.Key.Height/height;
        if (!(sx > 0 && sy > 0) || !float.IsFinite(sx+sy)) return pixels;
        float pixelSize = Math.Max(sx,sy);
        foreach (var quad in layout.Quads)
        {
            var box = quad.Box;
            if (!(box.Z > 0 && box.W > 0) || !float.IsFinite(box.X+box.Y+box.Z+box.W)) continue;
            bool solid = quad.Scale == 0;
            var glyph = quad.Glyph;
            if (!solid && (glyph.Width <= 0 || glyph.Height <= 0)) continue;

            // Clip the pixel bounds only. The gradient and texture coordinates
            // still refer to the complete quad, including any offscreen part.
            static int Edge(float value,int bound) => (int)Math.Clamp(MathF.Ceiling(value-.5f),0,bound);
            int left = Edge(box.X/sx,width), right = Edge((box.X+box.Z)/sx,width);
            int top = Edge(box.Y/sy,height), bottom = Edge((box.Y+box.W)/sy,height);
            if (right <= left || bottom <= top) continue;
            float invSoftness = 1/Math.Max(quad.Softness,pixelSize);
            float fieldScale = quad.Scale * (SdfGlyph.Range/127);
            float texels = glyph.Width/box.Z;
            for (int y=top;y<bottom;y++)
            {
                float v = ((y+.5f)*sy-box.Y)/box.W;
                var color = Vector4.Clamp(Vector4.Lerp(quad.Top,quad.Bottom,v),Vector4.Zero,Vector4.One);
                if (color.W <= 0) continue;
                float ty = Math.Clamp(v*glyph.Height-.5f,0,Math.Max(0,glyph.Height-1));
                int row = (int)ty*glyph.Width, next = Math.Min((int)ty+1,glyph.Height-1)*glyph.Width;
                float fy = ty-(int)ty;
                int p = (y*width+left)*4;
                for (int x=left;x<right;x++,p+=4)
                {
                    float alpha = color.W;
                    if (!solid)
                    {
                        float tx = Math.Clamp(((x+.5f)*sx-box.X)*texels-.5f,0,glyph.Width-1);
                        int a = (int)tx, b = Math.Min(a+1,glyph.Width-1);
                        float fx = tx-a;
                        var mask = glyph.Pixels;
                        float upper = mask[row+a]*(1-fx)+mask[row+b]*fx;
                        float lower = mask[next+a]*(1-fx)+mask[next+b]*fx;
                        float sample = upper+(lower-upper)*fy;
                        if (sample <= 0) continue;
                        float distance = (sample-128)*fieldScale + quad.Expand;
                        alpha *= Math.Clamp(.5f + distance*invSoftness,0,1);
                        if (alpha <= 0) continue;
                    }
                    float ink = alpha*255, remaining = 1-alpha;
                    pixels[p]   = (byte)(ink*color.Z + remaining*pixels[p]   + .5f);
                    pixels[p+1] = (byte)(ink*color.Y + remaining*pixels[p+1] + .5f);
                    pixels[p+2] = (byte)(ink*color.X + remaining*pixels[p+2] + .5f);
                    pixels[p+3] = (byte)(ink         + remaining*pixels[p+3] + .5f);
                }
            }
        }
        return pixels;
    }
}
