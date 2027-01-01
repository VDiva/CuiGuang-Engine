using System.Numerics;

namespace CuiGuang.StudioBridge.Modeling;

// Built only for binding and explicit fit/diagnostic commands, never per frame.
internal sealed class WardrobeSurface
{
    internal readonly record struct Hit(int Face, Vector3 Point, Vector3 Normal, Vector3 Barycentric);
    sealed record Node(Vector3 Min,Vector3 Max,int Start,int End,Node? Left=null,Node? Right=null);
    readonly IReadOnlyList<Vector3> points;
    readonly IReadOnlyList<int> indices;
    readonly int[] order;
    readonly Node root;

    public WardrobeSurface(IReadOnlyList<Vector3> points,IReadOnlyList<int> indices)
    {
        this.points=points;
        this.indices=indices;
        if(indices.Count<3)throw new InvalidOperationException("请先创建有表面的模型。");
        order=Enumerable.Range(0,indices.Count/3).ToArray();
        var centers=new Vector3[order.Length];
        foreach(int f in order)
        {
            var (a,b,c)=Triangle(f);
            centers[f]=(a+b+c)/3;
        }
        Node Build(int start,int end)
        {
            var min=new Vector3(float.PositiveInfinity);var max=-min;
            for(int i=start;i<end;i++)
            {
                var (a,b,c)=Triangle(order[i]);
                min=Vector3.Min(min,Vector3.Min(a,Vector3.Min(b,c)));
                max=Vector3.Max(max,Vector3.Max(a,Vector3.Max(b,c)));
            }
            if(end-start<=8)return new(min,max,start,end);
            var size=max-min;
            int axis=size.X>=size.Y && size.X>=size.Z ? 0 : size.Y>=size.Z?1:2;
            int mid=start;
            float split=(max[axis]+min[axis])*.5f;
            for(int i=start;i<end;i++)
                if(centers[order[i]][axis]<split)
                {
                    (order[i],order[mid])=(order[mid],order[i]);
                    mid++;
                }
            if(Math.Min(mid-start,end-mid)<(end-start)/8)
            {
                Array.Sort(order,start,end-start,Comparer<int>.Create((i,j)=>centers[i][axis].CompareTo(centers[j][axis])));
                mid=(start+end)/2;
            }
            return new(min,max,start,end,Build(start,mid),Build(mid,end));
        }
        root=Build(0,order.Length);
    }

    (Vector3,Vector3,Vector3) Triangle(int f)=>
        (points[indices[f*3]],points[indices[f*3+1]],points[indices[f*3+2]]);

    static Vector3 Closest(Vector3 p,Vector3 a,Vector3 b,Vector3 c)
    {
        var ab=b-a;var ac=c-a;var ap=p-a;
        float d1=Vector3.Dot(ab,ap),d2=Vector3.Dot(ac,ap);
        if(d1<=0 && d2<=0)return Vector3.UnitX;
        var bp=p-b;
        float d3=Vector3.Dot(ab,bp),d4=Vector3.Dot(ac,bp);
        if(d3>=0 && d4<=d3)return Vector3.UnitY;
        float vc=d1*d4-d3*d2;
        if(vc<=0 && d1>=0 && d3<=0 && d1>d3)
            return Vector3.Lerp(Vector3.UnitX,Vector3.UnitY,d1/(d1-d3));
        var cp=p-c;
        float d5=Vector3.Dot(ab,cp),d6=Vector3.Dot(ac,cp);
        if(d6>=0 && d5<=d6)return Vector3.UnitZ;
        float vb=d5*d2-d1*d6;
        if(vb<=0 && d2>=0 && d6<=0 && d2>d6)
            return Vector3.Lerp(Vector3.UnitX,Vector3.UnitZ,d2/(d2-d6));
        float va=d3*d6-d5*d4;
        if(va<=0 && d4>=d3 && d5>=d6 && d4-d3+d5-d6>0)
            return Vector3.Lerp(Vector3.UnitY,Vector3.UnitZ,(d4-d3)/(d4-d3+d5-d6));
        float denom=va+vb+vc;
        return denom<=0?Vector3.UnitX:new Vector3(va,vb,vc)/denom;
    }

    public Hit Nearest(Vector3 p)
    {
        float best=float.PositiveInfinity;
        Hit result=new(-1,default,default,default);
        float Distance(Node n)=>Vector3.DistanceSquared(p,Vector3.Clamp(p,n.Min,n.Max));
        void Visit(Node n)
        {
            if(n.Left is {} l && n.Right is {} r)
            {
                float dl=Distance(l),dr=Distance(r);
                if(dl>dr){(l,r)=(r,l);(dl,dr)=(dr,dl);}
                if(dl<best)Visit(l);
                if(dr<best)Visit(r);
                return;
            }
            for(int i=n.Start;i<n.End;i++)
            {
                int f=order[i];
                var (a,b,c)=Triangle(f);
                var normal=Vector3.Cross(b-a,c-a);
                if(normal.LengthSquared()<=1e-30f)continue;
                var bary=Closest(p,a,b,c);
                var q=bary.X*a+bary.Y*b+bary.Z*c;
                float dist=Vector3.DistanceSquared(q,p);
                if(!(dist<best))continue;
                best=dist;
                result=new(f,q,Vector3.Normalize(normal),bary);
            }
        }
        Visit(root);
        if(result.Face<0)throw new InvalidOperationException("无法找到有效表面，请检查重叠顶点和退化三角形。");
        return result;
    }

    // Endpoint contact is not a penetration. Test edges in both directions to
    // catch a coarse sleeve piercing the arm even when all vertices are outside.
    static bool Cross(Vector3 start,Vector3 end,Vector3 a,Vector3 b,Vector3 c)
    {
        var delta=end-start;var ab=b-a;var ac=c-a;
        var q=Vector3.Cross(delta,ac);
        float det=Vector3.Dot(ab,q);
        if(Math.Abs(det)<1e-20f)return false;
        var s=start-a;
        float u=Vector3.Dot(s,q)/det;
        if(u<0 || u>1)return false;
        var r=Vector3.Cross(s,ab);
        float v=Vector3.Dot(delta,r)/det;
        if(v<0 || u+v>1)return false;
        float t=Vector3.Dot(ac,r)/det;
        return t>1e-5f && t<1-1e-5f;
    }

    public bool Intersects(Vector3 a,Vector3 b,Vector3 c)
    {
        var min=Vector3.Min(a,Vector3.Min(b,c));var max=Vector3.Max(a,Vector3.Max(b,c));
        bool Visit(Node n)
        {
            if(n.Min.X>max.X || n.Min.Y>max.Y || n.Min.Z>max.Z ||
               n.Max.X<min.X || n.Max.Y<min.Y || n.Max.Z<min.Z)return false;
            if(n.Left is {} l && n.Right is {} r)return Visit(l) || Visit(r);
            for(int i=n.Start;i<n.End;i++)
            {
                var (x,y,z)=Triangle(order[i]);
                if(Cross(a,b,x,y,z) || Cross(b,c,x,y,z) || Cross(c,a,x,y,z) ||
                   Cross(x,y,a,b,c) || Cross(y,z,a,b,c) || Cross(z,x,a,b,c))return true;
            }
            return false;
        }
        return Visit(root);
    }
}
