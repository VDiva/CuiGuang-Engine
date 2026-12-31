using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace CuiGuang.PlayKit;

sealed class Atlas : FrameworkElement
{
    public Expedition? Run;
    public bool Full,Contrast;
    double zoom=1,cell;
    Vector shift;
    Point origin,down,last;
    public Atlas()
    {
        ClipToBounds=true;
        MouseWheel+=(_,e)=>
        {
            if(!Full)return;
            zoom=Math.Clamp(zoom*Math.Pow(1.15,e.Delta/120d),.72,3.8);
            InvalidateVisual();
        };
        MouseLeftButtonDown+=(_,e)=>{down=last=e.GetPosition(this);CaptureMouse();};
        MouseMove+=(_,e)=>
        {
            if(!IsMouseCaptured)return;
            var p=e.GetPosition(this);
            shift+=p-last;last=p;
            shift=new(Math.Clamp(shift.X,-ActualWidth*zoom*.45,ActualWidth*zoom*.45),Math.Clamp(shift.Y,-ActualHeight*zoom*.45,ActualHeight*zoom*.45));
            InvalidateVisual();
        };
        MouseLeftButtonUp+=(_,e)=>
        {
            ReleaseMouseCapture();
            var p=e.GetPosition(this);if((p-down).Length>5)return;
            if(e.ClickCount==2){shift=default;zoom=1;InvalidateVisual();return;}
            if(Hit(p) is not int n || Run==null)return;
            if(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)&&Run.Beacons.Contains(n)) Run.Teleport(n);
            else
            {
                Run.Destination=Run.Destination==n?null:n;
                Run.ShowRoute=true;
            }
            InvalidateVisual();
        };
        MouseRightButtonDown+=(_,e)=>
        {
            if(Hit(e.GetPosition(this)) is {} n && Run!=null && !Run.Pins.Remove(n))Run.Pins.Add(n,"旗");
            InvalidateVisual();
        };
    }
    int? Hit(Point p)
    {
        if(cell<=0 || Run?.Map is not {} map)return null;
        int x=(int)Math.Floor((p.X-origin.X)/cell+.5),y=(int)Math.Floor((p.Y-origin.Y)/cell+.5);
        return x>=0 && y>=0 && x<map.Width && y<map.Height?y*map.Width+x:null;
    }
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var game=Run;
        if(game?.Map is not {} plan|| ActualWidth<2||ActualHeight<2)return;
        var board=new Rect(0,0,ActualWidth,ActualHeight);
        dc.DrawRoundedRectangle(Ui.Ink(Full?"#F40A1420":"#DE0A1420"),new Pen(Ui.Ink("#40606A"),1),board,12,12);
        var mint=Ui.Ink(Contrast?"#66C7FF":"#56E5CA");var amber=Ui.Ink("#FFCA6B");
        var red=Ui.Ink(Contrast?"#FF91DB":"#FF836E");
        var path=game.Route();
        double margin=Full?64:13;
        cell=Math.Max(.1,Math.Min((ActualWidth-2*margin)/plan.Width,(ActualHeight-2*margin)/plan.Height)*(Full?zoom:1));
        origin=new Point((ActualWidth-cell*(plan.Width-1))/2,(ActualHeight-cell*(plan.Height-1))/2)+(Full?shift:default);
        Point At(int i)=>origin+new Vector(i%plan.Width*cell,i/plan.Width*cell);
        void Label(string text,Point p,Brush ink,double size)
        {
            var ft=new FormattedText(text,CultureInfo.CurrentCulture,FlowDirection.LeftToRight,new Typeface("Microsoft YaHei UI"),size,ink,VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(ft,p-new Vector(ft.Width/2,ft.Height/2));
        }
        dc.PushClip(new RectangleGeometry(new Rect(0,Full?48:0,ActualWidth,Math.Max(0,ActualHeight-(Full?96:0)))));
        foreach(var link in plan.Paths)
        {
            if(!game.Seen.Contains(link.A)&&!game.Seen.Contains(link.B)) continue;
            var locked=!game.Open&&plan.Gate==link;
            dc.DrawLine(new Pen(locked?amber:Ui.Ink("#3C5C70"),cell*.28),At(link.A),At(link.B));
        }
        for(int i=0;i<plan.Count;i++)
        {
            var p=At(i);
            var fill=game.Seen.Contains(i)?Ui.Ink("#325267"):Ui.Ink("#192C3B");
            double r=cell*.39;
            dc.DrawRoundedRectangle(fill,game.Destination==i?new Pen(amber,2):null,new Rect(p.X-r,p.Y-r,2*r,2*r),r*.24,r*.24);
        }
        if(game.ShowRoute)
        {
            var pen=new Pen(mint,Math.Max(2,cell*.063)){DashStyle=DashStyles.Dot,DashCap=PenLineCap.Round};
            for(int i=1;i<path.Length;i++)dc.DrawLine(pen,At(path[i-1]),At(path[i]));
        }
        void Mark(int n,string title,Brush brush)
        {
            if(Full && cell>28) Label(title,At(n),brush,Math.Clamp(cell*.24,10,18));
            else dc.DrawEllipse(brush,null,At(n),cell*.16,cell*.16);
        }
        if(!game.Open)Mark(plan.Key,"星钥",amber);
        Mark(plan.End,game.BossHealth>0?"守卫":"出口",game.BossHealth>0?red:Brushes.Plum);
        foreach(int n in game.Beacons)Mark(n,n==0?"入口":"营地",mint);
        if(game.Seen.Contains(plan.Trap))Mark(plan.Trap,"陷阱",red);
        if(game.Seen.Contains(plan.Chest) && game.Find("宝箱").Enabled)Mark(plan.Chest,"宝箱",amber);
        var guard=game.Find("巡守");int at=plan.Locate(guard.WorldPosition);
        if(guard.Enabled&&game.Seen.Contains(at))Mark(at,"敌",red);
        if(Full&&game.Game.Find("引路萤") is {Enabled:true} guide)
        {
            var delta=guide.WorldPosition-plan.At(0);
            Label("✦",origin+new Vector(delta.X,delta.Z)*(cell/Labyrinth.Span),mint,16);
        }
        foreach(var ally in game.Game.Scene.Objects.Where(o=>o.Enabled && o.Name.StartsWith("队友/",StringComparison.Ordinal)))
            Mark(plan.Locate(ally.WorldPosition),"友",Brushes.DeepSkyBlue);
        foreach(int n in game.Pins.Keys)Label("⚑",At(n)+new Vector(cell*.25,-cell*.25),amber,Full?18:10);
        var pos=game.Hero!.WorldPosition;var start=plan.At(0);
        var hero=origin+new Vector(pos.X-start.X,pos.Z-start.Z)*(cell/Labyrinth.Span);
        double radius=Math.Clamp(cell*.16,3,9);
        dc.DrawEllipse(mint,new Pen(Brushes.White,1.75),hero,radius,radius);
        dc.Pop();
        if(!Full)return;
        string route=!game.ShowRoute?"路线隐藏":path.Length==0?"道路封锁":$"途经 {path.Length} 个房间";
        Label($"{game.Chapter.Name}   ·   探索 {game.Seen.Count*100/plan.Count}%   ·   {route}",new(ActualWidth/2,24),mint,16);
        Label("左键导航    右键插旗    Shift + 单击传送点    滚轮缩放    拖动平移    双击复位",new(ActualWidth/2,ActualHeight-24),Brushes.White,13);
    }
}
