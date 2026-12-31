using CuiGuang.Core;
using CuiGuang.Rendering;

static class SdfFontChecks
{
    public static void Run()
    {
        static void Check(bool ok,string reason)
        {
            if (!ok) throw new Exception(reason);
            Console.WriteLine("PASS  " + reason);
        }

        using var cache = new SdfFontCache();
        var face = cache.GetFont("Arial",null,false,false);
        var glyph = face.GetGlyph("A");
        Check(glyph.Pixels.Length == glyph.Width*glyph.Height && glyph.Top < 0 &&
            glyph.Pixels[0] == 0 && glyph.Pixels.Any(x => x > 140) &&
            glyph.Pixels.Any(x => x is > 80 and < 110) && glyph.Pixels.Any(x => x is > 20 and < 60),
            "distance field contains ink, contour and graded space for outlines");
        Check(ReferenceEquals(glyph.Pixels,face.GetGlyph("A").Pixels) &&
            !glyph.Pixels.SequenceEqual(cache.GetFont("Arial",null,true,true).GetGlyph("A").Pixels),
            "font masks are shared within a style and separated by weight and slant");
        Check(face.Ascent > 0 && face.Descent > 0 && face.LineHeight >= face.Ascent+face.Descent &&
            face.GetGlyph(" ") is { Width:0, Advance:>0 } && face.GetGlyph("n\u0303").Advance > 0,
            "baseline metrics, whitespace and combining characters");

        var style = new UiTextStyle { FontFamily="Arial",Alignment=UiTextAlignment.Center,
            Gradient=true,GradientColor="#0000FF" };
        var key = new UiTextKey("H",style,"#80FF0000",48,56,56);
        byte[] Draw(UiTextKey request) => UiTextBitmap.Render(new(cache,request),112,112);
        var bgra = Draw(key);
        bool red = false, blue = false, premultiplied = true;
        for (int i=0;i<bgra.Length;i+=4)
        {
            int b = bgra[i], r = bgra[i+2], a = bgra[i+3];
            premultiplied &= b <= a && r <= a && a <= 128 && bgra[i+1] == 0;
            if (i < bgra.Length/2 && r > 80 && b < 48) red = true;
            if (i > bgra.Length/2 && b > 80 && r < 48) blue = true;
        }
        Check(red && blue && premultiplied, "CPU bitmap uses a vertical gradient and premultiplied BGRA");
        Check(Draw(key with { Style=style with { MaxVisibleCharacters=0 } }).All(b => b == 0),
            "hidden glyphs leave the CPU bitmap transparent");
        var clipped = Draw(key with { Text="<u>W</u>",Width=12,
            Style=style with { OutlineWidth=2,OutlineColor="#00FF00",Shadow=true,ShadowSoftness=1 } });
        Check(clipped.Where((_,i) => i%4 == 1).Any(g => g > 70), "CPU outline survives clipping and scaling");

        var folder = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        if (File.Exists(Path.Combine(folder,"msyh.ttc")))
            Check(!face.GetGlyph("淬").Pixels.SequenceEqual(face.GetGlyph("光").Pixels),
                "Windows glyph fallback distinguishes CJK characters with a Latin font");
        var path = Path.Combine(folder,"arial.ttf");
        if (!File.Exists(path)) return;
        var bytes = File.ReadAllBytes(path);
        Check(SdfFontCache.FamilyName(bytes) == "Arial" && SdfFontCache.FamilyName(bytes[..64]) == null &&
            SdfFontCache.FamilyName([0,1,2,3]) == null, "private font validation and truncated asset rejection");
        var loaded = cache.GetFont("Consolas",bytes,false,false);
        Check(loaded.GetGlyph("A").Advance == glyph.Advance && loaded.Kerning("A","V") < 0,
            "embedded font overrides requested family and supplies kerning");
    }
}
