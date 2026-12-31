using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using U=UnityEngine;
using UI=UnityEngine.UI;
using ES=UnityEngine.EventSystems;
namespace CuiGuang.Core;

public static partial class UiInput
{
    // The native viewport supplies game keys. The WPF player routes text (including IME)
    // through its TextBox and never enters this path.
    static readonly ConditionalWeakTable<PlaySession,UI.InputField> editing=new();
    public static void EditFocused(PlaySession session)
    {
        if(!editing.TryGetValue(session,out var field))return;
        if(!field.isActiveAndEnabled || !field.IsInteractable() || field.readOnly || !session.Scene.Objects.Contains(field.gameObject.Raw))
        {editing.Remove(session);return;}
        if(Input.GetKeyDown("Return") || Input.GetKeyDown("Enter") || Input.GetKeyDown("Tab"))
        {
            editing.Remove(session);
            field.onEndEdit.Invoke(field.text);
            if(Input.GetKeyDown("Tab"))return;
        }
        else if(Input.anyKey)
        {
            string text=field.text;
            if(Input.GetKeyDown("Back") && !field.Held.Contains("Back") && text.Length>0)
                text=text[..(text.Length>1 && char.IsSurrogatePair(text,text.Length-2)?^2:^1)];
            bool shift=Input.GetKey("LeftShift")||Input.GetKey("RightShift");
            var pressed=Input.PressedKeys();
            foreach(var key in pressed)
            {
                if(!Input.GetKeyDown(key)||field.Held.Contains(key))continue;
                if(key.Length==1 && char.IsAsciiLetter(key[0]))text+=shift?char.ToUpperInvariant(key[0]):char.ToLowerInvariant(key[0]);
                else if(key.Length==2 && key[0]=='D' && char.IsAsciiDigit(key[1]))text+=key[1];
                else if(key=="Space")text+=" ";
            }
            field.Held=pressed;
            field.text=text;
        }
        else field.Held=[];
        Input.Sample([],Input.MousePosition,[]);
    }
    internal static U.Component? View(UiKind kind) => kind switch {
        UiKind.Button=>new UI.Button(), UiKind.Toggle=>new UI.Toggle(), UiKind.Slider=>new UI.Slider(),
        UiKind.Image=>new UI.Image(), UiKind.RawImage=>new UI.RawImage(), UiKind.InputField=>new UI.InputField(), _=>null };
    internal static U.Component? View(UiControllerKind kind) => kind switch {
        UiControllerKind.GraphicRaycaster=>new UI.GraphicRaycaster(), UiControllerKind.EventSystem=>new ES.EventSystem(),
        UiControllerKind.StandaloneInputModule=>new ES.StandaloneInputModule(), UiControllerKind.CanvasGroup=>new U.CanvasGroup(),
        UiControllerKind.HorizontalLayoutGroup=>new UI.HorizontalLayoutGroup(),UiControllerKind.VerticalLayoutGroup=>new UI.VerticalLayoutGroup(),
        UiControllerKind.GridLayoutGroup=>new UI.GridLayoutGroup(),_=>null };
    internal static U.Object? Resolve(string reference)
    {
        if(reference.Length<4 || PlaySession.Current is not {} game) return null;
        string id=reference[3..];
        foreach(var owner in game.Scene.Objects)
        {
            if(reference.StartsWith("@c:"))
            {
                foreach(var c in owner.Components)
                    if(c.ScriptId==id) return c is ScriptComponent script?game.Scripts.Lookup(script):U.GameObject.Wrap(owner).View(c);
            }
            else if(owner.ScriptId==id) return reference.StartsWith("@t:")?U.GameObject.Wrap(owner).transform:U.GameObject.Wrap(owner);
        }
        return null;
    }
    [ThreadStatic] static int depth;
    internal static void Fire(UiCall[] calls,object? input)
    {
        if(calls.Length==0 || depth>=32)return;
        depth++;
        try
        {
            foreach(var call in calls)
            {
                if(Resolve(call.Target) is not {} target)continue;
                try
                {
                    object? arg=call.Mode switch {
                        0=>input, 2=>Resolve(call.Argument), 3=>int.Parse(call.Argument,CultureInfo.InvariantCulture),
                        4=>float.Parse(call.Argument,CultureInfo.InvariantCulture),5=>call.Argument,6=>call.Argument is "true" or "1",_=>null };
                    foreach(var m in target.GetType().GetMethods(BindingFlags.Instance|BindingFlags.Public))
                    {
                        if(m.Name!=call.Method || m.ReturnType!=typeof(void) || m.ContainsGenericParameters)continue;
                        var ps=m.GetParameters();
                        if(arg==null && call.Mode!=2 && ps.Length==0) m.Invoke(target,null);
                        else if(ps.Length==1 && (arg!=null ? ps[0].ParameterType.IsInstanceOfType(arg) :
                            call.Mode==2 && typeof(U.Object).IsAssignableFrom(ps[0].ParameterType))) m.Invoke(target,[arg]);
                        else continue;
                        break;
                    }
                }
                catch(Exception ex){ Debug.Log($"{call.Method} · {ex.GetBaseException().Message}"); }
            }
        }
        finally {depth--;}
    }
    internal static ES.EventSystem? Current()
    {
        if(PlaySession.Current is {} game)
            foreach(var owner in game.Scene.Objects)
                foreach(var c in owner.Components)
                    if(c is UiControllerComponent {Enabled:true,Kind:UiControllerKind.EventSystem} && owner.ActiveInHierarchy)
                        return U.GameObject.Wrap(owner).View(c) as ES.EventSystem;
        return null;
    }
    public static bool Allows(GameObject owner,bool pointer=true)
    {
        for(GameObject? p=owner;p!=null;p=p.Parent)
            foreach(var c in p.Components)
                if(c is UiControllerComponent ctrl && ((ctrl.Kind==UiControllerKind.CanvasGroup && ctrl.Enabled &&
                    (!ctrl.Interactable || pointer && !ctrl.BlocksRaycasts)) ||
                    pointer && ctrl.Kind==UiControllerKind.GraphicRaycaster && !ctrl.Enabled)) return false;
        return true;
    }
    public static bool Clickable(HudComponent spec) => spec.Kind==HudKind.Button ||
        spec.Widget?.Kind is UiKind.Toggle or UiKind.Slider or UiKind.InputField;
    public static bool Activate(PlaySession game,GameObject owner,HudComponent spec,float x=.5f,float y=.5f)
    {
        if(!Clickable(spec)||!owner.ActiveInHierarchy||!spec.Enabled||!spec.Interactable||!Allows(owner)||!owner.Components.Contains(spec)
            || !game.Scene.Objects.Contains(owner) || spec.OnlyOnWin && !game.Won) return false;
        var obj=U.GameObject.Wrap(owner);
        if(editing.TryGetValue(game,out var last) && last.Backing!=spec)
        {
            editing.Remove(game);
            if(last.isActiveAndEnabled) last.onEndEdit.Invoke(last.text);
        }
        Current()?.SetSelectedGameObject(obj);
        switch(obj.View(spec))
        {
            case UI.Button: return game.ClickHud(owner,spec);
            case UI.Toggle t: t.isOn=!t.isOn; return true;
            case UI.Slider s: s.normalizedValue=spec.Widget!.Direction switch {1=>1-x,2=>1-y,3=>y,_=>x};return true;
            case UI.InputField field:
                if(!field.readOnly){field.Held=[];editing.AddOrUpdate(game,field);}
                return true;
            default:return false;
        }
    }
    static partial void Navigate(PlaySession session)
    {
        bool tab=Input.GetKeyDown("Tab"), submit=U.Input.GetButtonDown("Submit")||Input.GetKeyDown("Enter");
        int axis=Input.GetKeyDown("Left")||Input.GetKeyDown("Up")||Input.GetKeyDown("PadLeft")||Input.GetKeyDown("PadUp")?-1:
            Input.GetKeyDown("Right")||Input.GetKeyDown("Down")||Input.GetKeyDown("PadRight")||Input.GetKeyDown("PadDown")?1:0;
        if(!tab&&!submit&&axis==0 || Current() is not {sendNavigationEvents:true} system)return;
        var module=system.GetComponent<ES.StandaloneInputModule>();
        if(module==null || !module.enabled)return;
        var selected=system.currentSelectedGameObject ?? system.firstSelectedGameObject;
        var list=session.Scene.Objects.Where(o=>o.ActiveInHierarchy && Allows(o,false) &&
            o.Components.Any(c=>c is HudComponent {Enabled:true,Interactable:true} h && Clickable(h))).ToList();
        if(list.Count==0)return;
        int i=list.IndexOf(selected?.Raw!);
        if(i>=0 && axis!=0 && selected!.GetComponent<UI.Slider>() is {} slider)
        {
            slider.value+=axis*(slider.wholeNumbers?1:(slider.maxValue-slider.minValue)/10);return;
        }
        if(i<0)i=0;else if(tab||axis!=0)i=(i+(axis<0?-1:1)+list.Count)%list.Count;
        var item=list[i];
        system.SetSelectedGameObject(U.GameObject.Wrap(item));
        if(submit)Activate(session,item,item.Components.OfType<HudComponent>().First(Clickable));
    }
}
