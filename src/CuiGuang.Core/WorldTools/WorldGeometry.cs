using System.Numerics;
using static System.MathF;

namespace CuiGuang.Core;

/// <summary>Small flat-shaded mesh batches. All positions are local and colours are sRGB.</summary>
internal sealed class ShapeBatch
{
    readonly List<Vertex> vertices = [];
    readonly List<int> indices = [];
    public bool Empty => indices.Count == 0;
    public Mesh Finish(Material material) => new([..vertices],[..indices],material);

    public void Triangle(Vector3 a,Vector3 b,Vector3 c,Vector3 color)
    {
        var n=Vector3.Cross(b-a,c-a);
        if (n.LengthSquared()<1e-14f) return;
        n=Vector3.Normalize(n);
        int k=vertices.Count;
        vertices.Add(new(a,n,new(color,1),Vector2.Zero));
        vertices.Add(new(b,n,new(color,1),Vector2.UnitX));
        vertices.Add(new(c,n,new(color,1),Vector2.UnitY));
        indices.AddRange([k,k+1,k+2]);
    }
    public void Quad(Vector3 a,Vector3 b,Vector3 c,Vector3 d,Vector3 color)
    {
        Triangle(a,b,c,color); Triangle(a,c,d,color);
    }
    public void Beam(Vector3 a, Vector3 b, float radius, Vector3 color)
    {
        Vector3 axis = b-a;
        if (axis.LengthSquared()<1e-8f) return;
        var d = Vector3.Normalize(axis);
        var x = Vector3.Normalize(Vector3.Cross(d,Abs(d.Y)>.96f ? Vector3.UnitX : Vector3.UnitY))*radius;
        var y = Vector3.Cross(d,x);
        Quad(a-x-y,a-x+y,a+x+y,a+x-y,color);
        Quad(b-x-y,b+x-y,b+x+y,b-x+y,color);
        for(int i=0;i<4;i++)
        {
            Quad(a-x-y,a+x-y,b+x-y,b-x-y,color);
            (x,y) = (y,-x);
        }
    }
    public void Crown(Vector3 center,Vector3 size,float yaw,Vector3 color,int count = 8)
    {
        Vector3 Rim(int i)
        {
            float f=Tau*i/count+yaw;
            float r=1+.09f*Sin(3*f+yaw);
            return center+new Vector3(size.X*Cos(f)*r,size.Y*.07f*Cos(f*4),size.Z*Sin(f)*r);
        }
        for(int i=0;i<count;i++)
        {
            var a=Rim(i); var b=Rim(i+1);
            Triangle(a,center+Vector3.UnitY*size.Y,b,color*(.95f+.05f*Sin(yaw+i)));
            Triangle(b,center-Vector3.UnitY*size.Y*.25f,a,color*.75f);
        }
    }
    public void PlantMesh(Plant plant, Vector3 origin)
    {
        float s=plant.Scale, yaw=plant.Yaw*GameObject.Rad;
        if (plant.Kind==Foliage.Fir)
        {
            Beam(origin-Vector3.UnitY*(.12f*s),origin+Vector3.UnitY*(1.45f*s),.09f*s,new(.35f,.23f,.15f));
            for (int i=0;i<3;i++)
            {
                float w=.94f-i*.19f;
                var needles = Vector3.Lerp(new(.09f,.29f,.25f),new(.38f,.52f,.20f),.46f+.44f*Sin(yaw*13));
                if (Cos(yaw*5)>.956f) needles = new(.78f,.38f,.1f);
                var color = needles*(.83f+.14f*i+.09f*Sin(yaw));
                Crown(origin+Vector3.UnitY*((.74f+.61f*i)*s),new Vector3(w,1.32f,w)*s,yaw+i*.32f,color);
            }
        }
        else
        {
            for (int i=0;i<10;i++)
            {
                float a=i*2.4f+yaw;
                var v=new Vector3(Cos(a),0,Sin(a))*s;
                var side=new Vector3(-v.Z,0,v.X)*.026f;
                var root=origin+v*.075f-Vector3.UnitY*.035f;
                Triangle(root-side,root+side,origin+v*.175f+Vector3.UnitY*((.24f+.075f*Sin(1.2f*a))*s),
                    new Vector3(.43f,.65f,.24f)*(1+.12f*Sin(a)));
            }
        }
    }

    public static Mesh CabinDetails(Vector3 size)
    {
        var b=new ShapeBatch();
        float width=size.X,height=size.Y,depth=size.Z;
        float halfW=width*.5f,halfD=depth*.5f;
        var dark=new Vector3(.245f,.15f,.115f);
        var cedar=new Vector3(.51f,.27f,.16f);
        var cream=new Vector3(.93f,.77f,.49f);
        var glass=new Vector3(1,.74f,.34f);
        var stone=new Vector3(.39f,.395f,.43f);
        for(int side=-1;side<=1;side+=2)
        {
            float z=side*(halfD+.008f);
            b.Triangle(new(-halfW,height,z),new(halfW,height,z),new(0,height+width*.26f,z),cream);
            b.Beam(new(-halfW,height,z),new(halfW,height,z),.072f,dark);
            b.Beam(new(0,height,z),new(0,height+width*.25f,z),.06f,cedar);
            b.Beam(new(side*halfW,0,z),new(side*halfW,height,z),.076f,cedar);
            for(int sign=-1; sign<=1; sign+=2)
            {
                float x=sign*halfW;
                b.Beam(new(x,0,z),new(x,height,z),.072f,cedar);
                b.Beam(new(x*.25f,height,z),new(0,height+width*.15f,z),.028f,dark);
            }

            float face=side*halfW;
            Vector3 Wall(float u,float v,float offset) => new(face+side*offset,v,u);
            b.Beam(Wall(-halfD-.2f,height,0),Wall(halfD+.2f,height,0),.078f,dark);
            b.Beam(Wall(-halfD,.16f,0),Wall(halfD,.16f,0),.16f,stone);
            b.Beam(Wall(-halfD,.4f,0),Wall(halfD,.4f,0),.05f,cedar);
            // Glazed windows with raised timber mullions and a projecting sill.
            for(int k=-1;k<=1;k+=2)
            {
                float mid=k*depth*.21f, left=mid-depth*.145f,right=mid+depth*.145f;
                float low=height*.34f, high=height*.74f;
                b.Quad(Wall(left,low,.02f),Wall(left,high,.02f),Wall(right,high,.02f),Wall(right,low,.02f),glass);
                foreach(var u in new[]{left,mid,right})
                    b.Beam(Wall(u,low,.05f),Wall(u,high,.05f),u==mid?.022f:.053f,dark);
                foreach(var v in new[] {low,(low+high)/2,high})
                    b.Beam(Wall(left,v,.05f),Wall(right,v,.05f),v==low||v==high?.047f:.022f,dark);
                b.Beam(Wall(left-.12f,low-.08f,.076f),Wall(right+.12f,low-.08f,.076f),.078f,cedar);
                b.Beam(Wall(left-.13f,high+.09f,.076f),Wall(right+.13f,high+.09f,.076f),.078f,cedar);
            }
            var jamb=side*Math.Min(width*.26f,.8f);
            b.Beam(new(jamb,0,halfD+.03f),new(jamb,2.09f,halfD+.03f),.08f,dark);
            for(int k=0;k<=6;k++)
            {
                float u=(depth+.52f)*(k/6f-.5f);
                b.Beam(new(0,height+width*.26f+.08f,u),new(side*(halfW+.16f),height+.01f,u),.027f,stone);
            }
        }
        b.Beam(new(-1,2.09f,halfD+.04f),new(1,2.09f,halfD+.04f),.092f,cedar);
        b.Beam(new(0,height+width*.26f+.09f,-halfD-.28f),new(0,height+width*.26f+.09f,halfD+.28f),.086f,dark);
        b.Beam(new(halfW*.47f,height,-halfD*.54f),new(halfW*.47f,height+1.4f,-halfD*.54f),.19f,stone);
        b.Beam(new(halfW*.47f,height+1.36f,-halfD*.54f),new(halfW*.47f,height+1.52f,-halfD*.54f),.245f,dark);
        return b.Finish(new("木窗与梁柱",.76f,Kind:3));
    }
}

internal static class WeatherGeometry
{
    public static Mesh Precipitation(bool snow, float amount, int seed)
    {
        var rng = new Random(seed);
        var batch = new ShapeBatch();
        // Repeat the same slice above itself so wrapping the band by twelve metres is seamless.
        for(int i=0;i<Math.Max(1,(int)(amount*390));i++)
        {
            var p=new Vector3((rng.NextSingle()-.5f)*23, rng.NextSingle()*12-6,(rng.NextSingle()-.5f)*23);
            for(int j=0;j<2;j++)
            {
                var center=p+Vector3.UnitY*(12*j);
                float r = snow ? .023f : .008f;
                var down=snow ? Vector3.UnitY*.045f : new Vector3(-.021f,.23f,0);
                var c=snow ? Vector3.One : new(.59f,.76f,.9f);
                batch.Triangle(center-Vector3.UnitX*r,center+Vector3.UnitX*r,center+down,c);
                batch.Triangle(center-Vector3.UnitZ*r,center+Vector3.UnitZ*r,center+down,c);
            }
        }
        return batch.Finish(new(snow?"飞雪":"雨丝",.92f,Emission:.44f));
    }

    public static Mesh Clouds(float storm)
    {
        var rng = new Random(313);
        var batch = new ShapeBatch();
        var baseColor = Vector3.Lerp(new(.94f,.95f,.96f),new(.38f,.45f,.55f),storm);
        for(int i=0; i<19+storm*24; i++)
        {
            var p=new Vector3((rng.NextSingle()-.5f)*190,22+rng.NextSingle()*16,(rng.NextSingle()-.5f)*146);
            for(int j=0; j<4; j++)
            {
                var offset = new Vector3((rng.NextSingle()-.5f)*14,rng.NextSingle()*1.8f,(rng.NextSingle()-.5f)*5);
                batch.Crown(p+offset,new Vector3(9,2.8f,4.3f)*(.6f+rng.NextSingle()*.7f),i+j,baseColor);
            }
        }
        return batch.Finish(new("流云",.83f,Emission:.14f));
    }

    public static Mesh Lightning()
    {
        var rng = new Random(902);
        var batch = new ShapeBatch();
        var p = new Vector3(4,24,0);
        for(int i=0;i<18;i++)
        {
            var q = p+new Vector3((rng.NextSingle()-.5f)*3.4f,-1.4f,.1f);
            batch.Beam(p,q,.048f,new(.85f,.91f,1));
            if(i%4==0) batch.Beam(p,p+new Vector3(i%8==0?4:-4,-4,1),.016f,new(.72f,.84f,1));
            p=q;
        }
        return batch.Finish(new("闪电",Emission:6));
    }
}
