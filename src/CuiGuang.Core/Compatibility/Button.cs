using UnityEngine.Events;

namespace UnityEngine.UI;

[RequireComponent(typeof(RectTransform)), DisallowMultipleComponent]
public class Button : Selectable
{
    public class ButtonClickedEvent : UnityEvent;
    ButtonClickedEvent? click;
    public ButtonClickedEvent onClick { get => click ??= new() { Persistent=Hud?.Widget?.Calls ?? [] }; set=>click=value; }
}
