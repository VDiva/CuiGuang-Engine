using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CuiGuang.Core;

// Keep numeric values in sync with the Toon constants in Scene.hlsl.
public enum ToonMaterialKind { Auto, Generic, Skin, Face, Hair, Cloth, Metal }

/// <summary>Cel shading controls. Midpoints select the defaults of each material.
/// Optional sRGB colors multiply the albedo in the first and second shade.</summary>
public sealed record ToonSettings(ToonMaterialKind Kind = ToonMaterialKind.Auto,
    float Step = .5f, float Feather = .5f, float Highlight = .5f,
    string? ShadeColor = null, string? DeepShadeColor = null)
{
    public static readonly ToonSettings Default = new();
    // Reuse classifications across frames and instances. Renaming a material
    // creates a different key, and unloading the model releases the old name.
    static readonly ConditionalWeakTable<string, ToonSettings> Classifications = new();
    internal static ToonSettings ForName(string name) =>
        Classifications.GetValue(name ?? "", static key => new ToonSettings(Classify(key)));

    static bool Parse(string? text, out int rgb)
    {
        rgb = 0;
        return text is { Length: 7 } && text[0] == '#' &&
            int.TryParse(text.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out rgb);
    }

    public bool IsValid() => Enum.IsDefined(Kind) && Step is >= 0 and <= 1 && Feather is >= 0 and <= 1 &&
        Highlight is >= 0 and <= 1 && (ShadeColor == null || Parse(ShadeColor, out _)) &&
        (DeepShadeColor == null || Parse(DeepShadeColor, out _));

    internal static Vector4 Color(string? text) => Parse(text, out int rgb)
        ? new Vector4((rgb >> 16) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f, 1)
        : default;

    public JsonObject ToJson() => JsonSerializer.SerializeToNode(this)!.AsObject();

    // Match delimited English names, so e.g. "chair", "surface" and "skinning"
    // do not accidentally opt a prop into character lighting.
    static bool Token(string name, string word)
    {
        int at = name.IndexOf(word, StringComparison.OrdinalIgnoreCase);
        if (at < 0) return false;
        int end = at + word.Length;
        return (at == 0 || !char.IsAsciiLetter(name[at-1]) || char.IsUpper(name[at]) && char.IsLower(name[at-1])) &&
            (end == name.Length || !char.IsAsciiLetter(name[end]) || char.IsUpper(name[end]) && char.IsLower(name[end-1]));
    }

    internal static bool IsHead(string? name) => name != null &&
        (Token(name, "Head") || name is "头" or "头部" or "頭" or "頭部");

    public ToonMaterialKind Resolve(string name) =>
        Kind == ToonMaterialKind.Auto ? ForName(name).Kind : Kind;

    static ToonMaterialKind Classify(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return ToonMaterialKind.Generic;
        if (name.Contains("皮肤") || name.Contains("肤色") || name.Contains("肌") || Token(name,"Skin"))
            return ToonMaterialKind.Skin;
        if (name.Contains("面部") || name.Contains("面容") || name.Contains('脸') || name.Contains('顔') || Token(name,"Face"))
            return ToonMaterialKind.Face;
        if (name.Contains("发饰") || name.Contains("髪飾") || Token(name,"Hairpin")) return ToonMaterialKind.Generic;
        if (name.Contains("头发") || name.Contains("发丝") || name.Contains("刘海") || name.Contains("银发") ||
            name.Contains("长发") || name.Contains("短发") || name.Contains('髪') || name.Contains('髮') ||
            Token(name,"Hair") || Token(name,"Bangs"))
            return ToonMaterialKind.Hair;
        if (name.Contains("金属") || name.Contains("锻金") || name.Contains("玫瑰金") ||
            Token(name,"Metal") || Token(name,"Gold") || Token(name,"Steel"))
            return ToonMaterialKind.Metal;
        if (name.Contains("衣") || name.Contains("裙") || name.Contains("披风") || name.Contains("帽") ||
            name.Contains("布料") || name.Contains("丝绒") || Token(name,"Cloth") || Token(name,"Dress") ||
            Token(name,"Hat") || Token(name,"Fabric") || Token(name,"Skirt") || Token(name,"Coat"))
            return ToonMaterialKind.Cloth;
        return ToonMaterialKind.Generic;
    }
}
