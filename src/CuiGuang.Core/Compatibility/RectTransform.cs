using C = CuiGuang.Core;
using Vec = System.Numerics.Vector2;

namespace UnityEngine;

public enum RenderMode { ScreenSpaceOverlay, ScreenSpaceCamera, WorldSpace }

public struct Rect(float x, float y, float width, float height)
{
    public float x=x, y=y, width=width, height=height;
    public readonly float xMin => x;
    public readonly float yMin => y;
    public readonly float xMax => x+width;
    public readonly float yMax => y+height;
    public readonly Vector2 min => new(xMin,yMin);
    public readonly Vector2 max => new(xMax,yMax);
    public readonly Vector2 center => new(x+width*.5f,y+height*.5f);
    public readonly Vector2 size => new(width,height);
    public readonly bool Contains(Vector2 point) =>
        point.x>=xMin && point.x<xMax && point.y>=yMin && point.y<yMax;
}

[RequireComponent(typeof(RectTransform)), DisallowMultipleComponent]
public sealed class Canvas : Behaviour
{
    C.CanvasComponent Data => (C.CanvasComponent)Backing!;
    public RenderMode renderMode { get => Data.RenderMode; set => Data.RenderMode=value; }
    public float planeDistance { get => Data.PlaneDistance; set => Data.PlaneDistance=value; }
    public bool pixelPerfect { get => Data.PixelPerfect; set => Data.PixelPerfect=value; }
    public int targetDisplay { get => Data.TargetDisplay; set => Data.TargetDisplay=value; }
    public int sortingLayerID { get => Data.SortingLayerId; set => Data.SortingLayerId=value; }
    public int sortingOrder { get => Data.SortingOrder; set => Data.SortingOrder=value; }
    public bool overrideSorting { get => Data.OverrideSorting; set => Data.OverrideSorting=value; }
    public float referencePixelsPerUnit { get => Data.ReferencePixelsPerUnit; set => Data.ReferencePixelsPerUnit=value; }
    public Canvas rootCanvas => transform.parent?.GetComponentInParent<Canvas>(true)?.rootCanvas ?? this;
    public bool isRootCanvas => rootCanvas==this;
    public float scaleFactor
    {
        get => Data.Viewport == default ? Data.ScaleFactor : C.UiLayout.CanvasScale(Data,Data.Viewport.X,Data.Viewport.Y);
        set => Data.ScaleFactor=Math.Max(.01f,value);
    }
    public Camera? worldCamera
    {
        get => Data.CameraId is { } id && GameObject.Current.Scene.Objects.FirstOrDefault(o => o.ScriptId == id) is {} cam
            ? GameObject.Wrap(cam).GetComponent<Camera>() : null;
        set => Data.CameraId = value == null ? null : C.ScriptLibrary.Reference(value.gameObject.Raw)[3..];
    }
}

[DisallowMultipleComponent]
public sealed class RectTransform : Transform
{
    public enum Axis { Horizontal, Vertical }
    public enum Edge { Left, Right, Top, Bottom }
    C.RectTransformComponent Data => (C.RectTransformComponent)Backing!;
    public Vector2 anchorMin { get => Data.AnchorMin; set => Data.AnchorMin=value; }
    public Vector2 anchorMax { get => Data.AnchorMax; set => Data.AnchorMax=value; }
    public Vector2 pivot { get => Data.Pivot; set => Data.Pivot=value; }
    public Vector2 sizeDelta { get => Data.SizeDelta; set => Data.SizeDelta=value; }
    public Vector2 anchoredPosition { get => Data.AnchoredPosition; set => Data.AnchoredPosition=value; }
    public Vector3 anchoredPosition3D
    {
        get => new(anchoredPosition.x,anchoredPosition.y,base.localPosition.z);
        set { anchoredPosition=value; var p=base.localPosition; p.z=value.z; base.localPosition=p; }
    }
    Vec ParentSize => parent is RectTransform pose ? (Vec)pose.rect.size : default;
    Vec AnchorOffset => parent is RectTransform pose
        ? ParentSize * (Data.AnchorMin + Data.Pivot * (Data.AnchorMax - Data.AnchorMin) - (Vec)pose.pivot)
        : default;
    public override Vector3 localPosition
    {
        get { var xy = AnchorOffset + Data.AnchoredPosition; return new(xy.X,xy.Y,base.localPosition.z); }
        set { Data.AnchoredPosition = new Vec(value.x,value.y) - AnchorOffset; base.localPosition=value; }
    }
    public Rect rect
    {
        get
        {
            Vec size = ParentSize * (Data.AnchorMax - Data.AnchorMin) + Data.SizeDelta;
            if (parent is not RectTransform && gameObject.Raw.Get<C.CanvasComponent>() is { } canvas)
            {
                var viewport = canvas.Viewport == default ? canvas.ReferenceResolution : canvas.Viewport;
                size = viewport / C.UiLayout.CanvasScale(canvas,viewport.X,viewport.Y);
            }
            return new(-size.X * pivot.x,-size.Y * pivot.y,size.X,size.Y);
        }
    }
    public Vector2 offsetMin
    {
        get => Data.AnchoredPosition - Data.SizeDelta * Data.Pivot;
        set
        {
            Vec delta = value - offsetMin;
            Data.SizeDelta -= delta;
            Data.AnchoredPosition += delta * (Vec.One - Data.Pivot);
        }
    }
    public Vector2 offsetMax
    {
        get => Data.AnchoredPosition + Data.SizeDelta * (Vec.One - Data.Pivot);
        set
        {
            Vec delta = value - offsetMax;
            Data.SizeDelta += delta;
            Data.AnchoredPosition += delta * Data.Pivot;
        }
    }
    public void SetSizeWithCurrentAnchors(Axis axis,float size)
    {
        int i=(int)axis;
        var delta=Data.SizeDelta;
        delta[i]=size - ParentSize[i]*(Data.AnchorMax[i]-Data.AnchorMin[i]);
        Data.SizeDelta=delta;
    }
    public void SetInsetAndSizeFromParentEdge(Edge edge,float inset,float size)
    {
        int i=edge is Edge.Left or Edge.Right ? 0 : 1;
        bool end=edge is Edge.Right or Edge.Top;
        Vec lo=Data.AnchorMin, hi=Data.AnchorMax, delta=Data.SizeDelta, pos=Data.AnchoredPosition;
        lo[i]=hi[i]=end?1:0;
        delta[i]=size;
        pos[i]=end ? -inset-size*(1-Data.Pivot[i]) : inset+size*Data.Pivot[i];
        Data.AnchorMin=lo; Data.AnchorMax=hi; Data.SizeDelta=delta; Data.AnchoredPosition=pos;
    }
    public void GetLocalCorners(Vector3[] fourCornersArray)
    {
        if (fourCornersArray.Length < 4) throw new ArgumentException("需要四个顶点。");
        var r=rect;
        fourCornersArray[0]=new(r.xMin,r.yMin);
        fourCornersArray[1]=new(r.xMin,r.yMax);
        fourCornersArray[2]=new(r.xMax,r.yMax);
        fourCornersArray[3]=new(r.xMax,r.yMin);
    }
    public void GetWorldCorners(Vector3[] fourCornersArray)
    {
        GetLocalCorners(fourCornersArray);
        for (Transform? current=this; current!=null; current=current.parent)
        {
            if (current is RectTransform root && root.GetComponent<Canvas>() is { isRootCanvas:true } canvas &&
                canvas.renderMode != RenderMode.WorldSpace)
            {
                var bounds = root.rect;
                for (int i=0;i<4;i++)
                    fourCornersArray[i]=(fourCornersArray[i]-new Vector3(bounds.x,bounds.y))*canvas.scaleFactor;
                return;
            }
            Vector3 scale=current.localScale, position=current.localPosition;
            var rotation=current.localRotation;
            for (int i=0;i<4;i++)
                fourCornersArray[i]=rotation*Vector3.Scale(fourCornersArray[i],scale)+position;
        }
    }
}
