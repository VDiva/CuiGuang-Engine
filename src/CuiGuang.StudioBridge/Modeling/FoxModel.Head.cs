using System.Numerics;
using static System.MathF;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class FoxModel
{
    void Head()
    {
        Part("脸庞",()=>Patch(88,46,(u,v)=>
        {
            var (s,c)=SinCos((u-.5f)*Tau);
            var (r,h)=SinCos(PI*v);
            float width=148*r*(1-.09f*h);
            return new(width*s,279-127*h,-26+139*r*c+6*h);
        },Fur,repeats:7));
        foreach(int side in new[]{-1,1})
        {
            string name=side>0?"左":"右";
            Part(name+"耳",()=>Ear(side));
            Part(name+"眼",()=>Eye(side));
            Part(name+"眉",()=>Brow(side));
        }
        Part("白色颊毛",Cheeks);
        Part("笑脸",Smile);
        Part("鼻尖",Snout);
    }

    void Ear(int side)
    {
        // Roll the rim forward and scoop the concha out of the same surface.
        Vector3[] profile=[
            new(142,34,0),new(142,39,12),new(139,53,22),new(131,78,35),
            new(119,114,50),new(106,158,65),new(93,205,72),
            new(86,242,66),new(85,273,51),new(89,293,4)];
        Patch(80,60,(u,v)=>
        {
            // Keep the two colour boundaries on longitudinal edge loops.
            // Narrow the panel near the ear tip without stepping across rows.
            float a=(u-.5f)*Tau;
            const float panel=Tau*9/80;
            float edgeWidth=.07f+.68f*float.Clamp((v-.31f)*5.6f,0,1)*float.Clamp((.83f-v)*5.6f,0,1);
            float angle=Abs(a)<panel ? a*edgeWidth/panel :
                CopySign(edgeWidth+(PI-edgeWidth)*(Abs(a)-panel)/(PI-panel),a);
            angle-=.076f*(1-Abs(a)/PI);
            var (s,c)=SinCos(angle);
            float edge=.083f*s+.012f*Sin(23*angle)+.009f*Cos(12*angle);
            var f=Drape(profile,v+edge*Exp(-Pow((v-.47f)/.16f,2))*Sin(PI*v));
            float depth=f.Z*(.84f+.12f*v);
            float inset=Max(0,1-Abs(angle)/1.14f);
            float hollow=Min(1,Max(0,(v-.28f)*10))*Min(1,Max(0,(.85f-v)*8));
            float z=depth*(c+.17f*hollow*Sin(PI*inset)-.45f*hollow*inset);
            float tilt=.43f;
            return new(side*(f.X+f.Z*s*Cos(tilt)+z*Sin(tilt)),f.Y,
                -19+z*Cos(tilt)-f.Z*s*Sin(tilt)-7*v);
        },Fur,side<0,(u,v)=>
        {
            if(Abs(u-.5f)<9f/80 && v>.316f && v<.75f) return Cream;
            return v<.47f?Cocoa:Fur;
        },repeats:3);
    }

    void Eye(int side)
    {
        // A single convex pane keeps the iris and pupil flush in profile.
        Vector3 Lens(float a,float r,float depth=0)
        {
            var (s,c)=SinCos(a);
            float x=30*r*s, y=32*r*c;
            float z=16*Sqrt(Max(0,1-r*r));
            return new(side*(59+x),276+y,97+z-.405f*x-.015f*y+depth);
        }
        Patch(56,18,(u,v)=>Lens(Tau*u,Sin(v*PI*.5f)),White,side<0);
        var rim=Seam(40,t=>Lens(-1.40f+t*2.6f+PI,.96f,1));
        Tube(rim,3.1f,Dark,10);
        Vector3 IrisPoint(float u,float v)
        {
            var (s,c)=SinCos(Tau*u);
            float x=-5+19.3f*v*s, y=2+22.5f*v*c;
            float r=Sqrt(x*x/900+y*y/1024);
            return Lens(Atan2(x/30,y/32),r,1.5f+3*(1-v*v));
        }
        Patch(48,16,IrisPoint,Iris,side<0,(_,v)=>v<.68f?Pupil:v>.91f?Dark:Iris);
        float offset=side>0?-.35f:.35f;
        Ball(IrisPoint(offset>0?.41f:.59f,.58f)+new Vector3(0,0,1),new(3.6f,3.9f,2),Spark,14,8);
    }

    void Brow(int side)
    {
        Vector3[] arch=[new(29,237,106),new(37,238,105),new(51,229,97),
            new(68,217,85),new(78,213,76),new(85,214,65)];
        Patch(12,26,(u,v)=>
        {
            var p=Drape(arch,v);
            var tangent=Vector3.Normalize(Drape(arch,v+.005f)-Drape(arch,v-.005f));
            var across=Vector3.Normalize(Vector3.Cross(Vector3.UnitZ,tangent));
            var (s,c)=SinCos(Tau*u);
            float w=6.6f*Min(1,Min(Sqrt(v*9),Sqrt((1-v)*6)));
            p+=w*(s*across+c*Vector3.Cross(tangent,across));
            return p with {X=p.X*side};
        },Cocoa,side>0);
    }

    // Top and bottom contours fan out into two tapered locks on each cheek.
    static readonly Vector3[] Ruff=[
        new(0,285,405),new(35,290,398),new(70,300,390),new(103,294,382),
        new(133,284,371),new(157,281,356),new(175,286,337),new(182,303,314),new(180,310,310)];
    static readonly Vector3[] Depth=[
        new(0,135,31),new(0,128,18),new(0,109,-5),new(0,85,-22),
        new(0,57,-42),new(0,27,-56),new(0,-4,-67),new(0,-31,-60),new(0,-48,-48)];

    static float Recess(float x,float y) =>
        11*Max(0,1-x*x/(38*38)-(y-339)*(y-339)/(39*39));

    void Cheeks()
    {
        Patch(100,64,(u,v)=>
        {
            float t=Abs(2*u-1);
            var p=Drape(Ruff,t);
            var z=Drape(Depth,t);
            var (s,c)=SinCos((v-.5f)*Tau);
            float y=float.Lerp(p.Y,p.Z,.5f+.5f*s);
            float x=p.X+Max(0,(t-.62f)/.38f)*(33*Exp(-Pow((y-292)/13,2))
                +23*Exp(-Pow((y-331)/14,2))-10*Exp(-Pow((y-313)/9,2)));
            return new(CopySign(x,u-.5f),y,float.Lerp(z.Z,z.Y,.5f+.5f*c)-Max(c,0)*Recess(x,y));
        },Cream);
    }

    void Smile()
    {
        // A rounded triangular opening, with a curved tongue inset at its base.
        Vector3 Lip(float u,float v,float depth)
        {
            float t=2*u-1;
            float y=311+4*(1-t*t)+v*(61*Pow(Max(0,1-t*t),.5f));
            float spread=Abs(t)*.132f*(1+.7f*Pow(1-Abs(t),3));
            var p=Drape(Ruff,spread);
            var z=Drape(Depth,spread);
            float h=2*(y-p.Y)/(p.Z-p.Y)-1;
            float c=Sqrt(Max(0,1-h*h));
            return new(CopySign(p.X,t),y,float.Lerp(z.Z,z.Y,.5f+.5f*c)-c*Recess(p.X,y)+depth+1.1f);
        }
        Patch(40,18,(u,v)=>Lip(u,v,0),Mouth);
        Patch(28,10,(u,v)=>
        {
            float t=2*u-1;
            float k=1-t*t;
            return Lip(.5f+.383f*t,.79f-.385f*k+v*(.55f*k),.7f+2*k*Sin(v*PI));
        },Tongue);
        foreach(int side in new[]{-1,1})
            Ball(new(side*17,310,130),new(22,14,18),Cream,28,14,side*.17f);
    }

    void Snout()
    {
        Patch(32,18,(u,v)=>
        {
            var (s,c)=SinCos((u-.5f)*Tau);
            var (r,h)=SinCos(v*PI);
            return new(16*r*s*(1+.5f*h),297-11*h,144+10*r*c+3*h);
        },Nose);
        Tube([new(0,305,143),new(0,313,140),new(0,320,135)],.95f,Hide);
    }

    void Tail()
    {
        // Sweep the brush from the centre seam out to the left, then turn up.
        Vector3[] spine=[
            new(0,599,-78),new(-41,618,-125),new(-91,622,-162),new(-142,614,-189),
            new(-181,586,-202),new(-206,548,-210),new(-218,504,-218),
            new(-224,458,-222),new(-222,420,-214),new(-208,387,-197)];
        Vector3[] width=[new(35),new(50),new(63),new(75),new(85),new(90),new(84),new(57),new(31),new(0)];
        Part("蓬松大尾巴",()=>Patch(72,63,(u,v)=>
        {
            float a=Tau*(u-.5f);
            if(v==1) return spine[^1];
            float t=v+(.034f*Cos(9*a)+.009f*Sin(17*a))*Exp(-Pow((v-.59f)/.14f,2));
            var p=Drape(spine,t);
            var tangent=Vector3.Normalize(Drape(spine,t+.002f)-Drape(spine,t-.002f));
            var across=Vector3.Normalize(Vector3.Cross(tangent,Vector3.UnitZ));
            var (s,c)=SinCos(a);
            float radius=Drape(width,t).X;
            return p+radius*(s*across+.97f*c*Vector3.Cross(across,tangent));
        },Fur,false,(_,v)=>v>.59f?Cream:Fur,repeats:4));
    }
}
