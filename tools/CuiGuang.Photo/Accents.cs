using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using CuiGuang.Core;
using static System.MathF;

// Floating garden. One object with one draw batch per material, metres in world space.
public static class Accents
{
    public static void Apply(Scene scene)
    {
        if (scene.Objects.Any(o => o.Name == "荷汀 · 晚灯")) return;
        var obj = new GameObject("荷汀 · 晚灯");
        new GardenMaker().Plant(obj);
        scene.Objects.Add(obj);
        var lake = scene.Objects.FirstOrDefault(o => o.Name == "湖岸远景");
        if (lake != null) scene.Reparent(obj, lake);
    }

    static readonly Vector3 Y = Vector3.UnitY;
    static Vector3 Dir(float a) => new(Cos(a), 0, Sin(a));
    static Vector3 Color(int c) => new((c >> 16) / 255f, (c >> 8 & 255) / 255f, (c & 255) / 255f);
    static Vector3 Mix(int a, int b, float t) => Vector3.Lerp(Color(a), Color(b), t);
    static Vector3 Normal(Vector3 v) => v.LengthSquared() < 1e-17f ? Y : Vector3.Normalize(v);

    sealed class Batch(Material material)
    {
        readonly List<Vertex> vertices = [];
        readonly List<int> indices = [];

        public void Finish(GameObject node)
        {
            if (vertices.Count > 0) node.Meshes.Add(new Mesh(vertices.ToArray(), indices.ToArray(), material));
        }

        public int Add(Vector3 p, Vector3 n, Vector3 c)
        {
            vertices.Add(new Vertex(p, Normal(n), new Vector4(Vector3.Clamp(c, Vector3.Zero, Vector3.One), 1), Vector2.Zero));
            return vertices.Count - 1;
        }

        public void Tri(int i, int j, int k)
        {
            indices.Add(i); indices.Add(j); indices.Add(k);
        }
        public void Strip(int i, int j)
        {
            Tri(i, i + 1, j);
            Tri(i + 1, j + 1, j);
        }
        public void Face(Vector3 p, Vector3 q, Vector3 r, Vector3 s, Vector3 a, Vector3 b)
        {
            var n = Normal(Vector3.Cross(q - p, s - p));
            var i = Add(p,n,a); Add(q,n,a); Add(s,n,b); Add(r,n,b);
            Strip(i, i + 2);
        }
        public void Stem(Vector3 p, float radius, float height, Vector3 bottom, Vector3 top, int sides=6)
        {
            for (int i = 0; i <= sides; i++)
            {
                var n = Dir(Tau * i / sides);
                int id = Add(p + n * radius, n, bottom);
                Add(p + n * radius * .76f + Y * height, n, top);
                if (i > 0) Strip(id - 2, id);
            }
        }
    }

    sealed class GardenMaker
    {
        readonly Random rng = new(19893);
        readonly Batch greens = new(new("莲叶 · 雨青", .81f, 0, .068f));
        readonly Batch petals = new(new("素蕊 · 胭脂", .51f, 0, .33f));
        readonly Batch gold = new(new("花心 · 蜜黄", .38f, .09f, .45f));
        readonly Batch wood = new(new("灯舟 · 茜木", .59f, .14f, .08f, 3));
        readonly Batch light = new(new("明纸 · 流火", .67f, 0, 3.2f));
        readonly Batch ripples = new(new("微澜", .59f, .05f, .18f));
        readonly Batch glimmer = new(new("倒映 · 星点", .44f, .06f, .94f));
        readonly List<(Vector3 p, float r)> pads = [];
        float Random(float a, float b) => a + (b-a)*rng.NextSingle();

        public void Plant(GameObject obj)
        {
            // A break between the two shelves keeps an uninterrupted path of light across the lake.
            Bed(-2.95f, -4.79f, 1.06f, true, 1);
            Bed(-1.32f, -5.37f, .82f, false, -1);
            Bed(-4.23f, -5.56f, .70f, false, 1);
            Bed( 2.07f, -5.73f, .98f, true, -1);
            Bed( 3.62f, -4.32f, 1.11f, false, 1);
            Bed( 4.80f, -5.05f, .65f, true, -1);
            SmallPatch(-5.3f, -6.2f, .78f);
            SmallPatch( 2.99f, -6.85f, .81f);
            SmallPatch(-3.6f, -7.24f, .67f);
            SmallPatch( 5.8f, -4.47f, .78f);

            Lantern(-3.88f, -9.8f, .88f, .31f);
            Lantern(-6.49f, -13.08f, .78f, -.16f);
            Lantern( 1.36f, -11.41f, .93f, -.35f);
            Lantern( 5.71f, -14.31f, .86f, .21f);
            Lantern(-4.22f, -19.3f, .83f, -.39f);
            Lantern( 3.18f, -22.2f, .77f, .54f);
            foreach (var b in new[]{greens, petals, gold, wood, light, ripples, glimmer}) b.Finish(obj);
        }

        void Bed(float x, float z, float s, bool pink, float hand)
        {
            Vector3 p = new(x,-.45f,z);
            Flower(p, .197f*s, pink);
            if (s > 1) Flower(p + new Vector3(.39f*hand,0,-.28f), .112f*s, !pink, true);
            TryPad(p + s * new Vector3(.252f*hand,0,.133f), .188f*s);
            TryPad(p + s * new Vector3(-.24f*hand,0,-.095f), .172f*s);
            TryPad(p + s * new Vector3(-.082f*hand,0,-.365f), .103f*s);
            Scatter(p,s);
            TryPad(p - Vector3.UnitZ*.027f*s, .089f*s);
            Ripple(p, .56f*s, .008f, .24f);
        }
        void SmallPatch(float x, float z, float s)
        {
            Vector3 p = new(x,-.45f,z);
            TryPad(p, .21f*s);
            Scatter(p,s);
        }
        void Scatter(Vector3 center, float s)
        {
            for (int i = 0; i < 15; i++)
            {
                var v = Dir(Random(0,Tau)) * Random(.31f,.86f) * s;
                TryPad(center + v * new Vector3(1.1f,1,.76f), Random(.063f,.18f)*s);
            }
            for (int k = 0; k < 6; k++)
            {
                var p = center + Dir(Random(0,Tau))*Random(.34f,.95f)*s;
                for (int i = 0; i < 12; i++)
                {
                    var c = p + Dir(Random(0,Tau))*Random(.014f,.204f)*s + Y * Random(.002f,.006f);
                    float r = Random(.007f,.026f)*s;
                    var tint = Mix(0x537F42,0xC4CF68,Random(0,1));
                    int index = greens.Add(c + Y*r*.1f,Y,tint);
                    for (int j=0; j<=6; j++)
                    {
                        var a = Dir(j*Tau/6);
                        int n = greens.Add(c + a * r * new Vector3(1,0,.78f), Y + a*.21f, tint*.84f);
                        if (j>0) greens.Tri(index,n,n-1);
                    }
                }
            }
        }

        void TryPad(Vector3 p, float radius)
        {
            if (pads.Any(other => Vector3.Distance(other.p, p) < (other.r + radius)*.96f)) return;
            pads.Add((p,radius));
            float rot = Random(0,Tau), cut = Random(.11f,.27f);
            float radialWarp = Random(-.12f,.09f);
            var baseColor = Mix(0x204E46,0x53804C,Random(0,1));
            var edge = Vector3.Lerp(baseColor,Color(0x9FAF5A),Random(.14f,.44f));
            const int sections = 32, rows = 4;
            var center = greens.Add(p+Y*.01f, Y, baseColor*.65f);
            int last = -1;
            for (int i=0; i<=sections; i++)
            {
                float a = rot + cut + (Tau-2*cut)*i/sections;
                var d = Dir(a);
                float wave = Sin(3*a+rot)*.12f + Sin(7*a)*.056f;
                float size = radius*(1 + Sin(a*5)*.022f + Cos(a*9)*.011f);
                for (int j=1; j<=rows; j++)
                {
                    float r = j == rows ? 1 : j*.305f;
                    float lift = (.035f*r + (.089f + wave*.44f)*r*r*r + radialWarp*r*d.Z);
                    var at = p + d*size*r + Y*(.01f + radius*lift);
                    var tint = Vector3.Lerp(baseColor,edge,r*r*r);
                    if (i%4==0) tint *= 1.12f;
                    int n = greens.Add(at, Y - d*(.04f+(.14f+wave*.6f)*r*r), tint);
                    if (i==0) continue;
                    if (j==1) greens.Tri(center,n,last-rows+1);
                    else greens.Strip(n-rows-1,n-1);
                }
                last = center+(i+1)*rows;
            }
        }

        void Flower(Vector3 p, float r, bool rose, bool bud = false)
        {
            float height = r * (bud ? .86f : .36f);
            greens.Stem(p, r*.047f,height+.015f,Color(0x2F6341),Color(0x90A552));
            p += height*Y;
            var tip = Color(rose ? 0xF1809A : 0xFFCFBC);
            var core = Color(rose ? 0xD46B72 : 0xE4A15E);
            var ivory = Color(rose ? 0xFFEADB : 0xFFF5D9);
            int layers = bud ? 2 : 3;
            for (int layer=0; layer<layers; layer++)
            {
                int count = (bud ? 6 : 9)-layer;
                for (int petal=0; petal<count; petal++)
                {
                    float a = Tau*petal/count + layer*.42f + Random(-.08f,.08f);
                    Vector3 d=Dir(a), t=Dir(a+PI/2);
                    float reach = (bud ? .36f-layer*.13f : 1-layer*.27f)*Random(.91f,1.04f);
                    float lift = (bud ? 1.14f+layer*.12f : .47f+layer*.22f)*Random(.91f,1.09f);
                    float width = (.40f-.044f*layer)*Random(.92f,1.03f);
                    Vector3 Point(float u, float v)
                    {
                        float b = Pow(Max(.005f,Sin(u*PI)),.60f);
                        float len = (bud ? .04f : .105f) + reach*(.9f*u + .1f*u*u) + .085f*b;
                        float h = lift*u + b*(.09f*v*v - .043f);
                        return p + r*(d*len + t*(v*width*b) + Y*h);
                    }
                    const int along=10, across=6;
                    for (int i=0; i<=along; i++)
                        for (int j=0; j<=across; j++)
                        {
                            float u=(float)i/along, v=2f*j/across-1;
                            var du=Point(u+.003f,v)-Point(u-.003f,v);
                            var dv=Point(u,v+.003f)-Point(u,v-.003f);
                            var tint=Vector3.Lerp(core,ivory,Min(1,u*3));
                            tint=Vector3.Lerp(tint,tip,Min(1,Pow(u,3)+.15f*v*v));
                            tint *= 1-.024f*Cos(v*5*PI)*Sin(PI*u);
                            int n=petals.Add(Point(u,v), Vector3.Cross(dv,du),tint);
                            if(i>0 && j>0) petals.Strip(n-across-2,n-1);
                        }
                }
            }
            if (bud) return;
            for (int i=0;i<24;i++)
            {
                float t=i*2.4f;
                float s=r*.174f*Sqrt((i+1)/24f);
                gold.Stem(p + Dir(t)*s,r*.028f,r*Random(.36f,.51f),Color(0xE4892C),Color(0xFFD660),4);
            }
            gold.Stem(p,r*.13f,.42f*r,Color(0xEAA02F),Color(0xFFDA4D),9);
        }

        void Ripple(Vector3 p,float r,float width,float intensity)
        {
            float start=Random(0,Tau);
            for (int i=0;i<5;i++)
            {
                float a=start+Tau*i/5, sweep=Random(.45f,1.15f);
                var tint=Mix(0x4C9A94,0xAFE0BB,Random(.06f,.56f)+intensity);
                int last=-1;
                for (int k=0;k<=16;k++)
                {
                    float u=k/16f, angle=a+u*sweep;
                    var dir=Dir(angle);
                    var center=p + dir * (r+.009f*Sin(9*angle)) + Y*.004f;
                    var side=dir*width*(.03f+Sin(PI*u));
                    int n=ripples.Add(center-side,Y,tint);
                    ripples.Add(center+side,Y,tint);
                    if(last>=0) ripples.Strip(n,last);
                    last=n;
                }
            }
        }

        void Lantern(float x,float z,float s,float yaw)
        {
            var p=new Vector3(x,-.45f,z);
            var a=Dir(yaw)*s;
            var b=Dir(yaw+PI/2)*s;
            var dark=Color(0x582720); var rim=Color(0xA55629);
            var goldPaper=Color(0xFFCD6E); var redPaper=Color(0xE2642D);
            for(int i=0;i<4;i++)
            {
                var right=p+(b+a)*.13f;
                Vector3 Panel(float width,float height,float side) => p + (b+a*side)*width + Y*height*s;
                void Band(Batch batch,float low,float high,float r1,float r2,Vector3 bottom,Vector3 top) =>
                    batch.Face(Panel(r1,low,-1),Panel(r1,low,1),Panel(r2,high,1),Panel(r2,high,-1),bottom,top);
                Band(wood,.004f,.061f,.135f,.198f,dark,rim);
                Band(wood,.061f,.064f,.198f,.122f,rim,dark);
                Band(light,.064f,.155f,.122f,.125f,redPaper,goldPaper);
                Band(light,.155f,.32f,.125f,.137f,goldPaper,Color(0xFF9140));
                Band(wood,.32f,.339f,.144f,.144f,dark,rim);
                Band(light,.339f,.34f,.144f,.001f,Color(0xFFAB54),Color(0xFFE5A0));
                wood.Stem(right+Y*.057f*s,.009f*s,.272f*s,dark,rim,4);
                (a,b)=(b,-a);
            }
            Ripple(p,.35f*s,.009f,.04f);
            for (int i=0;i<17;i++)
            {
                float t=i/17f;
                var center=p+Y*.006f+new Vector3(Random(-.044f,.044f),0,.22f+t*1.19f)*s;
                var half=Vector3.UnitX*Random(.066f,.153f)*(1-t*.84f)*s;
                var depth=Vector3.UnitZ*Random(.01f,.029f)*s;
                var tint=Mix(0xFFAD41,0xCE8754,t);
                glimmer.Face(center-half-depth,center-half+depth,center+half+depth,center+half-depth,tint,tint);
            }
        }
    }
}
