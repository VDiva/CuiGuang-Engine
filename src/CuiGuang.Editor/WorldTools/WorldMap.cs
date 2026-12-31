using System.Numerics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

/// <summary>Orthographic plan. Cache the relief image between pointer moves.</summary>
sealed class WorldMap : FrameworkElement
{
    public const int Size = 576;
    const int N = WorldPlan.N;
    const double Unit = Size/(WorldPlan.Half*2);
    public WorldPlan Plan { get; set; }
    public List<Vector2> Draft { get; } = [];
    public Vector2? CursorAt { get; set; }
    public float BrushRadius { get; set; }
    public WorldBlock? Ghost { get; set; }
    public LineKind Tool { get; set; }
    public float LineWidth { get; set; }
    public float RiverSpeed { get; set; } = 3;
    public bool GridLines { get; set; } = true;
    readonly WriteableBitmap relief = new(N,N,96,96,PixelFormats.Bgra32,null);
    readonly byte[] pixels = new byte[N*N*4];

    public static Vector2 ToLocal(Point p) => Vector2.Clamp(
        new Vector2((float)(p.X/Unit),(float)(p.Y/Unit))-new Vector2(WorldPlan.Half),
        new(-WorldPlan.Half),new(WorldPlan.Half));
    static Point Screen(Vector2 p) => new((p.X+WorldPlan.Half)*Unit,(p.Y+WorldPlan.Half)*Unit);

    public WorldMap(WorldPlan plan)
    {
        Plan=plan; Width=Height=Size; ClipToBounds=true;
        Cursor = System.Windows.Input.Cursors.Cross;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.Linear);
        RefreshHeight();
    }
    public void RefreshHeight()
    {
        var sun=Vector3.Normalize(new Vector3(-.52f,.81f,-.37f));
        for(int z=0;z<N;z++) for(int x=0;x<N;x++)
        {
            int i=z*N+x;
            var c=Plan.Color(i);
            float h=Plan.Heights[i];
            float shade=.32f+.75f*Vector3.Dot(Plan.Normal(x,z),sun);
            if(x>0 && z>0 && (Math.Floor(h)!=Math.Floor(Plan.Heights[i-1]) ||
                Math.Floor(h)!=Math.Floor(Plan.Heights[i-N]))) shade*=.78f;
            shade=Math.Clamp(shade,.28f,1.1f);
            if(h<0) c=Vector4.Lerp(c,new(.2f,.41f,.48f,1),Math.Min(-h*.35f,.85f));
            for(int j=0;j<3;j++) pixels[4*i+j]=(byte)Math.Clamp(c[2-j]*shade*255,0,255);
            pixels[4*i+3]=255;
        }
        relief.WritePixels(new Int32Rect(0,0,N,N),pixels,N*4,0);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double bleed=Unit*WorldPlan.Step*.5;
        dc.DrawImage(relief,new Rect(-bleed,-bleed,Size+2*bleed,Size+2*bleed));
        if(GridLines)
        {
            var grid=new Pen(B("#29FFFFFF"),1);
            var axis=new Pen(B("#7EFFFFFF"),1);
            for(int i=1;i<12;i++)
            {
                double t=i*Size/12d+.5;
                dc.DrawLine(i==6?axis:grid,new(t,0),new(t,Size));
                dc.DrawLine(i==6?axis:grid,new(0,t),new(Size,t));
            }
        }
        foreach(var l in Plan.Lines) Trace(dc,l,false);
        var shadow=B("#660F2927"); var pine=B("#1D503F"); var needles=B("#3E8A61"); var grass=B("#C5D691");
        foreach(var p in Plan.Plants)
        {
            var center=Screen(p.At);
            if(p.Kind==Foliage.Grass) dc.DrawEllipse(grass,null,center,1.3*p.Scale,1.3*p.Scale);
            else
            {
                double r=7.2*p.Scale;
                dc.DrawEllipse(shadow,null,new(center.X+r*.35,center.Y+r*.48),r,r);
                dc.DrawEllipse(pine,null,center,r,r);
                dc.DrawEllipse(needles,null,new(center.X-r*.18,center.Y-r*.25),r*.64,r*.64);
            }
        }
        foreach(var b in Plan.Blocks) Block(dc,b,false);
        if (Ghost!=null) Block(dc,Ghost,true);
        if (Draft.Count>0)
        {
            var nodes = CursorAt is { } q ? Draft.Append(q).ToArray() : Draft.ToArray();
            Trace(dc,new(Tool,nodes,LineWidth,RiverSpeed),true);
            foreach(var p in Draft) dc.DrawEllipse(B(Accent),new Pen(B(Dark),1.5),Screen(p),5,5);
        }
        if(CursorAt is { } pos && BrushRadius>0)
        {
            var center=Screen(pos);
            double r=BrushRadius*Unit;
            dc.DrawEllipse(B("#24FFF2C9"),new Pen(B("#B2151919"),3),center,r,r);
            dc.DrawEllipse(null,new Pen(B("#FFF3CB"),1.5),center,r,r);
            dc.DrawEllipse(B("#FFF3CB"),null,center,2,2);
        }
    }

    static void Block(DrawingContext dc,WorldBlock b,bool ghost)
    {
        var c=Screen(b.At);
        dc.PushTransform(new RotateTransform(-b.Yaw,c.X,c.Y));
        var w=b.Size.X*Unit; var h=b.Size.Z*Unit;
        var rect = new Rect(c.X-w/2,c.Y-h/2,w,h);
        var outline=new Pen(B(ghost?Accent:"#483D34"),1.6);
        dc.DrawRectangle(B(ghost?"#86FFDCB7":b.Kind==BlockKind.Cabin?"#CA8960":"#D4D6D3"),outline,rect);
        if(b.Kind==BlockKind.Stairs)
        {
            for(int i=1;i<b.Steps;i++) dc.DrawLine(outline,new(rect.Left,rect.Top+h*i/b.Steps),new(rect.Right,rect.Top+h*i/b.Steps));
        }
        if(b.Kind==BlockKind.Cabin) dc.DrawLine(outline,new(c.X,rect.Top),new(c.X,rect.Bottom));
        if(b.Kind is BlockKind.Cabin or BlockKind.Room)
            dc.DrawLine(new Pen(B("#FBE4A9"),4),new(c.X-7,rect.Bottom),new(c.X+7,rect.Bottom));
        dc.Pop();
    }

    static void Trace(DrawingContext dc,WorldLine l,bool pending)
    {
        var path=WorldPlan.PathSamples(l.Nodes);
        if(path.Length<2) return;
        var shape=new StreamGeometry();
        using(var context=shape.Open())
        {
            context.BeginFigure(Screen(path[0]),false,false);
            for(int i=1;i<path.Length;i++) context.LineTo(Screen(path[i]),true,true);
        }
        shape.Freeze();
        string color=l.Kind switch {LineKind.River=>"#5DC2CB",LineKind.Road=>"#E7D5AE",LineKind.Fence=>"#80502F",_=>"#FFD66F"};
        double width=l.Kind is LineKind.Patrol or LineKind.Fence ? 3 : l.Width*Unit;
        dc.DrawGeometry(null,new Pen(B(pending?Accent:"#624B3F36"),width+2.5){ LineJoin=PenLineJoin.Round },shape);
        var stroke=new Pen(B(color),width){ LineJoin=PenLineJoin.Round };
        if(l.Kind==LineKind.Patrol) stroke.DashStyle=DashStyles.Dash;
        dc.DrawGeometry(null,stroke,shape);
        if (l.Kind==LineKind.River && l.Speed!=0)
        {
            var marker=new Pen(B("#135469"),1.8) { StartLineCap=PenLineCap.Round, EndLineCap=PenLineCap.Round };
            double nextMark=20;
            for(int i=1;i<path.Length;i++)
            {
                var step=Screen(path[i])-Screen(path[i-1]);
                nextMark-=step.Length;
                if(nextMark>0 || step.Length<.001) continue;
                var forward=step*(Math.Sign(l.Speed)/step.Length);
                var side=new System.Windows.Vector(-forward.Y,forward.X)*Math.Clamp(width*.25,2.5,4);
                var tip=Screen(path[i])+forward*3;
                dc.DrawLine(marker,tip-forward*6+side,tip);
                dc.DrawLine(marker,tip-forward*6-side,tip);
                nextMark=64;
            }
        }
        if(l.Kind==LineKind.Fence)
            for(int i=0;i<path.Length;i+=5) dc.DrawEllipse(B("#3E3025"),null,Screen(path[i]),3,3);
    }
}
