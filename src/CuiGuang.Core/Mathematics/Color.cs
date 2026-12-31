namespace CuiGuang.Mathematics;

public struct Color(float r, float g, float b, float a = 1)
{
    public float r = r, g = g, b = b, a = a;
    public static Color white => new(1,1,1);
    public static Color black => new(0,0,0);
    public static Color clear => new(0,0,0,0);
    public static Color red => new(1,0,0);
    public static Color green => new(0,1,0);
    public static Color blue => new(0,0,1);
    public static Color cyan => new(0,1,1);
    public static Color magenta => new(1,0,1);
    public static Color yellow => new(1,.9215686f,.01568628f);
    public static Color gray => new(.5f,.5f,.5f);
    public static Color grey => gray;
    public static Color operator *(Color x, Color y) => new(x.r*y.r,x.g*y.g,x.b*y.b,x.a*y.a);
    public static Color operator *(Color x, float v) => new(x.r*v,x.g*v,x.b*v,x.a*v);
    public static Color operator +(Color x, Color y) => new(x.r+y.r,x.g+y.g,x.b+y.b,x.a+y.a);
    public static Color Lerp(Color x, Color y, float t) => x * (1 - Math.Clamp(t,0f,1f)) + y * Math.Clamp(t,0f,1f);
    public readonly override bool Equals(object? obj) => obj is Color c && (r,g,b,a) == (c.r,c.g,c.b,c.a);
    public readonly override int GetHashCode() => HashCode.Combine(r,g,b,a);
    public static bool operator ==(Color x, Color y) => (x.r,x.g,x.b,x.a) == (y.r,y.g,y.b,y.a);
    public static bool operator !=(Color x, Color y) => !(x == y);

    // Scene colors put the alpha byte first. Inline HTML colors put it last.
    internal readonly string Argb()
    {
        Color32 c = this;
        return $"#{c.a:X2}{c.r:X2}{c.g:X2}{c.b:X2}";
    }

    internal static Color FromArgb(string value)
    {
        var c = CuiGuang.Core.UiRichText.SceneColor(value);
        return new(c.X, c.Y, c.Z, c.W);
    }
}

public struct Color32(byte r, byte g, byte b, byte a)
{
    public byte r = r, g = g, b = b, a = a;
    static byte Byte(float v) => (byte)MathF.Round(Math.Clamp(v,0f,1f) * 255);
    public static implicit operator Color32(Color c) => new(Byte(c.r),Byte(c.g),Byte(c.b),Byte(c.a));
    public static implicit operator Color(Color32 c) => new(c.r/255f,c.g/255f,c.b/255f,c.a/255f);
}

public static class ColorUtility
{
    public static bool TryParseHtmlString(string htmlString, out Color color)
    {
        bool ok = CuiGuang.Core.UiRichText.TryColor(htmlString?.Trim().ToLowerInvariant(), true, out var c);
        color = new(c.X, c.Y, c.Z, c.W);
        return ok;
    }
    public static string ToHtmlStringRGB(Color color)
    {
        Color32 c = color;
        return $"{c.r:X2}{c.g:X2}{c.b:X2}";
    }
    public static string ToHtmlStringRGBA(Color color) => ToHtmlStringRGB(color) + ((Color32)color).a.ToString("X2");
}
