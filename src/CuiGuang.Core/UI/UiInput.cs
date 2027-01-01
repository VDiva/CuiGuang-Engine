using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;

namespace CuiGuang.Core;

public static partial class UiInput
{
    sealed class Focus
    {
        public GameObject? Selected;
        public HudComponent? Editing;
        public string[] Held = [];
        public ScrollGesture? Scroll;
    }

    static readonly ConditionalWeakTable<PlaySession, Focus> focus = new();
    internal static void ResetFocus(PlaySession game) => focus.Remove(game);
    internal static void ClearInvalidFocus(PlaySession game)
    {
        if (focus.TryGetValue(game, out var state) && state.Selected is { } selected &&
            (!selected.ActiveInHierarchy || !game.Scene.Objects.Contains(selected) || !Allows(selected, false)))
            ResetFocus(game);
    }
    // A native host supplies one batch of committed characters per frame, including IME and backspace.
    // Other hosts can leave this null to use key-based input (e.g. replay).
    public static string? TextInput { get; set; }

    static string RemoveLast(string text) =>
        text.Length == 0 ? text : text[..(text.Length > 1 && char.IsSurrogatePair(text,text.Length - 2) ? ^2 : ^1)];

    static bool Live(PlaySession session, GameObject? owner, HudComponent spec) =>
        owner != null && owner.ActiveInHierarchy && spec.Enabled && spec.Interactable &&
        (!spec.OnlyOnWin || session.Won) && owner.Components.Contains(spec) && session.Scene.Objects.Contains(owner);

    public static void EditFocused(PlaySession session)
    {
        string? committed = TextInput;
        TextInput = null;
        if (!focus.TryGetValue(session, out var state) || state.Editing is not { } field) return;
        if (!Live(session, state.Selected, field) || !Allows(state.Selected!, false) ||
            field.Widget is not { Kind: UiKind.InputField, ReadOnly: false })
        {
            state.Editing = null;
            return;
        }
        string text = field.Text;
        if (committed != null)
        {
            var builder = new StringBuilder(text);
            foreach (char ch in committed)
            {
                if (ch == '\b' && builder.Length > 0)
                {
                    int n = builder.Length;
                    builder.Length -= n >= 2 && char.IsSurrogatePair(builder[n - 2],builder[n - 1]) ? 2 : 1;
                }
                else if (!char.IsControl(ch)) builder.Append(ch);
            }
            text = builder.ToString();
        }
        else if (Input.anyKey)
        {
            if (Input.GetKeyDown("Back") && !state.Held.Contains("Back")) text = RemoveLast(text);
            bool shift = Input.GetKey("LeftShift") || Input.GetKey("RightShift");
            var pressed = Input.PressedKeys();
            foreach (string key in pressed)
            {
                if (!Input.GetKeyDown(key) || state.Held.Contains(key)) continue;
                if (key.Length == 1 && char.IsAsciiLetter(key[0])) text += shift ? char.ToUpperInvariant(key[0]) : char.ToLowerInvariant(key[0]);
                else if (key.Length == 2 && key[0] == 'D' && char.IsAsciiDigit(key[1])) text += key[1];
                else if (key == "Space") text += " ";
            }
            state.Held = pressed;
        }
        else state.Held = [];
        SetText(field, text);
        if (Input.GetKeyDown("Return") || Input.GetKeyDown("Enter") || Input.GetKeyDown("Tab"))
        {
            state.Editing = null;
            EndEdit(field);
            if (Input.GetKeyDown("Tab")) return;
        }
        Input.Sample([],Input.MousePosition,[]);
    }

    public static void SetSlider(HudComponent spec, float value)
    {
        if (spec.Widget is not {Kind: UiKind.Slider} slider || !float.IsFinite(value)) return;
        value = Math.Clamp(slider.WholeNumbers ? MathF.Round(value) : value, slider.Min, Math.Max(slider.Min, slider.Max));
        if (slider.Value == value) return;
        slider.Value = value;
        Notify(spec);
    }

    public static void SetToggle(HudComponent spec, bool value)
    {
        if (spec.Widget is not {Kind: UiKind.Toggle} toggle || toggle.Checked == value) return;
        toggle.Checked = value;
        Notify(spec);
    }

    public static void SetText(HudComponent spec, string? text)
    {
        if (spec.Widget is not {Kind: UiKind.InputField} field) return;
        text ??= "";
        int n = field.CharacterLimit;
        if (n > 0 && text.Length > n)
            text = text[..(char.IsSurrogatePair(text, n - 1) ? n - 1 : n)];
        if (spec.Text == text) return;
        spec.Text = text;
        Notify(spec);
    }

    public static void EndEdit(HudComponent spec)
    {
        if (spec.Widget?.Kind == UiKind.InputField) Notify(spec, true);
    }

    [ThreadStatic] static int depth;
    static void Notify(HudComponent spec, bool endEdit = false)
    {
        if (depth >= 32) return;
        depth++;
        try
        {
            if (endEdit) spec.RaiseEditEnded();
            else spec.RaiseChange();
        }
        catch (Exception error) { Debug.Log(ScriptRuntime.FormatError(error)); }
        finally { depth--; }
    }

    static object? Resolve(string reference)
    {
        if (reference.Length < 4 || PlaySession.Current is not {} game) return null;
        string id = reference[3..];
        foreach (var owner in game.Scene.Objects)
        {
            if (reference.StartsWith("@c:", StringComparison.Ordinal))
            {
                foreach (var c in owner.Components)
                    if (c.ScriptId == id) return c is ScriptComponent script ? game.Scripts.Lookup(script) : c;
            }
            else if (owner.ScriptId == id)
                return reference[..3] switch { "@t:" => new Transform(owner), "@g:" => owner, _ => null };
        }
        return null;
    }

    internal static void Fire(UiCall[] calls, object? input)
    {
        if (calls.Length == 0 || depth >= 32) return;
        depth++;
        try
        {
            foreach (var call in calls)
            {
                if (Resolve(call.Target) is not {} target) continue;
                try
                {
                    object? arg = call.Mode switch
                    {
                        0 => input, 2 => Resolve(call.Argument), 3 => int.Parse(call.Argument,CultureInfo.InvariantCulture),
                        4 => float.Parse(call.Argument,CultureInfo.InvariantCulture), 5 => call.Argument, 6 => call.Argument is "true" or "1", _ => null
                    };
                    foreach (var method in target.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public))
                    {
                        if (method.Name != call.Method || method.ReturnType != typeof(void) || method.ContainsGenericParameters) continue;
                        var ps = method.GetParameters();
                        if (arg == null && call.Mode != 2 && ps.Length == 0) method.Invoke(target,null);
                        else if (ps.Length == 1 && (arg != null ? ps[0].ParameterType.IsInstanceOfType(arg) :
                            call.Mode == 2 && ScriptReferences.Supported(ps[0].ParameterType))) method.Invoke(target,[arg]);
                        else continue;
                        break;
                    }
                }
                catch (Exception ex) { Debug.Log($"{call.Method} · {ex.GetBaseException().Message}"); }
            }
        }
        finally { depth--; }
    }

    public static bool Allows(GameObject owner, bool pointer = true)
    {
        if (PlaySession.Current?.Windows?.Allows(owner) == false) return false;
        for (GameObject? p = owner; p != null; p = p.Parent)
            foreach (var c in p.Components)
                if (c is UiControllerComponent ctrl && ((ctrl.Kind == UiControllerKind.CanvasGroup && ctrl.Enabled &&
                    (!ctrl.Interactable || pointer && !ctrl.BlocksRaycasts)) ||
                    pointer && ctrl.Kind == UiControllerKind.GraphicRaycaster && !ctrl.Enabled)) return false;
        return true;
    }

    public static bool Clickable(HudComponent spec) => spec.Kind == HudKind.Button ||
        spec.Widget?.Kind is UiKind.Toggle or UiKind.Slider or UiKind.InputField;

    public static bool Activate(PlaySession game, GameObject owner, HudComponent spec, float x = .5f, float y = .5f) =>
        Activate(game, owner, spec, x, y, pointer: true);

    static bool Activate(PlaySession game, GameObject owner, HudComponent spec, float x, float y, bool pointer)
    {
        if (!Clickable(spec) || !Live(game,owner,spec) || !Allows(owner,pointer) || pointer && spec.Widget?.RaycastTarget == false)
            return false;
        var state = focus.GetOrCreateValue(game);
        if (state.Editing is { } last && last != spec)
        {
            state.Editing = null;
            if (Live(game,state.Selected,last)) EndEdit(last);
        }
        state.Selected = owner;
        if (spec.Kind == HudKind.Button) return game.ClickHud(owner,spec);
        switch (spec.Widget)
        {
            case { Kind: UiKind.Toggle } toggle: SetToggle(spec,!toggle.Checked); return true;
            case { Kind: UiKind.Slider } slider:
                float fraction = slider.Direction switch { 1 => 1 - x, 2 => 1 - y, 3 => y, _ => x };
                SetSlider(spec, slider.Min + (slider.Max - slider.Min) * fraction);
                return true;
            case { Kind: UiKind.InputField, ReadOnly: false }:
                state.Held = [];
                state.Editing = spec;
                return true;
            default: return false;
        }
    }

    static partial void Navigate(PlaySession session)
    {
        bool tab = Input.GetKeyDown("Tab"), submit = Input.GetButtonDown("Submit") || Input.GetKeyDown("Enter");
        int axis = Input.GetKeyDown("Left") || Input.GetKeyDown("Up") || Input.GetKeyDown("PadLeft") || Input.GetKeyDown("PadUp") ? -1 :
            Input.GetKeyDown("Right") || Input.GetKeyDown("Down") || Input.GetKeyDown("PadRight") || Input.GetKeyDown("PadDown") ? 1 : 0;
        if (!tab && !submit && axis == 0) return;
        foreach (var controller in session.Scene.Objects)
        {
            if (!controller.ActiveInHierarchy) continue;
            UiControllerComponent? system = null;
            bool module = false;
            foreach (var component in controller.Components)
            {
                if (component is not UiControllerComponent { Enabled:true } ctrl) continue;
                if (ctrl.Kind == UiControllerKind.EventSystem) system ??= ctrl;
                if (ctrl.Kind == UiControllerKind.StandaloneInputModule) module = true;
            }
            if (system is not { Navigation:true } || !module) continue;

            var state = focus.GetOrCreateValue(session);
            GameObject? selected = state.Selected;
            if (selected == null && system.FirstSelected is { } id)
                foreach (var obj in session.Scene.Objects)
                    if (obj.ScriptId == id) { selected = obj; break; }

            // Keep only the neighbors needed for this key. A missing or no
            // longer selectable focus starts at the first eligible control.
            (GameObject Owner,HudComponent Hud)? first = null, last = null, pick = null;
            bool takeNext = false, wrapBack = false;
            foreach (var obj in session.Scene.Objects)
            {
                if (!obj.ActiveInHierarchy) continue;
                HudComponent? item = null;
                foreach (var component in obj.Components)
                    if (component is HudComponent { Enabled:true, Interactable:true } hud &&
                        (!hud.OnlyOnWin || session.Won) && Clickable(hud)) { item = hud; break; }
                if (item == null || !Allows(obj,false)) continue;
                first ??= (obj,item);
                if (selected == null || takeNext) { pick = (obj,item); break; }
                if (!wrapBack && obj == selected)
                {
                    if (axis != 0 && item.Widget is {Kind: UiKind.Slider} slider)
                    {
                        SetSlider(item, slider.Value + axis * (slider.WholeNumbers ? 1 : (slider.Max - slider.Min) / 10));
                        return;
                    }
                    if (axis < 0)
                    {
                        if (last.HasValue) { pick = last; break; }
                        wrapBack = true;
                    }
                    else if (tab || axis > 0) takeNext = true;
                    else { pick = (obj,item); break; }
                }
                last = (obj,item);
            }
            if ((pick ?? (wrapBack ? last : first)) is not { } result) return;
            var (owner, spec) = result;
            state.Selected = owner;
            if (submit) Activate(session,owner,spec,.5f,.5f,pointer:false);
            return;
        }
    }
}
