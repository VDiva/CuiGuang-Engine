using System.Numerics;
using static System.MathF;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class FoxModel
{
    void Outfit()
    {
        Part("亚麻短袍", Tunic);
        Part("双肩背带", Harness);
        Part("皮腰带与方扣", WaistBelt);
        Part("旅行挎包", Satchel);
        Part("斗篷", Mantle);
        Part("翻折兜帽", Hood);
        Part("橡果胸针", Acorn);
    }

    // The welts, seams and embroidery sample the very same surface as the cloth.
    static Vector3[] Seam(int steps, Func<float,Vector3> point) =>
        Enumerable.Range(0,steps+1).Select(i=>point((float)i/steps)).ToArray();

    static Vector3 Drape(Vector3[] knots, float t)
    {
        float at = float.Clamp(t,0,1)*(knots.Length-1);
        int i = Math.Min((int)at,knots.Length-2);
        float s = at-i;
        var a = knots[Math.Max(i-1,0)];
        var b = knots[i];
        var c = knots[i+1];
        var d = knots[Math.Min(i+2,knots.Length-1)];
        return Vector3.Lerp(b,c,s*s*(3-2*s)) + .5f*s*(1-s)*((c-a)*(1-s)-(d-b)*s);
    }

    // Width at the shoulders, waist and flared hem. Allow a little fluting
    // below the belt, without disturbing the fit of the leather straps.
    static Vector3 Shirt(float angle,float y,float offset=0)
    {
        float flare = Max(0,(y-562)/73);
        float taper = Max(0,(526-y)/130);
        float folds = flare*(2.2f*Cos(9*angle)+1.7f*Sin(5*angle));
        var (s,c) = SinCos(angle);
        return new((101-45*taper+flare*39+folds+offset)*s, y-flare*9*s*s,
            9+(92-26*taper*taper+flare*6+folds+offset)*c);
    }

    void Tunic()
    {
        Patch(80,21,(u,v)=>Shirt(Tau*(u-.5f),396+239*v),Linen);
        Tube(Seam(80,t=>Shirt(Tau*(t-.5f),635)),5.7f,Linen);
        Stitch(Seam(80,t=>Shirt(Tau*(t-.5f),629,1)),Tan,9,5,1);
        Tube(Seam(32,t=>Shirt(.085f,432+202*t)),2.1f,Tan);
        Stitch(Seam(32,t=>Shirt(.123f,432+202*t,1)),Flax,7,4,.9f);
    }

    void Harness()
    {
        foreach(int side in new[]{-1,1})
        {
            Vector3 Strap(float u,float v)
            {
                float y = 434+126*v;
                return Shirt(side*(v*1.32f-.16f)+.196f*u,y,6+2*(1-u*u)+(side<0 ? 4 : 0));
            }
            Patch(18,13,(u,v)=>Shirt(side*(-.05f+v*1.19f+1.5f*u),434+114*v,2),Boot,side<0);
            LeatherStrip(Strap);
        }

        // The loose end tucks under the buckle and follows the skirt.
        Vector3 End(float u,float v) =>
            Shirt(.32f+.52f*v+u*.156f,553+80*v-6*u*u*v,7+2*(1-u*u));
        LeatherStrip(End);
        Tube(Seam(10,t=>End(t*2-1,1)),2.6f,Boot);
    }

    void LeatherStrip(Func<float,float,Vector3> surface,bool flip=false)
    {
        Patch(8,20,(u,v)=>surface(2*u-1,v),Hide,flip);
        foreach(int side in new[]{-1,1})
        {
            Tube(Seam(20,t=>surface(side,t)),2.4f,Boot,6);
            Stitch(Seam(20,t=>surface(.72f*side,t)),Tan,7,5,.93f);
        }
    }

    void WaistBelt()
    {
        Vector3 Belt(float u,float v)
        {
            var (s,c) = SinCos(Tau*(u-.5f));
            float r = 1.8f*Sin(PI*v);
            return new((111+r)*s,531+39*v+3*c,8+(106+r)*c);
        }
        Patch(64,6,Belt,Hide);
        foreach(int side in new[]{0,1})
        {
            Tube(Seam(64,t=>Belt(t,side)),2.6f,Boot);
            Stitch(Seam(64,t=>Belt(t,.14f+side*.72f)),Tan,7,5,.95f);
        }

        for(int i=0;i<4;i++)
            Ball(Belt(.557f+i*.031f,.5f)+Vector3.UnitZ,new(2,2,2),Dark,10,6);
        // Bend the tongue and buckle to the curvature of the waist.
        Vector3 Buckle(float x,float y,float z)=>new(28+x,553+y,122-.22f*x+z);
        Patch(8,4,(u,v)=>Buckle(46*u-23,40*v-20,-4),Boot);
        List<Vector3> frame=[];
        for(int n=0;n<4;n++)
        {
            float a=n*PI/2;
            float x=18*Sign(Cos(a+PI/4)), y=17*Sign(Sin(a+PI/4));
            frame.AddRange(Seam(5,t=>Buckle(x+5*Cos(a+t*PI/2),y+5*Sin(a+t*PI/2),0)));
        }
        frame.Add(frame[0]);
        Tube(frame,4.5f,Gold,12);
        Tube([Buckle(5,0,-6),Buckle(18,0,2),Buckle(25,0,3)],2.8f,Gold);
        Tube([Buckle(-24,0,2),Buckle(-16,0,1),Buckle(-12,0,-2)],2.8f,Gold);
    }

    void Satchel()
    {
        // Tilt and yaw the whole bag together so the edge binding doesn't drift.
        static Vector3 Bag(float x,float y,float z) =>
            new(-64+x-.144f*y-.19f*z,575+y+.144f*x,127+z+.19f*x);
        // Intersect each ray with a superellipse instead of rounding each
        // coordinate separately. This keeps pole and axis samples well spaced.
        static float Roundness(float a,float b)=>Pow(Pow(a,6)+Pow(b,6),-1f/6);
        static Vector3 Pouch(float u,float v)
        {
            var (s,c)=SinCos(Tau*u);
            var (r,z)=SinCos(PI*v);
            float k=Roundness(r,z);
            float w=Roundness(s,c)*r*k;
            return Bag(45*w*s,52*w*c,17*k*z);
        }
        Patch(48,22,Pouch,Tan,repeats:3);
        foreach(int side in new[]{-1,1})
            Tube([Bag(29*side,-24,-11),Bag(29*side,-42,-17),Bag(29*side,-22,-48)],7,Hide);
        Tube(Seam(48,t=>Pouch(t,.32f)),2.9f,Tan);
        Stitch(Seam(48,t=>Pouch(t,.248f)),Flax,6,4,1);
        Vector3 Flap(float u,float v)
        {
            float x=(2*u-1)*(43-4*v*v);
            float y=-52+v*(57-.32f*Abs(x)-.005f*x*x);
            return Bag(x,y,23-.003f*x*x-18*Pow(1-v,9));
        }
        Patch(24,14,Flap,Tan);
        var border=Seam(12,t=>Flap(0,t)).Concat(Seam(24,t=>Flap(t,1)).Skip(1))
            .Concat(Seam(12,t=>Flap(1,1-t)).Skip(1)).ToArray();
        Tube(border,3,Tan);
        Stitch(border.Select(p=>Vector3.Lerp(p,Bag(0,-36,26),.16f)+Vector3.UnitZ).ToArray(),Flax,6,4,1);
        Ball(Bag(0,-10,23),new(10,10,4),Bronze,20,10);
        Ball(Bag(0,-10,26),new(7,7,4),Gold,20,10);
    }

    void Mantle()
    {
        // Three contour splines, ordered from the clasp around one shoulder
        // to the middle of the back. Leave the front open below the clasp.
        Vector3[] neck =
        [
            new(5,405,73),new(27,403,69),new(53,400,60),new(76,400,47),
            new(90,399,33),new(97,398,16),new(99,398,-3),new(95,399,-22),
            new(90,400,-38),new(80,404,-51),new(67,409,-63),new(49,412,-73),
            new(28,416,-80),new(0,417,-83)
        ];
        Vector3[] shoulder =
        [
            new(10,420,89),new(45,430,87),new(81,440,79),new(110,446,64),
            new(129,453,43),new(144,454,20),new(148,459,-12),new(137,478,-36),
            new(121,491,-64),new(111,502,-79),new(97,510,-95),new(76,518,-105),
            new(41,526,-110),new(0,529,-113)
        ];
        Vector3[] hem =
        [
            new(16,438,98),new(55,463,92),new(100,481,82),new(145,492,65),
            new(182,505,41),new(198,521,10),new(190,537,-24),new(159,550,-46),
            new(132,564,-65),new(150,592,-83),new(164,617,-98),new(135,642,-112),
            new(84,656,-120),new(0,661,-126)
        ];
        foreach(int side in new[]{-1,1})
        {
            Vector3 Cape(float u,float v)
            {
                var a=Drape(neck,u);
                var b=Drape(shoulder,u);
                var c=Drape(hem,u);
                var p=Vector3.Lerp(a,c,v)+(b-.5f*(a+c))*(4*v*(1-v));
                p.X*=side;
                return p;
            }
            Patch(65,20,Cape,Moss,side<0);
            Tube(Seam(78,t=>Cape(t,1)),5,Leaf);
            Vector3 Border(float u)
            {
                var inward=Vector3.Normalize(Cape(u,.9f)-Cape(u,1));
                var tangent=Cape(u+.005f,1)-Cape(u-.005f,1);
                var normal=Vector3.Normalize(Vector3.Cross(inward,tangent))*side;
                return Cape(u,1)+inward*9+normal*1.8f;
            }
            Stitch(Seam(104,Border),Thread,13,6,1.65f);
            if(side>0)
            {
                // The diagonal strap is also visible through the gap below the hood.
                Vector3 Back(float u,float v)
                {
                    float along=.90f-.267f*v+.022f*u;
                    return Cape(along,.15f+.85f*v)+new Vector3(1,0,-5+u*u);
                }
                LeatherStrip(Back);
            }
        }
    }

    void Hood()
    {
        // Bunch the hood in two rolls in front and let it sag at the nape.
        Vector3[] folds =
        [
            new(75,385,60),new(102,375,86),new(114,380,94),new(119,393,99),
            new(117,400,94),new(125,408,101),new(129,421,105),new(125,434,98),
            new(114,438,88),new(85,426,65)
        ];
        Vector3 Collar(float angle,float v)
        {
            var (s,c)=SinCos(angle);
            var f=Drape(folds,v);
            float back=Pow(Max(0,-c),2);
            float dip=Pow(Max(0,c),6);
            float ripple=2*Cos(3*angle+5*v);
            return new((f.X+ripple)*s,
                f.Y+back*(3+68*v*v)+dip*(22-18*v)+ripple,
                -9+(f.Z+ripple+9*back)*c);
        }
        Patch(72,27,(u,v)=>Collar(u*Tau,v),Moss);
        foreach(int side in new[]{-1,1})
            Stitch(Seam(36,t=>Collar(PI+side*.037f,.14f+.73f*t)),Thread,11,6,1.5f);
        Stitch(Seam(96,t=>Collar(Tau*t,.295f)),Thread,5,18,1.15f);
    }

    void Acorn()
    {
        Vector3[] nut=[new(24,427,17),new(27,440,19),new(21,460,15),new(9,472,7),new(1,476,1)];
        Vector3[] cap=[new(3,409,3),new(17,413,13),new(27,422,19),new(30,432,21),new(28,436,19)];
        static Vector3 Pin(Vector3[] profile,float angle,float v)
        {
            var p=Drape(profile,v);
            var (s,c)=SinCos(angle);
            return new(6+s*p.X,p.Y,110+c*p.Z+.1f*(p.Y-435));
        }
        // Pin through the folded collar, including the gap behind the cap.
        Ball(new(6,425,96),new(18,13,19),Bronze,20,10);
        Ball(new(4,407,107),new(6,10,6),Gold,14,10,-.3f);
        Patch(32,14,(u,v)=>Pin(nut,Tau*u,v),Gold);
        Patch(32,12,(u,v)=>Pin(cap,Tau*u,v),Bronze);
        Tube(Seam(32,t=>Pin(cap,Tau*t,.84f)),2,Gold);
        for(int i=0;i<8;i++)
            Tube(Seam(14,t=>Pin(nut,Tau*i/8,.16f+.75f*t)),.96f,Bronze,6);
        for(int i=0;i<12;i++)
        foreach(int side in new[]{-1,1})
            Tube(Seam(9,t=>Pin(cap,Tau*i/12+side*.91f*t,.24f+.58f*t)),1,Gold,6);
    }
}
