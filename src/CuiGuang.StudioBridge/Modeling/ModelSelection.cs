using System.Numerics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using static CuiGuang.Editor.Kit;
using Vector = System.Windows.Vector;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelView
{
    // The document is never renumbered when objects are temporarily hidden.
    public readonly HashSet<int> Hidden = [];
    public readonly HashSet<int> Points = [];
    public readonly HashSet<(int A,int B)> Edges = [];
    public readonly HashSet<int> Faces = [];
    public Rect? Marquee;
    public bool EdgeGuide,PointGuide;
    int[]? visibleIds;
    ModelDocument? sourceMesh;
    public void ClearSelection()
    {
        Faces.Clear(); Edges.Clear(); Points.Clear();
        Vertex=-1; SelectFace(-1);
    }
    public void ClearTools()
    {
        Hidden.Clear(); ClearSelection(); Marquee=null;
    }
    ModelDocument VisibleMesh(ModelDocument source)
    {
        sourceMesh=source;
        visibleIds=null;
        if(Hidden.Count==0)return source;
        var mesh=new ModelDocument { Vertices=source.Vertices,UV=source.UV,Weights=source.Weights,
            Materials=source.Materials,Bones=source.Bones,Clips=source.Clips,ActiveClip=source.ActiveClip };
        visibleIds=Enumerable.Range(0,source.FaceCount).Where(f=>!Hidden.Contains(f)).ToArray();
        foreach(int f in visibleIds)
        {
            mesh.FaceMaterials.Add(source.FaceMaterials[f]);
            for(int k=3*f;k<3*f+3;k++)mesh.Indices.Add(source.Indices[k]);
        }
        return mesh;
    }
    void RefreshSelection()
    {
        var source=sourceMesh??doc;
        if(source==null){selected=[];return;}
        IEnumerable<int> active=Faces;
        if(Face>=0 && Face<source.FaceCount && Faces.Count==0)
            active=PartMode ? source.PartFaces(Face) : source.FaceGroup(Face);
        selected=visibleIds==null ? active.Where(f=>(uint)f<source.FaceCount).ToArray() :
            active.Select(f=>Array.BinarySearch(visibleIds,f)).Where(f=>f>=0).ToArray();
    }
    void DrawEditing(DrawingContext dc)
    {
        if(PointGuide && doc!=null && vertices.Length<=35_000)
        {
            var color=B("#C5D5E6F5");
            var visible=new HashSet<int>();
            for(int k=0;k<doc.Indices.Count;k+=3)
            {
                int a=doc.Indices[k],b=doc.Indices[k+1],c=doc.Indices[k+2];
                if(Vector3.Dot(Vector3.Cross(vertices[b]-vertices[a],vertices[c]-vertices[a]),eye)<=0)continue;
                visible.Add(a);visible.Add(b);visible.Add(c);
            }
            foreach(int i in visible)dc.DrawEllipse(color,null,Project(vertices[i]),1.8,1.8);
        }
        var line=new Pen(B("#FFCB58"),2.5);
        foreach(var (a,b) in Edges)
            if((uint)a<vertices.Length && (uint)b<vertices.Length)
                dc.DrawLine(line,Project(vertices[a]),Project(vertices[b]));
        foreach(int i in Points)
            if((uint)i<vertices.Length)dc.DrawEllipse(line.Brush,null,Project(vertices[i]),4,4);
        if(Marquee is {} box)dc.DrawRectangle(B("#25359FFE"),new Pen(B("#80C9FF"),1),box);
    }

    // Project once for all candidates. The optional depth buffer handles occluded
    // points on a back layer as well as front-facing surfaces behind another part.
    public Func<Vector3,bool> BoxTest(Rect box,bool through)
    {
        if(through || doc==null)return p=>box.Contains(Project(p));
        int width=(int)Math.Min(1600,Math.Ceiling(ActualWidth)+1);
        int height=(int)Math.Min(1600,Math.Ceiling(ActualHeight)+1);
        double sx=(width-1)/Math.Max(1,ActualWidth),sy=(height-1)/Math.Max(1,ActualHeight);
        Vector3 Screen(Vector3 p)
        {
            var s=Project(p);
            return new((float)(s.X*sx),(float)(s.Y*sy),Vector3.Dot(p-Center,eye));
        }
        var projected=vertices.Select(Screen).ToArray();
        var depth=new float[width*height];
        Array.Fill(depth,float.NegativeInfinity);
        for(int k=0;k<doc.Indices.Count;k+=3)
        {
            var a=projected[doc.Indices[k]];var b=projected[doc.Indices[k+1]];var c=projected[doc.Indices[k+2]];
            var min=Vector3.Max(Vector3.Zero,Vector3.Min(a,Vector3.Min(b,c)));
            var max=Vector3.Min(new Vector3(width-1,height-1,0),Vector3.Max(a,Vector3.Max(b,c)));
            b-=a;c-=a;
            float det=b.X*c.Y-b.Y*c.X;
            if(MathF.Abs(det)<1e-7f)continue;
            for(int y=(int)min.Y;y<=max.Y;y++)
            for(int x=(int)min.X;x<=max.X;x++)
            {
                float u=((x-a.X)*c.Y-(y-a.Y)*c.X)/det;
                float v=((y-a.Y)*b.X-(x-a.X)*b.Y)/det;
                if(u<0 || v<0 || u+v>1)continue;
                int i=y*width+x;
                depth[i]=Math.Max(depth[i],a.Z+u*b.Z+v*c.Z);
            }
        }
        return p=>
        {
            if(!box.Contains(Project(p)))return false;
            var s=Screen(p);
            int x=Math.Clamp((int)MathF.Round(s.X),0,width-1),y=Math.Clamp((int)MathF.Round(s.Y),0,height-1);
            return depth[y*width+x]<=s.Z+Span*3/width;
        };
    }
}

internal sealed partial class ModelStudio
{
    enum TransformMode { Move,Rotate,Scale }
    TransformMode meshTool;
    bool edgeMode,boxMode,through,softSelect,symmetry;
    int snapMode;
    double snapStep=.1,softRadius=.65;
    Point boxOrigin;
    bool addBox;
    int[]? dragVertices;
    Dictionary<int,(float Strength,int Pair)>? falloff;
    float mirrorTolerance;
    Vector3 snapTotal;
    Vector3 appliedSnap;

    static (int A,int B) Ordered(int a,int b)=>a<b?(a,b):(b,a);
    IEnumerable<(int A,int B)> TriangleEdges(int f)
    {
        if(model.Polygons.FirstOrDefault(p=>p.Contains(f)) is {} polygon){foreach(var side in polygon.Sides())yield return side;yield break;}
        var q=model.Quads.FirstOrDefault(q=>q.F==f || q.G==f);
        if(q!=null){for(int i=0;i<4;i++)yield return q.Side(i);yield break;}
        for(int k=0;k<3;k++)yield return Ordered(model.Indices[3*f+k],model.Indices[3*f+(k+1)%3]);
    }
    int[] FaceSelection()=>view.Faces.Count!=0?[..view.Faces]:view.Face<0?[]:
        view.PartMode?model.PartFaces(view.Face):model.FaceGroup(view.Face);

    void MeshClick((int Face,int Vertex,Vector3 Position)? hit,Point p,bool extend)
    {
        if(hit is not {} pick){if(!extend)view.ClearSelection();return;}
        // Preserve an existing group when dragging one of its members.
        if(!extend && (pointMode && view.Points.Contains(pick.Vertex) ||
            !edgeMode && !pointMode && view.Faces.Contains(pick.Face)))return;
        if(!extend && !edgeMode)view.ClearSelection();
        static void Toggle<T>(HashSet<T> set,T value){if(!set.Add(value))set.Remove(value);}
        if(pointMode)
        {
            Toggle(view.Points,pick.Vertex);
            view.Vertex=view.Points.LastOrDefault(-1);
        }
        else if(edgeMode)
        {
            var closest=TriangleEdges(pick.Face).MinBy(e=>
            {
                var a=view.Project(model.Vertices[e.A]);var d=view.Project(model.Vertices[e.B])-a;
                return (p-a-d*Math.Clamp(Vector.Multiply(p-a,d)/Math.Max(1e-8,d.LengthSquared),0,1)).LengthSquared;
            });
            if(!extend && view.Edges.Contains(closest))return;
            if(!extend)view.ClearSelection();
            Toggle(view.Edges,closest);
        }
        else
        {
            int[] faces=view.PartMode?model.PartFaces(pick.Face):model.FaceGroup(pick.Face);
            if(extend && view.Faces.Count==0 && view.Face>=0)view.Faces.UnionWith(FaceSelection());
            if(view.Faces.Contains(pick.Face))view.Faces.ExceptWith(faces);
            else view.Faces.UnionWith(faces);
            view.SelectFace(view.Faces.Contains(pick.Face)?pick.Face:view.Faces.LastOrDefault(-1));
        }
        view.Overlay();
    }
    void SelectBox(Rect box)
    {
        if(!addBox)view.ClearSelection();
        var inside=view.BoxTest(box,through);
        for(int f=0;f<model.FaceCount;f++)
        {
            if(view.Hidden.Contains(f))continue;
            int a=model.Indices[3*f],b=model.Indices[3*f+1],c=model.Indices[3*f+2];
            if(pointMode)
            {
                for(int k=0;k<3;k++)
                {
                    int i=model.Indices[3*f+k];
                    if(inside(model.Vertices[i]))view.Points.Add(i);
                }
            }
            else if(edgeMode)
            {
                foreach(var e in TriangleEdges(f))
                    if(inside((model.Vertices[e.A]+model.Vertices[e.B])*.5f))view.Edges.Add(e);
            }
            else if(inside((model.Vertices[a]+model.Vertices[b]+model.Vertices[c])/3))view.Faces.Add(f);
        }
        if(view.PartMode)
            foreach(var part in model.Parts())
                if(part.Any(view.Faces.Contains))view.Faces.UnionWith(part);
        view.Vertex=view.Points.LastOrDefault(-1);
        view.SelectFace(view.Faces.LastOrDefault(-1));
        RefreshPanel();
    }
    void HideSelection(bool show)
    {
        if(show)view.Hidden.Clear();
        else
        {
            var faces=FaceSelection();
            if(faces.Length==0)throw new InvalidOperationException("请选择面或部件。");
            if(view.Hidden.Count+faces.Length>=model.FaceCount)throw new InvalidOperationException("请至少保留一个可见面。");
            view.Hidden.UnionWith(faces);
        }
        view.ClearSelection(); Refresh();
    }
    void FocusSelection()
    {
        if(stage!=Stage.Mesh || (!HasSelection && view.Hidden.Count==0)){view.Fit();return;}
        var ids=SelectedVertices();
        if(ids.Length==0)return;
        var bounds=ids.Select(i=>model.Vertices[i]);
        var lo=bounds.Aggregate(Vector3.Min);var hi=bounds.Aggregate(Vector3.Max);
        view.Center=(lo+hi)*.5f;
        view.Span=Math.Clamp(Math.Max(.13f,(hi-lo).Length()*1.2f)*(float)Math.Max(1,view.ActualWidth/Math.Max(1,view.ActualHeight)),.05f,1e5f);
        view.Camera();
    }
    bool HasSelection=>view.Face>=0 || view.Vertex>=0 || view.Points.Count>0 || view.Edges.Count>0 || view.Faces.Count>0;
    int[] MeshVertices()
    {
        if(view.Points.Count>0)return [..view.Points];
        if(view.Edges.Count>0)return view.Edges.SelectMany(e=>new[]{e.A,e.B}).Distinct().ToArray();
        if(view.Vertex>=0)return [view.Vertex];
        var faces=FamilySelection(FaceSelection());
        if(faces.Length==0 && view.Hidden.Count==0)return Enumerable.Range(0,model.Vertices.Count).ToArray();
        return (faces.Length==0?Enumerable.Range(0,model.FaceCount).Where(f=>!view.Hidden.Contains(f)):faces)
            .SelectMany(f=>model.Indices.GetRange(3*f,3)).Distinct().ToArray();
    }

    void StartTransform(TransformMode mode)
    {
        meshTool=mode;
        if(!HasSelection){RefreshPanel();return;}
        last=Mouse.GetPosition(view);
        if(!view.IsMouseOver){RefreshPanel();return;}
        drag=Gesture.Move;before=Capture();moved=false;modalTransform=true;
        view.CaptureMouse();Tell("移动鼠标调整，单击确认，Esc 取消，X / Y / Z 限制方向。");
    }
    bool modalTransform;
    Vector3 SnapDelta(Vector3 delta,Point point)
    {
        if(snapMode==0)return delta;
        snapTotal+=delta;
        Vector3 result;
        if(snapMode==1)
        {
            float step=(float)snapStep;
            result=Vector3.Round(snapTotal/step)*step;
        }
        else
        {
            result=snapTotal;
            var ids=dragVertices??=SelectedVertices();
            var basis=before!.Model;
            var skip=ids.ToHashSet();
            float best=18;
            Vector3? at=null;
            for(int f=0;f<basis.FaceCount;f++)
            {
                if(view.Hidden.Contains(f))continue;
                int ia=basis.Indices[3*f],ib=basis.Indices[3*f+1],ic=basis.Indices[3*f+2];
                if(snapMode==4 && (skip.Contains(ia)||skip.Contains(ib)||skip.Contains(ic)))continue;
                var a=basis.Vertices[ia];var b=basis.Vertices[ib];var c=basis.Vertices[ic];
                void Goal(Vector3 x)
                {
                    var d=(float)(view.Project(x)-point).Length;
                    if(d>=best)return;
                    best=d;at=x;
                }
                if(snapMode==4)
                {
                    var ac=view.Project(c)-view.Project(a);var ab=view.Project(b)-view.Project(a);
                    var ap=point-view.Project(a);double det=Vector.CrossProduct(ab,ac);
                    if(Math.Abs(det)<1e-8)continue;
                    float u=(float)(Vector.CrossProduct(ap,ac)/det),v=(float)(Vector.CrossProduct(ab,ap)/det);
                    if(u>=0&&v>=0&&u+v<=1)
                    {
                        var q=a+(b-a)*u+(c-a)*v;
                        if(at==null || view.Nearer(q,at.Value))at=q;
                    }
                }
                else for(int k=0;k<3;k++)
                {
                    int i=basis.Indices[f*3+k],j=basis.Indices[f*3+(k+1)%3];
                    if(skip.Contains(i))continue;
                    var x=basis.Vertices[i];
                    if(snapMode==2)Goal(x);
                    else if(!skip.Contains(j))
                    {
                        var d=basis.Vertices[j]-x;var line=view.Project(x+d)-view.Project(x);
                        Goal(x+d*(float)Math.Clamp(Vector.Multiply(point-view.Project(x),line)/Math.Max(1e-9,line.LengthSquared),0,1));
                    }
                }
            }
            if(at is {} goal && ids.Length>0)
                result=goal-ids.Aggregate(Vector3.Zero,(s,i)=>s+basis.Vertices[i])/ids.Length;
        }
        if(axis!=0)result*=axis==1?Vector3.UnitX:axis==2?Vector3.UnitY:Vector3.UnitZ;
        var move=result-appliedSnap;appliedSnap=result;
        return move;
    }

    Dictionary<int,(float Strength,int Pair)> InfluenceSet(int[] ids)
    {
        var factors=new Dictionary<int,(float,int)>();
        if(ids.Length==0)return factors;
        var points=model.Vertices;
        var looking=softSelect?new VertexIndex(points,ids):null;
        var mirror=symmetry?new VertexIndex(points,Enumerable.Range(0,points.Count)):null;
        mirrorTolerance=Math.Max(1e-6f,view.Span*1e-5f);
        var selected=ids.ToHashSet();
        for(int i=0;i<points.Count;i++)
        {
            float strength=1;
            if(!selected.Contains(i))
            {
                if(looking==null)continue;
                float d=Vector3.Distance(points[i],points[looking.Nearest(points[i])])/(float)softRadius;
                if(d>=1)continue;
                strength=1-d*d*(3-2*d);
            }
            int other=-1;
            if(mirror!=null)
            {
                var p=points[i];p.X=-p.X;
                int j=mirror.Nearest(p);
                if(Vector3.Distance(points[j],p)<=mirrorTolerance && (i==j || !selected.Contains(j)))other=j;
            }
            factors[i]=(strength,other);
        }
        return factors;
    }
    void ChangePositions(Func<Vector3,Vector3> transform,int[] ids)
    {
        if(view.PartMode && model.Objects.Count>0)
        {
            var chosen=ids.ToHashSet();
            for(int i=0;i<model.Objects.Count;i++)
            {
                var n=model.Objects[i];
                if(n.Pivot is {} center && chosen.Contains(n.Anchor))model.Objects[i]=n with{Pivot=transform(center)};
            }
        }
        if(!symmetry && !softSelect)
        {
            foreach(int i in ids)model.Vertices[i]=transform(model.Vertices[i]);
            return;
        }
        var influence=drag==Gesture.Move?falloff??=InfluenceSet(ids):InfluenceSet(ids);
        var done=new HashSet<int>();
        foreach(var (i,(strength,pair)) in influence.OrderByDescending(k=>k.Value.Strength))
        {
            if(!done.Add(i))continue;
            var p=model.Vertices[i];
            var d=(transform(p)-p)*strength;
            if(i==pair)d.X=0;
            model.MoveVertex(i,d);
            if(pair>=0 && done.Add(pair))model.MoveVertex(pair,new(-d.X,d.Y,d.Z));
        }
    }
}

internal sealed partial class ModelView
{
    public bool Nearer(Vector3 a,Vector3 b)=>Vector3.Dot(a-b,eye)>0;
}

// Shared by the soft selection, symmetry and clothing transfer tools.
internal sealed class VertexIndex
{
    readonly List<Vector3> positions;
    readonly int[] order;
    public VertexIndex(List<Vector3> points,IEnumerable<int> indices)
    {
        positions=points;order=[..indices];
        if(order.Length==0)throw new InvalidOperationException("找不到可用的参考顶点。");
        var comparers=Enumerable.Range(0,3).Select(d=>Comparer<int>.Create((i,j)=>positions[i][d].CompareTo(positions[j][d]))).ToArray();
        void Build(int begin,int end,int d)
        {
            if(end<=begin+1)return;
            Array.Sort(order,begin,end-begin,comparers[d]);
            int m=(begin+end)/2;
            Build(begin,m,(d+1)%3);Build(m+1,end,(d+1)%3);
        }
        Build(0,order.Length,0);
    }
    public int Nearest(Vector3 p)
    {
        float min=float.PositiveInfinity;int result=-1;
        void Visit(int from,int to,int d)
        {
            if(from>=to)return;
            int m=(from+to)/2;int i=order[m];
            float dist=Vector3.DistanceSquared(positions[i],p);
            if(dist<min){min=dist;result=i;}
            float offset=p[d]-positions[i][d];int axis=(d+1)%3;
            if(offset<=0)Visit(from,m,axis);else Visit(m+1,to,axis);
            if(offset*offset>min)return;
            if(offset<=0)Visit(m+1,to,axis);else Visit(from,m,axis);
        }
        Visit(0,order.Length,0);return result;
    }
}
