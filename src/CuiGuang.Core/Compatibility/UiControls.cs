using C = CuiGuang.Core;
using UnityEngine.Events;
namespace UnityEngine
{
    [DisallowMultipleComponent]
    public class CanvasGroup : Behaviour
    {
        C.UiControllerComponent Data => (C.UiControllerComponent)Backing!;
        public float alpha { get=>Data.Alpha; set=>Data.Alpha=Math.Clamp(value,0,1); }
        public bool interactable { get=>Data.Interactable; set=>Data.Interactable=value; }
        public bool blocksRaycasts { get=>Data.BlocksRaycasts; set=>Data.BlocksRaycasts=value; }
    }

    public class Texture : Object { internal byte[]? Content; }
    public sealed class Texture2D : Texture
    {
        public Texture2D(int width,int height) { }
        public bool LoadImage(byte[] data) { if(data.Length==0)return false; Content=data; return true; }
    }
    public class Sprite : Object { public Texture2D? texture {get; internal set;} }
}
namespace UnityEngine.EventSystems
{
    [DisallowMultipleComponent]
    public class EventSystem : Behaviour
    {
        internal C.UiControllerComponent Data => (C.UiControllerComponent)Backing!;
        public static EventSystem? current => C.UiInput.Current();
        public bool sendNavigationEvents {get=>Data.Navigation;set=>Data.Navigation=value;}
        public int pixelDragThreshold {get=>Data.DragThreshold;set=>Data.DragThreshold=value;}
        public GameObject? firstSelectedGameObject
        {
            get => Data.FirstSelected==null ? null : C.UiInput.Resolve("@g:"+Data.FirstSelected) as GameObject;
            set => Data.FirstSelected=value==null?null:C.ScriptLibrary.Reference(value.Raw)[3..];
        }
        public GameObject? currentSelectedGameObject {get;private set;}
        public void SetSelectedGameObject(GameObject? value) => currentSelectedGameObject=value;
    }

    [RequireComponent(typeof(EventSystem)),DisallowMultipleComponent]
    public class StandaloneInputModule : Behaviour
    {
        C.UiControllerComponent Data => (C.UiControllerComponent)Backing!;
        public float inputActionsPerSecond {get=>Data.ActionsPerSecond;set=>Data.ActionsPerSecond=value;}
        public float repeatDelay {get=>Data.RepeatDelay;set=>Data.RepeatDelay=value;}
    }
}
namespace UnityEngine.UI
{
    [RequireComponent(typeof(Canvas)), DisallowMultipleComponent]
    public class GraphicRaycaster : Behaviour
    {
        C.UiControllerComponent Data => (C.UiControllerComponent)Backing!;
        public bool ignoreReversedGraphics {get=>Data.IgnoreReversedGraphics;set=>Data.IgnoreReversedGraphics=value;}
    }
    [RequireComponent(typeof(RectTransform)),DisallowMultipleComponent]
    public abstract class LayoutGroup : Behaviour
    {
        internal C.UiControllerComponent Data => (C.UiControllerComponent)Backing!;
    }
    public abstract class HorizontalOrVerticalLayoutGroup : LayoutGroup
    {
        public float spacing {get=>Data.Spacing.X;set=>Data.Spacing=new(value);}
        public bool childForceExpandWidth {get=>Data.ChildForceExpandWidth;set=>Data.ChildForceExpandWidth=value;}
        public bool childForceExpandHeight {get=>Data.ChildForceExpandHeight;set=>Data.ChildForceExpandHeight=value;}
    }
    public class VerticalLayoutGroup : HorizontalOrVerticalLayoutGroup;
    public class HorizontalLayoutGroup : HorizontalOrVerticalLayoutGroup;
    public class GridLayoutGroup : LayoutGroup
    {
        public Vector2 spacing {get=>new(Data.Spacing.X,Data.Spacing.Y);set=>Data.Spacing=new(value.x,value.y);}
        public Vector2 cellSize {get=>new(Data.CellSize.X,Data.CellSize.Y);set=>Data.CellSize=new(value.x,value.y);}
        public int constraintCount {get=>Data.Columns;set=>Data.Columns=Math.Max(1,value);}
    }
    [RequireComponent(typeof(RectTransform))]
    public abstract class Graphic : Behaviour
    {
        internal C.HudComponent Hud => (C.HudComponent)Backing!;
        internal C.UiWidget Widget => Hud.Widget!;
        public RectTransform rectTransform => (RectTransform)transform;
        public Color color {get=>Color.FromArgb(Hud.Color);set=>Hud.Color=value.Argb();}
        public bool raycastTarget {get=>Widget.RaycastTarget;set=>Widget.RaycastTarget=value;}
    }
    [DisallowMultipleComponent]
    public class Image : Graphic
    {
        public bool preserveAspect {get=>Widget.PreserveAspect; set=>Widget.PreserveAspect=value;}
        public float fillAmount {get=>Widget.Fill;set=>Widget.Fill=Math.Clamp(value,0,1);}
        Sprite? source;
        public Sprite? sprite
        {
            get=>source ??= Widget.Picture==null?null:new Sprite { texture=new Texture2D(1,1){ Content=Widget.Picture } };
            set {source=value; Widget.Picture=value?.texture?.Content;}
        }
    }
    [DisallowMultipleComponent]
    public class RawImage : Graphic
    {
        Texture? source;
        public Texture? texture
        {
            get=>source ??= Widget.Picture==null?null:new Texture2D(1,1) {Content=Widget.Picture};
            set {source=value; Widget.Picture=value?.Content;}
        }
        public Rect uvRect {get=>new(Widget.UV.X,Widget.UV.Y,Widget.UV.Z,Widget.UV.W);set=>Widget.UV=new(value.x,value.y,value.width,value.height);}
    }
    [RequireComponent(typeof(RectTransform))]
    public abstract class Selectable : Behaviour
    {
        internal C.HudComponent Hud => (C.HudComponent)Backing!;
        internal C.UiWidget Widget => Hud.Widget!;
        public bool interactable {get=>Hud.Interactable;set=>Hud.Interactable=value;}
        public bool IsInteractable() => interactable && C.UiInput.Allows(gameObject.Raw,false);
        public void Select() => EventSystems.EventSystem.current?.SetSelectedGameObject(gameObject);
    }
    [DisallowMultipleComponent]
    public class Slider : Selectable
    {
        public enum Direction {LeftToRight,RightToLeft,BottomToTop,TopToBottom}
        public class SliderEvent : UnityEvent<float>;
        SliderEvent? changed;
        public SliderEvent onValueChanged {get=>changed??=new(){ Persistent=Widget.Calls };set=>changed=value;}
        public Direction direction {get=>(Direction)Widget.Direction;set=>Widget.Direction=(int)value;}
        public float minValue {get=>Widget.Min;set {Widget.Min=value;this.value=this.value;}}
        public float maxValue {get=>Widget.Max;set {Widget.Max=value;this.value=this.value;}}
        public bool wholeNumbers {get=>Widget.WholeNumbers;set {Widget.WholeNumbers=value;this.value=this.value;}}
        public float normalizedValue {get=>Widget.Progress;set=>this.value=minValue+(maxValue-minValue)*value;}
        public float value {get=>Widget.Value;set {var old=this.value;SetValueWithoutNotify(value);if(old!=this.value)onValueChanged.Invoke(this.value);}}
        public void SetValueWithoutNotify(float value) =>
            Widget.Value=Math.Clamp(wholeNumbers?MathF.Round(value):value,minValue,Math.Max(minValue,maxValue));
    }
    [DisallowMultipleComponent]
    public class Toggle : Selectable
    {
        public class ToggleEvent : UnityEvent<bool>;
        ToggleEvent? changed;
        public ToggleEvent onValueChanged {get=>changed??=new(){ Persistent=Widget.Calls };set=>changed=value;}
        public bool isOn {get=>Widget.Checked;set {if(value==isOn)return;Widget.Checked=value;onValueChanged.Invoke(value);}}
        public void SetIsOnWithoutNotify(bool value)=>Widget.Checked=value;
    }
    [DisallowMultipleComponent]
    public class InputField : Selectable
    {
        internal string[] Held = [];
        public class OnChangeEvent : UnityEvent<string>;
        public class SubmitEvent : UnityEvent<string>;
        OnChangeEvent? changed;
        SubmitEvent? end;
        public OnChangeEvent onValueChanged {get=>changed??=new(){Persistent=Widget.Calls};set=>changed=value;}
        public SubmitEvent onEndEdit {get=>end??=new(){Persistent=Widget.EndEdit};set=>end=value;}
        public bool readOnly {get=>Widget.ReadOnly;set=>Widget.ReadOnly=value;}
        public int characterLimit {get=>Widget.CharacterLimit;set=>Widget.CharacterLimit=Math.Max(value,0);}
        public string text {get=>Hud.Text;set {string before=text;SetTextWithoutNotify(value);if(before!=text)onValueChanged.Invoke(text);}}
        public void SetTextWithoutNotify(string value)
        {
            value??="";
            Hud.Text=characterLimit>0 && value.Length>characterLimit?value[..characterLimit]:value;
        }
    }
}
