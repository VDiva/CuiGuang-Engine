using System.Numerics;
using CuiGuang.Core;
using static System.MathF;

public static class Kitchen
{
    public static GameObject Create()
    {
        var m = new CookMesh();
        var wood = m.Mat("栗木", .44f, kind: 10);
        var mint = m.Mat("磨旧薄荷漆", .52f, kind: 10);
        var tile = m.Mat("手工釉砖", .38f, kind: 11);
        var stone = m.Mat("米色石灰岩", .64f, kind: 11);
        var brass = m.Mat("黄铜", .25f, .84f, kind: 12);
        var copper = m.Mat("锻铜", .24f, .8f, kind: 12);
        var steel = m.Mat("烟熏铸铁", .35f, .55f);
        var enamel = m.Mat("搪瓷", .21f, .15f);
        var china = m.Mat("瓷器", .28f);
        var linen = m.Mat("亚麻", .85f);
        var leaves = m.Mat("常春藤", .53f, glow: .047f);
        var glass = m.Mat("雨夜", .4f, glow: .64f);
        var drops = m.Mat("水珠", .2f, glow: 1.1f);
        var glow = m.Mat("白炽灯", .24f, glow: 5);
        var warm = m.Mat("灯罩内壁", .29f, .37f, .78f);
        var powder = m.Mat("果蔬", .49f);
        var aqua = m.Mat("青釉", .27f, .04f, .12f, 11);
        var rng = new Random(78201);
        float R(float a, float b) => a + (b - a) * rng.NextSingle();
        var X = Vector3.UnitX; var Y = Vector3.UnitY; var Z = Vector3.UnitZ;
        const int gold = 0xE7A549, oak = 0x98502C, dark = 0x422A23, milk = 0xFFEDCF, black = 0x272529;
        void Box(Material mat, int c, float x, float y, float z, float w, float h, float d, float r = 0) =>
            m.Box(mat,c,new(x,y,z),new(w,h,d),r);
        void Orb(Material mat, int c, Vector3 p, float r, int n = 12) =>
            m.Ball(mat,c,p,new(r),sides:n,rings:n / 2);
        void Band(Material mat, int c, Vector3 p, float radius, float thickness, int sides = 24) =>
            m.Torus(mat,c,p,Y,radius,thickness,sides,6);
        void Lathe(Material mat, int c, Vector3 p, int n, params (float r, float y)[] curve)
        {
            Vector3 At(int i, int j)
            {
                float a = Tau*i/n;
                return p + new Vector3(Cos(a)*curve[j].r,curve[j].y,Sin(a)*curve[j].r);
            }
            for (int i=0;i<n;i++)
                for(int j=0;j+1<curve.Length;j++)
                    m.Quad(mat,c,At(i,j),At(i,j+1),At(i+1,j+1),At(i+1,j));
        }
        void Arch(Material mat, int c, float x, float y, float z, float rx, float ry, float w, float d, int n=54)
        {
            Vector3 Point(int i, float t, float depth)
            {
                float a = PI*i/n;
                return new(x+(rx+t)*Cos(a),y+(ry+t)*Sin(a),z+depth);
            }
            for(int i=0;i<n;i++)
            {
                m.Quad(mat,c,Point(i,0,0),Point(i,w,0),Point(i+1,w,0),Point(i+1,0,0));
                m.Quad(mat,c,Point(i,0,0),Point(i+1,0,0),Point(i+1,0,-d),Point(i,0,-d));
                m.Quad(mat,c,Point(i,w,0),Point(i,w,-d),Point(i+1,w,-d),Point(i+1,w,0));
            }
            foreach(float side in new[]{-1f,1f})
                Box(mat,c,x+side*(rx+w*.5f), (y-1.25f)*.5f,z-d*.5f,w,y+1.25f,d);
        }

        // Strips of hardwood floor, a plaster wall and individually glazed tiles.
        int[] floorTones=[0x8A583F,0x895C49,0x73442F,0x96593B,0x9C6846];
        for(int j=0;j<30;j++)
            for(int i=-3;i<=3;i++)
                Box(wood,floorTones[rng.Next(5)],i*3.7f+(j%3)*1.12f,-1.31f,3.6f-j*.48f,3.691f,.12f,.47f);
        Box(stone,0xC69D7E,-.5f,2.45f,-6.72f,9.4f,7.5f,.22f);
        Box(stone,0xC69D7E,-9.05f,2.45f,-6.72f,2.1f,7.5f,.22f);
        Box(stone,0xCEA885,6.3f,5,-6.72f,5.7f,1.45f,.22f);
        Box(stone,0x9A7761,-6.46f,-.21f,-6.72f,3.3f,2.7f,.22f);
        int[] ceramic=[0xE3C09E,0xD9B18E,0xE6BE99,0xDBB693,0xDDB494];
        for(int i=0;i<10;i++)
            for(int j=0;j<9;j++)
            {
                var x = -.64f+i*.51f;
                float y = 1.06f+j*.486f;
                int c = ceramic[rng.Next(5)];
                Box(tile,c,x,y,-6.573f,.50f,.475f,.065f);
                // Four chamfers catch the light on the uneven grout line.
                var a=new Vector3(x-.25f,y-.237f,-6.54f);
                var b=a+X*.50f; var d=a+Y*.474f; var e=b+Y*.474f;
                Vector3 ToFace(Vector3 q)=>Vector3.Lerp(q,new(x,y,-6.54f),.045f)+.009f*Z;
                m.Quad(tile,c,a,b,ToFace(b),ToFace(a));m.Quad(tile,c,b,e,ToFace(e),ToFace(b));
                m.Quad(tile,c,e,d,ToFace(d),ToFace(e));m.Quad(tile,c,d,a,ToFace(a),ToFace(d));
                m.Quad(tile,c,ToFace(a),ToFace(b),ToFace(e),ToFace(d));
            }

        // Curved reveal of the adjoining tiled washroom.
        float archX=6.3f, spring=2.03f, radius=2.24f;
        for(int i=0;i<64;i++)
        {
            Vector3 Edge(int k)=>new(archX+radius*Cos(PI*k/64),spring+radius*Sin(PI*k/64),-6.565f);
            var a=Edge(i);var b=Edge(i+1);
            m.Quad(stone,0xD4A777,a,new(a.X,4.56f,a.Z),new(b.X,4.56f,b.Z),b);
        }
        Arch(wood,dark,archX,spring,-6.36f,2.16f,2.23f,.46f,.52f);
        Arch(wood,0x884729,archX,spring,-6.32f,2.19f,2.26f,.37f,.1f);
        Arch(wood,0xAB6335,archX,spring,-6.27f,2.23f,2.30f,.065f,.1f);
        Arch(wood,0xAC6338,archX,spring,-6.29f,2.48f,2.55f,.055f,.1f);
        Arch(wood,0x6E351F,archX,spring,-6.30f,2.34f,2.41f,.055f,.08f);
        Box(stone,0x9CB3A6,7.18f,2,-10.35f,7.8f,6.8f,.2f);
        int[] wet=[0x386269,0x306571,0x346A76,0x44828A];
        for(int j=0;j<14;j++)
            for(int i=0;i<16;i++)
            {
                Box(aqua,wet[rng.Next(4)],3.85f+i*.47f,-1+j*.47f,-10.21f,.456f,.456f,.09f);
                if (i<8) Box(aqua,wet[rng.Next(4)],3.99f,-1+j*.47f,-6.75f-i*.47f,.14f,.456f,.456f);
            }
        var tub=new Vector3(7.6f,.66f,-9.1f);
        m.Ball(china,0xDEDEE1,tub,new(1.89f,.81f,.79f),sides:36,rings:16);
        m.Ball(china,0xFCF7EF,tub+.41f*Y,new(1.99f,.16f,.92f),sides:36,rings:10);
        for(int i=0;i<23;i++)Orb(china,0xE2EDF0,tub+new Vector3(R(-1.55f,1.55f),R(.52f,.68f),R(-.23f,.12f)),R(.07f,.19f),9);
        foreach(float s in new[]{-1,1})
            m.Rod(brass,gold,tub+new Vector3(s*1.22f,-.37f,.2f),tub+new Vector3(s*1.35f,-1.90f,.34f),.095f,12,.05f);
        m.Tube(brass,gold,[new(5.85f,.6f,-9.9f),new(5.85f,2.91f,-9.9f),new(5.92f,3.02f,-9.9f),new(6.17f,3.02f,-9.9f),new(6.25f,2.88f,-9.9f)],.038f,12);
        m.Rod(brass,gold,new(6.25f,2.94f,-9.9f),new(6.25f,2.77f,-9.9f),.045f,18,.19f);
        // Folding rack with a draped herringbone tea towel.
        foreach(float x in new[]{5.63f,7.43f})
            foreach(float s in new[]{-1,1})
            {
                m.Rod(wood,0xCA7C3C,new(x+s*.17f,-1.25f,-7.2f+s*.82f),new(x-s*.15f,2.47f,-7.2f-s*.42f),.057f,10);
                Orb(brass,gold,new(x,1.19f,-7.2f),.095f);
            }
        for(int i=0;i<4;i++)m.Rod(wood,0xC37A3C,new(5.4f,2.44f-.79f*i,-6.8f),new(7.65f,2.44f-.79f*i,-6.8f),.052f,12);
        Vector3 Fabric(int i,int j)
        {
            float u=i/25f,t=j/36f;
            float bend=Max(0,t-.78f);
            float fold = .19f * (1-Exp(-70*t));
            return new(6.03f+1.04f*u-.24f*t,2.55f-3.91f*t+5.9f*bend*bend+.019f*Sin(14*u+2*t),-6.76f+fold+.065f*Sin(14*u+3*t)+.35f*t+5.6f*bend*bend);
        }
        for(int i=0;i<25;i++)for(int j=0;j<36;j++)
            m.Quad(linen,j is 27 or 29 ? 0xAB4540 : 0xFFF2DF,Fabric(i,j),Fabric(i,j+1),Fabric(i+1,j+1),Fabric(i+1,j));

        // Blue rainy window, oak muntins, water trails and droplets on the pane.
        for (int j=0;j<28;j++)
        {
            int blue=0x25496B+j*0x010203;
            Box(glass,blue,-6.43f,.95f+j*.157f,-6.66f,3.42f,.158f,.04f);
        }
        for(int i=0;i<150;i++)
        {
            float x=R(-8,-4.9f),y=R(1.32f,4.55f);
            var a=new Vector3(x,y,-6.61f);
            var b=a+new Vector3(-.004f,R(.025f,.38f),0);
            float w=R(.002f,.009f);
            m.Quad(drops,0x7AB1DE,a-X*w,a+X*w,b+X*.001f,b-X*.001f);
            if(i%4==0)m.Ball(drops,0xAEE4FF,a,new(.015f,.025f,.011f),sides:6,rings:4);
        }
        Arch(wood,0x733E26,-6.43f,3.79f,-6.35f,1.48f,.62f,.18f,.28f);
        Arch(wood,0xC58049,-6.43f,3.79f,-6.30f,1.54f,.68f,.045f,.12f);
        for(int i=-1;i<=1;i++)
        {
            Box(wood,0x593C2D,-6.43f+i*.74f,2.72f,-6.47f,.068f,3.44f,.12f,.011f);
            Box(wood,0x654532,-6.43f,2.78f+i*.82f,-6.44f,3.05f,.08f,.12f,.012f);
        }
        Box(wood,oak,-6.44f,1.16f,-6.22f,3.48f,.18f,.72f,.035f);

        // Painted face frames around recessed Shaker panels and crescent brass pulls.
        void Cupboard(float x, float w, float z, float top)
        {
            Box(mint,0x688777,x,(top-1.25f)/2,z-.73f,w,top+1.25f,1.46f);
            Box(wood,0x76503A,x,top-.095f,z-.67f,w+.08f,.19f,1.62f,.032f);
            Box(stone,0xCE956D,x,top-.054f,z-.66f,w+.11f,.108f,1.65f,.026f);
            int count=(int)Round(w/1.18f);
            float width=w/count;
            for(int i=0;i<count;i++)
            {
                float cx=x-w*.5f+(i+.5f)*width;
                int c=i%2==0?0x789887:0x7D9E90;
                Box(mint,0x516C60,cx,top-1.10f,z+.018f,width-.025f,1.71f,.05f);
                Box(mint,c,cx,top-.389f,z+.068f,width-.04f,.346f,.12f,.022f);
                Box(mint,0x6D8B7A,cx,top-1.27f,z+.048f,width-.12f,1.28f,.094f);
                foreach(float s in new[]{-1,1})
                {
                    Box(mint,c,cx+s*(width*.5f-.083f),top-1.27f,z+.102f,.12f,1.36f,.08f);
                    Box(mint,c,cx,top-1.27f+s*.62f,z+.102f,width-.25f,.12f,.08f);
                    Box(mint,0x94AC93,cx+s*(width*.5f-.16f),top-1.27f,z+.098f,.035f,1.115f,.034f);
                }
                m.Ball(brass,gold,new(cx,top-.403f,z+.138f),new(.162f,.087f,.115f),sides:16,rings:8);
                Box(brass,0xC27C31,cx,top-.455f,z+.18f,.33f,.024f,.16f);
                Orb(brass,gold,new(cx+width*.34f,top-.79f,z+.175f),.059f,12);
            }
        }
        Cupboard(-4.02f,6.71f,-4.33f,.88f);
        Cupboard(2.75f,2.21f,-4.33f,.94f);

        // Cast iron range with nickel bands and brass dials.
        Box(steel,0x232126,.49f,-.2f,-5.01f,2.31f,2.16f,1.61f,.052f);
        Box(steel,0x473C36,.49f,.60f,-4.16f,2.27f,.41f,.103f,.04f);
        Box(steel,0x292529,.49f,-.34f,-4.15f,2.19f,1.33f,.11f,.055f);
        Box(enamel,0x201C21,.49f,-.49f,-4.091f,1.89f,.76f,.038f,.017f);
        Box(steel,0xBBB1A2,.49f,.845f,-4.15f,2.31f,.075f,.16f,.027f);
        Box(steel,0x968477,.49f,.36f,-4.10f,2.26f,.043f,.11f,.02f);
        m.Rod(brass,gold,new(-.42f,.163f,-3.93f),new(1.4f,.163f,-3.93f),.043f,20);
        foreach(float x in new[]{-.42f,1.4f})
        {
            m.Rod(brass,0xBD732C,new(x,.163f,-4.13f),new(x,.163f,-3.93f),.059f);
            Orb(brass,gold,new(x,.163f,-3.93f),.065f);
        }
        for(int i=0;i<5;i++)
        {
            var p=new Vector3(-.365f+.418f*i,.61f,-4.104f);
            m.Rod(brass,gold,p,p+.10f*Z,.10f,24,.075f);
            m.Torus(brass,0xFFD989,p+.103f*Z,Z,.067f,.011f,20,6);
            m.Rod(steel,black,p+.103f*Z,p+.109f*Z,.052f,16);
            m.Rod(brass,gold,p+.11f*Z,p+.11f*Z+Y*.044f,.007f,8);
        }
        foreach(float x in new[]{-.05f,1.04f})
        {
            Band(steel,0x363034,new(x,.94f,-4.9f),.399f,.047f);
            for(int i=0;i<6;i++)
            {
                var a=Tau*i/6;var q=new Vector3(Cos(a),0,Sin(a));
                m.Rod(steel,0x49403F,new Vector3(x,.963f,-4.9f)+q*.22f,new Vector3(x,.963f,-4.9f)+q*.459f,.033f,8);
            }
        }
        // Buttercream whistling kettle, rolled rim, handle and angled spout.
        var kettle = new Vector3(.055f,.995f,-4.93f);
        Lathe(enamel,0xFFD287,kettle,44,(.32f,0),(.403f,.04f),(.419f,.094f),(.405f,.37f),(.373f,.50f),(.31f,.59f),(.24f,.63f),(.18f,.65f));
        Band(steel,black,kettle+.043f*Y,.401f,.023f,32);
        m.Ball(enamel,0xFFE0A4,kettle+Y*.64f,new(.237f,.063f,.237f),sides:26,rings:10);
        Band(brass,gold,kettle+Y*.651f,.215f,.014f);
        Orb(steel,black,kettle+Y*.728f,.061f);
        m.Rod(enamel,0xFFD383,kettle+new Vector3(.291f,.37f,0),kettle+new Vector3(.541f,.594f,0),.114f,22,.057f);
        m.Rod(brass,gold,kettle+new Vector3(.533f,.577f,0),kettle+new Vector3(.57f,.61f,0),.068f,18);
        m.Tube(steel,black,Enumerable.Range(0,26).Select(i=>kettle+new Vector3(.314f*Cos(PI*i/25),.552f+.372f*Sin(PI*i/25),0)).ToArray(),.039f,12);
        foreach(float sign in new[]{-1,1})Orb(brass,gold,kettle+new Vector3(sign*.31f,.551f,0),.053f);
        // Red lacquered Dutch oven.
        var pot=new Vector3(2.27f,.944f,-4.858f);
        Lathe(enamel,0xCB180D,pot,48,(.354f,0),(.427f,.023f),(.462f,.087f),(.494f,.425f),(.493f,.494f),(.453f,.508f));
        Band(steel,0x37171A,pot+Y*.033f,.417f,.017f,32);
        Band(enamel,0x660E11,pot+Y*.506f,.486f,.025f,36);
        m.Ball(enamel,0xBE110D,pot+Y*.518f,new(.494f,.112f,.494f),sides:38,rings:12);
        Band(enamel,0xF23918,pot+Y*.525f,.49f,.014f,32);
        m.Rod(steel,black,pot+Y*.612f,pot+Y*.69f,.06f,16,.09f);
        m.Ball(enamel,0x941014,pot+Y*.688f,new(.114f,.041f,.112f),sides:18,rings:8);
        foreach(float s in new[]{-1,1})
            m.Tube(enamel,0xAB120A,Enumerable.Range(0,14).Select(i=>pot+new Vector3(s*(.448f+.166f*Sin(PI*i/13)),.397f+.038f*Sin(PI*i/13),.146f*Cos(PI*i/13))).ToArray(),.032f,10);

        // Three hammered pans hanging from a brass rail. Each surface faces slightly
        // away from its neighbours to vary the grazing copper highlights.
        Box(wood,0x95522D,1.04f,4.48f,-6.05f,3.91f,.11f,.83f,.023f);
        m.Rod(brass,0xC2893A,new(-.58f,4.167f,-5.90f),new(2.94f,4.167f,-5.90f),.038f,18);
        foreach(float x in new[]{-.575f,2.925f})
        {
            Box(wood,oak,x,4.20f,-6.464f,.155f,.53f,.132f,.018f);
            m.Rod(brass,gold,new(x,4.17f,-6.48f),new(x,4.17f,-5.90f),.047f,14);
            Orb(brass,gold,new(x,4.17f,-5.9f),.071f);
        }
        for(int i=0;i<3;i++)
        {
            float r = i==0?.453f:.505f;
            var p=new Vector3(.15f+1.035f*i,3.22f-(i==0?0:.086f),-5.994f);
            var axis=Vector3.Normalize(new Vector3(-.295f+.098f*i,.095f,1));
            m.Rod(copper,0xCA672C,p-axis*.135f,p+axis*.106f,r,48,r*.897f);
            m.Torus(copper,0xE8863E,p+axis*.093f,axis,r*.891f,r*.067f,48,9);
            m.Torus(copper,0xD97633,p-axis*.125f,axis,r,.017f,44,7);
            m.Ball(copper,0xCC662E,p+.114f*axis,new(r*.86f,r*.86f,.048f),
                Quaternion.CreateFromYawPitchRoll(Atan2(axis.X,axis.Z),-Asin(axis.Y),0),34,15);
            var a=p+Y*(r-.025f)+Z*.025f;var b=new Vector3(p.X,4.131f,-5.875f);
            m.Rod(brass,gold,a,a+.125f*Y,.072f,14,.04f);
            m.Rod(steel,0x37231B,a+.082f*Y,b,.043f,14,.052f);
            m.Torus(steel,black,b+Y*.044f,Z,.055f,.024f,18,8);
            m.Torus(brass,gold,b+Y*.061f,X,.068f,.015f,18,6);
            Orb(brass,0xF2B657,b-.052f*Y+.053f*Z,.017f,8);
        }

        // Open hutch with turned clay canisters, ceramic blue stripes, and cork stoppers.
        Box(mint,0x496156,-2.25f,2.77f,-6.45f,2.84f,3.94f,.12f);
        for(int i=0;i<12;i++)Box(mint,0x617464,-3.57f+i*.236f,2.77f,-6.374f,.224f,3.91f,.052f);
        foreach(float x in new[]{-3.624f,-.826f})
        {
            Box(mint,0x829780,x,2.77f,-6.04f,.16f,3.94f,.86f,.022f);
            Box(mint,0x9AAB90,x,2.77f,-5.596f,.225f,3.94f,.067f,.018f);
        }
        foreach(float y in new[]{.928f,2.075f,3.16f,4.38f})
        {
            Box(mint,0x718C7C,-2.22f,y,-6.034f,2.83f,.103f,.848f,.023f);
            Box(wood,0xA96939,-2.22f,y-.027f,-5.61f,2.83f,.027f,.027f);
        }
        void Jar(float x,float y,float z,float h,int c,bool stripe)
        {
            float radius=h*.298f;
            var p=new Vector3(x,y,z);
            Lathe(china,c,p,18,(radius*.72f,0),(radius,.043f),(radius,.77f*h),(radius*.85f,.86f*h),(radius*.69f,.90f*h));
            m.Rod(stripe?china:wood,stripe?milk:0x9F6540,p+Y*h*.89f,p+Y*h*.965f,radius*.82f,16);
            if(stripe)
            {
                Band(china,0x304F83,p+Y*h*.772f,radius,.013f,18);
                Band(china,0x426190,p+Y*h*.715f,radius,.006f,18);
                Orb(china,milk,p+Y*h,radius*.237f,10);
            }
            else Band(brass,gold,p+Y*h*.864f,radius*.769f,.018f,16);
        }
        int[] jars=[0xE5C393,0xFBEAC9,0xB16829,0x738868,0xD0AC6C];
        for(int row=0;row<3;row++)for(int i=0;i<5;i++)
        {
            int k=rng.Next(5);
            Jar(-3.33f+.515f*i,row==0?.98f:row==1?2.128f:3.213f,R(-6.1f,-5.88f),R(.456f,.779f),jars[k],k<=1);
        }
        var jug=new Vector3(-.972f,.878f,-4.973f);
        Lathe(china,0xF7DBAC,jug,28,(.20f,0),(.24f,.034f),(.251f,.466f),(.269f,.511f),(.246f,.516f),(.215f,.12f));
        Band(china,0x325087,jug+.438f*Y,.252f,.016f);
        Band(china,0xFFF3D3,jug+.511f*Y,.265f,.015f);
        for(int i=0;i<5;i++)
        {
            var d=Vector3.Normalize(new Vector3(-.41f+i*.21f,1,R(-.23f,.24f)));
            var h=jug+d*R(.755f,1.062f);
            m.Rod(wood,0xA75E2D,jug+.129f*Y,h,.027f,10);
            m.Ball(wood,i%2==0?0xAE6435:0xC18B51,h+d*.116f,new(.085f,.161f,.041f),
                Quaternion.CreateFromYawPitchRoll(R(-.6f,.6f),0,-Atan2(d.X,d.Y)),14,9);
        }
        var bowl=new Vector3(-1.90f,.882f,-4.627f);
        Lathe(china,0xE8CBA5,bowl,36,(.21f,0),(.31f,.085f),(.417f,.255f),(.463f,.378f),(.422f,.378f),(.269f,.117f));
        Band(china,0xFFF1CE,bowl+Y*.378f,.449f,.019f);
        for(int i=0;i<6;i++)
        {
            float a=i*Tau/6;
            m.Ball(powder,i%2==0?0xF4BB15:0xF4A90B,bowl+new Vector3(Sin(a)*.235f,.39f,Cos(a)*.235f),new(.135f,.128f,.158f),sides:15,rings:9);
        }
        Orb(powder,0xFADB28,bowl+Y*.539f,.174f,16);

        // A porcelain tea set beneath the blue window.
        var tea = new Vector3(-5.51f,.881f,-4.72f);
        m.Ball(china,0xFFECCC,tea+Y*.302f,new(.359f,.322f,.359f),sides:27,rings:15);
        Band(china,milk,tea+Y*.046f,.194f,.033f);
        m.Torus(china,milk,tea+new Vector3(.343f,.33f,0),Z,.181f,.032f,24,8);
        m.Tube(china,milk,[tea+new Vector3(-.224f,.18f,0),tea+new Vector3(-.392f,.321f,0),tea+new Vector3(-.488f,.504f,0),tea+new Vector3(-.562f,.571f,0)],.061f,14);
        m.Ball(china,milk,tea+Y*.611f,new(.224f,.065f,.224f),sides:22,rings:8);
        Orb(china,milk,tea+Y*.703f,.054f);
        Band(china,0x37579E,tea+Y*.613f,.216f,.011f);
        for(int i=0;i<8;i++)
        {
            float a=i*Tau/8;
            var pt=tea+new Vector3(Cos(a)*.089f,.322f+Sin(a)*.085f,.34f);
            m.Ball(china,0x325399,pt,new(.068f,.03f,.018f),Quaternion.CreateFromAxisAngle(Z,a),10,6);
        }
        var cup=tea+new Vector3(.712f,.027f,.05f);
        Lathe(china,milk,cup,22,(.104f,0),(.148f,.038f),(.179f,.261f),(.166f,.264f),(.142f,.093f));
        Band(china,0x2B4980,cup+.225f*Y,.174f,.01f,20);
        m.Torus(china,milk,cup+new Vector3(.178f,.146f,0),Z,.069f,.016f,16,6);
        m.Rod(china,milk,cup-.025f*Y,cup,.244f,22,.274f);

        // Spun brass pendant with an open reflector and a visible pearl bulb.
        var lamp=new Vector3(-1.12f,3.17f,-3.65f);
        m.Rod(steel,black,lamp+Y*.49f,lamp+Y*2.2f,.026f,12);
        Lathe(brass,0xBC772D,lamp,60,(.707f,-.055f),(.689f,.047f),(.644f,.137f),(.569f,.231f),(.451f,.315f),(.317f,.374f),(.17f,.414f),(.12f,.444f));
        Lathe(warm,0xFFC654,lamp,48,(.697f,-.058f),(.65f,.041f),(.434f,.274f),(.17f,.345f),(.097f,.365f));
        Band(brass,0xFFBD53,lamp-Y*.06f,.708f,.021f,56);
        Band(brass,0xD99239,lamp+Y*.418f,.145f,.024f);
        m.Rod(brass,gold,lamp+Y*.39f,lamp+Y*.632f,.145f,24,.088f);
        Band(brass,0xFCB95F,lamp+Y*.562f,.116f,.018f);
        m.Rod(brass,gold,lamp+Y*.121f,lamp+Y*.43f,.074f,18);
        Orb(glow,0xFFE384,lamp,.127f,26);
        var lantern=new Vector3(-4.32f,3.70f,-6.05f);
        Box(brass,0x865328,-4.56f,3.809f,-6.506f,.177f,.437f,.079f,.025f);
        m.Tube(brass,0xC38235,[lantern+new Vector3(-.24f,.103f,-.44f),lantern+new Vector3(-.24f,.345f,-.345f),lantern+new Vector3(-.17f,.483f,-.196f),lantern+new Vector3(-.061f,.571f,-.042f),lantern+Y*.576f,lantern+Y*.415f],.028f);
        Lathe(brass,0xA96224,lantern,8,(.299f,.202f),(.312f,.222f),(.273f,.252f),(.098f,.381f),(.055f,.452f));
        Band(brass,0xE9A748,lantern+Y*.218f,.301f,.018f,8);
        Lathe(brass,0xA96224,lantern,8,(.035f,-.35f),(.197f,-.241f),(.199f,-.188f));
        Orb(brass,gold,lantern-Y*.36f,.044f);
        for(int i=0;i<6;i++)
        {
            var r=new Vector3(Cos(i*Tau/6+.42f),0,Sin(i*Tau/6+.42f));
            m.Rod(brass,0x855327,lantern-Y*.2f+r*.165f,lantern+Y*.227f+r*.246f,.017f,9);
        }
        m.Ball(glow,0xFFB947,lantern,new(.107f,.162f,.103f),sides:22,rings:12);
        m.Rod(brass,gold,lantern+Y*.131f,lantern+Y*.263f,.058f,12);

        // Folded leaf blades with a central spine and serrated silhouettes.
        int[] leafTones=[0x56811F,0x64821C,0x7F9C26,0x4B6F1B,0x2D5318,0x9AAB32];
        void Leaf(Vector3 root, Vector3 tip, float twist)
        {
            var dir=tip-root; var f=Vector3.Normalize(dir);
            var axis=Vector3.Normalize(Vector3.Cross(f,new Vector3(.012f,.031f,1)));
            axis=Vector3.Transform(axis,Quaternion.CreateFromAxisAngle(f,twist));
            var normal=Vector3.Normalize(Vector3.Cross(axis,f));
            float length=dir.Length();
            int c=leafTones[rng.Next(leafTones.Length)];
            for(int side=-1;side<=1;side+=2)
            {
                var last=root;var edge=root;
                for(int j=1;j<=5;j++)
                {
                    float t=j/5f;
                    var mid=root+dir*t+Z*(.17f*length*Sin(t*PI));
                    var next=mid+length*Sin(Pow(t,.72f)*PI)*(.30f*side*axis+normal*.091f);
                    m.Quad(leaves,c,last,mid,next,edge);
                    last=mid;edge=next;
                }
            }
        }
        void Vine(Vector3 start, float length, float spread)
        {
            float phase=R(0,Tau);
            var old=start;
            int n=(int)(length/.117f);
            for(int j=0;j<n;j++)
            {
                float t=(j+1f)/n;
                var p=start-Y*(t*length)+X*Sin(phase+5*t)*spread+Z*(.056f*Sin(phase+12*t));
                m.Rod(leaves,0x445222,old,p,.012f,5);
                float w=R(.22f,.398f)*(1-t*.46f);
                Leaf(p,p+w*new Vector3((j%2==0?1:-1)*R(.6f,1.04f),R(-1.1f,-.38f),R(.26f,.77f)),R(-1.15f,1.15f));
                old=p;
            }
        }
        for(int i=0;i<9;i++)Vine(new(R(-7.69f,-6.468f),4.7f,R(-5.75f,-5.1f)),R(1.9f,3.74f),R(.1f,.36f));
        for(int i=0;i<7;i++)Vine(new(R(3.19f,3.91f),4.78f,R(-6.12f,-5.58f)),R(.93f,2.43f),R(.06f,.24f));
        for(int i=0;i<4;i++)Vine(new(R(7.46f,8.2f),4.72f,-6.01f),R(.73f,2.81f),.16f);
        var planter=new Vector3(-4.18f,.882f,-5.24f);
        Lathe(stone,0xAA5F40,planter,20,(.235f,0),(.291f,.34f),(.33f,.36f),(.33f,.446f),(.281f,.446f));
        Band(stone,0xBB724F,planter+Y*.44f,.312f,.018f);
        for(int i=0;i<33;i++)
        {
            var p=planter+new Vector3(R(-.131f,.131f),.365f,R(-.12f,.12f));
            var d=new Vector3(R(-.411f,.412f),R(.287f,.8f),R(-.35f,.382f));
            m.Rod(leaves,0x516015,p,p+d,.01f,5);
            Leaf(p+d*.66f,p+d*1.22f,R(-.93f,.93f));
            Leaf(p+d*.69f,p+d*.55f+new Vector3(R(-.337f,.337f),R(-.095f,.26f),.246f),R(-.93f,.93f));
        }


        // Two-tier brass service trolley behind the left corner of the table.
        var cart=new Vector3(-5.055f,0,-3.12f);
        foreach(float sx in new[]{-1f,1f})foreach(float sz in new[]{-1f,1f})
        {
            var foot=cart+new Vector3(.854f*sx,0,.43f*sz);
            m.Rod(brass,gold,foot-.162f*Y,foot+1.48f*Y,.027f,12);
            foreach(float y in new[]{.117f,1.222f,1.405f})
                m.Rod(brass,0xC78432,foot+(y-.028f)*Y,foot+(y+.028f)*Y,.047f,12);
            Orb(brass,gold,foot+1.478f*Y,.044f);
            m.Torus(steel,black,foot-.126f*Y,Z,.104f,.037f,18,7);
            m.Rod(brass,gold,foot-.126f*Y-.042f*Z,foot-.126f*Y+.042f*Z,.075f,16);
            Orb(brass,0xFFE591,foot-.126f*Y+.046f*Z,.023f,8);
        }
        foreach(float y in new[]{.115f,1.221f})
        {
            var p=cart+Y*y;
            m.Box(wood,0x7B4228,p,new(1.69f,.052f,.861f),.014f);
            foreach(float s in new[]{-1f,1f})
            {
                m.Box(brass,0xC89040,p+s*.43f*Z,new(1.71f,.084f,.047f),.012f);
                m.Box(brass,0xC89040,p+s*.854f*X,new(.045f,.084f,.873f),.011f);
                m.Rod(brass,gold,p+new Vector3(-.85f,.17f,s*.43f),p+new Vector3(.85f,.17f,s*.43f),.017f,10);
                m.Rod(brass,gold,p+new Vector3(s*.854f,.17f,-.43f),p+new Vector3(s*.854f,.17f,.43f),.018f,10);
            }
        }
        m.Tube(brass,gold,[new(-5.91f,1.38f,-3.55f),new(-6.053f,1.66f,-3.55f),new(-6.099f,1.712f,-3.476f),
            new(-6.099f,1.712f,-2.764f),new(-6.053f,1.66f,-2.69f),new(-5.91f,1.38f,-2.69f)],.029f,10);
        for(int i=0;i<10;i++)
        {
            var p=cart+new Vector3(.12f+R(-.019f,.02f),.15f+i*.047f,.015f);
            float r=i<5?.39f:.325f;
            Lathe(china,0xFFE6BD,p,24,(r*.64f,0),(r*.82f,.018f),(r,.074f),(r,.093f),(r*.73f,.052f),(.01f,.052f));
            Band(china,i%4==0?0x5875A1:milk,p+.084f*Y,r,.009f,24);
        }
        var coffee=cart+new Vector3(.093f,1.272f,-.058f);
        Lathe(china,milk,coffee,32,(.17f,0),(.209f,.045f),(.261f,.152f),(.252f,.295f),(.197f,.39f),(.162f,.4f));
        Band(china,0x3C5692,coffee+.388f*Y,.19f,.009f);
        m.Ball(china,0xFFEDD4,coffee+Y*.411f,new(.183f,.036f,.183f),sides:20,rings:8);
        Orb(china,milk,coffee+Y*.473f,.051f);
        m.Torus(china,milk,coffee+new Vector3(.232f,.233f,0),Z,.111f,.023f,18,7);
        m.Tube(china,milk,[coffee+new Vector3(-.199f,.14f,0),coffee+new Vector3(-.303f,.215f,0),
            coffee+new Vector3(-.401f,.399f,0),coffee+new Vector3(-.479f,.412f,0)],.044f,10);
        foreach(float sign in new[]{-1f,1f})
            for(int j=0;j<5;j++)
            {
                float a=Tau*j/5;
                m.Ball(china,0x2D529A,coffee+new Vector3(.07f*sign+Cos(a)*.044f,.218f+.052f*Sin(a),.242f),
                    new(.043f,.019f,.014f),Quaternion.CreateFromAxisAngle(Z,a),8,5);
            }
        var mug=cart+new Vector3(.579f,1.273f,.122f);
        Lathe(china,milk,mug,20,(.074f,0),(.107f,.035f),(.136f,.224f),(.123f,.223f),(.077f,.033f));
        Band(china,0x335CAA,mug+.19f*Y,.13f,.009f);
        m.Torus(china,milk,mug+new Vector3(.133f,.129f,0),Z,.064f,.013f,15,5);
        Vector3 Towel(int i,int j)
        {
            float u=i/20f,t=j/22f;
            return cart+new Vector3(-.72f+.46f*u+.02f*Sin(9*t),1.451f-.952f*t+.009f*Sin(15*u),
                .383f+.112f*(1-Exp(-t*34))+.032f*Sin(u*18+t*3));
        }
        for(int i=0;i<20;i++)for(int j=0;j<22;j++)
            m.Quad(linen,i is 2 or 4 or 16 or 18 || j is 18 or 20 ? 0xB0282B : 0xFFF6DA,Towel(i,j),Towel(i,j+1),Towel(i+1,j+1),Towel(i+1,j));

        return m.Build("雨夜厨房 · 餐具和橱柜");
    }
}
