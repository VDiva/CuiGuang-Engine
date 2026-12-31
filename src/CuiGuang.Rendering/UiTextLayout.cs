using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using CuiGuang.Core;

namespace CuiGuang.Rendering;

public readonly record struct UiTextKey(string Text, UiTextStyle Style, string Color, float Size, float Width, float Height)
{
    public static UiTextKey From(HudComponent spec,string text,UiBox box) =>
        new(text,spec.TextStyle(),spec.Color,spec.FontSize,box.Width/box.Scale,box.Height/box.Scale);
}

public readonly record struct UiGlyphQuad(SdfGlyph Glyph, Vector4 Box, Vector4 Top, Vector4 Bottom,
    float Scale, float Expand, float Softness);

/// <summary>Positions are in local canvas units. Camera movement does not require
/// reshaping text, even for a tilted world-space canvas.</summary>
public sealed class UiTextLayout
{
    public UiTextKey Key { get; }
    public float FontSize { get; private set; }
    public int LineCount { get; private set; }
    public bool Overflowed { get; private set; }
    public Vector2 PreferredSize { get; private set; }
    public IReadOnlyList<UiGlyphQuad> Quads => quads;
    readonly List<UiGlyphQuad> quads = [];

    readonly record struct Letter(UiInlineStyle Style, SdfGlyph Glyph, int Em, int Ascent, int Descent,
        float Kern, bool Space, bool BreakAfter, bool Newline);
    readonly record struct Metric(float Scale,float Offset,float Before,float Width);
    readonly record struct Line(int Start,int End,float Width,float Ascent,float Height,bool Paragraph);

    // Layout groups query the natural size first and the wrapped height once
    // they have allocated a width. Keep both results, but no glyph bitmaps.
    sealed class Measurements
    {
        public (UiTextKey Key, Vector2 Size) Natural, Wrapped;
    }
    [ThreadStatic] static ConditionalWeakTable<HudComponent,Measurements>? measurements;

    internal static Vector2 MeasurePreferred(HudComponent spec,float width)
    {
        if (!(width > 0)) return default;
        var text = spec.DisplayText(PlaySession.Current);
        if (text.Length == 0) return default;
        var style = spec.TextStyle();
        if (!style.WordWrap && !style.AutoSize) width = float.PositiveInfinity;
        var key = new UiTextKey(text,style,"",spec.FontSize,width,float.PositiveInfinity);
        var sizes = (measurements ??= new()).GetOrCreateValue(spec);
        ref var cached = ref (float.IsPositiveInfinity(width) ? ref sizes.Natural : ref sizes.Wrapped);
        if (cached.Key != key)
        {
            var shared = SdfFontCache.Current;
            using var temporary = shared == null ? new SdfFontCache() : null;
            cached = (key,new UiTextLayout(shared ?? temporary!,key,measureOnly:true).PreferredSize);
        }
        return cached.Size;
    }

    public UiTextLayout(SdfFontCache fonts,UiTextKey key) : this(fonts,key,false) { }

    UiTextLayout(SdfFontCache fonts,UiTextKey key,bool measureOnly)
    {
        Key = key;
        var style = key.Style;
        if (!(key.Width > 0 && key.Height > 0) || string.IsNullOrEmpty(key.Text)) return;
        const int limit = 8192;
        string text = key.Text;
        if (text.Length > limit) text = text[..(char.IsHighSurrogate(text[limit-1]) ? limit-1 : limit)];
        text = text.ReplaceLineEndings("\n");
        var letters = new List<Letter>(text.Length);
        SdfFont? previousFont = null;
        string previous = "";
        foreach (var span in UiRichText.Parse(text,style))
        {
            var s = span.Style;
            var font = fonts.GetFont(style.FontFamily,style.FontData,s.Bold,s.Italic);
            var elements = StringInfo.GetTextElementEnumerator(span.Text);
            while (elements.MoveNext())
            {
                string c = elements.GetTextElement();
                bool newline = c == "\n", space = c is " " or "\t" or "\u3000";
                bool breakAfter = !s.NoBreak && (space || c is "-" or "/" || c[0] >= 0x2e80);
                var glyph = font.GetGlyph(newline ? "" : c == "\t" ? "    " : c,measureOnly);
                float kern = font == previousFont && !newline ? font.Kerning(previous,c) : 0;
                letters.Add(new(s,glyph,font.EmSize,font.Ascent,font.LineHeight-font.Ascent,kern,space,breakAfter,newline));
                previousFont = newline ? null : font;
                previous = c;
            }
        }
        if (letters.Count == 0) return;
        var metrics = new Metric[letters.Count];
        var lines = new List<Line>();
        float size = float.IsFinite(key.Size) ? Math.Clamp(key.Size,1,1024) : 18;
        if (style.AutoSize)
        {
            float min = Math.Clamp(style.MinSize,1,1024), max = Math.Clamp(style.MaxSize,min,1024);
            size = max;
            if (!Measure(max))
            {
                for (int step = 0; step < 14 && max-min > .05f; step++)
                {
                    float mid = (min+max)*.5f;
                    if (Measure(mid)) min = mid; else max = mid;
                }
                size = min;
            }
        }
        FontSize = size;
        Overflowed = !Measure(size) || key.Text.Length > limit;
        if (measureOnly) return;

        bool Measure(float pointSize)
        {
            lines.Clear();
            float widest = 0, height = 0;
            for (int i = 0; i < letters.Count; i++)
            {
                var l = letters[i];
                float scale = Math.Clamp(pointSize*l.Style.SizeFactor+l.Style.SizeOffset,1,1024)/l.Em;
                float gap = style.CharacterSpacing + l.Style.Spacing + l.Kern*scale;
                metrics[i] = new(scale,l.Style.Baseline + pointSize*l.Style.BaselineEm,gap,
                    l.Glyph.Advance*scale + (l.Space ? style.WordSpacing : 0));
            }

            for (int start = 0; start <= letters.Count;)
            {
                int end = start, lastBreak = -1;
                float x = 0;
                while (end < letters.Count && !letters[end].Newline)
                {
                    var m = metrics[end];
                    // Keep the addition order identical to the preferred width calculation.
                    float next = x + (m.Width + (end == start ? 0 : m.Before));
                    if (style.WordWrap && end > start && next > key.Width && !letters[end].Space &&
                        !(letters[end].Style.NoBreak && letters[end-1].Style.NoBreak))
                    {
                        if (lastBreak > start) end = lastBreak;
                        break;
                    }
                    x = next;
                    if (letters[end].BreakAfter) lastBreak = end+1;
                    end++;
                }
                bool paragraph = end < letters.Count && letters[end].Newline;
                int trim = end;
                while (trim > start && letters[trim-1].Space) trim--;
                float ascent = 0, descent = 0;
                x = 0;
                for (int i = start; i < trim; i++)
                {
                    var m = metrics[i];
                    ascent = Math.Max(ascent,letters[i].Ascent*m.Scale+m.Offset);
                    descent = Math.Max(descent,letters[i].Descent*m.Scale-m.Offset);
                    x += m.Width + (i == start ? 0 : m.Before);
                }
                if (trim == start)
                {
                    int i = Math.Min(start,letters.Count-1);
                    ascent = letters[i].Ascent*metrics[i].Scale;
                    descent = letters[i].Descent*metrics[i].Scale;
                }
                var line = new Line(start,trim,x,ascent,ascent+descent,paragraph);
                if (lines.Count > 0) height += Advance(lines[^1]);
                lines.Add(line);
                widest = Math.Max(widest,x);
                if (end == letters.Count) break;
                start = paragraph ? end+1 : end;
            }
            PreferredSize = new(widest,height+lines[^1].Height);
            return widest <= key.Width && PreferredSize.Y <= key.Height;
        }

        float Advance(Line line) => Math.Max(1,line.Height+style.LineSpacing+(line.Paragraph ? style.ParagraphSpacing : 0));
        float total = lines[0].Height, top = 0;
        LineCount = 1;
        for (; LineCount < lines.Count; LineCount++)
        {
            top += Advance(lines[LineCount-1]);
            if (top+lines[LineCount].Height > key.Height) break;
            total = top+lines[LineCount].Height;
        }

        // Draw each effect behind the entire run so neighboring glyphs never cover a face.
        var shadows = new List<UiGlyphQuad>();
        var glows = new List<UiGlyphQuad>();
        var outlines = new List<UiGlyphQuad>();
        var faces = new List<UiGlyphQuad>();
        Vector4 ink = UiRichText.SceneColor(key.Color), bottom = UiRichText.SceneColor(style.GradientColor),
            shadow = UiRichText.SceneColor(style.ShadowColor), glow = UiRichText.SceneColor(style.GlowColor),
            outline = UiRichText.SceneColor(style.OutlineColor);
        float y = (key.Height-total)*((int)style.Alignment/3)*.5f;
        for (int row = 0; row < LineCount; row++)
        {
            var line = lines[row];
            float length = line.Width;
            int end = line.End;
            bool dots = style.Overflow == UiTextOverflow.Ellipsis && (length > key.Width ||
                (row == LineCount-1 && (LineCount < lines.Count || key.Text.Length > limit)));
            SdfGlyph dotGlyph = default;
            int dotIndex = Math.Min(line.Start,letters.Count-1);
            if (dots)
            {
                var first = letters[dotIndex].Style;
                dotGlyph = fonts.GetFont(style.FontFamily,style.FontData,first.Bold,first.Italic).GetGlyph("…");
                length += dotGlyph.Advance*metrics[dotIndex].Scale;
                while (end > line.Start && (length > key.Width || letters[end-1].Space))
                {
                    var m = metrics[--end];
                    length -= m.Width + (end == line.Start ? 0 : m.Before);
                }
            }
            float x = (key.Width-length)*((int)style.Alignment%3)*.5f;
            for (int i = line.Start; i < end && i < style.MaxVisibleCharacters; i++)
            {
                var m = metrics[i];
                if (i > line.Start) x += m.Before;
                Paint(letters[i].Glyph,i,x,y+line.Ascent,m.Width+(i+1 < end ? metrics[i+1].Before : 0));
                x += m.Width;
            }
            if (dots && end < style.MaxVisibleCharacters)
                Paint(dotGlyph,dotIndex,x,y+line.Ascent,dotGlyph.Advance*metrics[dotIndex].Scale);
            y += Advance(line);
        }
        quads.AddRange(shadows);
        quads.AddRange(glows);
        quads.AddRange(outlines);
        quads.AddRange(faces);

        void Paint(SdfGlyph glyph,int index,float x,float baseline,float advance)
        {
            var l = letters[index];
            var s = l.Style;
            float scale = metrics[index].Scale, em = scale*l.Em;
            baseline -= metrics[index].Offset;
            float alpha = ink.W*s.Alpha*(s.Color?.W ?? 1);
            if (alpha <= 0) return;
            var color = (s.Color ?? ink) with { W = alpha };
            if (s.Mark is {} mark)
                Solid(quads,baseline-l.Ascent*scale,(l.Ascent+l.Descent)*scale,mark with { W = mark.W*alpha });
            if (glyph.Width > 0)
            {
                var box = new Vector4(x+glyph.Left*scale,baseline+glyph.Top*scale,glyph.Width*scale,glyph.Height*scale);
                float range = (SdfGlyph.Range-1)*scale;
                float stroke = Math.Clamp(style.OutlineWidth,0,range);
                if (style.Shadow)
                {
                    var tint = shadow with { W = shadow.W*alpha };
                    var offset = new Vector4(style.ShadowOffset.X,-style.ShadowOffset.Y,0,0);
                    shadows.Add(new(glyph,box+offset,tint,tint,scale,stroke*.5f,Math.Clamp(style.ShadowSoftness,0,range)));
                }
                if (style.GlowWidth > 0)
                {
                    var tint = glow with { W = glow.W*alpha };
                    float width = Math.Min(style.GlowWidth,range);
                    glows.Add(new(glyph,box,tint,tint,scale,width*.5f,width));
                }
                if (stroke > 0)
                {
                    var tint = outline with { W = outline.W*alpha };
                    outlines.Add(new(glyph,box,tint,tint,scale,stroke,0));
                }
                var last = style.Gradient && s.Color == null ? bottom with { W = bottom.W*alpha } : color;
                // Exclude SDF padding from the visible gradient.
                float extra = (SdfGlyph.Range+1)/Math.Max(1,glyph.Height-2*(SdfGlyph.Range+1));
                faces.Add(new(glyph,box,Vector4.Lerp(color,last,-extra),Vector4.Lerp(color,last,1+extra),scale,0,0));
            }
            float weight = Math.Max(1,em*(s.Bold ? .065f : .045f));
            if (s.Underline) Solid(faces,baseline+.09f*em,weight,color);
            if (s.Strike) Solid(faces,baseline-.3f*em,weight,color);
            void Solid(List<UiGlyphQuad> layer,float t,float h,Vector4 tint)
            {
                if (advance > 0) layer.Add(new(default,new(x,t,advance,h),tint,tint,0,0,0));
            }
        }
    }
}
