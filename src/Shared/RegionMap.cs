using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using CuiGuang.Runtime;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

// Only draws occupied cells, including for sparse maps with enormous extents.
internal sealed class RegionMap : FrameworkElement
{
    readonly Cell[] cells;
    public new HashSet<Cell> Loaded { get; }=[];
    public HashSet<Cell> Pins { get; }=[];
    public HashSet<Cell> Selection { get; }=[];
    public Action? Changed {get;set;}
    public Action? SelectionChanged {get;set;}
    Point? first;
    Point current;
    double step, left, top;
    public RegionMap(IEnumerable<Cell> occupied)
    {
        cells=occupied.Distinct().ToArray();
        MinHeight=100;
        ClipToBounds=true;
        Cursor=Cursors.Cross;
        MouseLeftButtonDown+=(_,e)=>{ first=current=e.GetPosition(this); CaptureMouse(); InvalidateVisual(); };
        MouseMove+=(_,e)=>{
            current=e.GetPosition(this);
            if(first!=null) InvalidateVisual();
            else if(step>0) ToolTip=$"X {Math.Floor((current.X-left)/step)}    Z {Math.Floor((current.Y-top)/step)}";
        };
        MouseLeftButtonUp+=(_,e)=>{
            if(first is not {} start) return;
            first=null;
            ReleaseMouseCapture();
            var rect=new Rect(start,e.GetPosition(this));
            bool toggle=Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
            if(!toggle) Selection.Clear();
            foreach(var cell in cells)
                if(Rectangle(cell).IntersectsWith(rect) && !Selection.Add(cell) && toggle) Selection.Remove(cell);
            SelectionChanged?.Invoke();
            InvalidateVisual();
        };
        LostMouseCapture+=(_,_)=>{first=null; InvalidateVisual();};
    }
    public void Set(IEnumerable<Cell> cells)
    {
        Loaded.Clear(); Loaded.UnionWith(cells); Loaded.UnionWith(Pins); InvalidateVisual();
    }
    public void Action(string command)
    {
        switch(command)
        {
            case "all": Loaded.UnionWith(cells); break;
            case "only": Loaded.Clear(); Loaded.UnionWith(Selection); break;
            case "load": Loaded.UnionWith(Selection); break;
            case "unload": Loaded.ExceptWith(Selection); break;
            case "pin": Pins.UnionWith(Selection); break;
            case "unpin": Pins.ExceptWith(Selection); break;
        }
        Loaded.UnionWith(Pins);
        InvalidateVisual();
        Changed?.Invoke();
    }
    Rect Rectangle(Cell c)=>new(left+c.X*step,top+c.Z*step,step,step);
    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(B("#15171B"),null,new Rect(RenderSize));
        if(cells.Length==0) return;
        double x=cells.Min(c=>c.X), z=cells.Min(c=>c.Z);
        double w=cells.Max(c=>c.X)-x+1, h=cells.Max(c=>c.Z)-z+1;
        step=Math.Max(.00000001,Math.Min((ActualWidth-16)/w,(ActualHeight-16)/h));
        left=(ActualWidth-w*step)*.5-x*step;
        top=(ActualHeight-h*step)*.5-z*step;
        var line=new Pen(B("#17191C"),1);
        var selected=new Pen(B("#FFC564"),2);
        var live=B("#275580"); var pin=B("#187E68");var off=B("#333840");
        foreach(var cell in cells)
        {
            var r=Rectangle(cell);
            dc.DrawRectangle(Pins.Contains(cell)?pin:Loaded.Contains(cell)?live:off,line,r);
            if(step>72)
            {
                var txt=new FormattedText($"{cell.X} , {cell.Z}", System.Globalization.CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,new Typeface("Segoe UI"),12,B("#D7E2F0"),VisualTreeHelper.GetDpi(this).PixelsPerDip);
                dc.DrawText(txt,new Point(r.Left+8,r.Top+8));
            }
        }
        foreach(var c in Selection)dc.DrawRectangle(null,selected,Rectangle(c));
        if(first is {} a)dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(55,55,155,255)),selected,new Rect(a,current));
    }
}
