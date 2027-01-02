using System.Numerics;
using System.Text.Json.Serialization;

namespace CuiGuang.Core;

public enum UiKind { Button, Image, RawImage, Slider, Toggle, InputField }
public enum SliderDirection { LeftToRight, RightToLeft, BottomToTop, TopToBottom }
public enum UiControllerKind { GraphicRaycaster, EventSystem, StandaloneInputModule, HorizontalLayoutGroup, VerticalLayoutGroup, GridLayoutGroup, CanvasGroup, ScrollView, ContentSizeFitter, LayoutElement }
public enum UiFitMode { Unconstrained, MinSize, PreferredSize }
public enum UiGridAxis { Horizontal, Vertical }
public enum UiGridCorner { UpperLeft, UpperRight, LowerLeft, LowerRight }
public sealed record UiCall(string Target, string Method, int Mode, string Argument);

public sealed record UiWidget
{
    public UiKind Kind { get; init; }
    public bool RaycastTarget { get; set; } = true;
    public bool PreserveAspect { get; set; }
    public float Fill { get; set; } = 1;
    public byte[]? Picture { get; set; }
    /// <summary>RawImage samples the named video texture while available, otherwise it shows Picture.</summary>
    public string RenderTexture { get; set => field = value?.Trim() ?? ""; } = "";
    // Display-only provenance for an embedded copy. Never resolve this from a scene file.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public string? PictureName { get; set; }
    public Vector4 UV { get; set; } = new(0,0,1,1);
    public float Min { get; set; }
    public float Max { get; set; } = 1;
    public float Value { get; set; }
    public int Direction { get; set; }
    public bool WholeNumbers { get; set; }
    public bool Checked { get; set; }
    public int CharacterLimit { get; set; }
    public bool ReadOnly { get; set; }
    public UiCall[] Calls { get; set; } = [];
    public UiCall[] EndEdit { get; set; } = [];
    [JsonIgnore] public float Progress => Math.Clamp((Value-Min)/Math.Max(.000001f,Max-Min),0,1);
}

public sealed partial class HudComponent
{
    public event Action? Clicked;
    public event Action<float>? SliderChanged;
    public event Action<bool>? ToggleChanged;
    public event Action<string>? TextChanged;
    public event Action<string>? EditEnded;

    internal void RaiseClicked()
    {
        if (Widget != null) UiInput.Fire(Widget.Calls, null);
        Clicked?.Invoke();
    }

    internal void RaiseChange()
    {
        if (Widget == null) return;
        switch (Widget.Kind)
        {
            case UiKind.Slider:
                float value = Widget.Value;
                UiInput.Fire(Widget.Calls, value);
                SliderChanged?.Invoke(value);
                break;
            case UiKind.Toggle:
                bool active = Widget.Checked;
                UiInput.Fire(Widget.Calls, active);
                ToggleChanged?.Invoke(active);
                break;
            case UiKind.InputField:
                string text = Text;
                UiInput.Fire(Widget.Calls, text);
                TextChanged?.Invoke(text);
                break;
        }
    }

    internal void RaiseEditEnded()
    {
        string text = Text;
        if (Widget != null) UiInput.Fire(Widget.EndEdit, text);
        EditEnded?.Invoke(text);
    }

    internal void RemoveListeners(ScriptLibrary library)
    {
        Clicked = library.Detach(Clicked);
        SliderChanged = library.Detach(SliderChanged);
        ToggleChanged = library.Detach(ToggleChanged);
        TextChanged = library.Detach(TextChanged);
        EditEnded = library.Detach(EditEnded);
    }

    void ClearListeners()
    {
        Clicked = null;
        SliderChanged = null;
        ToggleChanged = null;
        TextChanged = null;
        EditEnded = null;
    }

    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public UiWidget? Widget { get; set; }
    public override Component Clone()
    {
        var copy = (HudComponent)base.Clone();
        copy.ClearListeners();
        if (Widget is {} widget) copy.Widget = widget with { Calls=[..widget.Calls], EndEdit=[..widget.EndEdit] };
        return copy;
    }

    internal void RemapUiReferences(Dictionary<string,string?> ids)
    {
        if (Widget == null) return;
        string Map(string name) => name.Length>3 && name[0]=='@' && ids.TryGetValue(name[3..],out var next)
            ? name[..3]+next : name;
        void Remap(UiCall[] set)
        {
            for (int i=0;i<set.Length;i++)
                set[i]=set[i] with { Target=Map(set[i].Target), Argument=set[i].Mode==2 ? Map(set[i].Argument) : set[i].Argument };
        }
        Remap(Widget.Calls);
        Remap(Widget.EndEdit);
    }
}

public sealed class UiControllerComponent : GameComponent
{
    // Scrolling changes the projection only. Content/fit and child constraints
    // affect the measured geometry and must invalidate the cached layout.
    internal int LayoutVersion { get; private set; }
    void SetLayout<T>(ref T storage, T value) where T : struct
    {
        if (EqualityComparer<T>.Default.Equals(storage, value)) return;
        storage = value;
        LayoutVersion++;
    }

    public UiControllerKind Kind { get; set => SetLayout(ref field, value); }
    public string? FirstSelected { get; set; }
    public bool Navigation { get; set; } = true;
    public bool IgnoreReversedGraphics { get; set; } = true;
    public int DragThreshold { get; set; } = 10;
    public float RepeatDelay { get; set; } = .5f;
    public float ActionsPerSecond { get; set; } = 10;
    public Vector2 Spacing { get; set => SetLayout(ref field, value); }
    public Vector2 CellSize { get; set => SetLayout(ref field, value); } = new(100,100);
    public Vector4 Padding { get; set => SetLayout(ref field, value); }
    public int Columns { get; set => SetLayout(ref field, value); }
    public bool ChildForceExpandWidth { get; set => SetLayout(ref field, value); } = true;
    public bool ChildForceExpandHeight { get; set => SetLayout(ref field, value); } = true;
    public bool BlocksRaycasts { get; set; } = true;
    public bool Interactable { get; set; } = true;
    public float Alpha { get; set; } = 1;
    // ScrollView measures its content from the top left, in canvas units.
    public bool Horizontal { get; set => SetLayout(ref field, value); }
    public bool Vertical { get; set => SetLayout(ref field, value); } = true;
    public Vector2 ContentSize { get; set => SetLayout(ref field, value); } = new(0,400);
    public Vector2 ScrollOffset { get; set; }
    public float ScrollSensitivity { get; set; } = 40;
    public UiTextAlignment ChildAlignment { get; set => SetLayout(ref field, value); } = UiTextAlignment.TopLeft;
    public bool ReverseArrangement { get; set => SetLayout(ref field, value); }
    public bool ChildControlWidth { get; set => SetLayout(ref field, value); } = true;
    public bool ChildControlHeight { get; set => SetLayout(ref field, value); } = true;
    public int Rows { get; set => SetLayout(ref field, value); }
    public UiGridAxis StartAxis { get; set => SetLayout(ref field, value); }
    public UiGridCorner StartCorner { get; set => SetLayout(ref field, value); }
    public UiFitMode HorizontalFit { get; set => SetLayout(ref field, value); } = UiFitMode.PreferredSize;
    public UiFitMode VerticalFit { get; set => SetLayout(ref field, value); } = UiFitMode.PreferredSize;
    public bool IgnoreLayout { get; set => SetLayout(ref field, value); }
    public float MinWidth { get; set => SetLayout(ref field, value); } = -1;
    public float MinHeight { get; set => SetLayout(ref field, value); } = -1;
    public float PreferredWidth { get; set => SetLayout(ref field, value); } = -1;
    public float PreferredHeight { get; set => SetLayout(ref field, value); } = -1;
    public float FlexibleWidth { get; set => SetLayout(ref field, value); } = -1;
    public float FlexibleHeight { get; set => SetLayout(ref field, value); } = -1;

    internal Vector2? FittedContent;
    public override void ResetRuntimeState() => FittedContent = null;

    public override void Update(GameObject owner, float dt)
    {
        if ((UiLayout.IsGroup(Kind) || Kind == UiControllerKind.ContentSizeFitter) &&
            PlaySession.Current is {} game) game.Scene.RequestUiLayout();
    }
    internal void RemapUiReferences(Dictionary<string,string?> ids)
    {
        if (FirstSelected != null && ids.TryGetValue(FirstSelected,out var id)) FirstSelected=id;
    }
}

public static partial class UiInput
{
    public static void Navigation(PlaySession session)
    {
        if (Input.anyKeyDown) Navigate(session);
    }
    static partial void Navigate(PlaySession session);
}

public static class UiWidgets
{
    public static bool Known(string type) => Enum.TryParse<UiKind>(type,out var widget) && type==widget.ToString() ||
        Enum.TryParse<UiControllerKind>(type,out var controller) && type==controller.ToString();
    public static bool NeedsRect(string type) => type is not ("StandaloneInputModule" or "EventSystem" or "CanvasGroup");
    public static Component? Create(string type)
    {
        if (Enum.TryParse<UiKind>(type,out var kind) && type==kind.ToString())
            return new HudComponent
            {
                Kind=kind==UiKind.Button ? HudKind.Button : kind==UiKind.Slider ? HudKind.Progress : HudKind.Label,
                Widget=new() { Kind=kind }, Color="#FFFFFF", Text=kind==UiKind.Button?"Button":""
            };
        if (Enum.TryParse<UiControllerKind>(type,out var controller) && type==controller.ToString())
            return new UiControllerComponent { Kind=controller };
        return null;
    }
}
