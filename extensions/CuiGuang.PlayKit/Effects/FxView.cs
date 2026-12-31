using System.Numerics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Controls;

namespace CuiGuang.PlayKit.Effects;

internal sealed class FxView : FrameworkElement
{
    public FxGraph Graph = null!;
    public float Seconds;
    public bool GridVisible=true;
    readonly List<FxParticle> particles=[];
    public int RefreshParticles()
    {
        particles.Clear();
        particles.AddRange(FxSampler.At(Graph,Seconds));
        InvalidateVisual();
        return particles.Count;
    }
    double angle=.31, tilt=.44, zoom=1;
    Point prev;
    readonly FxPainter painter=new();
    public FxView()
    {
        ClipToBounds=true;
        Cursor=Cursors.SizeAll;
        ToolTip="拖动旋转视角，滚轮缩放，双击复位";
        MouseLeftButtonDown+=(_,e)=>
        {
            if (e.ClickCount==2){ angle=.31; tilt=.44; zoom=1; InvalidateVisual(); }
            prev=e.GetPosition(this); CaptureMouse();
        };
        MouseLeftButtonUp+=(_,_)=>ReleaseMouseCapture();
        MouseMove+=(_,e)=>
        {
            if (!IsMouseCaptured) return;
            var p=e.GetPosition(this); angle+=(p.X-prev.X)*.011;
            tilt=Math.Clamp(tilt+(p.Y-prev.Y)*.008,.02,1.53);
            prev=p; InvalidateVisual();
        };
        MouseWheel+=(_,e)=>{ zoom=Math.Clamp(zoom*Math.Pow(1.1,e.Delta/120.0),.16,5); InvalidateVisual(); e.Handled=true; };
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w=ActualWidth,h=ActualHeight;
        dc.DrawRectangle(new RadialGradientBrush(Color.FromRgb(25,39,53),Color.FromRgb(8,14,23)),null,new Rect(0,0,w,h));
        if (w<1 || h<1 || Graph==null) return;
        double k=Math.Min(w/8,h/5.8)*zoom;
        double ca=Math.Cos(angle),sa=Math.Sin(angle),ct=Math.Cos(tilt),st=Math.Sin(tilt);
        Point Project(Vector3 p)=>new(w*.5+k*(p.X*ca+p.Z*sa),h*.67+k*((p.Z*ca-p.X*sa)*st-p.Y*ct));
        if (GridVisible)
        {
            var waves=particles.Where(p=>p.Output.Style==FxStyle.Shockwave).Take(4).ToList();
            var pen=new Pen(painter.Paint(0x456585,.34f),.75);
            Vector3 GridPoint(int row,int column,bool reverse)
            {
                var v=reverse?new Vector3(column*.2f,0,row):new Vector3(row,0,column*.2f);
                foreach (var wave in waves)
                {
                    var delta=v-wave.Position(); delta.Y=0;
                    float distance=delta.Length(), offset=(distance-wave.Radius)*4;
                    v+=delta/(distance+.05f)*(.24f*MathF.Exp(-offset*offset)*wave.Opacity);
                }
                return v;
            }
            for(int j=-12;j<=12;j++)
            for(int axis=0;axis<2;axis++)
            {
                var start=Project(GridPoint(j,-60,axis==1));
                int step=waves.Count>0?1:120;
                for(int i=-60+step;i<=60;i+=step)
                {
                    var end=Project(GridPoint(j,i,axis==1));
                    dc.DrawLine(pen,start,end); start=end;
                }
            }
        }
        painter.Render(dc,particles,Seconds,_=>default,p=>Project(p),_=>k);
    }
}

internal sealed class FxPainter
{
    readonly Dictionary<(uint,int,bool),Brush> palette=new();
    public Brush Paint(uint rgb,float opacity,bool glow=false)
    {
        int alpha=Math.Clamp((int)(opacity*32),0,32);
        rgb&=0xF8F8F8;
        var key=(rgb,alpha,glow);
        if (palette.TryGetValue(key,out var saved)) return saved;
        if (palette.Count>3000) palette.Clear();
        var c=Color.FromArgb((byte)(alpha*255/32),(byte)(rgb>>16),(byte)(rgb>>8),(byte)rgb);
        Brush brush=glow?new RadialGradientBrush(c,Color.FromArgb(0,c.R,c.G,c.B)):new SolidColorBrush(c);
        brush.Freeze(); palette[key]=brush;
        return brush;
    }

    public void Render(DrawingContext dc,IReadOnlyList<FxParticle> particles,float seconds,
        Func<FxParticle,Vector3> offset,Func<Vector3,Point?> project,Func<Vector3,double> scale)
    {
        Point? previous=null;
        int last=-1,complex=0;
        foreach (var p in particles)
        {
            var origin=offset(p);
            var pos=p.Position()+origin;
            if(project(pos) is not Point center){previous=null;continue;}
            double x=center.X,y=center.Y,r=scale(pos)*p.Radius;
            if(r<.08 || p.Opacity<.01f) continue;
            var brush=Paint(p.Color,p.Opacity);
            var style=p.Output.Style;
            switch(style)
            {
                case FxStyle.Glow:
                case FxStyle.Smoke:
                    dc.DrawEllipse(Paint(p.Color,p.Opacity,true),null,center,r,r);
                    if(style==FxStyle.Glow) dc.DrawEllipse(Paint(p.Color,p.Opacity*.8f,true),null,center,.43*r,.43*r);
                    break;
                case FxStyle.Streak:
                    if(project(origin+p.Position(p.Output.Tail)) is Point tail)
                        dc.DrawLine(new Pen(brush,Math.Max(1,r)),center,tail);
                    dc.DrawEllipse(brush,null,center,r*.52,r*.52);
                    break;
                case FxStyle.Ribbon:
                    if (previous.HasValue && last==p.Layer)
                    {
                        var pen=new Pen(brush,Math.Max(1,r)) {StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round};
                        dc.DrawLine(pen,center,previous.Value);
                        dc.DrawLine(new Pen(Paint(0xFFFFFF,p.Opacity),r*.28),center,previous.Value);
                    }
                    previous=center; last=p.Layer;
                    break;
                case FxStyle.Spark:
                    dc.DrawEllipse(Paint(p.Color,p.Opacity*.6f,true),null,center,r*2,r*2);
                    dc.DrawLine(new Pen(brush,1.2),new(x-r,y),new(x+r,y));
                    dc.DrawLine(new Pen(brush,1.2),new(x,y-r*1.5),new(x,y+r*1.5));
                    break;
                case FxStyle.Shockwave:
                case FxStyle.Decal:
                    if(complex++>=32) break;
                    Point? Key(int i,float size)
                    {
                        float a=i*MathF.PI/24+seconds*.33f;
                        return project(pos+new Vector3(MathF.Cos(a),0,MathF.Sin(a))*(size*p.Radius));
                    }
                    StreamGeometry Ring(float radius)
                    {
                        var result=new StreamGeometry();
                        using var ctx=result.Open();
                        bool open=false;
                        for(int i=0;i<=48;i++)
                        {
                            if(Key(i,radius) is not Point v){open=false;continue;}
                            if(!open) ctx.BeginFigure(v,false,false);
                            else ctx.LineTo(v,true,true);
                            open=true;
                        }
                        return result;
                    }
                    var rim=Ring(1);
                    dc.DrawGeometry(null,new Pen(Paint(p.Color,.22f*p.Opacity),Math.Max(2,r*.12)),rim);
                    dc.DrawGeometry(null,new Pen(brush,1.7),rim);
                    dc.DrawGeometry(null,new Pen(brush,.9),Ring(.84f));
                    if(style==FxStyle.Decal)
                    {
                        for(int i=0;i<48;i+=2)
                        {
                            if(Key(i,.87f) is Point a && Key(i,.97f) is Point b)
                                dc.DrawLine(new Pen(brush,1.7),a,b);
                            if(i%8==0 && Key(i,.8f) is Point c && Key(i+16,.8f) is Point d)
                                dc.DrawLine(new Pen(brush,1.2),c,d);
                        }
                    }
                    break;
                case FxStyle.Dissolve:
                    if(complex++>=12) break;
                    var edge=Paint(0xFFF5D8,1);
                    for(int i=-14;i<=14;i++)
                    for(int j=-14;j<=14;j++)
                    {
                        if(Math.Abs(i)+Math.Abs(j)>14) continue;
                        float noise=MathF.Sin(i*47+j*12.48f)*1234.56f;
                        float density=(noise-MathF.Floor(noise))*.46f+(j+14)*.54f/28;
                        if (density<p.T) continue;
                        dc.DrawRectangle(density-p.T<.08?edge:brush,null,new Rect(x+i*r/14,y+j*r/14,r/14+.35,r/14+.35));
                    }
                    break;
            }
        }
    }
}

internal sealed class FxCurve(float[] values,float max,Action update) : FrameworkElement
{
    int drag=-1;
    Point Key(int i)=>new(6+(ActualWidth-12)*i/4,6+(ActualHeight-12)*(1-values[i]/max));
    protected override void OnRender(DrawingContext context)
    {
        context.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(10,20,31)),null,new Rect(RenderSize),5,5);
        for(int i=0;i<values.Length;i++)
        {
            var k=Key(i);
            context.DrawLine(new Pen(Brushes.DarkSlateGray,1),new(k.X,6),new(k.X,ActualHeight-6));
            if(i>0) context.DrawLine(new Pen(Brushes.Turquoise,1.7),Key(i-1),k);
            context.DrawEllipse(Brushes.MintCream,null,k,3.8,3.8);
        }
    }
    void Adjust(Point p)
    {
        values[drag]=max*(float)Math.Clamp(1-(p.Y-6)/Math.Max(1,ActualHeight-12),0,1);
        InvalidateVisual(); update();
    }
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var p=e.GetPosition(this);
        drag=(int)Math.Clamp(Math.Round((p.X-6)*4/Math.Max(1,ActualWidth-12)),0,4);
        CaptureMouse(); Adjust(p);
    }
    protected override void OnMouseMove(MouseEventArgs e){ if(IsMouseCaptured) Adjust(e.GetPosition(this)); }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)=>ReleaseMouseCapture();
}
