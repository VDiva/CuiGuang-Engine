using System.Numerics;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed class WardrobeFit
{
    readonly WardrobeShape shape;
    readonly Vector3 bottom,head;
    readonly float radius,depth,headHeight;
    public readonly float Height;

    internal static (Vector3 Min,Vector3 Max) Bounds(IReadOnlyList<Vector3> points)
    {
        if(points.Count==0)throw new InvalidOperationException("请先载入网格。");
        var min=points[0];var max=points[0];
        foreach(var v in points){min=Vector3.Min(min,v);max=Vector3.Max(max,v);}
        return (min,max);
    }

    public WardrobeFit(ModelDocument body,WardrobeShape shape)
    {
        this.shape=shape;
        var (min,max)=Bounds(body.Vertices);
        Height=Math.Max(max.Y-min.Y,1e-5f);
        bottom=new((min.X+max.X)*.5f,min.Y,(min.Z+max.Z)*.5f);
        float y=bottom.Y+Height*shape.FaceBase;
        headHeight=Height*(1-shape.FaceBase);
        var center=(min+max)*.5f;var span=max-min;
        if(y<max.Y)
        {
            var (low,high)=Bounds(body.Vertices.Where(v=>v.Y>=y).ToArray());
            center=(low+high)*.5f;
            span=high-low;
        }
        head=new(center.X,y,center.Z);
        radius=Math.Clamp(span.X*.5f,headHeight*.15f,headHeight*.65f);
        depth=Math.Clamp(span.Z*.5f,headHeight*.15f,headHeight*.65f);
    }

    static float Ease(float v)
    {
        v=Math.Clamp(v,0,1);
        return v*v*(3-2*v);
    }
    static float Region(float t,float center,float width)=>Ease(1-Math.Abs(t-center)/width);
    static float Spot(float x,float y)=>Ease(1-x*x-y*y);

    // One continuous rest-space warp drives the skeleton, clothing and skin.
    // Facial edits have front and width falloff and never affect the skeleton.
    internal Vector3 Warp(Vector3 p,bool face=false)
    {
        var d=p-bottom;float y=d.Y/Height;
        float hip=shape.Hips*.24f*Region(y,.46f,.145f);
        float waist=shape.Waist*.25f*Region(y,.59f,.13f);
        float chest=shape.Chest*.25f*Region(y,.69f,.145f);
        float shoulders=shape.Shoulders*.23f*Region(y,.77f,.13f);
        var q=p;
        q.X+=d.X*(hip+waist+chest*.48f+shoulders);
        q.Z+=d.Z*(hip+waist+chest);
        float h=(p.Y-head.Y)/headHeight,x=(p.X-head.X)/radius,z=(p.Z-head.Z)/depth;
        float mask=Ease((h+.22f)/.5f)*Ease((1.6f-Math.Abs(x))/.5f);
        q+=(p-head)*(shape.Head*.2f*mask);
        q.X+=(p.X-head.X)*shape.Width*.2f*mask;
        if(face && mask>0)
        {
            float front=shape.Back?-1:1;
            float amount=Ease(front*z*2.4f)*mask;
            float ax=Math.Abs(x), eye=Spot((ax-.39f)/.46f,(h-.54f)/.19f);
            float jaw=Region(h,.24f,.29f);
            float lips=Spot(x/.7f,(h-.23f)/.14f);
            float nose=Spot(x/.32f,(h-.395f)/.205f);
            float chin=Spot(x/.6f,(h-.1f)/.19f);
            q.X+=amount*radius*(x*(shape.Jaw*.21f*jaw+shape.Mouth*.35f*lips)
                + Math.Sign(x)*eye*(shape.Eyes*.105f+shape.EyeSize*(ax-.39f)*.44f));
            q.Y+=amount*headHeight*(shape.EyeSize*eye*(h-.54f)*.45f-shape.Chin*chin*.08f);
            q.Z+=amount*depth*front*(nose*shape.Nose*.23f+chin*shape.Chin*.09f);
        }
        if(shape.Legs!=0 || shape.Height!=0)
            q.Y=bottom.Y+(q.Y-bottom.Y+Math.Clamp(y,0,.5f)*Height*shape.Legs*.25f)*(1+shape.Height*.2f);
        return q;
    }

    internal Vector3[] Dress(WardrobePiece piece,WardrobeWear wear)
    {
        var (min,max)=Bounds(piece.Positions);
        var pivot=(min+max)*.5f;
        var radians=wear.Angles*(MathF.PI/180);
        var rotation=Quaternion.CreateFromYawPitchRoll(radians.Y,radians.X,radians.Z);
        var result=new Vector3[piece.Positions.Length];
        for(int i=0;i<result.Length;i++)
        {
            var p=piece.Positions[i];
            if(wear.Angles!=default || wear.Scale!=1)
                p=pivot+Vector3.Transform((p-pivot)*wear.Scale,rotation);
            result[i]=Warp(p)+wear.Move+(wear.Push?[i]??Vector3.Zero);
        }
        if(wear.Gap!=0)
        {
            var normals=Normals(result,piece.Indices);
            for(int i=0;i<result.Length;i++)result[i]+=normals[i]*(Height*wear.Gap);
        }
        return result;
    }

    internal static Vector3[] Normals(IReadOnlyList<Vector3> points,IReadOnlyList<int> indices)
    {
        var normals=new Vector3[points.Count];
        for(int i=0;i<indices.Count;i+=3)
        {
            int a=indices[i],b=indices[i+1],c=indices[i+2];
            var n=Vector3.Cross(points[b]-points[a],points[c]-points[a]);
            normals[a]+=n;normals[b]+=n;normals[c]+=n;
        }
        for(int i=0;i<normals.Length;i++)
            if(normals[i].LengthSquared()>1e-30f)normals[i]=Vector3.Normalize(normals[i]);
        return normals;
    }
}
