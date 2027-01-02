using System.Numerics;
using System.Text.Json.Serialization;

namespace CuiGuang.Core;

/// <summary>Local, uniform cells. One signed distance per cell encoded at 1/8 cell precision.
/// Bake static meshes explicitly after editing geometry. Rigid movement reuses the same data.</summary>
[ComponentDiscriminator("meshDistanceField")]
public sealed class MeshDistanceFieldComponent : VisualComponent
{
    public int Resolution { get; set; }=40;
    public float Margin { get; set; }=.015f;
    public bool FillInterior { get; set; }=true;
    [JsonInclude] public byte[] Cells { get; private set; }=[];
    [JsonInclude] public Vector3 Minimum { get; private set; }
    [JsonInclude] public float Voxel { get; private set; }
    [JsonInclude] public int Side { get; private set; }
    [JsonIgnore] public bool Ready => Side is >=8 and <=64 && Cells?.Length==Side*Side*Side && Voxel>0 && float.IsFinite(Voxel);

    public float Distance(Vector3 point)
    {
        if(!Ready)return float.PositiveInfinity;
        Vector3 q=(point-Minimum)/Voxel-new Vector3(.5f);
        int n=Side;
        if(!float.IsFinite(q.LengthSquared()) || q.X<0||q.Y<0||q.Z<0||q.X>=n-1||q.Y>=n-1||q.Z>=n-1)
            return float.PositiveInfinity;
        int x=(int)q.X,y=(int)q.Y,z=(int)q.Z;
        float ax=q.X-x,ay=q.Y-y;
        float Row(int p)=>Cells[p]+ax*(Cells[p+1]-Cells[p]);
        float Slice(int p)=>Row(p)*(1-ay)+Row(p+n)*ay;
        int i=x+n*(y+n*z);
        float a=Slice(i),b=Slice(i+n*n);
        return (a+(q.Z-z)*(b-a)-128)*Voxel*.125f;
    }

    public void Bake(GameObject owner)
    {
        int n=Math.Clamp(Resolution,8,64), m=n*n, len=m*n;
        var lo=new Vector3(float.MaxValue);
        var hi=-lo;
        foreach(var mesh in owner.Meshes)
        {
            if(mesh.Pose!=null || mesh.IsDeformed)throw new InvalidOperationException("距离场需要静态网格。");
            foreach(var v in mesh.Vertices){lo=Vector3.Min(lo,v.Position);hi=Vector3.Max(hi,v.Position);}
        }
        var extent=hi-lo;
        float step=Math.Max(extent.X,Math.Max(extent.Y,extent.Z))/(n-4);
        if(!(step>1e-7f) || !float.IsFinite(step))throw new InvalidOperationException("请先选中有效的静态网格。");
        var corner=(lo+hi)*.5f-new Vector3(n*.5f*step);
        var dist=new float[len];Array.Fill(dist,1e9f);
        var wall=new bool[len];
        int Limit(float a)=>Math.Clamp((int)MathF.Floor(a),0,n-1);
        static float Segment(Vector3 p,Vector3 a,Vector3 e)
        {
            var v=p-a;
            return (v-e*Math.Clamp(Vector3.Dot(v,e)/Math.Max(e.LengthSquared(),1e-15f),0,1)).LengthSquared();
        }
        // Rasterise a narrow band using distance to the face or nearest edge.
        foreach(var mesh in owner.Meshes)
        {
            Vector3 P(int index)=>(mesh.Vertices[mesh.Indices[index]].Position-corner)/step-new Vector3(.5f);
            for(int i=0;i+2<mesh.Indices.Length;i+=3)
            {
                var a=P(i);var b=P(i+1);var c=P(i+2);
                var ab=b-a;var bc=c-b;var ca=a-c;
                var normal=Vector3.Cross(ab,c-a);
                if(normal.LengthSquared()<1e-16f)continue;
                normal=Vector3.Normalize(normal);
                var na=Vector3.Cross(normal,ab);var nb=Vector3.Cross(normal,bc);var nc=Vector3.Cross(normal,ca);
                var min=Vector3.Min(a,Vector3.Min(b,c))-Vector3.One;
                var max=Vector3.Max(a,Vector3.Max(b,c))+Vector3.One;
                for(int z=Limit(min.Z);z<=Limit(max.Z);z++)
                for(int y=Limit(min.Y);y<=Limit(max.Y);y++)
                for(int x=Limit(min.X);x<=Limit(max.X);x++)
                {
                    int j=x+n*y+m*z;var p=new Vector3(x,y,z);
                    float d=Vector3.Dot(p-a,normal);
                    if(Math.Abs(d)>.867f)continue;
                    float d2=Vector3.Dot(na,p-a)>=0&&Vector3.Dot(nb,p-b)>=0&&Vector3.Dot(nc,p-c)>=0
                        ? d*d : Math.Min(Segment(p,a,ab),Math.Min(Segment(p,b,bc),Segment(p,c,ca)));
                    if(d2>.751f)continue;
                    wall[j]=true;dist[j]=Math.Min(dist[j],d2);
                }
            }
        }
        if(!Array.Exists(wall,static b=>b))throw new InvalidOperationException("网格没有有效的三角形。");
        // Flood from the padded exterior, preserving open doorways and arches.
        var exterior=new bool[len];var queue=new Queue<int>();
        void Push(int j){if(!wall[j]&&!exterior[j]){exterior[j]=true;queue.Enqueue(j);}}
        Push(0);
        while(queue.TryDequeue(out int p)){
            int x=p%n,y=p/n%n,z=p/m;
            if(x>0)Push(p-1);if(x<n-1)Push(p+1);
            if(y>0)Push(p-n);if(y<n-1)Push(p+n);
            if(z>0)Push(p-m);if(z<n-1)Push(p+m);
        }
        // Separable squared distance transform. Bake only, never in a simulation tick.
        var row=new float[n];
        void Pass(int offset,int stride){
            for(int i=0;i<n;i++)row[i]=dist[offset+stride*i];
            for(int i=0;i<n;i++){
                float d=row[i];
                for(int j=0;j<n;j++)d=Math.Min(d,row[j]+(i-j)*(i-j));
                dist[offset+stride*i]=d;
            }
        }
        for(int y=0;y<n;y++)for(int x=0;x<n;x++)Pass(y*m+x*n,1);
        for(int y=0;y<n;y++)for(int x=0;x<n;x++)Pass(y*m+x,n);
        for(int y=0;y<n;y++)for(int x=0;x<n;x++)Pass(y*n+x,m);
        var data=new byte[len];
        for(int i=0;i<len;i++){
            float d=MathF.Sqrt(dist[i]);
            if(FillInterior&&!exterior[i]&&!wall[i])d=-d;
            data[i]=(byte)Math.Clamp(128+(int)MathF.Round(8*d),0,255);
        }
        Minimum=corner;Side=n;Voxel=step;Cells=data;
    }
}
