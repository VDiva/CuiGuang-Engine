using System.Numerics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Input;
using System.Windows.Controls;
using Vector=System.Windows.Vector;

namespace CuiGuang.PlayKit.Effects;

internal sealed class FxView : FrameworkElement
{
    static readonly Brush Stage = CreateStage();
    static readonly Brush Haze = CreateHaze();
    static readonly Pen Minor = Stroke(0x51647A,80,.8), Major = Stroke(0x627B93,98,1);
    static readonly Pen AxisX = Stroke(0xF38077,215,1.5), AxisY = Stroke(0x80D595,215,1.5),
        AxisZ = Stroke(0x69BDFC,215,1.5);
    static Pen Stroke(uint rgb, byte alpha, double width)
    {
        var pen=new Pen(new SolidColorBrush(Color.FromArgb(alpha,(byte)(rgb >> 16),(byte)(rgb >> 8),(byte)rgb)),width);
        pen.Freeze();
        return pen;
    }
    static Brush CreateStage()
    {
        var brush=new RadialGradientBrush(Color.FromRgb(39,47,57),Color.FromRgb(15,18,23))
        {
            Center=new(.5,.63), GradientOrigin=new(.5,.63), RadiusX=.68, RadiusY=.69
        };
        brush.Freeze();
        return brush;
    }
    static Brush CreateHaze()
    {
        var brush=new LinearGradientBrush(Color.FromRgb(15,18,23),Color.FromArgb(0,15,18,23),
            new Point(0,.05),new Point(0,.6));
        brush.Freeze();
        return brush;
    }
    public FxGraph Graph = null!;
    public float Seconds;
    public bool GridVisible=true;
    public readonly FxStats Stats=new();
    public FxEmitter? SelectedEmitter;
    public Brush? Backdrop;
    public bool ShowHandles;
    public Action? BeforeMove,Moved,MoveEnded;
    int axis=-1;
    Point origin;
    readonly Vector[] projected=new Vector[3];
    float start;
    bool moved;
    public void SetCamera(double yaw,double pitch){angle=yaw;tilt=pitch;zoom=1;InvalidateVisual();}
    readonly List<FxParticle> particles=[];
    readonly CuiGuang.Core.SceneParticles localSolver=new();
    public int RefreshParticles()
    {
        particles.Clear();
        particles.AddRange(FxSampler.At(Graph,Seconds,Stats));
        localSolver.CorrectLocalPreview(particles,Stats);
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
            prev=e.GetPosition(this);
            if(ShowHandles && SelectedEmitter is {} em && e.ClickCount==1)
                for(int i=0;i<3;i++)
                    if(projected[i].Length>1 && (prev-(origin+projected[i]*(44/projected[i].Length))).Length<10)
                    {
                        axis=i;moved=false;start=i==0?em.X:i==1?em.Y:em.Z;
                        break;
                    }
            CaptureMouse();
        };
        LostMouseCapture+=(_,_)=>{axis=-1;if(moved){moved=false;MoveEnded?.Invoke();}};
        MouseLeftButtonUp+=(_,_)=>ReleaseMouseCapture();
        MouseMove+=(_,e)=>
        {
            if (!IsMouseCaptured) return;
            var p=e.GetPosition(this);
            if(axis>=0 && SelectedEmitter is {} em)
            {
                var v=projected[axis];
                float value=Math.Clamp(start+(float)(Vector.Multiply(p-prev,v)/Math.Max(1,v.LengthSquared)),-10,10);
                if(!moved){BeforeMove?.Invoke();moved=true;}
                if(axis==0)em.X=value;else if(axis==1)em.Y=value;else em.Z=value;
                Moved?.Invoke();return;
            }
            angle+=(p.X-prev.X)*.011;
            tilt=Math.Clamp(tilt+(p.Y-prev.Y)*.008,.02,1.53);
            prev=p; InvalidateVisual();
        };
        MouseWheel+=(_,e)=>{ zoom=Math.Clamp(zoom*Math.Pow(1.1,e.Delta/120.0),.16,5); InvalidateVisual(); e.Handled=true; };
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w=ActualWidth,h=ActualHeight;
        dc.DrawRectangle(Backdrop??Stage,null,new Rect(RenderSize));
        if (w<1 || h<1 || Graph==null) return;
        double k=Math.Min(w/8,h/5.8)*zoom;
        double ca=Math.Cos(angle),sa=Math.Sin(angle),ct=Math.Cos(tilt),st=Math.Sin(tilt);
        Point Project(Vector3 p)=>new(w*.5+k*(p.X*ca+p.Z*sa),h*.67+k*((p.Z*ca-p.X*sa)*st-p.Y*ct));
        if (GridVisible)
        {
            DrawFloor(dc,Project,k,st);
            if(Backdrop==null)dc.DrawRectangle(Haze,null,new Rect(RenderSize));
        }
        painter.Render(dc,particles,Seconds,_=>default,p=>Project(p),_=>k,RenderSize);
        if(ShowHandles && SelectedEmitter is {} em)
        {
            var center=new Vector3(em.X,em.Y,em.Z);
            origin=Project(center);
            void Handle(int i,Vector3 direction,Pen pen)
            {
                var v=projected[i]=Project(center+direction)-origin;
                if(v.Length<=1)return;
                Point end=origin+v*(44/v.Length);
                dc.DrawLine(pen,origin,end);dc.DrawEllipse(pen.Brush,null,end,5,5);
            }
            Handle(0,Vector3.UnitX,AxisX);Handle(1,Vector3.UnitY,AxisY);Handle(2,Vector3.UnitZ,AxisZ);
            dc.DrawEllipse(Brushes.White,null,origin,3,3);
        }
        if(GridVisible && w>=200 && h>=140)
        {
            // Match the live projection, but keep the widget independent of camera zoom.
            double length=h<250?15:21;
            Point origin=new(length+13,h-length-13);
            void Axis(Vector3 direction,Pen pen)
            {
                Point end=origin+(Project(direction)-Project(Vector3.Zero))*(length/k);
                dc.DrawLine(pen,origin,end);
                dc.DrawEllipse(pen.Brush,null,end,2.5,2.5);
            }
            Axis(Vector3.UnitX,AxisX);
            Axis(Vector3.UnitY,AxisY);
            Axis(Vector3.UnitZ,AxisZ);
            dc.DrawEllipse(painter.Paint(0xD7DCE4,.95f),null,origin,2.5,2.5);
        }
    }

    void DrawFloor(DrawingContext dc,Func<Vector3,Point> project,double scale,double sine)
    {
        var waves=particles.Where(p=>p.Output.Style==FxStyle.Shockwave).Take(4)
            .Select(p=>(Center:p.Position(),p.Radius,p.Opacity)).ToArray();
        // Keep unit spacing near the default view and thin the grid when zoomed out.
        double extent=(.5*ActualWidth+.67*ActualHeight/sine)/scale;
        int stride=1;
        while(stride*scale<25 || extent/stride>52) stride*=2;
        int lines=(int)Math.Ceiling(extent/stride);
        for(int j=-lines;j<=lines;j++)
        for(int axis=0;axis<2;axis++)
        {
            var pen=j%4==0?Major:Minor;
            Vector3 PointAt(float t)=>axis==0?new(j*stride,0,t):new(t,0,j*stride);
            float bound=lines*stride;
            var start=project(PointAt(-bound));
            var end=project(PointAt(bound));
            if(waves.Length==0)
            {
                dc.DrawLine(pen,start,end);
                continue;
            }
            // Only tessellate the central section that carries the shockwave distortion.
            var line=new StreamGeometry();
            using(var ctx=line.Open())
            {
                ctx.BeginFigure(start,false,false);
                int steps=(int)Math.Min(60,bound*5);
                for(int i=-steps;i<=steps;i++)
                {
                    var v=PointAt(i*.2f);
                    foreach(var wave in waves)
                    {
                        var delta=v-wave.Center; delta.Y=0;
                        float distance=delta.Length(), offset=(distance-wave.Radius)*4;
                        v+=delta/(distance+.05f)*(.24f*MathF.Exp(-offset*offset)*wave.Opacity);
                    }
                    ctx.LineTo(project(v),true,true);
                }
                ctx.LineTo(end,true,true);
            }
            dc.DrawGeometry(null,pen,line);
        }
    }
}

internal sealed class FxPainter
{
    readonly Dictionary<(uint,int,bool),Brush> palette=new();
    readonly System.Runtime.CompilerServices.ConditionalWeakTable<FxImage,BitmapSource> images=new();
    readonly Dictionary<(FxImage,int,int,int),ImageBrush> tiles=[];
    ImageBrush Tile(FxParticle p,FxImage image)
    {
        var d=p.Output;
        int frame=d.Frame(p.Age,p.T);
        var key=(image,d.Columns,d.Rows,frame);
        if(tiles.TryGetValue(key,out var tile))return tile;
        if(tiles.Count>=256)tiles.Clear();
        var bitmap=images.GetValue(image,static texture=>{
            var data=BitmapSource.Create(texture.Width,texture.Height,96,96,PixelFormats.Bgra32,null,texture.Bgra,texture.Width*4);
            data.Freeze();return data;
        });
        tile=new ImageBrush(bitmap){ViewboxUnits=BrushMappingMode.RelativeToBoundingBox,Stretch=Stretch.Fill,
            Viewbox=new Rect((frame%d.Columns)/(double)d.Columns,(frame/d.Columns)/(double)d.Rows,1d/d.Columns,1d/d.Rows)};
        tile.Freeze();
        return tiles[key]=tile;
    }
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
        Func<FxParticle,Vector3> offset,Func<Vector3,Point?> project,Func<Vector3,double> scale,Size viewport=default)
    {
        Point? previous=null;
        int last=-1,complex=0;
        foreach (var p in particles)
        {
            if(p.Output.Style==FxStyle.Screen)
            {
                if(viewport.Width<=0 || viewport.Height<=0)continue;
                dc.PushOpacity(p.Opacity);
                Brush mask;
                if(p.Output.Texture is {} screen)mask=Tile(p,screen);
                else
                {
                    var tint=((SolidColorBrush)Paint(p.Color,.55f+.35f*MathF.Cos(6*p.Age))).Color;
                    mask=new RadialGradientBrush(Color.FromArgb(0,tint.R,tint.G,tint.B),tint);
                }
                dc.DrawRectangle(mask,null,new Rect(viewport));
                dc.Pop();
                continue;
            }
            var origin=offset(p);
            var pos=p.Position()+origin;
            if(project(pos) is not Point center){previous=null;continue;}
            double x=center.X,y=center.Y,r=scale(pos)*p.Radius;
            if(r<.08 || p.Opacity<.01f) continue;
            var brush=Paint(p.Color,p.Opacity);
            var style=p.Output.Style;
            if(p.Output.Texture is {} image && style is not (FxStyle.Beam or FxStyle.Ribbon or FxStyle.Streak))
            {
                var bounds=new Rect(x-r,y-r,2*r,2*r);
                var texture=Tile(p,image);
                dc.PushOpacity(p.Opacity);
                dc.DrawRectangle(texture,null,bounds);
                dc.PushOpacityMask(texture);
                dc.DrawRectangle(Paint(p.Color,.3f),null,bounds);
                dc.Pop();dc.Pop();
                continue;
            }
            switch(style)
            {
                case FxStyle.Beam:
                    if(project(origin+new Vector3(p.Output.BeamX,p.Output.BeamY,p.Output.BeamZ)) is Point beam)
                    {
                        dc.DrawLine(new Pen(Paint(p.Color,p.Opacity*.3f),Math.Max(1,r*1.5)),center,beam);
                        dc.DrawLine(new Pen(brush,Math.Max(1,r*.8)),center,beam);
                        dc.DrawLine(new Pen(Paint(0xFFFFFF,p.Opacity),Math.Max(.6,r*.22)),center,beam);
                    }
                    break;
                case FxStyle.Fluid:
                    dc.DrawEllipse(Paint(p.Color,p.Opacity*.8f),null,center,r,r);
                    dc.DrawEllipse(Paint(0xFFFFFF,p.Opacity*.75f,true),null,new(x-r*.3,y-r*.4),r*.35,r*.29);
                    break;
                case FxStyle.VolumeSmoke:
                    dc.DrawEllipse(Paint(p.Color,Math.Min(1,p.Opacity*p.Output.Density*.7f),true),null,center,r,r);
                    for(int j=0;j<3;j++)
                    {
                        double a=j*2.1+p.Id+seconds*.6;
                        dc.DrawEllipse(Paint(p.Color,.35f*p.Opacity,true),null,
                            new(x+Math.Cos(a)*r*.35,y+Math.Sin(a)*r*.35),r*.65,r*.65);
                    }
                    break;
                case FxStyle.Lightning:
                    if(project(origin+p.Position(p.Output.Tail)) is Point endpoint)
                    {
                        var delta=endpoint-center;
                        var normal=new Vector(-delta.Y,delta.X);
                        var line=new StreamGeometry();
                        using(var path=line.Open())
                        {
                            path.BeginFigure(center,false,false);
                            for(int j=1;j<8;j++)path.LineTo(center+delta*(j/8d)+
                                normal*(.055*Math.Sin(p.Id*17+j*23+Math.Floor(seconds*23))),true,false);
                            path.LineTo(endpoint,true,false);
                        }
                        dc.DrawGeometry(null,new Pen(brush,Math.Max(1,r)),line);
                        dc.DrawGeometry(null,new Pen(Paint(0xFFFFFF,p.Opacity),Math.Max(.6,r*.3)),line);
                    }
                    break;
                case FxStyle.Mesh:
                    var body=new StreamGeometry();
                    Point top=new(x,y-r),bottom=new(x,y+r);
                    using(var path=body.Open())
                    {
                        path.BeginFigure(top,true,true);
                        path.LineTo(new(x+r*.65,y),true,false);path.LineTo(bottom,true,false);
                        path.LineTo(new(x-r*.65,y),true,false);
                    }
                    dc.DrawGeometry(brush,null,body);
                    var seam=new Point(x+Math.Sin(p.Age*Math.Tau*p.Output.Spin+p.Id)*r*.65,y);
                    var rimPen=new Pen(Paint(0xFFFFFF,p.Opacity*.6f),.8);
                    dc.DrawLine(rimPen,top,seam);dc.DrawLine(rimPen,seam,bottom);
                    break;
                case FxStyle.Distortion:
                    dc.DrawEllipse(null,new Pen(Paint(p.Color,p.Opacity*.35f),Math.Max(.5,r*.06)),center,r,r);
                    break;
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
