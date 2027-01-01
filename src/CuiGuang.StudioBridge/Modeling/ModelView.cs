using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using static CuiGuang.Editor.Kit;
using Quaternion = System.Numerics.Quaternion;
using Vector = System.Windows.Vector;

namespace CuiGuang.StudioBridge.Modeling;

// Both display paths share the orthographic camera, guides and editing tools.
internal sealed partial class ModelView : Grid
{
    sealed class Layer(Action<DrawingContext> render) : FrameworkElement
    {
        protected override void OnRender(DrawingContext dc) => render(dc);
    }
    readonly Viewport3D viewport = new();
    readonly Model3DGroup solids = new();
    public ModelSky Sky { get; } = new();
    public ModelReference Reference { get; }
    readonly Layer ground, hints;
    ModelDocument? doc;
    Vector3[] vertices = [];
    Matrix4x4[] matrices = [];
    int[] selected = [];
    public bool Wire,Perspective;
    float PerspectiveDistance=>Span/(2*MathF.Tan(23*MathF.PI/180));
    public const int MaxWireFaces = 100_000;
    public bool PartMode;
    public int Bone = -1, Vertex = -1;
    public int Face { get; private set; } = -1;
    // Render supplies a tool-specific default every frame. A user override
    // belongs to the viewport and survives playback, scrubbing and undo.
    public bool ShowRig;
    bool? rigOverride;
    public bool RigVisible
    {
        get => rigOverride ?? ShowRig;
        set { rigOverride = value == ShowRig ? null : value; Overlay(); }
    }
    public bool ShowGround
    {
        set => ground.Visibility=value ? Visibility.Visible : Visibility.Collapsed;
    }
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
        Children.Add(Sky);
        Reference = new(this) { IsHitTestVisible = false, Opacity = .65 };
        Children.Add(Reference);
        Children.Add(ground);
        Children.Add(engineImage);
        Children.Add(viewport);
        Children.Add(hints);
        var stage = new Model3DGroup();
        stage.Children.Add(new AmbientLight(Color.FromRgb(100,104,115)));
        stage.Children.Add(new DirectionalLight(Color.FromRgb(193,200,212),new(.35,-.85,-.54)));
        stage.Children.Add(new DirectionalLight(Color.FromRgb(94,131,161),new(-.9,-.2,.38)));
        stage.Children.Add(new DirectionalLight(Color.FromRgb(120,97,76),new(.42,-.18,.82)));
        stage.Children.Add(solids);
        viewport.Children.Add(new ModelVisual3D { Content = stage });
        InitializeEngineView();
        SizeChanged += (_,_) => Camera();
        Camera();
    }

    public void RenderPreview(System.Windows.Media.Imaging.RenderTargetBitmap snapshot)
    {
        var guide=Reference.Visibility;var plane=ground.Visibility;
        try
        {
            hints.Visibility=ground.Visibility=Reference.Visibility=Visibility.Hidden;
            UpdateLayout();snapshot.Render(this);
        }
        finally
        {
            hints.Visibility=Visibility.Visible;ground.Visibility=plane;Reference.Visibility=guide;
        }
    }
    static Point3D Point3(Vector3 p) => new(p.X,p.Y,p.Z);
    static Vector3D Direction(Vector3 p) => new(p.X,p.Y,p.Z);
    void Basis()
    {
        Pitch = Math.Clamp(Pitch,-1.569f,1.569f);
        eye = new(MathF.Sin(Yaw)*MathF.Cos(Pitch), MathF.Sin(Pitch),MathF.Cos(Yaw)*MathF.Cos(Pitch));
        right = Vector3.Normalize(Vector3.Cross(Vector3.UnitY,eye));
        up = Vector3.Cross(eye,right);
    }
    public void Camera()
    {
        Basis();
        Sky.Look(eye,up);
        if (Reference.Source != null) Reference.InvalidateVisual();
        var distance = Math.Max(100,Span*50);
        viewport.Camera = Perspective ? new PerspectiveCamera(Point3(Center+eye*PerspectiveDistance),Direction(-eye),Direction(up),46)
            { NearPlaneDistance=Math.Max(.00001,Span*.001),FarPlaneDistance=distance*4 } : new OrthographicCamera(Point3(Center+eye*distance),Direction(-eye), Direction(up), Span)
            { NearPlaneDistance = 0.001, FarPlaneDistance = distance * 4 };
        ground.InvalidateVisual();
        RequestFrame();
        Overlay();
    }
    public void Fit()
    {
        if (vertices.Length == 0) { Center = default; Span = 5; }
        else
        {
            // Fit the visible silhouette instead of the 3D diagonal. This also
            // leaves room for tall characters and wide parts in narrow windows.
            Basis();
            var min = new Vector3(float.PositiveInfinity);
            var max = new Vector3(float.NegativeInfinity);
            foreach (var v in vertices)
            {
                var p = new Vector3(Vector3.Dot(v,right),Vector3.Dot(v,up),Vector3.Dot(v,eye));
                min=Vector3.Min(min,p); max=Vector3.Max(max,p);
            }
            var middle=(min+max)*.5f;
            Center=middle.X*right+middle.Y*up+middle.Z*eye;
            float aspect = (float)(Math.Max(1,ActualWidth) / Math.Max(1,ActualHeight));
            var size=max-min;
            float margin=Math.Abs(Pitch)<.001f || Math.Abs(Pitch)>1.568f ? 1.15f : 1.26f;
            Span=Math.Clamp(Math.Max(size.X,size.Y*aspect)*margin,.05f,100000f);
        }
        Camera();
    }

    public Point Project(Vector3 p)
    {
        var delta=p-Center;
        double zoom=Perspective?Zoom*PerspectiveDistance/Math.Max(Span*.001f,PerspectiveDistance-Vector3.Dot(delta,eye)):Zoom;
        return new(ActualWidth/2+Vector3.Dot(delta,right)*zoom, ActualHeight/2-Vector3.Dot(delta,up)*zoom);
    }
    public Vector3 Delta(Vector motion) => (right*(float)motion.X - up*(float)motion.Y)/(float)Zoom;
    public Vector3 Unproject(Point pt) => Center+Delta(pt-new Point(ActualWidth/2,ActualHeight/2));
    public void Overlay() => hints.InvalidateVisual();
    public void SelectFace(int face)
    {
        Face=face;
        RefreshSelection();
        Overlay();
    }

    public void UpdateMesh(ModelDocument model, ModelPose? pose, bool smooth, bool weights)
    {
        doc=VisibleMesh(model);
        matrices=pose!=null ? model.SkinMatrices(pose) : [];
        vertices=pose!=null ? model.DeformWithMatrices(matrices,ExpressionVertices) : [..model.Vertices];
        ApplyDropTransform();
        showingWeights=weights;
        smoothMesh=smooth;
        pendingMaterials=null;
        if (EngineActive)
        {
            viewport.Visibility=Visibility.Collapsed;
            solids.Children.Clear();
            batches.Clear();
            previews.Clear();
            textures.Clear();
            meshDirty=true;
            RequestFrame();
        }
        else UpdateSimpleMesh();
        SelectFace(Face);
    }

    void UpdateSimpleMesh()
    {
        if (doc is not {} model) return;
        var weights=showingWeights;
        viewport.Visibility=Visibility.Visible;
        engineImage.Visibility=Visibility.Collapsed;
        // The WPF hit test reports local vertex indices. Keep each batch in
        // triangle order with its original face IDs, including in weight mode.
        var groups=new List<int>?[weights ? 1 : model.Materials.Count];
        for (int face=0;face<model.FaceCount;face++)
            (groups[weights ? 0 : model.FaceMaterials[face]] ??= []).Add(face);
        batches.Clear();
        var normals = smoothMesh ? model.Normals(vertices) : null;
        for (int slot=0;slot<groups.Length;slot++)
        {
            if (groups[slot] is not {} faces) continue;
            var data=new MeshGeometry3D();
            foreach (int face in faces)
            for (int k=face*3;k<face*3+3;k++)
            {
                int ix=model.Indices[k];
                data.Positions.Add(Point3(vertices[ix]));
                if (normals!=null) data.Normals.Add(Direction(normals[ix]));
                if (weights)
                {
                    var w=model.Weights[ix];
                    float amount=w.Influence(Bone);
                    data.TextureCoordinates.Add(new(Math.Clamp(amount,.001,.999),.5));
                }
                else
                {
                    var uv=model.UV[ix];
                    data.TextureCoordinates.Add(new(uv.X,uv.Y));
                }
            }
            data.Freeze();
            batches.Add(new GeometryModel3D { Geometry=data },(slot,faces));
        }
        RefreshMaterials();
    }

    public (int Face,int Vertex,Vector3 Position)? Pick(Point p)
    {
        if (EngineActive)
        {
            if(PickEngine(p) is not {} hit)return null;
            return (visibleIds?[hit.Face]??hit.Face,hit.Vertex,hit.Position);
        }
        RayMeshGeometry3DHitTestResult? nearest=null;
        VisualTreeHelper.HitTest(viewport,null, hit =>
        {
            if (hit is RayMeshGeometry3DHitTestResult ray && (nearest==null || ray.DistanceToRayOrigin<nearest.DistanceToRayOrigin))
                nearest=ray;
            return HitTestResultBehavior.Continue;
        },new PointHitTestParameters(p));
        if (doc==null || nearest==null) return null;
        var q=nearest.PointHit;
        int face=batches[(GeometryModel3D)nearest.ModelHit].Faces[nearest.VertexIndex1/3];
        int vertex=Enumerable.Range(3*face,3).Select(i=>doc.Indices[i]).MinBy(i=>(Project(vertices[i])-p).LengthSquared);
        return (visibleIds?[face]??face,vertex,new((float)q.X,(float)q.Y,(float)q.Z));
    }

    (Point A, Point B) Joint(int i)
    {
        var bone=doc!.Bones[i];
        var m=i<matrices.Length ? matrices[i] : Matrix4x4.Identity;
        return (Project(Vector3.Transform(bone.Head,m)),Project(Vector3.Transform(bone.Tail,m)));
    }
    public int PickBone(Point pt)
    {
        if (!RigVisible || doc==null) return -1;
        int result=-1;
        double best=13;
        for (int i=0;i<doc.Bones.Count;i++)
        {
            var (a,b)=Joint(i);
            var segment=b-a;
            double t=Math.Clamp(Vector.Multiply(pt-a,segment)/Math.Max(.001,segment.LengthSquared),0,1);
            double d=(pt-(a+t*segment)).Length;
            if (d<best) { best=d; result=i; }
        }
        return result;
    }
    public bool ClickAxis(Point point)
    {
        var origin=new Point(ActualWidth-56,58);
        foreach(var (dir,yaw,pitch) in new[]{(Vector3.UnitX,1.5708f,0f),(Vector3.UnitY,0f,1.569f),(Vector3.UnitZ,0f,0f)})
        {
            var end=origin+new Vector(Vector3.Dot(dir,right),-Vector3.Dot(dir,up))*32;
            if((end-point).Length>9)continue;
            Yaw=yaw;Pitch=pitch;Camera();return true;
        }
        return false;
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
        if ((Wire || EdgeGuide) && doc.FaceCount<=MaxWireFaces)
        {
            // Batch wire outlines in one drawing so a detailed model doesn't
            // allocate a separate WPF drawing instruction for every edge.
            var interior=(sourceMesh??doc).HiddenDiagonals();
            var lines=new StreamGeometry();
            using(var path=lines.Open())
            for(int i=0;i<doc.Indices.Count;i+=3)
            {
                var a=At(i); var b=At(i+1); var c=At(i+2);
                if(Vector.CrossProduct(b-a,c-a)>0) continue;
                if(interior.Count==0)
                {
                    path.BeginFigure(a,false,true);path.LineTo(b,true,false);path.LineTo(c,true,false);
                }
                else for(int j=0;j<3;j++)
                {
                    int k=i+j,l=i+(j+1)%3;
                    if(interior.Contains(QuadFace.Order(doc.Indices[k],doc.Indices[l])))continue;
                    path.BeginFigure(At(k),false,false);path.LineTo(At(l),true,false);
                }
            }
            lines.Freeze();
            dc.DrawGeometry(null,new Pen(B("#80202B38"),.8),lines);
        }
        if (selected.Length != 0) DrawSelection(dc);
        DrawEditing(dc);DrawGuide(dc);
        DrawMotionGuides(dc);
        if(Radius>0)
        {
            var ink=B("#B334245A");
            foreach(int i in doc.Mask.Take(20000))if((uint)i<vertices.Length)dc.DrawEllipse(ink,null,Project(vertices[i]),3,3);
        }
        if(Vertex>=0 && Vertex<vertices.Length) dc.DrawEllipse(B(SelectedGold),new(B("#302714"),1.5),Project(vertices[Vertex]),5,5);
        if(RigVisible)
        {
            DrawPoseHints(dc);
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

    void DrawSelection(DrawingContext dc)
    {
        // Shared edges of two facing triangles cancel. Only the silhouette
        // and open boundaries remain, even on a densely subdivided part.
        var rim = new HashSet<(int, int)>();
        void Edge(int a, int b)
        {
            var edge = a < b ? (a,b) : (b,a);
            if (!rim.Add(edge)) rim.Remove(edge);
        }
        var fill = new StreamGeometry { FillRule = FillRule.Nonzero };
        using (var g = fill.Open())
        {
            var indices = doc!.Indices;
            foreach (int f in selected)
            {
                int a=indices[3*f], b=indices[3*f+1], c=indices[3*f+2];
                if (PartMode)
                {
                    var normal=Vector3.Cross(vertices[b]-vertices[a],vertices[c]-vertices[a]);
                    if (Vector3.Dot(normal,eye)<=0) continue;
                }
                else
                {
                    g.BeginFigure(Project(vertices[a]),true,true);
                    g.LineTo(Project(vertices[b]),false,false);
                    g.LineTo(Project(vertices[c]),false,false);
                }
                Edge(a,b); Edge(b,c); Edge(c,a);
            }
        }
        if (!PartMode) dc.DrawGeometry(B("#2AECA74A"),null,fill);
        else if (rim.Count == 0)
        {
            // Open sheets are selectable from their reverse side too.
            var indices = doc!.Indices;
            foreach (int f in selected)
            {
                int a=indices[3*f], b=indices[3*f+1], c=indices[3*f+2];
                Edge(a,b); Edge(b,c); Edge(c,a);
            }
        }
        var outline=new Pen(B("#FFD27B"),1.8);
        foreach (var (a,b) in rim)
            dc.DrawLine(outline,Project(vertices[a]),Project(vertices[b]));
    }
}
