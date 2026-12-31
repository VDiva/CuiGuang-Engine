using System.Numerics;
using System.Text.Json.Serialization;
using U = UnityEngine;

namespace CuiGuang.Core;

public enum UiKind { Button, Image, RawImage, Slider, Toggle, InputField }
public enum UiControllerKind { GraphicRaycaster, EventSystem, StandaloneInputModule, HorizontalLayoutGroup, VerticalLayoutGroup, GridLayoutGroup, CanvasGroup }
public sealed record UiCall(string Target, string Method, int Mode, string Argument);

public sealed record UiWidget
{
    public UiKind Kind { get; init; }
    public bool RaycastTarget { get; set; } = true;
    public bool PreserveAspect { get; set; }
    public float Fill { get; set; } = 1;
    public byte[]? Picture { get; set; }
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
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public UiWidget? Widget { get; set; }
    public override Component Clone()
    {
        var copy = (HudComponent)base.Clone();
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
    public UiControllerKind Kind { get; set; }
    public string? FirstSelected { get; set; }
    public bool Navigation { get; set; } = true;
    public bool IgnoreReversedGraphics { get; set; } = true;
    public int DragThreshold { get; set; } = 10;
    public float RepeatDelay { get; set; } = .5f;
    public float ActionsPerSecond { get; set; } = 10;
    public Vector2 Spacing { get; set; }
    public Vector2 CellSize { get; set; } = new(100,100);
    public Vector4 Padding { get; set; }
    public int Columns { get; set; }
    public bool ChildForceExpandWidth { get; set; } = true;
    public bool ChildForceExpandHeight { get; set; } = true;
    public bool BlocksRaycasts { get; set; } = true;
    public bool Interactable { get; set; } = true;
    public float Alpha { get; set; } = 1;
    public override void Update(GameObject owner,float dt)
    {
        if(Kind is not (UiControllerKind.HorizontalLayoutGroup or UiControllerKind.VerticalLayoutGroup or UiControllerKind.GridLayoutGroup)
            || PlaySession.Current is not {} game || owner.Get<RectTransformComponent>() is not {} rect)return;
        Vector2 viewport=new(800,600);
        for(GameObject? p=owner;p!=null;p=p.Parent)
            if(p.Get<CanvasComponent>() is {Viewport.X:>0} canvas) viewport=canvas.Viewport;
        if(!UiLayout.TryResolve(owner,viewport.X,viewport.Y,out var box) || !box.Visible)return;
        float w=box.Width/box.Scale-Padding.X-Padding.Y,h=box.Height/box.Scale-Padding.Z-Padding.W;
        int count=0;
        foreach(var child in game.Scene.Objects)
            if(child.Parent==owner && child.Enabled && child.Get<RectTransformComponent>()!=null)count++;
        if(count==0)return;
        bool grid=Kind==UiControllerKind.GridLayoutGroup,horizontal=Kind==UiControllerKind.HorizontalLayoutGroup;
        int cols=Columns>0?Columns:Math.Max(1,(int)((w+Spacing.X)/Math.Max(1,CellSize.X+Spacing.X)));
        Vector2 origin=new(Padding.X,Padding.Z);
        int i=0;
        foreach(var child in game.Scene.Objects)
        {
            if(child.Parent!=owner || !child.Enabled || child.Get<RectTransformComponent>() is not {} r)continue;
            if(grid)
            {
                r.SizeDelta=CellSize;
                origin=new(Padding.X+i%cols*(CellSize.X+Spacing.X),Padding.Z+i/cols*(CellSize.Y+Spacing.Y));
            }
            else
            {
                float width=ChildForceExpandWidth?(horizontal?(w-Spacing.X*(count-1))/count:w):r.SizeDelta.X;
                float height=ChildForceExpandHeight?(horizontal?h:(h-Spacing.Y*(count-1))/count):r.SizeDelta.Y;
                r.SizeDelta=new(Math.Max(0,width),Math.Max(0,height));
            }
            r.AnchorMin=r.AnchorMax=new(0,1);
            r.AnchoredPosition=new(origin.X+r.SizeDelta.X*r.Pivot.X,-origin.Y-r.SizeDelta.Y*(1-r.Pivot.Y));
            if(horizontal)origin.X+=r.SizeDelta.X+Spacing.X;
            else origin.Y+=r.SizeDelta.Y+Spacing.Y;
            i++;
        }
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
    public static string FullName(string type) => (type switch {
        "CanvasGroup"=>"UnityEngine.", "StandaloneInputModule" or "EventSystem"=>"UnityEngine.EventSystems.", _=>"UnityEngine.UI." }) + type;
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
