using System;
using System.Numerics;
using CuiGuang.Core;
using static System.MathF;

/// <summary>A laughing butter-board pilot. Origin is on the counter under the board.</summary>
public static class Rider
{
    public static GameObject Create()
    {
        var m = new CookMesh();
        var butter = m.Mat("Butter / fresh cut", .23f, 0, .022f);
        var fluff = m.Mat("Pilot / down", .71f, 0, .042f);
        var bill = m.Mat("Pilot / bill and feet", .33f);
        var eyes = m.Mat("Pilot / expression", .49f);
        var canvas = m.Mat("Pilot / sailcloth", .59f);
        var leather = m.Mat("Pilot / flight cap", .41f);
        var brass = m.Mat("Pilot / brushed brass", .27f, .65f);
        var glass = m.Mat("Pilot / smoked glass", .135f, .39f);
        var glint = m.Mat("Pilot / reflection", .17f, .05f, .52f);
        const int wheat = 0xffde92, cream = 0xffedb0, orange = 0xff8016, gold = 0xfcb757;
        const int ink = 0x25121c, red = 0xbd2133, oxblood = 0x681927, blue = 0x295784, navy = 0x162e4d;
        Vector3 X = Vector3.UnitX, Y = Vector3.UnitY, Z = Vector3.UnitZ;
        Quaternion Turn(Vector3 axis, float a) => Quaternion.CreateFromAxisAngle(axis, a);
        Quaternion Aim(Vector3 oldAxis, Vector3 axis)
        {
            var n = Vector3.Normalize(axis);
            return Quaternion.Normalize(new Quaternion(Vector3.Cross(oldAxis, n), 1 + Vector3.Dot(oldAxis, n)));
        }
        Vector3[] Curve(int n, Func<float, Vector3> sample)
        {
            var p = new Vector3[n+1];
            for (int i=0;i<=n;i++) p[i] = sample((float)i/n);
            return p;
        }
        void Oval(Material mat, int col, Vector3 a, Vector3 b, float width, float depth, int res=18)
            => m.Ball(mat,col,(a+b)*.5f,new(width,Vector3.Distance(a,b)*.5f,depth),Aim(Y,b-a),res,res/2+1);

        m.Box(butter,0xffca3d,new(0,.0725f,0),new(1.45f,.145f,.66f),.047f,Quaternion.Identity);
        // Offset stance, with each ankle blending into three splayed toes.
        void Foot(Vector3 heel, Vector3 hip, float turn)
        {
            Quaternion r=Turn(Y,-turn);
            Vector3 P(float x,float y,float z) => heel + Vector3.Transform(new Vector3(x,y,z),r);
            var knee=P(.027f,.072f,0);
            Oval(bill,0xe8600c,knee-(hip-knee)*.32f,hip,.070f,.067f);
            m.Ball(bill,orange,knee,new(.070f,.073f,.072f),r,18,10);
            m.Ball(bill,orange,P(.062f,.042f,0),new(.127f,.046f,.098f),r,22,12);
            for(int i=-1;i<=1;i++)
            {
                var toe=P(.116f+.018f*(1-Abs(i)),.031f,i*.055f);
                m.Ball(bill,0xff8b19,toe,new(.092f,.034f,.045f),r*Turn(Y,-.24f*i),18,10);
            }
        }
        Foot(new(-.382f,.145f,.095f),new(-.133f,.329f,.160f),.43f);
        Foot(new(.203f,.145f,-.046f),new(.117f,.376f,-.031f),.275f);

        // The tail peeks out behind the hem of the vest.
        m.Ball(fluff,wheat,new(-.158f,.376f,-.018f),new(.310f,.179f,.214f),Turn(Z,.19f),30,16);
        Oval(fluff,cream,new(-.316f,.289f,-.064f),new(-.472f,.58f,-.084f),.078f,.113f);
        Oval(fluff,wheat,new(-.329f,.30f,-.018f),new(-.488f,.503f,.024f),.064f,.079f);
        var torso = new Vector3(-.041f,.455f,.012f);
        var lean = Turn(Z,.285f);
        Vector3 Body(float x,float y,float z) => torso+Vector3.Transform(new Vector3(x,y,z),lean);
        m.Ball(canvas,blue,torso,new(.321f,.219f,.237f),lean,36,20);
        // Rounded piping at the sewn lower edge, then small running stitches.
        Vector3 Hem(float a, float h)
        {
            float r=Sqrt(1-h*h/(.219f*.219f));
            return Body(.321f*r*Cos(a),h,.237f*r*Sin(a));
        }
        m.Tube(canvas,navy,Curve(52,t=>Hem(Tau*t,-.147f)),.010f,8);
        for(int i=0;i<24;i++)
            m.Rod(canvas,0xe9b475,Hem(Tau*i/24,-.13f),Hem(Tau*(i+.42f)/24,-.13f),.00255f,6);
        Vector3 Strap(float a) => Body(-.142f,.198f*Sin(a),.216f*Cos(a));
        m.Tube(leather,0xa4602a,Curve(40,t=>Strap(t*Tau)),.021f,10);
        var buckle=Body(-.142f,-.033f,.223f);
        m.Box(leather,0xf2bc6d,buckle,new(.158f,.045f,.018f),.007f,lean);
        m.Box(brass,gold,buckle+.013f*Z,new(.054f,.060f,.014f),.005f,lean);
        m.Box(leather,0x9d5928,buckle+.021f*Z,new(.035f,.035f,.007f),.002f,lean);
        foreach(float h in new[]{-.057f,.057f})
            m.Ball(brass,gold,buckle+Vector3.Transform(h*X,lean)+.012f*Z,new(.008f),default,10,6);

        // Eight interlocking pieces of the life-ring badge.
        var badge=Body(.097f,-.045f,.227f);
        var normal=Vector3.Normalize(new Vector3(.275f,-.163f,1));
        var badgeRot = Aim(Z,normal);
        m.Ball(canvas,navy,badge,new(.089f,.089f,.016f),badgeRot,22,10);
        for(int i=0;i<8;i++)
            m.Tube(canvas,i%2==0 ? 0xfff6d6 : 0xe42728,Curve(6,t=>
            {
                float angle=(i+t*1.025f)*PI/4+.09f;
                return badge+Vector3.Transform(new Vector3(.057f*Cos(angle),.057f*Sin(angle),.016f),badgeRot);
            }),.023f,10);

        // Two different wing silhouettes sell the counterbalance while turning.
        void Sleeve(Vector3 socket, Vector3 direction)
        {
            var n = Vector3.Normalize(direction);
            m.Ball(canvas,blue,socket,new(.117f,.132f,.111f),Aim(Y,n),20,12);
            m.Torus(canvas,navy,socket+.063f*n,n,.092f,.014f,30,8);
            m.Torus(canvas,0x5e8dac,socket+.047f*n,n,.103f,.005f,28,6);
        }
        var left = new Vector3(-.198f,.538f,.135f);
        var right = new Vector3(.196f,.495f,-.120f);
        Sleeve(left,new(-.52f,.65f,.54f));
        Sleeve(right,new(1,-.04f,.15f));
        Oval(fluff,wheat,new(-.197f,.543f,.195f),new(-.470f,.820f,.275f),.099f,.083f,22);
        Oval(fluff,cream,new(-.265f,.611f,.252f),new(-.562f,.942f,.259f),.067f,.056f,22);
        Oval(fluff,0xffe6a1,new(-.275f,.596f,.252f),new(-.591f,.839f,.279f),.063f,.056f,20);
        Oval(fluff,wheat,new(-.266f,.574f,.244f),new(-.565f,.739f,.276f),.057f,.052f,20);
        Oval(fluff,wheat,right,new(.551f,.439f,-.075f),.104f,.083f,22);
        Oval(fluff,cream,new(.341f,.514f,-.080f),new(.673f,.466f,-.058f),.055f,.056f,22);
        Oval(fluff,0xffe7a6,new(.346f,.484f,-.088f),new(.619f,.389f,-.042f),.053f,.056f,20);
        Oval(fluff,wheat,new(.325f,.468f,-.077f),new(.552f,.338f,-.032f),.047f,.051f,20);

        // Facial features follow the head surface, so the smile reads from both sides.
        var c = new Vector3(.219f,.7562f,.017f);
        var yaw = Turn(Y,.628f);
        var f = Vector3.Transform(Z,yaw);
        var s = Vector3.Transform(X,yaw);
        Vector3 Face(float x,float y,float z) => c+x*s+y*Y+z*f;
        Vector3 Skin(float x,float y) => Face(x,y,Sqrt(Max(0,.257f*.257f-x*x-y*y)));
        m.Ball(fluff,0xffe5a4,c,new(.257f),Quaternion.Identity,46,28);
        foreach(int d in new[]{-1,1})
        {
            var cheek = Skin(d*.151f,-.047f);
            var nc = Vector3.Normalize(cheek-c);
            var blush = Aim(Z,nc);
            m.Ball(fluff,0xffbb7b,cheek-.009f*nc,new(.069f,.047f,.011f),blush,24,12);
            m.Ball(fluff,0xfa9673,cheek-.003f*nc,new(.051f,.034f,.007f),blush,20,10);
            // Stroke thickens in the middle and tapers at both ends.
            Vector3 Lid(float t) => Skin(d*(.078f+.096f*t),.008f+.035f*Sin(PI*t)+.004f*t)+.002f*f;
            float Weight(float t) => .0028f+.010f*Sin(PI*t);
            for(int j=0;j<14;j++)
            {
                float a=j/14f, b=(j+1)/14f;
                m.Rod(eyes,ink,Lid(a),Lid(b),Weight(a),9,Weight(b));
                m.Ball(eyes,ink,Lid(a),new(Weight(a)),Quaternion.Identity,9,6);
            }
            m.Rod(eyes,ink,Lid(.72f),Skin(d*.169f,.055f),.0065f,9,.001f);
            m.Rod(eyes,ink,Lid(.82f),Skin(d*.182f,.040f),.005f,9,.001f);
        }

        // The open lower bill cups a tongue. Separate upper and lower lips make
        // the beak readable in silhouette even at a grazing viewing angle.
        var lower = yaw*Turn(X,.48f);
        m.Ball(bill,0xe95c08,Face(0,-.117f,.300f),new(.111f,.037f,.120f),lower,30,16);
        m.Ball(eyes,0x6b1c16,Face(0,-.088f,.301f),new(.107f,.054f,.114f),lower,30,16);
        m.Ball(bill,0xf75443,Face(0,-.123f,.379f),new(.069f,.023f,.052f),lower,24,14);
        m.Ball(bill,0xf1710b,Face(0,-.049f,.323f),new(.139f,.039f,.128f),yaw*Turn(X,.045f),32,16);
        m.Ball(bill,0xff8e13,Face(0,-.038f,.319f),new(.137f,.041f,.129f),yaw*Turn(X,.125f),32,16);
        m.Ball(bill,0xff8e13,Face(0,-.016f,.278f),new(.080f,.045f,.074f),yaw*Turn(X,.269f),24,12);
        foreach(int d in new[]{-1,1})
        {
            m.Ball(eyes,0x993914,Face(.032f*d,.010f,.315f),new(.011f,.005f,.015f),yaw*Turn(X,.53f),16,8);
            m.Ball(bill,0xf97509,Face(d*.101f,-.042f,.243f),new(.041f,.029f,.063f),yaw*Turn(X,.20f),18,10);
        }

        // Tilt the cap back from the brow. All trims, straps and goggle mounts
        // are generated in that frame so they sit flush with the leather.
        var capRotation = yaw*Turn(X,-.421f);
        var up=Vector3.Transform(Y,capRotation);
        var front=Vector3.Transform(Z,capRotation);
        var cap=c+.092f*up;
        Vector3 Around(float a) => front*Cos(a)+s*Sin(a);
        Vector3 Band(float a, float h, float offset=0)
            => cap + h*up+(.279f*Sqrt(1-h*h/(.235f*.235f))+offset)*Around(a);
        m.Ball(leather,red,cap,new(.279f,.235f,.279f),capRotation,46,26);
        m.Torus(leather,oxblood,c,up,.257f,.010f,60,8);
        m.Torus(leather,0xe63232,c+.008f*up,up,.260f,.008f,60,8);
        for(int i=0;i<60;i++)
            m.Rod(canvas,0xf8ac79,Band(i*Tau/60,-.072f),Band((i+.49f)*Tau/60,-.072f),.0021f,6);
        for(int j=0;j<4;j++)
        {
            var side=Around(.7854f+PI*.5f*j);
            m.Tube(leather,0x9e1930,Curve(22,t=>
            {
                float a=-.278f+t*1.849f;
                return cap+(.235f*Sin(a))*up+(.279f*Cos(a))*side;
            }),.0034f,7);
        }
        m.Ball(leather,0xee3531,cap+.235f*up,new(.025f,.012f,.025f),capRotation,18,8);
        // A broad honey leather goggle strap with contrasting piping.
        for(int k=-3;k<=3;k++)
            m.Torus(leather,Abs(k)==3?0x522330:0xc97d32,cap+.009f*k*up,up,.280f,.0075f,56,6);
        foreach(int d in new[]{-1,1})
        {
            var a=d*1.345f;
            var n=Around(a);
            var hinge=Band(a,0,.010f);
            var buckleRot=capRotation*Turn(Y,a);
            m.Box(brass,gold,hinge,new(.076f,.076f,.011f),.005f,buckleRot);
            m.Box(leather,0x7d371d,hinge+.006f*n,new(.048f,.052f,.010f),.004f,buckleRot);
            m.Ball(brass,0xffca6d,hinge+.011f*n,new(.015f,.015f,.007f),buckleRot,16,8);
            for(int j=0;j<4;j++)
            {
                float b=d*(1.69f+j*.15f);
                m.Ball(leather,0x5a241d,Band(b,0,.008f),new(.0065f),default,10,6);
            }
        }
        var bridge = cap+.269f*front+.074f*up;
        m.Box(leather,0x45202a,bridge,new(.125f,.043f,.046f),.013f,capRotation);
        m.Box(brass,gold,bridge+.022f*front,new(.068f,.018f,.015f),.006f,capRotation);
        foreach(int d in new[]{-1,1})
        {
            var n=Vector3.Normalize(.845f*front+.304f*up+d*.425f*s);
            var lens=cap+.273f*n;
            var r=Vector3.Normalize(Vector3.Cross(Y,n));
            var h=Vector3.Cross(n,r);
            var rot=Aim(Z,n);
            m.Ball(leather,0x321e2a,lens-.008f*n,new(.119f,.119f,.049f),rot,32,16);
            m.Torus(leather,0x462330,lens+.008f*n,n,.104f,.016f,36,10);
            m.Rod(brass,0xb67536,lens+.010f*n,lens+.040f*n,.103f,36);
            m.Torus(brass,0xffc465,lens+.040f*n,n,.092f,.012f,40,10);
            m.Torus(leather,0x301527,lens+.041f*n,n,.080f,.0045f,36,8);
            m.Ball(glass,0x364764,lens+.037f*n,new(.082f,.082f,.030f),rot,32,16);
            // Stylised sky reflection following the curvature of the glass.
            m.Tube(glint,0xffe1a5,Curve(14,t=>
            {
                float a=1.28f+t*1.16f;
                return lens+.0601f*n+.055f*(Cos(a)*r+Sin(a)*h);
            }),.0035f,7);
            m.Ball(glint,0xfff2dc,lens+.061f*n-.047f*r+.016f*h,new(.0065f),default,10,6);
        }
        return m.Build("黄油滑手 · 飞行小鸭");
    }
}
