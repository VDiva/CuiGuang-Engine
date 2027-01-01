using System.Numerics;
using System.Windows.Controls;
using System.Windows.Media;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelDocument
{
    internal void DeformCage(string operation,float strength,int handle)
    {
        var min=Vertices.Aggregate(Vector3.Min);var max=Vertices.Aggregate(Vector3.Max);
        var span=Vector3.Max(max-min,new Vector3(.00001f));var center=(min+max)*.5f;
        if(Math.Abs(strength)>1440 || handle is <0 or >80)throw new InvalidDataException("请检查变形参数。");
        for(int i=0;i<Vertices.Count;i++)
        {
            var p=Vertices[i]-center;var t=(Vertices[i]-min)/span;
            float angle=strength*MathF.PI/180;
            switch(operation)
            {
                case "twist":p=Vector3.Transform(p,Quaternion.CreateFromAxisAngle(Vector3.UnitY,angle*(t.Y-.5f)));break;
                case "bend":
                    if(Math.Abs(angle)<1e-5f)continue;
                    float radius=span.Y/angle,phase=p.Y/radius;
                    p=new((radius+p.X)*MathF.Cos(phase)-radius,(radius+p.X)*MathF.Sin(phase),p.Z);break;
                case "taper":
                    float scale=1+strength*t.Y;p.X*=scale;p.Z*=scale;break;
                case "lattice":
                    static float Basis(int k,float u)=>k switch{0=>(1-u)*(1-u),1=>2*u*(1-u),_=>u*u};
                    int h=handle%27;
                    p[handle/27]+=strength*Basis(h%3,t.X)*Basis(h/3%3,t.Y)*Basis(h/9,t.Z);break;
                default:throw new InvalidDataException("未知变形。");
            }
            Vertices[i]=p+center;
        }
    }

    internal void RepeatPath(int[] faces,Vector3[] guide)
    {
        if(faces.Length==0 || guide.Length<2)throw new InvalidOperationException("需要选中部件与至少两个路径点。");
        var ids=Corners(faces).ToArray();
        if((long)ids.Length*guide.Length+Vertices.Count>MaxVertices || (long)faces.Length*guide.Length+FaceCount>MaxFaces)
            throw new InvalidOperationException("阵列超出容量。");
        var center=ids.Aggregate(Vector3.Zero,(a,i)=>a+Vertices[i])/ids.Length;
        for(int k=0;k<guide.Length;k++)
        {
            var delta=guide[Math.Min(k+1,guide.Length-1)]-guide[Math.Max(0,k-1)];
            var q=Quaternion.CreateFromAxisAngle(Vector3.UnitY,MathF.Atan2(delta.X,delta.Z));
            var copy=new Dictionary<int,int>();
            foreach(int i in ids)
            {
                copy[i]=Vertices.Count;
                Vertices.Add(guide[k]+Vector3.Transform(Vertices[i]-center,q));UV.Add(UV[i]);Weights.Add(Weights[i]);
            }
            foreach(int f in faces)
            {
                for(int j=0;j<3;j++)Indices.Add(copy[Indices[3*f+j]]);
                FaceMaterials.Add(FaceMaterials[f]);
            }
        }
    }

    // Every guide sample owns an across-strip tangent. Probe in both
    // directions so the new cage follows the surface on curved parts.
    internal void TraceQuads(ModelDocument high,List<(Vector3 P,Vector3 N)> samples,float width)
    {
        if(samples.Count<2 || width<=0)throw new InvalidOperationException("请在高模上标出走向，并填写正宽度。");
        var tree=new BakeTree(high);int start=Vertices.Count;
        CheckSize(start+2*samples.Count,FaceCount+2*(samples.Count-1));
        for(int i=0;i<samples.Count;i++)
        {
            var (p,n)=samples[i];
            var along=samples[Math.Min(i+1,samples.Count-1)].P-samples[Math.Max(0,i-1)].P;
            var side=Vector3.Normalize(Vector3.Cross(n,along));
            if(!float.IsFinite(side.X))throw new InvalidOperationException("请调整重复或折返的路径点。");
            for(int j=0;j<2;j++)
            {
                var sample=p+(j-.5f)*side*width;
                var origin=sample+n*width;
                int f=tree.Hit(origin,-n,width*2,out float d);
                if(f<0)throw new InvalidOperationException("投影超出高模表面，请减小宽度。");
                Vertices.Add(origin-d*n);
                UV.Add(new((float)i/(samples.Count-1),j));
                int near=Enumerable.Range(3*f,3).Select(k=>high.Indices[k]).MinBy(v=>Vector3.DistanceSquared(high.Vertices[v],sample));
                Weights.Add(high.Weights[near]);
            }
            if(i==0)continue;
            int a=start+2*i-2;
            Quads.Add(new(FaceCount,FaceCount+1,a,a+2,a+3,a+1));
            Indices.AddRange([a,a+2,a+3,a,a+3,a+1]);FaceMaterials.AddRange([0,0]);
        }
    }
}

internal sealed partial class ModelView
{
    internal readonly List<(Vector3 P,Vector3 N)> GuidePoints=[];
    internal ModelDocument? Cage;
    internal bool ShowGuide;
    void DrawGuide(DrawingContext dc)
    {
        if(!ShowGuide)return;
        if(Cage is {} low)
        {
            var lines=new StreamGeometry();
            using(var path=lines.Open())
            {
                var hide=low.HiddenDiagonals();
                for(int f=0;f<low.FaceCount;f++)
                    for(int k=0;k<3;k++)
                    {
                        int a=low.Indices[3*f+k],b=low.Indices[3*f+(k+1)%3];
                        if(hide.Contains(QuadFace.Order(a,b)))continue;
                        path.BeginFigure(Project(low.Vertices[a]),false,false);path.LineTo(Project(low.Vertices[b]),true,false);
                    }
            }
            lines.Freeze();dc.DrawGeometry(null,new Pen(B("#BE59E4C1"),1.2),lines);
        }
        var pen=new Pen(B("#FFBC65"),2);
        for(int i=0;i<GuidePoints.Count;i++)
        {
            var p=Project(GuidePoints[i].P);
            if(i>0)dc.DrawLine(pen,Project(GuidePoints[i-1].P),p);
            dc.DrawEllipse(B("#FFCB80"),null,p,3.5,3.5);
        }
    }
}

internal sealed partial class ModelStudio
{
    bool traceMode;
    ModelDocument? highSurface;
    void ClearSurfaceTools()
    {
        traceMode=false;view.GuidePoints.Clear();view.Cage=null;highSurface=null;view.ShowGuide=false;
    }
    void SurfaceTools()
    {
        Section(inspector,$"多边面  ·  {model.Quads.Count} 四边面  /  {model.Polygons.Count(p=>p.Loop.Length>4)} 多边面");
        void Topology(string label,Action<HalfEdges> act,bool infer=false)=>Edit(()=>
        {
            act(new HalfEdges(model,infer));view.ClearTools();
        },label);
        Duo(inspector,Wrap("填充边界",()=>Topology("已填充边界",h=>h.Close(view.Edges,false))),
            Wrap("桥接两环",()=>Topology("已桥接边界",h=>h.Close(view.Edges,true))));
        Duo(inspector,Wrap("溶解边",()=>
        {
            if(view.Edges.Count!=1)throw new InvalidOperationException("请选择一条内边。");
            Topology("已溶解边",h=>h.Dissolve(FirstEdge()));
        }),Wrap("两点切刀",()=>
        {
            var ids=SelectedVertices();
            if(ids.Length!=2)throw new InvalidOperationException("请选择两个顶点。");
            Topology("已切开多边面",h=>h.Knife(ids[0],ids[1]),true);
        }));
        inspector.Children.Add(Wrap("Catmull-Clark 细分",()=>ApplyOperation("catmull",1)));
        inspector.Children.Add(Note("未选边时填充所有孔洞。用 Shift 加选完整边界，桥接需要两环点数一致。"));
        Section(inspector,$"表面路径  ·  {view.GuidePoints.Count} 点");
        Duo(inspector,Wrap("绘制走向",()=>{traceMode=!traceMode;boxMode=false;RefreshPanel();},traceMode),
            Wrap("清除路径",()=>{view.GuidePoints.Clear();Refresh();}));
        var width=Numeric(inspector,"路径宽度",.12f,"trace.width");
        Vector3[] PathPoints()=>view.GuidePoints.Select(x=>x.P).ToArray();
        Duo(inspector,Wrap("圆截面扫掠",()=>Edit(()=>model.AddTube(PathPoints(),width()/2),"已沿路径扫掠。")),
            Wrap("沿线阵列",()=>Edit(()=>model.RepeatPath(FaceSelection(),PathPoints()),"已沿路径复制选区。")));
        Section(inspector,"引导重拓扑");
        inspector.Children.Add(Note("在高模上单击描点，追加投影面带，绿色线框显示低模。结束后可继续焊接边界。"));
        Duo(inspector,Wrap("追加面带",()=>
        {
            var low=view.Cage?.Clone()??new ModelDocument{Bones=[..model.Bones],Clips=model.Clips.Select(c=>c.Clone()).ToList(),Materials=[..model.Materials]};
            low.TraceQuads(model,view.GuidePoints,width());low.Validate();
            view.Cage=low;view.GuidePoints.Clear();Refresh();
        }),Wrap("清除低模",()=>{view.Cage=null;Refresh();}));
        if(view.Cage is {} result)inspector.Children.Add(Wrap($"使用低模   ·   {result.FaceCount} 面",()=>
        {
            highSurface=model.Clone();Edit(()=>{model=result;view.ClearTools();},"已保留高模用于烘焙。");
            view.Cage=null;traceMode=false;view.GuidePoints.Clear();Refresh();
        },true));
        inspector.Children.Add(Wrap("减面并保留原始高模",()=>
        {
            highSurface=model.Clone();ApplyOperation("decimate",.5f);
        }));
    }
}
