using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using static CuiGuang.Editor.Kit;
using Quaternion = System.Numerics.Quaternion;
using Vector = System.Windows.Vector;

namespace CuiGuang.StudioBridge.Modeling;

// Orthographic projection and picking share one camera. Grid and handles are
// cheap WPF overlays, the actual mesh uses depth-tested 3D triangles.
internal sealed class ModelView : Grid
{
    sealed class Layer(Action<DrawingContext> render) : FrameworkElement
    {
        protected override void OnRender(DrawingContext dc) => render(dc);
    }
    readonly Viewport3D viewport = new();
    readonly GeometryModel3D solid = new();
    readonly Layer ground, hints;
    ModelDocument? doc;
    Vector3[] vertices = [];
    Matrix4x4[] matrices = [];
    int[] selected = [];
    public bool Wire;
    public bool PartMode;
    public int Bone = -1, Vertex = -1;
    public int Face { get; private set; } = -1;
    public bool ShowRig;
    public Point? CursorPoint;
    public double Radius;
    public (Vector3 Head,Vector3 Tail)? Draft;
    public Vector3 Center;
    public float Span = 5;
    public float Yaw = .58f, Pitch = .32f;
    Vector3 eye, up, right;
    public double Zoom => Math.Max(1, ActualWidth) / Span;

    public ModelView()
    {
        Background = new LinearGradientBrush(Color.FromRgb(49,56,66), Color.FromRgb(30,35,43), 90);
        ClipToBounds = true;
        Focusable = true;
        ground = new(DrawGrid) { IsHitTestVisible = false };
        hints = new(DrawHints) { IsHitTestVisible = false };
        Children.Add(ground);
        Children.Add(viewport);
        Children.Add(hints);
        var stage = new Model3DGroup();
        stage.Children.Add(new AmbientLight(Color.FromRgb(100,104,115)));
        stage.Children.Add(new DirectionalLight(Color.FromRgb(193,200,212),new(.35,-.85,-.54)));
        stage.Children.Add(new DirectionalLight(Color.FromRgb(94,131,161),new(-.9,-.2,.38)));
        stage.Children.Add(solid);
        viewport.Children.Add(new ModelVisual3D { Content = stage });
        SizeChanged += (_,_) => Camera();
        Camera();
    }

    static Point3D Point3(Vector3 p) => new(p.X,p.Y,p.Z);
    static Vector3D Direction(Vector3 p) => new(p.X,p.Y,p.Z);
    public void Camera()
    {
        Pitch = Math.Clamp(Pitch,-1.569f,1.569f);
        eye = new(MathF.Sin(Yaw)*MathF.Cos(Pitch), MathF.Sin(Pitch),MathF.Cos(Yaw)*MathF.Cos(Pitch));
        right = Vector3.Normalize(Vector3.Cross(Vector3.UnitY,eye));
        up = Vector3.Cross(eye,right);
        var distance = Math.Max(100,Span*50);
        viewport.Camera = new OrthographicCamera(Point3(Center+eye*distance),Direction(-eye), Direction(up), Span)
            { NearPlaneDistance = 0.001, FarPlaneDistance = distance * 4 };
        ground.InvalidateVisual();
        Overlay();
    }
    public void Fit()
    {
        if (vertices.Length == 0) { Center = default; Span = 5; }
        else
        {
            var min = vertices[0];
            var max = min;
            foreach (var v in vertices) { min=Vector3.Min(min,v); max=Vector3.Max(max,v); }
            Center=(min+max)/2;
            float aspect = (float)(ActualWidth / Math.Max(1,ActualHeight));
            Span=Math.Clamp((max-min).Length()*Math.Max(1,aspect)*1.12f,.05f,100000f);
        }
        Camera();
    }

    public Point Project(Vector3 p)
    {
        var delta=p-Center;
        return new(ActualWidth/2+Vector3.Dot(delta,right)*Zoom, ActualHeight/2-Vector3.Dot(delta,up)*Zoom);
    }
    public Vector3 Delta(Vector motion) => (right*(float)motion.X - up*(float)motion.Y)/(float)Zoom;
    public Vector3 Unproject(Point pt) => Center+Delta(pt-new Point(ActualWidth/2,ActualHeight/2));
    public void Overlay() => hints.InvalidateVisual();
    public void SelectFace(int face)
    {
        Face=face;
        selected=doc!=null && face>=0 && face<doc.FaceCount ? PartMode ? doc.PartFaces(face) : doc.FaceGroup(face) : [];
        Overlay();
    }

    public void UpdateMesh(ModelDocument model, Quaternion[]? pose, bool smooth, bool weights)
    {
        doc=model;
        matrices=pose!=null ? model.SkinMatrices(pose) : [];
        vertices=pose!=null ? model.Deform(pose) : [..model.Vertices];
        var data=new MeshGeometry3D();
        var normals = smooth && pose==null ? model.Normals() : null;
        foreach (int ix in model.Indices)
        {
            data.Positions.Add(Point3(vertices[ix]));
            if (normals!=null) data.Normals.Add(Direction(normals[ix]));
            if (weights)
            {
                float amount=0;
                if (ix<model.Weights.Count && Bone>=0)
                {
                    var w=model.Weights[ix];
                    amount=(w.Joint0==Bone ? w.Weight0 : 0)+(w.Joint1==Bone ? 1-w.Weight0 : 0);
                }
                data.TextureCoordinates.Add(new(Math.Clamp(amount,.001,.999),.5));
            }
        }
        data.Freeze();
        solid.Geometry=data;
        Brush paint = B("#B2C2D1");
        if (weights)
        {
            paint=new LinearGradientBrush
            {
                MappingMode=BrushMappingMode.Absolute, StartPoint=new(0,0),EndPoint=new(1,0),
                GradientStops = { new(Colors.DarkSlateBlue,0),new(Colors.DeepSkyBlue,.22),new(Colors.MediumSpringGreen,.5),
                    new(Colors.Gold,.75),new(Colors.OrangeRed,1) }
            };
        }
        solid.Material=solid.BackMaterial=new DiffuseMaterial(paint);
        SelectFace(Face);
    }

    public (int Face,int Vertex,Vector3 Position)? Pick(Point p)
    {
        RayMeshGeometry3DHitTestResult? nearest=null;
        VisualTreeHelper.HitTest(viewport,null, hit =>
        {
            if (hit is RayMeshGeometry3DHitTestResult ray && (nearest==null || ray.DistanceToRayOrigin<nearest.DistanceToRayOrigin))
                nearest=ray;
            return HitTestResultBehavior.Continue;
        },new PointHitTestParameters(p));
        if (doc==null || nearest==null) return null;
        var q=nearest.PointHit;
        int face=nearest.VertexIndex1/3;
        int vertex=Enumerable.Range(3*face,3).Select(i=>doc.Indices[i]).MinBy(i=>(Project(vertices[i])-p).LengthSquared);
        return (face,vertex,new((float)q.X,(float)q.Y,(float)q.Z));
    }

    (Point A, Point B) Joint(int i)
    {
        var bone=doc!.Bones[i];
        var m=i<matrices.Length ? matrices[i] : Matrix4x4.Identity;
        return (Project(Vector3.Transform(bone.Head,m)),Project(Vector3.Transform(bone.Tail,m)));
    }
    public int PickBone(Point pt)
    {
        int result=-1;
        double best=13;
        for (int i=0;i<doc!.Bones.Count;i++)
        {
            var (a,b)=Joint(i);
            var segment=b-a;
            double t=Math.Clamp(Vector.Multiply(pt-a,segment)/Math.Max(.001,segment.LengthSquared),0,1);
            double d=(pt-(a+t*segment)).Length;
            if (d<best) { best=d; result=i; }
        }
        return result;
    }
    void DrawGrid(DrawingContext dc)
    {
        var step=MathF.Pow(10,MathF.Floor(MathF.Log10(Span/6)));
        float x=MathF.Round(Center.X/step)*step, z=MathF.Round(Center.Z/step)*step;
        float range=step*80;
        var minor=new Pen(B("#244E606E"),.7);
        var major=new Pen(B("#5367808D"),.8);
        for (int i=-80;i<=80;i++)
        {
            float a=x+i*step,b=z+i*step;
            var pen=i%5==0?major:minor;
            dc.DrawLine(pen,Project(new(a,0,z-range)),Project(new(a,0,z+range)));
            dc.DrawLine(pen,Project(new(x-range,0,b)),Project(new(x+range,0,b)));
        }
        dc.DrawLine(new(B("#99B86973"),1),Project(new(x-range,0,0)),Project(new(x+range,0,0)));
        dc.DrawLine(new(B("#9975AAE5"),1),Project(new(0,0,z-range)),Project(new(0,0,z+range)));
    }

    static void Polygon(DrawingContext dc, Brush? fill, Pen pen, params Point[] p)
    {
        var shape=new StreamGeometry();
        using (var context=shape.Open())
        {
            context.BeginFigure(p[0],fill!=null,true);
            for (int i=1;i<p.Length;i++) context.LineTo(p[i],true,false);
        }
        shape.Freeze();
        dc.DrawGeometry(fill,pen,shape);
    }
    void DrawHints(DrawingContext dc)
    {
        if (doc==null) return;
        Point At(int i)=>Project(vertices[doc.Indices[i]]);
        if (Wire && doc.Indices.Count<=90000)
        {
            var edge=new Pen(B("#80202B38"),.8);
            for(int i=0;i<doc.Indices.Count;i+=3)
            {
                var a=At(i); var b=At(i+1); var c=At(i+2);
                if(Vector.CrossProduct(b-a,c-a)>0) continue;
                dc.DrawLine(edge,a,b);dc.DrawLine(edge,b,c);dc.DrawLine(edge,c,a);
            }
        }
        var selectedFill=B("#77ECA74A");
        var outline=new Pen(B("#FFD881"),1);
        foreach (int face in selected)
        {
            int i=3*face;
            var a=At(i);var b=At(i+1);var c=At(i+2);
            if(PartMode && Vector.CrossProduct(b-a,c-a)>0) continue;
            Polygon(dc,selectedFill,outline,a,b,c);
        }
        if(Vertex>=0 && Vertex<vertices.Length) dc.DrawEllipse(B(SelectedGold),new(B("#302714"),1.5),Project(vertices[Vertex]),5,5);
        if(ShowRig)
        {
            void BoneShape(Point a,Point b,bool active)
            {
                var v=b-a;
                var n=new Vector(-v.Y,v.X)/Math.Max(1,v.Length)*Math.Clamp(v.Length*.095,4,12);
                var color=B(active ? "#FFCC62" : "#79D8FE");
                var border=new Pen(B("#132735"),1.6);
                Polygon(dc,color,border,a,a+v*.26+n,b,a+v*.26-n);
                dc.DrawLine(new(B("#6B192C3C"),1.3),a,b);
                dc.DrawEllipse(color,border,a,5,5);
                dc.DrawEllipse(color,border,b,4,4);
            }
            for (int i=0;i<doc.Bones.Count;i++) {var(a,b)=Joint(i);BoneShape(a,b,i==Bone);}
            if(Draft is {} draft) BoneShape(Project(draft.Head),Project(draft.Tail),true);
        }
        if(CursorPoint is {} pt && Radius>0)
        {
            double r=Radius*Zoom;
            dc.DrawEllipse(B("#127ABCFF"),new(B("#B4DBFF"),1.4),pt,r,r);
            dc.DrawEllipse(B("#D3F2FF"),null,pt,2,2);
        }
        var origin=new Point(ActualWidth-56,58);
        foreach(var (dir,color,axis) in new[]{(Vector3.UnitX,"#FC8486","X"),(Vector3.UnitY,"#99DA80","Y"),(Vector3.UnitZ,"#81BAFF","Z")})
        {
            var end=origin+new Vector(Vector3.Dot(dir,right),-Vector3.Dot(dir,up))*32;
            dc.DrawLine(new(B(color),1.8),origin,end);
            dc.DrawEllipse(B(color),null,end,8,8);
            dc.DrawText(new FormattedText(axis,System.Globalization.CultureInfo.InvariantCulture,FlowDirection.LeftToRight,
                new Typeface("Segoe UI Semibold"),11,B("#142332"),VisualTreeHelper.GetDpi(this).PixelsPerDip),end-new Vector(3.5,7.5));
        }
    }
}
