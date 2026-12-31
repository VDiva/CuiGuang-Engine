using System.Globalization;
using System.Numerics;
using System.Text;

namespace CuiGuang.Core;

public readonly record struct UiInlineStyle(bool Bold, bool Italic, bool Underline, bool Strike)
{
    public float SizeFactor { get; init; } = 1;
    public float SizeOffset { get; init; }
    public float BaselineEm { get; init; }
    public float Baseline { get; init; }
    public float Spacing { get; init; }
    public bool NoBreak { get; init; }
    public Vector4? Color { get; init; }
    public Vector4? Mark { get; init; }
    public float Alpha { get; init; } = 1;
    internal int Case { get; init; }
}

public readonly record struct UiTextSpan(string Text, UiInlineStyle Style);

/// <summary>Shared rich text tokenizer for rendering and TMP_Text.GetParsedText().
/// Invalid or unsupported tags stay editable as literal text.</summary>
public static class UiRichText
{
    public static string PlainText(string? text, bool richText = true)
    {
        if (string.IsNullOrEmpty(text) || !richText || !text.Contains('<')) return text ?? "";
        var result = new StringBuilder(text.Length);
        foreach (var span in Parse(text, UiTextStyle.Default)) result.Append(span.Text);
        return result.ToString();
    }

    public static IEnumerable<UiTextSpan> Parse(string text, UiTextStyle style)
    {
        var current = new UiInlineStyle(style.Bold, style.Italic, style.Underline, style.Strikethrough);
        if (!style.RichText || !text.Contains('<')) { yield return new(text,current); yield break; }
        Stack<(string Tag,UiInlineStyle Previous)> stack = new();
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != '<') continue;
            int end = text.IndexOf('>', i, Math.Min(text.Length-i,96));
            if (end < 0) continue;
            string tag = text[(i+1)..end].Trim().ToLowerInvariant();
            int split = tag.IndexOf('=');
            string name = split < 0 ? tag : tag[..split].Trim();
            string value = split < 0 ? "" : tag[(split+1)..].Trim().Trim('"','\'');
            if (name.StartsWith('#')) { value = name; name = "color"; }
            var next = current;
            if (name.StartsWith('/'))
            {
                if (!stack.TryPeek(out var match) || match.Tag != name[1..]) continue;
                next = stack.Pop().Previous;
            }
            else if (name is "noparse")
            {
                int close = text.IndexOf("</noparse>",end+1,StringComparison.OrdinalIgnoreCase);
                if (close < 0) continue;
                if (i > start) yield return Span(text[start..i],current);
                yield return Span(text[(end+1)..close],current);
                start = close + 10;
                i = start-1;
                continue;
            }
            else if (name is "br" or "br/" or "br /")
            {
                if (i > start) yield return Span(text[start..i],current);
                yield return new("\n",current);
                start = end+1;
                i = end;
                continue;
            }
            else
            {
                if (stack.Count >= 32 || !TryOpen(name,value,current,out next)) continue;
                // TMP alpha tags set the current opacity until the next alpha tag.
                if (name != "alpha") stack.Push((name,current));
            }
            if (i > start) yield return Span(text[start..i],current);
            current = next;
            i = end;
            start = end+1;
        }
        if (start < text.Length) yield return Span(text[start..],current);
    }

    static UiTextSpan Span(string text, UiInlineStyle style) =>
        new(style.Case switch { 1 => text.ToUpperInvariant(), -1 => text.ToLowerInvariant(), _ => text },style);

    static bool TryOpen(string tag,string value,UiInlineStyle s,out UiInlineStyle result)
    {
        result = s;
        switch (tag)
        {
            case "b": result = s with { Bold = true }; break;
            case "i": result = s with { Italic = true }; break;
            case "u": result = s with { Underline = true }; break;
            case "s": case "strikethrough": result = s with { Strike = true }; break;
            case "nobr": result = s with { NoBreak = true }; break;
            case "uppercase": case "allcaps": result = s with { Case = 1 }; break;
            case "lowercase": result = s with { Case = -1 }; break;
            case "sub": case "sup":
                result = s with { SizeFactor = s.SizeFactor*.65f, SizeOffset = s.SizeOffset*.65f,
                    BaselineEm = s.BaselineEm + (tag == "sup" ? .35f : -.16f) }; break;
            case "color": case "mark":
                if (!TryColor(value,true,out var color)) return false;
                result = tag == "mark" ? s with { Mark = color } : s with { Color = color }; break;
            case "alpha":
                if (!byte.TryParse(value.TrimStart('#'),NumberStyles.HexNumber,CultureInfo.InvariantCulture,out byte alpha)) return false;
                result = s with { Alpha = alpha/255f }; break;
            case "size": case "voffset": case "cspace":
                bool percent = value.EndsWith('%');
                if (percent) value = value[..^1];
                if (value.EndsWith("px")) value = value[..^2];
                if (!float.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out float n) ||
                    !float.IsFinite(n) || Math.Abs(n) > 4096) return false;
                result = tag switch
                {
                    "voffset" => percent ? s with { BaselineEm = n/100 } : s with { Baseline = n },
                    "cspace" => s with { Spacing = n },
                    _ when percent => s with { SizeFactor = n/100, SizeOffset = 0 },
                    _ when value.StartsWith('+') || value.StartsWith('-') => s with { SizeOffset = s.SizeOffset+n },
                    _ => s with { SizeFactor = 0, SizeOffset = n }
                };
                break;
            default: return false;
        }
        return true;
    }

    // Scene fields use ARGB, but TMP color and mark tags put alpha last.
    public static Vector4 SceneColor(string? value) => TryColor(value,false,out var color) ? color : Vector4.One;

    internal static bool TryColor(string? value,bool alphaLast,out Vector4 color)
    {
        color = default;
        ReadOnlySpan<char> raw = value.AsSpan().Trim().TrimStart('#');
        if (alphaLast) raw = raw switch
        {
            "white"=>"ffffff", "black"=>"000000", "red"=>"ff0000", "blue"=>"0000ff", "green"=>"008000",
            "yellow"=>"ffff00", "cyan" or "aqua"=>"00ffff", "magenta"=>"ff00ff", "orange"=>"ffa500",
            "purple"=>"800080", "grey" or "gray"=>"808080", "lime"=>"00ff00", _ => raw
        };
        if (raw.Length is not (3 or 4 or 6 or 8) ||
            !uint.TryParse(raw,NumberStyles.HexNumber,CultureInfo.InvariantCulture,out uint bits)) return false;
        int shift = raw.Length < 5 ? 4 : 8;
        uint max = (1u<<shift)-1;
        uint alpha = max;
        if (raw.Length is 4 or 8)
        {
            if (alphaLast) { alpha = bits & max; bits >>= shift; }
            else alpha = bits >> (3*shift);
        }
        color = new Vector4((bits>>(2*shift))&max,(bits>>shift)&max,bits&max,alpha)/max;
        return true;
    }
}
