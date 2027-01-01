using System.Numerics;
using System.Windows.Controls;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelDocument
{
    public HashSet<int> Mask {get;set;}=[];
    public void ShapeStroke(Vector3 point,Vector3 delta,float radius,float power,string brush,bool mirrored)
    {
        var hits=Brush(point,radius,power,mirrored);
        if(brush=="mask")
        {
            foreach(var (i,_) in hits)if(power>0)Mask.Add(i);else Mask.Remove(i);
            return;
        }
        hits.RemoveAll(h=>Mask.Contains(h.Id));
        if(hits.Count==0)return;
        var normals=Normals();
        var n=normals[hits.MaxBy(h=>h.Falloff).Id];
        foreach(var (i,falloff) in hits)
        {
            var p=Vertices[i];var center=point;var move=delta;var normal=n;
            if(mirrored && point.X*p.X<0){center.X=-point.X;move.X=-delta.X;normal.X=-n.X;}
            float distance=Vector3.Dot(center-p,normal);
            if(brush=="clay")
            {
                distance+=radius*.12f*Math.Sign(power);
                distance=power>0?Math.Max(0,distance):Math.Min(0,distance);
            }
            var d=(brush=="grab"?move:normal*distance)*Math.Abs(power)*falloff;
            if(mirrored && Math.Abs(p.X)<1e-6f)d.X=0;
            MoveVertex(i,d);
        }
    }

    // Bisect selected edges on ALL incident triangles, including neighbours
    // just outside the stroke, to avoid T-junctions on the brush boundary.
    public void RefineBrush(Vector3 center,float radius,bool mirror)
    {
        var target=new HashSet<(int,int)>();
        float max=radius*radius*.16f;
        bool Near(Vector3 p)
        {
            if(mirror)p.X=MathF.CopySign(p.X,center.X);
            return Vector3.DistanceSquared(center,p)<radius*radius;
        }
        for(int f=0;f<FaceCount;f++)
        {
            int a=Indices[3*f],b=Indices[3*f+1],c=Indices[3*f+2];
            if(!Near(Vertices[a])&&!Near(Vertices[b])&&!Near(Vertices[c])&&!Near((Vertices[a]+Vertices[b]+Vertices[c])/3))continue;
            int x=-1,y=-1;float longest=max;
            for(int k=0;k<3;k++)
            {
                int i=Indices[f*3+k],j=Indices[f*3+(k+1)%3];float dist=Vector3.DistanceSquared(Vertices[i],Vertices[j]);
                if(dist>longest && !Mask.Contains(i) && !Mask.Contains(j)){x=i;y=j;longest=dist;}
            }
            if(x>=0)target.Add(Edge(x,y));
        }
        if(target.Count==0)return;
        var splits=new Dictionary<(int,int),int>();
        int oldCount=FaceCount;
        for(int f=0;f<oldCount;f++)
        {
            bool first=true;
            void Divide(int a,int b,int c)
            {
                if(target.Contains(Edge(a,b))){Split(a,b,c);return;}
                if(target.Contains(Edge(b,c))){Split(b,c,a);return;}
                if(target.Contains(Edge(c,a))){Split(c,a,b);return;}
                if(first){Indices[f*3]=a;Indices[f*3+1]=b;Indices[f*3+2]=c;first=false;}
                else{CheckSize(Vertices.Count,FaceCount+1);Indices.AddRange([a,b,c]);FaceMaterials.Add(FaceMaterials[f]);}
            }
            void Split(int a,int b,int c)
            {
                if(!splits.TryGetValue(Edge(a,b),out int m))
                {
                    m=Vertices.Count;CheckSize(m+1,FaceCount);
                    Vertices.Add((Vertices[a]+Vertices[b])*.5f);UV.Add((UV[a]+UV[b])*.5f);Weights.Add(ModelWeight.Midpoint(Weights[a],Weights[b]));
                    splits[Edge(a,b)]=m;
                }
                Divide(a,m,c);Divide(m,b,c);
            }
            Divide(Indices[f*3],Indices[f*3+1],Indices[f*3+2]);
        }
        Quads.RemoveAll(q=>!q.Valid(this));
    }

    // Sample solid interiors along +Z using odd/even crossings. Shared lattice
    // corners produce welded quads; the optional smoothing pass relaxes steps.
    public ModelDocument VoxelSurface(int resolution,bool relax)
    {
        if(Vertices.Count==0 || Bones.Count!=0 || resolution is <8 or >64)
            throw new InvalidOperationException("体素重建适用于未绑骨的封闭体，分辨率为 8 至 64。");
        var lo=Vertices.Aggregate(Vector3.Min);var hi=Vertices.Aggregate(Vector3.Max);
        var size=hi-lo;float step=Math.Max(Math.Max(size.X,size.Y),size.Z)/resolution;
        if(!(step>1e-7f))throw new InvalidDataException("网格过小。");
        int n=resolution;
        var solid=new bool[n,n,n];var bvh=new BakeTree(this);
        for(int x=0;x<n;x++)for(int y=0;y<n;y++)
        {
            var o=lo+new Vector3(x+.5001f,y+.4997f,-1)*step;
            int previous=-1;
            for(int j=0;j<=n*4;j++)
            {
                if(bvh.Hit(o,Vector3.UnitZ,step*(n+2),out float d)<0)break;
                o.Z+=d;
                int z=Math.Clamp((int)MathF.Round((o.Z-lo.Z)/step),0,n);
                if(previous<0)previous=z;
                else{for(int k=previous;k<z;k++)solid[x,y,k]=true;previous=-1;}
                o.Z+=step*.0002f;
            }
            if(previous>=0)throw new InvalidOperationException("网格存在开口或相交面，无法确定体素内部。");
        }
        var m=new ModelDocument{Materials=[..Materials]};
        var map=new Dictionary<Vector3,int>();
        int V(Vector3 p)
        {
            if(map.TryGetValue(p,out var id))return id;
            id=map.Count;CheckSize(id+1,m.FaceCount);map.Add(p,id);
            m.Vertices.Add(lo+p*step);m.UV.Add(new(p.X/n,p.Y/n));m.Weights.Add(ModelWeight.Rigid(0));return id;
        }
        Vector3[] axes=[Vector3.UnitX,Vector3.UnitY,Vector3.UnitZ];
        for(int x=0;x<n;x++)for(int y=0;y<n;y++)for(int z=0;z<n;z++)
        {
            if(!solid[x,y,z])continue;
            var pt=new Vector3(x,y,z);
            for(int axis=0;axis<3;axis++)for(int sign=-1;sign<=1;sign+=2)
            {
                var other=pt+axes[axis]*sign;
                if(other[axis]>=0&&other[axis]<n&&solid[(int)other.X,(int)other.Y,(int)other.Z])continue;
                var p=sign>0?other:pt;var u=axes[(axis+1)%3];var v=axes[(axis+2)%3];
                if(sign<0)(u,v)=(v,u);
                int a=V(p),b=V(p+u),c=V(p+u+v),d=V(p+v),f=m.FaceCount;
                CheckSize(map.Count,f+2);
                m.Quads.Add(new(f,f+1,a,b,c,d));m.Indices.AddRange([a,b,c,a,c,d]);m.FaceMaterials.AddRange([0,0]);
            }
        }
        if(m.FaceCount==0)throw new InvalidOperationException("没有识别到封闭体，请增加分辨率。");
        if(relax)
        {
            var edges=m.QuadSides().Keys;
            for(int j=0;j<3;j++)
            {
                var sums=new Vector3[map.Count];var counts=new int[map.Count];
                foreach(var (a,b) in edges){sums[a]+=m.Vertices[b];counts[a]++;sums[b]+=m.Vertices[a];counts[b]++;}
                for(int i=0;i<map.Count;i++)m.Vertices[i]=Vector3.Lerp(m.Vertices[i],sums[i]/counts[i],.48f);
            }
        }
        m.Validate();return m;
    }
}

internal sealed partial class ModelStudio
{
    bool dynamicBrush;
    Vector3? strokeOrigin;
    int voxelSize=24;
    void SculptDetail()
    {
        Duo(actions,Wrap("抓取",()=>{brush="grab";RefreshPanel();},brush=="grab"),Wrap("粘土",()=>{brush="clay";RefreshPanel();},brush=="clay"));
        Duo(actions,Wrap("压平",()=>{brush="flatten";RefreshPanel();},brush=="flatten"),Wrap("遮罩",()=>{brush="mask";RefreshPanel();},brush=="mask"));
        Duo(actions,Wrap("反选遮罩",()=>Edit(()=>model.Mask=Enumerable.Range(0,model.Vertices.Count).Except(model.Mask).ToHashSet(),"已反选遮罩。")),
            Wrap("清除遮罩",()=>Edit(()=>model.Mask.Clear(),"已清除遮罩。")));
        actions.Children.Add(Wrap("动态细分",()=>{dynamicBrush=!dynamicBrush;RefreshPanel();},dynamicBrush));
        Section(inspector,"体素重建  ·  静态模型");
        Range(inspector,"网格分辨率",voxelSize,8,64,x=>voxelSize=(int)Math.Round(x));
        void Remesh(bool smooth)
        {
            if(expressions!=null)throw new InvalidOperationException("重建会改变拓扑，请先另存表情，并在独立模型上操作。");
            _=BlockUi("正在重建体素表面…",async ()=>
            {
                var result=await Task.Run(()=>model.VoxelSurface(voxelSize,smooth));
                Edit(()=>{model=result;view.ClearTools();activeSlot=0;},"已生成四边面，请重新展开 UV。");
            });
        }
        Duo(inspector,Wrap("体素重建",()=>Remesh(false)),Wrap("平滑重拓扑",()=>Remesh(true)));
        inspector.Children.Add(Note("使用封闭网格。重建会合并部件、使用首个材质并重置 UV，可撤销。动态细分改变顶点数量。"));
    }
}
