using System.Numerics;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Media;
using static CuiGuang.Editor.Kit;
using Point=System.Windows.Point;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelDocument
{
    internal sealed class Charts(int size)
    {
        public readonly int[] Faces=Enumerable.Repeat(-1,size*size).ToArray();
        public readonly Vector2[] Params=new Vector2[size*size];
        public readonly HashSet<int> Overlap=[];
        public int Degenerate;
    }
    public Charts RasterUv(int size,int slot=-1)
    {
        var charts=new Charts(size);long work=0;
        for(int f=0;f<FaceCount;f++)
        {
            if(slot>=0 && FaceMaterials[f]!=slot)continue;
            var a=UV[Indices[3*f]]*size;var b=UV[Indices[3*f+1]]*size;var c=UV[Indices[3*f+2]]*size;
            var min=Vector2.Max(Vector2.Min(a,Vector2.Min(b,c)),Vector2.Zero);
            var max=Vector2.Min(Vector2.Max(a,Vector2.Max(b,c)),new(size-1));
            b-=a;c-=a;
            float det=b.X*c.Y-b.Y*c.X;
            if(!float.IsFinite(det)||Math.Abs(det)<1e-7f){charts.Degenerate++;continue;}
            if(min.X>size||min.Y>size||max.X<0||max.Y<0)continue;
            work+=(long)((int)max.X-(int)min.X+1)*((int)max.Y-(int)min.Y+1);
            if(work>64000000)throw new InvalidDataException("UV 重叠密集，请先分岛展开。");
            for(int y=(int)min.Y;y<=max.Y;y++)for(int x=(int)min.X;x<=max.X;x++)
            {
                var p=new Vector2(x+.501f,y+.497f)-a;
                float u=(p.X*c.Y-p.Y*c.X)/det,v=(b.X*p.Y-b.Y*p.X)/det;
                if(u<0||v<0||u+v>1)continue;
                int index=y*size+x;
                if(charts.Faces[index]>=0 && Math.Min(Math.Min(u,v),1-u-v)>1e-6f)
                {charts.Overlap.Add(f);charts.Overlap.Add(charts.Faces[index]);}
                charts.Faces[index]=f;charts.Params[index]=new(u,v);
            }
        }
        return charts;
    }
    public float AreaRatio(int face)
    {
        var a=UV[Indices[3*face]];var b=UV[Indices[3*face+1]]-a;var c=UV[Indices[3*face+2]]-a;
        return MathF.Sqrt(MathF.Abs(b.X*c.Y-b.Y*c.X)/Math.Max(1e-15f,Cross(face).Length()));
    }
    public void MatchDensity(float factor)
    {
        if(!float.IsFinite(factor)||factor<=0)throw new InvalidOperationException("请指定正的像素密度。");
        foreach(var island in Parts())
        {
            var ids=Corners(island.ToArray());
            var middle=ids.Aggregate(Vector2.Zero,(sum,i)=>sum+UV[i])/ids.Count;
            double world=0,tex=0;
            foreach(int face in island){var a=Cross(face).Length();world+=a;tex+=a*Math.Pow(AreaRatio(face),2);}
            if(tex<=1e-15 || world<=1e-15)continue;
            float ratio=factor*(float)Math.Sqrt(world/tex);
            foreach(int i in ids)UV[i]=middle+(UV[i]-middle)*ratio;
        }
    }
    // A small read-only triangle hierarchy shared by normal projection and AO rays.
    sealed class BakeTree
    {
        sealed record Node(Vector3 Min,Vector3 Max,int Start,int End,Node? Left,Node? Right);
        readonly ModelDocument source;
        readonly Node root;
        readonly int[] order;
        public BakeTree(ModelDocument doc)
        {
            source=doc;order=Enumerable.Range(0,doc.FaceCount).ToArray();
            var centers=order.Select(f=>(P(f,0)+P(f,1)+P(f,2))/3).ToArray();
            var cmp=Enumerable.Range(0,3).Select(k=>Comparer<int>.Create((a,b)=>centers[a][k].CompareTo(centers[b][k]))).ToArray();
            Node Build(int start,int end)
            {
                var min=new Vector3(float.PositiveInfinity);var max=-min;
                for(int i=start;i<end;i++)for(int k=0;k<3;k++){var p=P(order[i],k);min=Vector3.Min(min,p);max=Vector3.Max(max,p);}
                if(end-start<=8)return new(min,max,start,end,null,null);
                var d=max-min;int axis=d.X>d.Y?0:1;if(d.Z>d[axis])axis=2;
                Array.Sort(order,start,end-start,cmp[axis]);
                int mid=(start+end)/2;
                return new(min,max,start,end,Build(start,mid),Build(mid,end));
            }
            root=Build(0,order.Length);
        }
        Vector3 P(int f,int k)=>source.Vertices[source.Indices[3*f+k]];
        public int Hit(Vector3 origin,Vector3 dir,float far,out float distance)
        {
            int best=-1;
            void Visit(Node node)
            {
                float lo=0,hi=far;
                for(int k=0;k<3;k++)
                {
                    if(Math.Abs(dir[k])<1e-10f){if(origin[k]<node.Min[k]||origin[k]>node.Max[k])return;continue;}
                    float a=(node.Min[k]-origin[k])/dir[k],b=(node.Max[k]-origin[k])/dir[k];
                    lo=Math.Max(lo,Math.Min(a,b));hi=Math.Min(hi,Math.Max(a,b));if(hi<lo)return;
                }
                if(node.Left!=null){Visit(node.Left);Visit(node.Right!);return;}
                for(int i=node.Start;i<node.End;i++)
                {
                    int f=order[i];var a=P(f,0);var e=P(f,1)-a;var h=P(f,2)-a;
                    var p=Vector3.Cross(dir,h);float det=Vector3.Dot(e,p);
                    if(Math.Abs(det)<1e-12f)continue;
                    var offset=origin-a;
                    float u=Vector3.Dot(offset,p)/det;if(u<0||u>1)continue;
                    var q=Vector3.Cross(offset,e);float v=Vector3.Dot(dir,q)/det;
                    if(v<0||v+u>1)continue;
                    float t=Vector3.Dot(h,q)/det;if(t<=0||t>=far)continue;
                    best=f;far=t;
                }
            }
            Visit(root);distance=far;return best;
        }
    }
    public ModelMaterial BakeSurface(ModelDocument high,int slot,int size=256)
    {
        var chart=RasterUv(size,slot);
        if(chart.Overlap.Count>0)throw new InvalidOperationException("当前材质 UV 重叠，请先使用智能展开。");
        var tree=new BakeTree(high);
        var length=(Vertices.Aggregate(Vector3.Max)-Vertices.Aggregate(Vector3.Min)).Length();
        float reach=length*.1f;
        var normal=new byte[size*size*4];var ao=new byte[normal.Length];int hits=0;
        Parallel.For(0,chart.Faces.Length,new ParallelOptions{MaxDegreeOfParallelism=4},pixel=>
        {
            int f=chart.Faces[pixel],i=pixel*4;
            normal[i]=normal[i+3]=255;normal[i+1]=normal[i+2]=128;
            ao[i]=ao[i+1]=ao[i+2]=ao[i+3]=255;
            if(f<0)return;
            var uv=chart.Params[pixel];
            int a=Indices[f*3],b=Indices[f*3+1],c=Indices[f*3+2];
            var u=Vertices[b]-Vertices[a];var v=Vertices[c]-Vertices[a];
            var pos=Vertices[a]+u*uv.X+v*uv.Y;
            var n=FaceNormal(f);var origin=pos+n*reach;
            int target=tree.Hit(origin,-n,reach*2,out float depth);
            if(target<0)return;
            var hit=origin-n*depth;
            var detail=high.FaceNormal(target);if(Vector3.Dot(detail,n)<0)detail=-detail;
            var s=UV[b]-UV[a];var t=UV[c]-UV[a];var sign=Math.Sign(s.X*t.Y-s.Y*t.X);
            var tangent=Vector3.Normalize((t.Y*u-s.Y*v)*sign);
            var side=Vector3.Cross(n,tangent)*sign;
            normal[i]=SurfacePaint.Unit(.5f+.5f*Vector3.Dot(n,detail));
            normal[i+1]=SurfacePaint.Unit(.5f+.5f*Vector3.Dot(side,detail));
            normal[i+2]=SurfacePaint.Unit(.5f+.5f*Vector3.Dot(tangent,detail));
            int blocked=0;
            for(int j=0;j<8;j++)
            {
                float angle=j*2.39996f;
                var d=Vector3.Normalize(detail*(.35f+j*.12f)+tangent*MathF.Cos(angle)+side*MathF.Sin(angle));
                if(Vector3.Dot(d,detail)>0 && tree.Hit(hit+detail*reach*.001f,d,reach,out _)>=0)blocked++;
            }
            ao[i]=ao[i+1]=ao[i+2]=(byte)(255-28*blocked);
            System.Threading.Interlocked.Increment(ref hits);
        });
        if(hits==0)throw new InvalidOperationException("投射未命中。检查高低模对齐和 UV。");
        return Materials[slot] with{Normal=ModelTexture.Encode(new("细节法线",size,size,normal)),
            Occlusion=ModelTexture.Encode(new("环境遮蔽",size,size,ao))};
    }
}

internal sealed partial class ModelStudio
{
    int bakeSize=256;
    bool uvHeat;
    HashSet<int> uvConflicts=[];
    void BakePanel()
    {
        Section(inspector,$"法线与环境遮蔽  ·  {bakeSize}²");
        inspector.Children.Add(Wrap("烘焙尺寸 ▾",()=>Pop(new[]{256,512,1024,2048}.Select(k=>(k+"²",(Action)(()=>{bakeSize=k;RefreshPanel();}))).ToArray())));
        void Bake(bool external,bool retained=false)
        {
            string? file=null;
            if(external)
            {
                var dlg=new OpenFileDialog{InitialDirectory=assets,Filter="对齐的高模|*.glb;*.gltf;*.fbx;*.obj"};
                if(dlg.ShowDialog(this)!=true)return;
                file=dlg.FileName;
            }
            _=BlockUi("正在投射高模和采样遮蔽…",async ()=>
            {
                var result=await Task.Run(()=>
                {
                    using var source=file==null?null:new ModelSource(file);
                    return model.BakeSurface(source?.Load(true)??(retained?highSurface!:model),activeSlot,bakeSize);
                });
                ChangeMaterial(result);
            });
        }
        Duo(inspector,Wrap("自身烘焙",()=>Bake(false)),Wrap("选择高模…",()=>Bake(true)));
        if(highSurface!=null)inspector.Children.Add(Wrap("从保留的高模投射",()=>Bake(false,true)));
    }
    void UvDiagnostics()
    {
        Duo(inspector,Wrap("面积拉伸热图",()=>{uvHeat=!uvHeat;RefreshPanel();},uvHeat),Wrap("检查 UV 重叠",()=>
        {
            var chart=model.RasterUv(384);uvConflicts=chart.Overlap;RefreshPanel();
            Tell($"UV 检测 · {chart.Overlap.Count} 个面重叠，{chart.Degenerate} 个面退化。单击岛可选取。");
        },uvConflicts.Count>0));
        var density=Numeric(inspector,"像素 / 单位",256,"UV.density");
        inspector.Children.Add(Wrap("按 1024 贴图统一密度",()=>Edit(()=>model.MatchDensity(density()/1024),"已调整岛密度，请检查边界与重叠。")));
    }
    void PickIsland(Point p,double size)
    {
        int face=model.RasterUv((int)size).Faces[Math.Clamp((int)p.Y,0,(int)size-1)*(int)size+Math.Clamp((int)p.X,0,(int)size-1)];
        if(face<0||view.Hidden.Contains(face))return;
        view.ClearSelection();pointMode=edgeMode=view.PartMode=false;
        view.Faces.UnionWith(model.PartFaces(face));view.SelectFace(face);Refresh();
    }
    void Heat(DrawingContext dc,Func<int,Point> at)
    {
        if(!uvHeat && uvConflicts.Count==0)return;
        var mean=Enumerable.Range(0,model.FaceCount).Select(model.AreaRatio).DefaultIfEmpty().Average();
        for(int f=0;f<model.FaceCount;f++)
        {
            if(view.Hidden.Contains(f))continue;
            var ratio=model.AreaRatio(f)/Math.Max(1e-7f,mean);
            if(!uvHeat&&!uvConflicts.Contains(f))continue;
            string color=uvConflicts.Contains(f)?"#DEFF2766":ratio>1.35?"#A6FF9740":ratio<.7?"#AE426BD9":"#8837CA92";
            var g=new StreamGeometry();
            using(var path=g.Open())
            {
                path.BeginFigure(at(model.Indices[3*f]),true,true);
                path.LineTo(at(model.Indices[3*f+1]),true,false);path.LineTo(at(model.Indices[3*f+2]),true,false);
            }
            dc.DrawGeometry(B(color),null,g);
        }
    }
}
