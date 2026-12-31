using CuiGuang.Core;
using System.Numerics;
using static System.MathF;

// 小铜豆 · a wind-up kitchen mechanic riding a pat of butter.
// The feet are planted in board space; the torso, head and hands have separate poses.
public static class Buddy
{
    readonly record struct Frame(Vector3 Origin, Quaternion Rotation)
    {
        public Vector3 P(float x, float y, float z) => Origin + V(x, y, z);
        public Vector3 V(float x, float y, float z) => Vector3.Transform(new Vector3(x, y, z), Rotation);
    }

    public static GameObject Create()
    {
        var m = new CookMesh();
        var mint = m.Mat("薄荷烤漆", .29f, .15f);
        var brass = m.Mat("蜜金黄铜", .25f, .69f);
        var nickel = m.Mat("拉丝镍", .32f, .60f);
        var joint = m.Mat("石墨橡胶", .48f, .08f);
        var lens = m.Mat("烟晶镜片", .15f, .46f);
        var led = m.Mat("月牙灯丝", .27f, .08f, 1.45f);
        var bulb = m.Mat("琥珀信标", .19f, .12f, 1.85f);
        var bag = m.Mat("焦糖牛皮", .56f);
        var glove = m.Mat("奶油帆布", .69f);
        var butter = m.Mat("金黄奶油", .245f, 0, .075f);
        const int jade = 0x69C9B1, deep = 0x246C64, gold = 0xF7BB61, bronze = 0xAE622E;
        const int graphite = 0x27232A, cream = 0xFFE6AD, saddle = 0xAA4E25;
        var xAxis = Vector3.UnitX;
        var yAxis = Vector3.UnitY;
        var zAxis = Vector3.UnitZ;
        var body = new Frame(new(.032f, .453f, -.014f), Quaternion.CreateFromYawPitchRoll(.195f, -.035f, -.225f));
        var head = new Frame(body.P(0, .308f, .005f), Quaternion.CreateFromYawPitchRoll(.25f, -.073f, -.168f));

        void Part(Frame frame, Material surface, int color, Vector3 p, Vector3 size, float edge) =>
            m.Box(surface, color, frame.Origin + Vector3.Transform(p, frame.Rotation), size, edge, frame.Rotation);
        void Dot(Material mat, int c, Vector3 center, float r) =>
            m.Ball(mat, c, center, new(r), default, 10, 6);

        // A wire wraps a flexible core. The normal frame follows a shallow bent axis.
        void Spring(Vector3 a, Vector3 mid, Vector3 b, float r, int turns)
        {
            int count = turns * 14;
            var path = new Vector3[count + 1];
            var wire = new Vector3[count + 1];
            for (int i = 0; i <= count; ++i)
            {
                float t = (float)i / count;
                var tangent = Vector3.Normalize(Vector3.Lerp(mid-a, b-mid, t));
                var up = Vector3.Normalize(Vector3.Cross(zAxis, tangent));
                var normal = Vector3.Cross(tangent, up);
                float phi = turns * Tau * t;
                path[i] = Vector3.Lerp(Vector3.Lerp(a, mid, t), Vector3.Lerp(mid, b, t), t);
                wire[i] = path[i] + r * (up * Cos(phi) + normal * Sin(phi));
            }
            m.Tube(joint, graphite, path, r*.83f, 10);
            m.Tube(nickel, 0x78665C, wire, r*.235f, 8);
        }

        void Screw(Frame f, float x, float y, float z, float r)
        {
            var at = f.P(x,y,z);
            var axis = f.V(0,0,1);
            m.Rod(brass, gold, at-axis*.003f, at+axis*.002f, r, 12);
            var d = f.V(.72f,.39f,0)*r;
            m.Rod(joint, 0x604034, at+axis*.0021f-d, at+axis*.0021f+d, .00135f, 5);
        }

        // Slightly softened butter corners and irregular melting beads on the front lip.
        m.Box(butter, 0xFFC337, new(0,.066f,0), new(.97f,.132f,.55f), .042f);
        foreach (var (x, radius) in new[] { (-.368f,.014f), (-.314f,.007f), (.167f,.008f), (.31f,.016f), (.353f,.005f) })
        {
            m.Ball(butter, 0xFFCE4E, new(x,.088f-radius,.271f), new(radius,radius*1.95f,radius*.65f), default,12,7);
        }
        // Two squat boots. Keep the welt flush against the board even while the torso leans.
        foreach (int sign in new[] {-1,1})
        {
            var boot = new Frame(new(sign*.174f, .132f, sign*-.011f), Quaternion.CreateFromAxisAngle(yAxis,.22f+sign*.295f));
            var ankle = boot.P(0,.077f,-.021f);
            var hip = body.P(sign*.114f,-.124f,0);
            Part(boot, joint, 0x49312A, new(0,.014f,.012f), new(.173f,.028f,.217f), .013f);
            Part(boot, brass, bronze, new(0,.032f,.012f), new(.169f,.019f,.21f), .009f);
            Part(boot, bag, saddle, new(0,.054f,.011f), new(.155f,.062f,.196f), .03f);
            m.Ball(brass, 0xE29849, boot.P(0,.054f,.057f), new(.081f,.036f,.057f), boot.Rotation, 18,9);
            Part(boot, bag, 0x613223, new(0,.083f,.011f), new(.145f,.014f,.032f), .006f);
            for (int k=-1;k<=1;k+=2) Dot(brass,gold,boot.P(k*.055f,.089f,.011f),.006f);
            m.Rod(joint, graphite, ankle-yAxis*.016f, ankle+yAxis*.018f, .06f, 20);
            m.Torus(brass, gold, ankle+yAxis*.015f, yAxis, .051f,.007f,22,7);
            var knee = (ankle+hip)*.5f+new Vector3(-.021f,.004f,.049f);
            Spring(ankle, knee, hip, .039f, sign<0 ? 5 : 4);
            m.Ball(joint, 0x413431, hip, new(.057f), default, 14,8);
        }

        // Enamel case, dark gasket, recessed ivory instrument panel and corner bolts.
        Part(body, mint, deep, new(0,-.116f,0), new(.402f,.068f,.246f),.032f);
        Part(body, brass, 0xBD7431, new(0,-.103f,0), new(.419f,.025f,.26f),.012f);
        Part(body, mint, jade, new(0,.009f,0), new(.438f,.268f,.278f),.069f);
        Part(body, mint, deep, new(0,.000f,.130f), new(.340f,.226f,.035f),.017f);
        Part(body, brass, gold, new(0,.003f,.144f), new(.323f,.208f,.023f),.011f);
        Part(body, mint, 0xFFE1A0, new(0,.002f,.154f), new(.302f,.188f,.017f),.008f);
        foreach (var k in new[]{-1,1})
        {
            Screw(body,k*.135f,.079f,.164f,.0085f);
            Screw(body,k*.135f,-.074f,.164f,.0085f);
            // Small exhaust slots extend around the sides, visible when the character banks.
            for(int j=0; j<3; ++j)
                Part(body, joint, 0x214645, new(k*.217f, -.071f+j*.025f,-.006f), new(.008f,.010f,.101f),.004f);
        }
        var front = body.V(0,0,1);
        var gauge = body.P(-.086f,.024f,.168f);
        m.Rod(brass, bronze, gauge-front*.006f,gauge+front*.008f,.043f,24);
        m.Torus(brass,gold,gauge+front*.009f,front,.037f,.0055f,22,7);
        m.Rod(mint,0x174D50,gauge+front*.007f,gauge+front*.010f,.035f,22);
        for(int i=0; i<7; ++i)
        {
            float theta = -.49f+i*.69f;
            Dot(led,cream,gauge+body.V(.026f*Cos(theta),.026f*Sin(theta),.011f),.0028f);
        }
        m.Rod(mint,0xFF5037,gauge+front*.012f,gauge+body.V(.017f,.018f,.012f),.003f,7);
        Dot(brass,gold,gauge+front*.013f,.005f);

        // A spanner, a short driver and a pencil protrude from a hand-stitched tool pouch.
        var wrench = body.P(.115f,.105f,.183f);
        m.Rod(nickel,0xC4D5D1,body.P(.071f,-.05f,.18f),wrench,.012f,10);
        var jaw = new Vector3[15];
        for (int j=0; j<jaw.Length; ++j)
        {
            float a = 2.05f+j*4.65f/(jaw.Length-1);
            jaw[j] = wrench+body.V(.026f*Cos(a),.026f*Sin(a),0);
        }
        m.Tube(nickel,0xE0E9DE,jaw,.009f,8);
        m.Rod(nickel,0xD4DBD5,body.P(.034f,-.034f,.181f),body.P(.038f,.095f,.181f),.006f,10);
        m.Ball(mint,0xD94A2B,body.P(.038f,.081f,.18f),new(.016f,.034f,.016f),body.Rotation,12,7);
        m.Rod(bag,0xFFB442,body.P(.008f,-.037f,.18f),body.P(-.013f,.075f,.18f),.009f,6);
        m.Rod(glove,cream,body.P(-.013f,.075f,.18f),body.P(-.018f,.093f,.18f),.009f,6,.001f);
        Part(body,bag,0x75351F,new(.051f,-.047f,.181f),new(.191f,.120f,.056f),.026f);
        Part(body,bag,saddle,new(.051f,-.039f,.205f),new(.192f,.104f,.030f),.015f);
        Part(body,bag,0x713322,new(.051f,.007f,.214f),new(.197f,.024f,.024f),.011f);
        for (int j=0;j<11;j++)
        {
            float x=-.027f+.015f*j;
            m.Rod(glove,0xFFC885,body.P(x,-.074f,.220f),body.P(x+.008f,-.074f,.220f),.0016f,5);
        }
        Part(body,bag,0xC66A35,new(.055f,-.016f,.226f),new(.035f,.057f,.014f),.006f);
        Screw(body,.055f,-.029f,.234f,.010f);

        // Reaching left hand high, right hand low. Each finger curls around the palm.
        foreach (int s in new[]{-1,1})
        {
            var baseJoint=body.P(s*.209f,.052f,0);
            var direction=body.V(s,0,0);
            m.Ball(joint,0x48352E,baseJoint,new(.064f),default,18,10);
            m.Torus(brass,bronze,baseJoint+direction*.024f,direction,.052f,.009f,22,8);
            var hand=new Frame(s<0 ? new(-.422f,.661f,.052f) : new(.49f,.403f,.059f),
                Quaternion.CreateFromYawPitchRoll(s<0 ? .08f : -.27f,.12f,s<0 ? -.33f : -.29f));
            var wrist=hand.Origin;
            var elbow=Vector3.Lerp(baseJoint,wrist,.51f)+new Vector3(.004f,s<0 ? .009f : -.023f,-.037f);
            Spring(baseJoint+direction*.028f,elbow,wrist,.042f,6);
            var axis=hand.V(s,0,0);
            m.Rod(bag,0x733322,wrist-axis*.021f,wrist+axis*.019f,.056f,20,.05f);
            m.Torus(brass,gold,wrist-axis*.016f,axis,.051f,.006f,24,7);
            m.Torus(glove,0xE5AF69,wrist+axis*.019f,axis,.046f,.007f,22,7);
            m.Ball(glove,cream,hand.P(s*.054f,0,0),new(.055f,.045f,.052f),hand.Rotation,18,10);
            for(int j=-1;j<=1;j++)
            {
                var start=hand.P(s*.074f,.007f,j*.029f);
                float reach=.127f-.012f*Abs(j);
                var knuckle=hand.P(s*reach,.004f,j*.038f);
                var tip=hand.P(s*(reach+(s<0 ? .022f : .004f)),s<0 ? -.016f : -.036f,j*.036f);
                m.Tube(glove,cream,[start,knuckle,tip],.0175f,9);
                Dot(glove,cream,knuckle,.0177f);
                Dot(glove,0xFFE1A0,tip,.0178f);
            }
            var thumb=hand.P(s*.079f,-.025f,.048f);
            m.Rod(glove,0xF6CA82,hand.P(s*.035f,-.007f,.024f),thumb,.025f,12,.022f);
            Dot(glove,cream,thumb,.022f);
        }

        var neck=body.P(0,.16f,0);
        m.Rod(joint,graphite,body.P(0,.121f,0),body.P(0,.215f,0),.102f,28);
        m.Torus(brass,gold,neck,body.V(0,1,0),.102f,.009f,26,8);
        Part(head,mint,0x7DD3B8,new(0,0,0),new(.474f,.268f,.303f),.091f);
        Part(head,mint,deep,new(0,.009f,-.041f),new(.477f,.229f,.047f),.023f);
        var gaze=head.V(0,0,1);
        foreach(int s in new[]{-1,1})
        {
            var ear=head.P(s*.232f,.003f,-.008f);
            var outward=head.V(s,0,0);
            m.Rod(joint,graphite,ear-outward*.011f,ear+outward*.014f,.067f,24);
            m.Rod(brass,bronze,ear+outward*.011f,ear+outward*.032f,.061f,24,.049f);
            m.Torus(brass,gold,ear+outward*.032f,outward,.045f,.006f,26,8);
            m.Rod(mint,deep,ear+outward*.029f,ear+outward*.035f,.037f,20);
            Dot(brass,gold,ear+outward*.036f,.012f);
            m.Rod(brass,bronze,head.P(s*.175f,.008f,.131f),head.P(s*.234f,.008f,.042f),.022f,10);

            var eye=head.P(s*.101f,.012f,.151f);
            m.Rod(joint,0x402B23,eye-gaze*.036f,eye+gaze*.029f,.100f,34);
            m.Rod(brass,0xCE7934,eye+gaze*.024f,eye+gaze*.055f,.096f,36,.092f);
            m.Torus(brass,gold,eye+gaze*.055f,gaze,.0825f,.012f,36,10);
            m.Torus(brass,0x8D492A,eye+gaze*.053f,gaze,.070f,.004f,34,7);
            m.Ball(lens,0x192330,eye+gaze*.048f,new(.073f,.073f,.019f),head.Rotation,30,14);
            var arc=new Vector3[13];
            for(int i=0;i<arc.Length;i++)
            {
                float a=.20f+i*(PI-.40f)/(arc.Length-1);
                arc[i]=eye+head.V(Cos(a)*.036f, Sin(a)*.034f-.016f,.067f);
            }
            m.Tube(led,0xFFDE83,arc,.009f,9);
            Dot(led,0xFFDE83,arc[0],.009f); Dot(led,0xFFDE83,arc[^1],.009f);
            Dot(led,0xFFF1CB,eye+head.V(-.035f,.040f,.061f),.006f);
            m.Ball(mint,0xF88059,head.P(s*.139f,-.080f,.143f),new(.026f,.011f,.006f),head.Rotation,12,7);
        }
        m.Rod(brass,bronze,head.P(-.021f,.014f,.184f),head.P(.021f,.014f,.184f),.016f,12);
        var smile=new Vector3[13];
        for(int i=0;i<smile.Length;i++)
        {
            float t=(i-6)/6f;
            smile[i]=head.P(t*.035f,-.092f+.016f*t*t,.142f+.004f*t*t);
        }
        m.Tube(joint,0x3F2928,smile,.0064f,8);
        Dot(joint,graphite,smile[0],.0064f); Dot(joint,graphite,smile[^1],.0064f);

        // A glass signal lamp on a backward-swept aerial.
        var socket=head.P(-.038f,.129f,-.028f);
        var signal=new Vector3(.028f,1.029f,-.035f);
        var shaft=Vector3.Normalize(signal-socket);
        m.Rod(brass,bronze,socket-shaft*.007f,socket+shaft*.023f,.042f,22,.031f);
        m.Torus(brass,gold,socket+shaft*.020f,shaft,.029f,.005f,20,7);
        m.Rod(nickel,0x514340,socket+shaft*.02f,signal,.012f,14,.009f);
        m.Rod(brass,gold,signal-shaft*.059f,signal-shaft*.037f,.018f,16,.029f);
        m.Ball(bulb,0xFF9D21,signal,new(.051f),default,24,14);
        m.Torus(brass,0xE68225,signal-shaft*.025f,shaft,.044f,.003f,24,6);
        Dot(led,0xFFF5C0,signal+new Vector3(-.017f,.023f,.039f),.01f);
        return m.Build("小铜豆 · 奶油滑手");
    }
}
