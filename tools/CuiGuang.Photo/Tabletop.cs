using System.Numerics;
using CuiGuang.Core;
using static System.MathF;
static class Tabletop
{
    public static GameObject Props()
    {
        var m=new CookMesh();var rand=new Random(4646);
        float R(float a,float b)=>a+(b-a)*rand.NextSingle();
        var wood=m.Mat("胡桃木",.475f,0,0,10);
        var copper=m.Mat("锤纹铜",.23f,.72f,0,12);
        var steel=m.Mat("镜面钢",.20f,.88f);
        var brass=m.Mat("黄铜",.238f,.84f);
        var red=m.Mat("果皮",.26f,.01f,0,15);
        var cloth=m.Mat("亚麻",.93f,0,0,13);
        var flour=m.Mat("面粉",.83f,0,.5f);
        var paint=m.Mat("釉",.197f,.03f);
        var green=m.Mat("叶",.58f,.04f,.035f);
        var bloom=m.Mat("绣球",.65f,0,.096f);
        var Y=Vector3.UnitY;var X=Vector3.UnitX;var Z=Vector3.UnitZ;
        Quaternion Q(Vector3 axis,float degrees)=>Quaternion.CreateFromAxisAngle(axis,degrees*PI/180);
        m.Box(wood,0x753917,new(0,-.21f,.32f),new(9.66f,.42f,7.96f),.09f);
        // Spun copper pan: flared outer wall, rolled rim and a second inner wall.
        var p=new Vector3(.13f,.006f,-.41f);
        m.Spin(copper,0xEB8642,p,[(0,0),(.97f,0),(1.03f,.006f),(1.085f,.048f),(1.123f,.117f),(1.182f,.36f),(1.201f,.39f),
            (1.208f,.402f),(1.186f,.412f),(1.169f,.398f),(1.101f,.137f),(1.07f,.085f),(.94f,.049f),(0,.049f)],90);
        m.Torus(brass,0xE79552,p+.405f*Y,Y,1.196f,.018f,96);
        m.Torus(copper,0xA14926,p+.035f*Y,Y,1.065f,.012f,86);
        var grip=p+new Vector3(-1.086f,.218f,.23f);
        m.Box(copper,0xAF5A23,grip,new(.13f,.198f,.316f),.04f,Q(Y,11));
        foreach (float dz in new[]{-.112f,.112f})
            m.Ball(brass,0xF2B775,grip+Z*dz-.065f*X,new(.037f));
        var curve=Enumerable.Range(0,23).Select(i=>{
            float t=i/22f;
            return grip+new Vector3(-t*1.27f,.026f+.30f*(1-Pow(1-t,3))+.027f*Sin(t*PI),-.28f*t);
        }).ToArray();
        m.Tube(copper,0xC06A2C,curve,.069f,24);
        m.Ball(copper,0xE48C38,curve[^1],new(.105f,.077f,.091f));
        for(int i=7;i<23;i++)m.Torus(brass,0xCF8438,curve[i],curve[i]-curve[i-1],.07f,.003f,20,5);
        // A rolling pin and slotted turner propped against it.
        var r0=new Vector3(2.68f,.213f,-2.43f);
        var d=Vector3.Normalize(new Vector3(.98f,0,.43f));
        m.Rod(wood,0xBE7544,r0-.895f*d,r0+.895f*d,.212f,48);
        foreach(float side in new[]{-1f,1f})
        {
            var dir=side*d;
            m.Torus(wood,0xD0874A,r0+dir*.887f,dir,.186f,.025f,48);
            m.Rod(wood,0xAC673B,r0+dir*.88f,r0+dir*1.03f,.065f,24);
            m.Ball(wood,0xC7844A,r0+dir*1.201f,new(.242f,.103f,.103f),Q(Y,-23));
        }
        var blade=new Vector3(2.36f,.596f,-2.858f);
        var q=Q(Y,-38)*Q(X,25);
        Vector3 B(Vector3 off)=>blade+Vector3.Transform(off,q);
        m.Tube(steel,0xF2E6E4,[new(1.08f,.077f,-2.44f),new(1.44f,.097f,-2.49f),new(1.77f,.223f,-2.38f),B(new(0,0,.49f))],.075f);
        for(int k=-2;k<=2;k++) m.Box(steel,0xE7E5E1,B(new(k*.174f,0,0)),new(.091f,.043f,.78f),.019f,q);
        foreach(int s in new[]{-1,1})m.Box(steel,0xE7E5E1,B(new(0,0,s*.4f)),new(.792f,.048f,.105f),.023f,q);
        // Soft cloth gathers, hem stripes follow the folds.
        Vector3 Cloth(float u,float v)
        {
            float x=-.175f+3.1f*u+.82f*v;
            float z=4.64f-1.14f*u-1.88f*v;
            return new(x,.077f+.037f*Sin(u*22+v*3)+.033f*Sin(v*12-u*6)+.111f*(1-v)+.044f*Sin(u*8+v*4),z);
        }
        for(int i=0;i<70;i++)for(int j=0;j<52;j++)
        {
            float u=i/70f,v=j/52f,du=1/70f,dv=1/52f;
            int col=i is 7 or 10 or 11 or 12 or 15 or 51 or 53 ? 0xAD2930:0xF3E1CB;
            m.Quad(cloth,col,Cloth(u,v),Cloth(u+du,v),Cloth(u+du,v+dv),Cloth(u,v+dv));
        }
        void Apple(float x,float z,float scale,int rgb)
        {
            Vector3 c=new(x,.12f,z);
            var shape=new (float,float)[]{(0,.075f),(.187f,.035f),(.288f,.119f),(.366f,.31f),(.395f,.48f),(.364f,.617f),(.316f,.688f),(.208f,.709f),(.111f,.669f),(.075f,.616f),(0,.574f)};
            m.Spin(red,rgb,c,shape.Select(a=>(a.Item1*scale,a.Item2*scale)).ToArray(),48);
            m.Rod(wood,0x543018,c+Y*.54f*scale,c+new Vector3(-.064f,.906f,.047f)*scale,.027f,12,.018f);
            var leaf=c+new Vector3(.109f,.829f,0)*scale;
            m.Ball(green,0x547929,leaf,new Vector3(.186f,.023f,.088f)*scale,Q(Z,33));
        }
        Apple(2.05f,3.186f,1.22f,0xB21425);
        Apple(1.934f,2.84f,1.07f,0xB3B132);
        foreach(var (x,z) in new[]{(1.52f,.803f),(1.95f,.674f),(-1.14f,2.57f),(-1.27f,2.35f),(-.86f,2.82f),(2.23f,.386f)})
            m.Ball(red,0x7A9725,new(x,.078f,z),new(.08f));
        var dish=new Vector3(-1.89f,0,2.984f);
        m.Spin(wood,0xC68755,dish,[(0,0),(.266f,0),(.47f,.06f),(.59f,.206f),(.55f,.232f),(.48f,.188f),(.31f,.087f),(0,.069f)]);
        for(int i=0;i<35;i++)
        {
            float angle=i*2.4f, radius=Sqrt(i/35f)*.451f;
            m.Ball(red,i%2==0?0x668A23:0x93A723,dish+new Vector3(radius*Cos(angle),.22f+.14f*(1-radius/.46f)+R(-.036f,.03f),radius*Sin(angle)),new(.09f),sides:15,rings:10);
        }
        // Scattered flour and tiny crumbs; a single mesh for the entire counter.
        for(int i=0;i<10400;i++)
        {
            float t=R(-PI,PI);
            float wide=(R(-1,1)+R(-1,1)+R(-1,1))*.17f;
            float x=(2.94f+wide)*Sin(t), z=.11f+(1.56f+wide)*Cos(t);
            float r=R(.001f,.01f);
            Vector3 pt=new(x,.003f,z);
            m.Tri(flour,0xFFF3DD,pt-X*r*.81f,pt+Z*r,pt+X*r+Y*r*.72f);
        }
        // Blue porcelain vase, stems and lavender hydrangeas.
        var v0=new Vector3(-3.05f,.878f,-4.53f);
        m.Spin(paint,0xF8EAD7,v0,[(.001f,0),(.248f,0),(.345f,.046f),(.426f,.287f),(.388f,.514f),(.274f,.648f),(.237f,.766f),(.288f,.833f),(.218f,.843f)]);
        foreach(float y in new[]{.09f,.123f,.802f,.836f})m.Torus(paint,0x305394,v0+y*Y,Y,y<.13f?.355f+(y-.09f)*.35f:.269f,.012f);
        for(int k=0;k<10;k++)
        {
            var r=new Vector3(Sin(k*Tau/10),0,Cos(k*Tau/10));
            var center=v0+.422f*r+Y*.339f;
            m.Ball(paint,0x3663AC,center,new(.035f,.072f,.035f),sides:9,rings:6);
            for(int j=-1;j<=1;j+=2) m.Ball(paint,0x486CAA,center+Vector3.Cross(r,Y)*.054f*j-.066f*Y,new(.046f,.029f,.032f),sides:9,rings:6);
        }
        m.Torus(paint,0xF8EAD7,v0+new Vector3(.34f,.508f,0),Z,.218f,.042f);
        for(int k=0;k<22;k++)
        {
            var axis=new Vector3(Sin(k*2.4f),0,Cos(k*2.4f));float h=R(.97f,1.5f);
            m.Rod(green,0x456626,v0+.52f*Y,v0+axis*.62f+h*Y,.014f,6);
            m.Ball(green,k%2==0?0x4B791D:0x849823,v0+axis*.608f+h*Y,new(.107f,.047f,.332f),Q(Y,k*137.51f)*Q(X,28),12,6);
        }
        for(int k=0;k<7;k++)
        {
            var flower=v0+new Vector3(Sin(k*2.4f)*.54f,1.622f+.184f*Sin(k*3.3f),Cos(k*2.4f)*.407f);
            for(int j=0;j<62;j++)
            {
                float y=1-j/31f,r=Sqrt(1-y*y);
                var offset=new Vector3(Cos(j*2.4f)*r,y,Sin(j*2.4f)*r)*.353f;
                int col=(j+k)%3==0?0xCB77C9:(j+k)%3==1?0x9456A9:0xEB99CD;
                m.Ball(bloom,col,flower+offset,new(.087f,.082f,.091f),Q(X,j*56),6,4);
            }
        }
        var bowl=new Vector3(-1.71f,.89f,-4.51f);
        m.Spin(paint,0xE8CDB2,bowl,[(0,0),(.32f,0),(.50f,.24f),(.54f,.40f),(.52f,.424f),(.424f,.28f),(0,.19f)]);
        for(int j=0;j<6;j++)m.Ball(red,0xFFD427,bowl+new Vector3(.25f*Cos(j*2.4f),.40f+.25f*(j%3==0?1:0),.25f*Sin(j*2.4f)),new(.183f,.156f,.181f));
        var obj=m.Build("烘焙台");
        foreach (var mesh in obj.Meshes.Where(s=>s.Material==copper || s.Material==brass))
            for(int i=0;i<mesh.Vertices.Length;i++)
            {
                var v=mesh.Vertices[i];
                mesh.Vertices[i]=v with { Position=(v.Position-p)*new Vector3(.841f,1,.841f)+new Vector3(.097f,.007f,-.172f) };
            }
        return obj;
    }
}
