using System.Text.Json.Serialization;

namespace CuiGuang.Core;

public enum UiVisualState { Normal, Hover, Pressed, Focused, Disabled }
public enum UiWindowEase { Spring, Smooth, Linear }

public partial class GameObject
{
    // Stable, reference-based targets for inspector-authored UI calls.
    public void SetActive(bool active) => Enabled = active;
    public void ToggleActive() => Enabled = !Enabled;
}

public sealed record UiButtonStyle
{
    public string Normal { get; init; } = "#F52E4A60";
    public string Hover { get; init; } = "#42647B";
    public string Pressed { get; init; } = "#1D384E";
    public string Focused { get; init; } = "#2866A1";
    public string Disabled { get; init; } = "#A53F4750";

    public string Background(UiVisualState state) => state switch
    {
        UiVisualState.Hover => Hover, UiVisualState.Pressed => Pressed,
        UiVisualState.Focused => Focused, UiVisualState.Disabled => Disabled, _ => Normal
    };
}

public sealed partial class HudComponent
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public UiButtonStyle? ButtonStyle { get; set; }
}

public static partial class UiInput
{
    public static UiVisualState ButtonState(PlaySession? session, GameObject owner, HudComponent button,
        bool hovered, bool pressed)
    {
        if (!button.Interactable || !Allows(owner, false)) return UiVisualState.Disabled;
        if (hovered && button.Widget?.RaycastTarget != false && Allows(owner))
            return pressed ? UiVisualState.Pressed : UiVisualState.Hover;
        return session != null && focus.TryGetValue(session, out var state) && state.Selected == owner
            ? UiVisualState.Focused : UiVisualState.Normal;
    }
}

// Null settings retain the timing and serialization of existing windows.
public sealed record UiWindowMotion
{
    public float OpenSeconds { get; init; } = .22f;
    public float CloseSeconds { get; init; } = .14f;
    public float StartScale { get; init; } = .9f;
    public float EndScale { get; init; } = .92f;
    public UiWindowEase Ease { get; init; }
}
