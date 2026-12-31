using CuiGuang.Core;
using System.Numerics;
using static System.MathF;

public sealed class CookMesh
{
    sealed class Batch
    {
        public readonly List<Vertex> v=[];
        public readonly List<int> i=[];
        public void Link(int a,int b,int c,int d)
        {
            i.Add(a); i.Add(b); i.Add(c);
            i.Add(a); i.Add(c); i.Add(d);
        }
    }
    readonly Dictionary<Material,Batch> batches=[];
    Batch Use(Material mat)
    {
        if(!batches.TryGetValue(mat,out var batch)) batches.Add(mat,batch=new Batch());
        return batch;
    }
    public Material Mat(string name, float rough=.42f,float metal=0,float glow=0,int kind=0)=>new(name,rough,metal,glow,kind);
    static Vector4 Tint(int c) => new(((c>>16)&255)/255f,((c>>8)&255)/255f,(c&255)/255f,1);
    static Vector3 Safe(Vector3 p)=> p.LengthSquared()<1e-14f ? Vector3.UnitY:Vector3.Normalize(p);
    static Vector3 Perp(Vector3 v)=>Safe(Vector3.Cross(v,Abs(v.Y)>.88f?Vector3.UnitZ:Vector3.UnitY));
    public void Tri(Material mat,int rgb,Vector3 a,Vector3 b,Vector3 c)
    {
        var t=Use(mat);var n=Safe(Vector3.Cross(b-a,c-a));
        var color=Tint(rgb);
        foreach(var p in new[]{a,b,c}) { t.i.Add(t.v.Count);t.v.Add(new(p,n,color,default)); }
    }
    public void Quad(Material mat,int rgb,Vector3 a,Vector3 b,Vector3 c,Vector3 d)
    {
        Tri(mat,rgb,a,b,c);Tri(mat,rgb,a,c,d);
    }
    public void Ball(Material mat,int rgb,Vector3 center,Vector3 radii,Quaternion rot=default,int sides=24,int rings=14)
    {
        if(rot==default)rot=Quaternion.Identity;
        var t=Use(mat);var c=Tint(rgb);
        sides=Math.Max(3,sides); rings=Math.Max(2,rings);
        var inv=Vector3.One/Vector3.Max(Vector3.Abs(radii),new(.00001f));
        for(int y=0;y<=rings;y++)
        {
            float f=PI*y/rings;
            for(int x=0;x<=sides;x++)
            {
                float a=Tau*x/sides;
                var n=new Vector3(Sin(f)*Cos(a),Cos(f),Sin(f)*Sin(a));
                var p=center+Vector3.Transform(n*radii,rot);
                int k=t.v.Count;
                t.v.Add(new(p,Vector3.Transform(Safe(n*inv),rot),c,new((float)x/sides,(float)y/rings)));
                if(x>0&&y>0)t.Link(k-sides-2,k-sides-1,k,k-1);
            }
        }
    }
    public void Box(Material mat,int rgb,Vector3 center,Vector3 size,float bevel=0,Quaternion rot=default)
    {
        var t=Use(mat);var c=Tint(rgb);
        if(rot==default)rot=Quaternion.Identity;
        var half=Vector3.Abs(size)*.5f;
        float r=ClampRadius(bevel,half);
        var inner=half-new Vector3(r);
        int count=r>0?5:1;
        float At(int i,float h) => count==1 ? (2*i-1)*h : i switch
           { 0=>-h,1=>-h+.6f*r,2=>-h+r,3=>h-r,4=>h-.6f*r,_=>h };
        for(int axis=0;axis<3;axis++)for(int s=-1;s<=1;s+=2)
        {
            int a=(axis+1)%3,b=(axis+2)%3;
            for(int y=0;y<=count;y++)for(int x=0;x<=count;x++)
            {
                Vector3 q=default,n=default;
                q[axis]=s*half[axis];q[a]=At(x,half[a]);q[b]=At(y,half[b]);n[axis]=s;
                if(r>0){var core=Vector3.Clamp(q,-inner,inner); n=Safe(q-core); q=core+n*r;}
                int k=t.v.Count;
                t.v.Add(new(center+Vector3.Transform(q,rot),Vector3.Transform(n,rot),c,new(q[a],q[b])));
                if(x>0&&y>0)t.Link(k-count-2,k-count-1,k,k-1);
            }
        }
        static float ClampRadius(float requested,Vector3 half)=>Math.Max(0,Math.Min(requested,Math.Min(half.X,Math.Min(half.Y,half.Z))*.997f));
    }
    public void Rod(Material mat,int rgb,Vector3 a,Vector3 b,float radius,int sides=20,float endRadius=-1)
    {
        var t=Use(mat);var c=Tint(rgb);var dir=Safe(b-a); var u=Perp(dir);var v=Vector3.Cross(dir,u);
        if(endRadius<0)endRadius=radius;
        float slope=(radius-endRadius)/Math.Max(.0001f,(b-a).Length());
        var last=radius*u;var last2=endRadius*u;
        int rim=0;
        for(int i=0;i<=sides;i++)
        {
            var w=Cos(Tau*i/sides)*u+Sin(Tau*i/sides)*v;
            int k=t.v.Count;
            var norm=Safe(w+dir*slope);
            t.v.Add(new(a+radius*w,norm,c,default));t.v.Add(new(b+endRadius*w,norm,c,default));
            if(i>0) { t.Link(rim,rim+1,k+1,k); Tri(mat,rgb,a,a+last,a+radius*w);Tri(mat,rgb,b,b+endRadius*w,b+last2); }
            rim=k;last=w*radius;last2=w*endRadius;
        }
    }
    public void Torus(Material mat,int rgb,Vector3 center,Vector3 axis,float radius,float tube,int sides=40,int rings=10)
    {
        var ax=Safe(axis);var u=Perp(ax); var v=Vector3.Cross(ax,u);var t=Use(mat);var c=Tint(rgb);
        for(int i=0;i<=sides;i++)for(int j=0;j<=rings;j++)
        {
            var fp=Cos(Tau*i/sides)*u+Sin(Tau*i/sides)*v;
            float a=Tau*j/rings;
            var n=Cos(a)*fp+Sin(a)*ax;
            int k=t.v.Count;
            t.v.Add(new(center+fp*radius+tube*n,n,c,default));
            if(i>0&&j>0)t.Link(k-rings-2,k-rings-1,k,k-1);
        }
    }
    public void Tube(Material mat,int rgb,Vector3[] points,float radius,int sides=12)
    {
        if(points.Length<2) return;
        var t=Use(mat);var c=Tint(rgb);var prev=Perp(Safe(points[1]-points[0]));
        for(int j=0;j<points.Length;j++)
        {
            var tangent=Safe(points[Math.Min(points.Length-1,j+1)]-points[Math.Max(0,j-1)]);
            var v=Safe(Vector3.Cross(tangent,prev));var u=prev=Safe(Vector3.Cross(v,tangent));
            for(int i=0;i<=sides;i++)
            {
                var n=Cos(Tau*i/sides)*u+Sin(Tau*i/sides)*v;
                int k=t.v.Count;
                t.v.Add(new(points[j]+radius*n,n,c,default));
                if(i>0&&j>0)t.Link(k-sides-2,k-sides-1,k,k-1);
            }
        }
    }
    public void Spin(Material mat,int rgb,Vector3 center,(float radius,float y)[] profile,int steps=64)
    {
        var b=Use(mat);var c=Tint(rgb);
        for (int j=0;j<profile.Length;j++)
        {
            var a=profile[Math.Max(0,j-1)];var z=profile[Math.Min(profile.Length-1,j+1)];
            var (r,h)=profile[j];
            for (int i=0;i<=steps;i++)
            {
                var dir=new Vector3(Cos(Tau*i/steps),0,Sin(Tau*i/steps));
                var n=Safe(dir*(z.y-a.y)-Vector3.UnitY*(z.radius-a.radius));
                int k=b.v.Count;
                b.v.Add(new(center+r*dir+h*Vector3.UnitY,n,c,default));
                if(i>0&&j>0)b.Link(k-steps-2,k-steps-1,k,k-1);
            }
        }
    }
    public GameObject Build(string name)
    {
        var obj=new GameObject(name);
        foreach(var (mat,batch) in batches)
            if(batch.i.Count>0) obj.Meshes.Add(new Mesh(batch.v.ToArray(),batch.i.ToArray(),mat));
        return obj;
    }
}
