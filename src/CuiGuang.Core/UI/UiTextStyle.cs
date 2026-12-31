using System.Numerics;
using System.Text.Json.Serialization;

namespace CuiGuang.Core;

public enum UiTextAlignment { TopLeft, Top, TopRight, Left, Center, Right, BottomLeft, Bottom, BottomRight }
public enum UiTextOverflow { Truncate, Ellipsis }

/// <summary>Canvas units, with Y positive upwards. Like image pixels, embedded font
/// bytes are immutable and shared by undo snapshots and prefab instances.</summary>
public sealed record UiTextStyle
{
    public static UiTextStyle Default { get; } = new();
    public static UiTextStyle Button { get; } = new() { Alignment = UiTextAlignment.Center, Bold = true, WordWrap = false };
    public string FontFamily { get; init; } = "Microsoft YaHei UI";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FontFile { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public byte[]? FontData { get; init; }
    public bool Bold { get; init; }
    public bool Italic { get; init; }
    public bool Underline { get; init; }
    public bool Strikethrough { get; init; }
    public bool RichText { get; init; } = true;
    public bool WordWrap { get; init; } = true;
    public UiTextAlignment Alignment { get; init; } = UiTextAlignment.Left;
    public UiTextOverflow Overflow { get; init; }
    public bool AutoSize { get; init; }
    public float MinSize { get; init; } = 10;
    public float MaxSize { get; init; } = 48;
    public float CharacterSpacing { get; init; }
    public float WordSpacing { get; init; }
    public float LineSpacing { get; init; }
    public float ParagraphSpacing { get; init; }
    public int MaxVisibleCharacters { get; init; } = int.MaxValue;
    public float OutlineWidth { get; init; }
    public string OutlineColor { get; init; } = "#111827";
    public bool Shadow { get; init; }
    public Vector2 ShadowOffset { get; init; } = new(2,-2);
    public float ShadowSoftness { get; init; }
    public string ShadowColor { get; init; } = "#99000000";
    public bool Gradient { get; init; }
    public string GradientColor { get; init; } = "#85CCFF";
    public float GlowWidth { get; init; }
    public string GlowColor { get; init; } = "#8840AFFF";
}

public sealed partial class HudComponent
{
    // A missing style keeps legacy scene data and replay fingerprints intact.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public UiTextStyle? Typography { get; set; }

    public UiTextStyle TextStyle() => Typography ?? (Kind == HudKind.Button ? UiTextStyle.Button : UiTextStyle.Default);
    public bool HasCanvasText() => Kind is HudKind.Label or HudKind.Button && Widget?.Kind is null or UiKind.Button;

    public string DisplayText(PlaySession? game)
    {
        string text = Text ?? "";
        if (!text.Contains('{')) return text;
        return text.Replace("{score}",(game?.Score ?? 0).ToString()).Replace("{goal}",(game?.Goal ?? 0).ToString())
            .Replace("{time}",(game?.CompletionTime ?? game?.Elapsed ?? 0).ToString("0.0"))
            .Replace("{state}",game?.Paused == true ? "暂停" : "运行");
    }
}
