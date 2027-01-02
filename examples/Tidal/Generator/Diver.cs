using System;
using System.Collections.Generic;
using System.Numerics;
using CuiGuang.Core;
using V = System.Numerics.Vector3;
using static System.MathF;

static partial class Ocean
{
    // One indexed mesh per joint. Soft suit, articulated seals and ceramic shells
    // use vertex colours so separate material draws aren't needed for the trim.
    readonly record struct SuitRing(float Y, float Width, float Depth, float X=0, float Z=0)
    {
        public V At(float a) => new(X + Width * Cos(a), Y, Z + Depth * Sin(a));
    }

    sealed class SuitPart
    {
        public readonly GameObject Node;
        readonly List<Vertex> vertices = new();
        readonly List<int> indices = new();
        public SuitPart(GameObject parent, string name, V offset)
        {
            Node = Add("潜水员 · " + name, offset);
            scene.Reparent(Node, parent, false);
        }
        public void Finish()
        {
            Node.MaterialSlots[0] = new MaterialSlot { Roughness=.44f, Metallic=.13f };
            Node.Meshes.Add(new Mesh(vertices.ToArray(),indices.ToArray(),new Material("深海陶瓷",.44f,.13f)));
        }

        static Vector4 Pigment(int rgb) =>
            new((rgb >> 16 & 255)/255f, (rgb >> 8 & 255)/255f, (rgb & 255)/255f, 1);

        public void Shell(int c, int n, params SuitRing[] rings)
        {
            int b = vertices.Count;
            for (int j = 0; j < rings.Length; j++)
            for (int i = 0; i < n; ++i)
            {
                float angle = Tau * i / n;
                var r = rings[j];
                V p = r.At(angle);
                var up = rings[Math.Min(rings.Length-1,j+1)].At(angle) - rings[Math.Max(0,j-1)].At(angle);
                var along = new V(-r.Width*Sin(angle), 0, r.Depth*Cos(angle));
                var normal = V.Normalize(V.Cross(up,along));
                vertices.Add(new Vertex(p,normal,Pigment(c),new Vector2((float)i/n,(float)j/(rings.Length-1))));
                if (j==0) continue;
                int prev = b + n*(j-1) + i, next = b + n*(j-1) + (i+1)%n;
                indices.AddRange([prev,prev+n,next, next,prev+n,next+n]);
            }
            void Cap(SuitRing r, int sign)
            {
                int v = vertices.Count;
                for (int k=0;k<n;k++)
                    vertices.Add(new Vertex(r.At(sign*Tau*k/n),-sign*V.UnitY,Pigment(c),Vector2.Zero));
                for(int i=1;i<n-1;++i) indices.AddRange([v,v+i,v+i+1]);
            }
            Cap(rings[0],1);
            Cap(rings[^1],-1);
        }

        public void Oval(int c, V p, V radii, int n=10, int lat=5, float tilt=0)
        {
            var rot = Quaternion.CreateFromAxisAngle(V.UnitZ,tilt);
            int b = vertices.Count;
            for(int j=0;j<=lat;j++)
            {
                float v = PI * ((float)j/lat - .5f);
                for(int i=0;i<n;i++)
                {
                    float a = Tau*i/n;
                    V d = j==0 ? -V.UnitY : j==lat ? V.UnitY : new V(Cos(a)*Cos(v),Sin(v),Sin(a)*Cos(v));
                    var normal = V.Transform(V.Normalize(d/radii),rot);
                    vertices.Add(new Vertex(p+V.Transform(d*radii,rot),normal,Pigment(c),Vector2.Zero));
                    if(j==0)continue;
                    int prev=b+n*(j-1)+i, next=b+n*(j-1)+(i+1)%n;
                    if(j>1)indices.AddRange([prev,prev+n,next]);
                    if(j<lat)indices.AddRange([next,prev+n,next+n]);
                }
            }
        }

        public void Hose(int c, V a, V b, float r1, float r2, int n=7)
        {
            V axis = b-a;
            V dir = V.Normalize(axis);
            V u = V.Normalize(V.Cross(dir, Abs(dir.Y)<.95f ? V.UnitY : V.UnitZ));
            V v = V.Cross(dir,u);
            int start=vertices.Count;
            for(int i=0;i<n;i++)
            {
                V d=Cos(i*Tau/n)*u+Sin(i*Tau/n)*v;
                V normal=V.Normalize(d + dir*((r1-r2)/axis.Length()));
                vertices.Add(new Vertex(a+d*r1,normal,Pigment(c),Vector2.Zero));
                vertices.Add(new Vertex(b+d*r2,normal,Pigment(c),Vector2.UnitY));
                int w=start+i*2,k=start+((i+1)%n)*2;
                indices.AddRange([w,k,w+1,k,k+1,w+1]);
            }
            for(int i=1;i<n-1;++i)
            {
                int k=start+2*i;
                indices.AddRange([start,k+2,k,start+1,k+1,k+3]);
            }
        }
    }

    static void Diver()
    {
        const int Pearl=0xadbac9, Edge=0xc5d0d8, Shell=0x8b9cb3, Alloy=0x64738a;
        const int Seal=0x131e30, Carbon=0x243248, Rubber=0x09131f, Steel=0x3b4b68;
        const int Glass=0x0c2a3d, Mint=0x6bdcd1, Bronze=0xc5945f;
        var root=Add("潜水员",new V(0,-.78f,1.62f));
        root.Scale = new V(.94f);
        var hip=new SuitPart(root,"髋",new V(0,.868f,0));
        hip.Shell(Seal,16,new(-.077f,.082f,.062f),new(-.04f,.134f,.087f),new(.04f,.153f,.103f),
            new(.09f,.137f,.091f),new(.165f,.116f,.088f));
        hip.Shell(Carbon,18,new(.057f,.147f,.103f),new(.063f,.156f,.108f),
            new(.102f,.146f,.104f),new(.111f,.128f,.094f));
        hip.Shell(Alloy,16,new(.106f,.142f,.102f),new(.113f,.137f,.099f));
        hip.Oval(Steel,new(0,.077f,.105f),new(.055f,.027f,.016f));
        var torso=new SuitPart(hip.Node,"上身",new V(0,.136f,0));
        torso.Shell(Seal,18,new(-.032f,.11f,.083f),new(.042f,.116f,.09f),new(.143f,.138f,.101f),
            new(.236f,.17f,.124f),new(.319f,.183f,.11f),new(.389f,.147f,.081f),new(.427f,.062f,.053f));
        // Tapered lumbar plates, raised spinal channel and fabric bellows.
        for (int j=0;j<4;j++)
        {
            float h=.012f+j*.034f, w=.121f+j*.005f;
            torso.Shell(j==0?Steel:Alloy,14,new(h,w-.003f,.09f+j*.004f),new(h+.012f,w+.002f,.096f+j*.004f),
                new(h+.027f,w+.003f,.095f+j*.004f));
        }
        torso.Shell(Shell,20,new(.137f,.126f,.106f),new(.168f,.15f,.122f),
            new(.275f,.185f,.133f),new(.327f,.19f,.119f),new(.366f,.17f,.105f),
            new(.399f,.107f,.082f),new(.41f,.067f,.068f));
        torso.Shell(Rubber,14,new(.39f,.076f,.075f),new(.423f,.075f,.071f),new(.483f,.051f,.052f));
        torso.Shell(Alloy,18,new(.405f,.079f,.076f),new(.421f,.081f,.076f),new(.426f,.074f,.072f));
        // A broad shield on flexible lumbar supports reads at long range.
        torso.Shell(Carbon,10,new(-.018f,.022f,.013f,0,.09f),new(.156f,.058f,.024f,0,.12f),
            new(.266f,.133f,.041f,0,.12f),new(.337f,.135f,.038f,0,.109f),new(.392f,.061f,.017f,0,.084f));
        torso.Shell(Shell,12,new(.163f,.024f,.012f,0,.143f),new(.236f,.084f,.027f,0,.142f),
            new(.302f,.131f,.032f,0,.128f),new(.344f,.114f,.021f,0,.123f),new(.373f,.062f,.012f,0,.106f));
        for (int j=0;j<4;j++)
            torso.Oval(Steel,new(0,.012f+.035f*j,.109f+.009f*j),new(.024f,.014f,.011f),8,4);
        var helmet=new SuitPart(torso.Node,"头盔",new V(0,.447f,-.011f));
        helmet.Shell(Pearl,20,new(-.008f,.052f,.074f,0,-.008f),new(.008f,.068f,.089f,0,-.011f),
            new(.056f,.085f,.107f,0,-.006f),new(.12f,.096f,.111f),new(.166f,.094f,.105f),
            new(.197f,.079f,.087f),new(.218f,.052f,.061f),new(.226f,.022f,.025f));
        helmet.Oval(Seal,new(0,.109f,-.061f),new(.098f,.072f,.072f),18,7);
        helmet.Oval(Glass,new(0,.112f,-.078f),new(.095f,.058f,.066f),16,6);
        helmet.Shell(Carbon,14,new(.001f,.058f,.022f,0,.069f),new(.02f,.065f,.024f,0,.074f),
            new(.067f,.063f,.024f,0,.088f),new(.09f,.05f,.017f,0,.088f));
        helmet.Oval(Mint,new(0,.054f,.112f),new(.026f,.004f,.003f),10,4);
        foreach(int side in new[]{-1,1})
        {
            float s=side;
            string sideName=side<0?"左":"右";
            hip.Oval(Alloy,new(.079f*s,-.004f,.069f),new(.063f,.067f,.035f),12,6,s*.37f);
            hip.Oval(Steel,new(.146f*s,.075f,.004f),new(.031f,.038f,.058f),10,5);
            torso.Oval(Shell,new(.105f*s,.294f,.093f),new(.073f,.086f,.038f),14,7,-s*.49f);
            torso.Oval(Pearl,new(.091f*s,.278f,-.104f),new(.086f,.088f,.042f),12,6,-s*.23f);
            torso.Hose(Carbon,new(.022f*s,.152f,.137f),new(.148f*s,.264f,.117f),.011f,.017f);
            torso.Hose(Alloy,new(.019f*s,.17f,.149f),new(.132f*s,.271f,.126f),.007f,.009f);
            torso.Hose(Edge,new(.038f*s,.363f,.118f),new(.137f*s,.337f,.106f),.007f,.009f);
            torso.Hose(Carbon,new(.052f*s,.418f,.034f),new(.088f*s,.356f,.117f),.014f,.013f,8);
            torso.Oval(Bronze,new(.088f*s,.356f,.118f),new(.013f,.013f,.009f),8,4);
            helmet.Hose(Carbon,new(.082f*s,.095f,0),new(.102f*s,.095f,0),.038f,.037f,14);
            helmet.Hose(Alloy,new(.102f*s,.095f,0),new(.106f*s,.095f,0),.029f,.027f,12);
            helmet.Hose(Seal,new(.106f*s,.095f,0),new(.109f*s,.095f,0),.014f,.014f,10);
            helmet.Hose(Steel,new(.084f*s,.105f,.054f),new(.035f*s,.12f,.103f),.006f,.005f);
            helmet.Hose(Steel,new(.035f*s,.12f,.103f),new(0,.12f,.111f),.005f,.005f);
            var arm=new SuitPart(torso.Node,sideName+"上臂",new(.193f*s,.324f,0));
            arm.Oval(Seal,new(0,-.009f,0),new(.072f,.081f,.078f),14,7);
            arm.Shell(Shell,14,new(-.089f,.052f,.055f,s*.016f),new(-.048f,.069f,.074f,s*.012f),
                new(.005f,.077f,.084f,s*.007f),new(.046f,.066f,.067f),new(.064f,.048f,.048f),
                new(.073f,.023f,.022f));
            arm.Shell(Carbon,12,new(-.278f,.049f,.048f),new(-.19f,.063f,.071f),new(-.12f,.065f,.071f),
                new(-.053f,.058f,.059f));
            arm.Oval(Shell,new(.024f*s,-.154f,.012f),new(.047f,.091f,.062f),12,6,-.055f*s);
            arm.Shell(Steel,12,new(-.262f,.052f,.051f),new(-.249f,.054f,.056f));
            var elbow=new SuitPart(arm.Node,sideName+"前臂",new(0,-.286f,0));
            elbow.Oval(Rubber,new(0,0,0),new(.051f,.058f,.055f),12,6);
            elbow.Oval(Steel,new(0,-.008f,.037f),new(.047f,.06f,.028f));
            elbow.Hose(Alloy,new(.039f*s,0,0),new(.054f*s,0,0),.031f,.029f,10);
            elbow.Shell(Shell,12,new(-.235f,.037f,.036f),new(-.208f,.043f,.046f),
                new(-.12f,.059f,.059f),new(-.072f,.062f,.064f),new(-.034f,.051f,.049f));
            elbow.Oval(Pearl,new(.022f*s,-.125f,.028f),new(.04f,.088f,.027f),10,5);
            elbow.Shell(Rubber,12,new(-.259f,.036f,.034f),new(-.223f,.044f,.046f));
            elbow.Shell(Alloy,12,new(-.241f,.044f,.044f),new(-.232f,.046f,.046f));
            var hand=new SuitPart(elbow.Node,sideName+"手",new(0,-.255f,0));
            hand.Oval(Carbon,new(0,-.039f,0),new(.029f,.061f,.046f),10,6);
            hand.Oval(Alloy,new(s*.018f,-.049f,0),new(.017f,.045f,.045f),10,5);
            for (int j=0;j<4;j++)
            {
                float z=(j-1.5f)*.02f;
                float length=.074f-.007f*Abs(j-1)-.005f*Max(0,j-2);
                V basePt=new(s*.003f,-.08f,z),joint=basePt+new V(-s*.007f,-length*.54f,z*.12f);
                V tip=joint+new V(-s*.022f,-length*.38f,-.003f);
                hand.Hose(Seal,basePt,joint,.011f,.01f,6);
                hand.Hose(Carbon,joint,tip,.01f,.008f,6);
                hand.Oval(Shell,basePt+new V(.014f*s,-.007f,0),new(.009f,.014f,.009f),6,4);
            }
            hand.Hose(Seal,new(-.013f*s,-.022f,-.026f),new(-.037f*s,-.073f,-.06f),.017f,.012f);
            hand.Hose(Carbon,new(-.037f*s,-.073f,-.06f),new(-.04f*s,-.098f,-.048f),.012f,.01f);
            var thigh=new SuitPart(hip.Node,sideName+"大腿",new(.091f*s,0,0));
            thigh.Shell(Carbon,14,new(-.39f,.056f,.059f),new(-.298f,.069f,.076f),
                new(-.126f,.088f,.097f),new(.008f,.073f,.076f));
            thigh.Shell(Alloy,14,new(-.331f,.065f,.07f),new(-.297f,.076f,.083f),
                new(-.152f,.091f,.101f),new(-.101f,.091f,.097f),new(-.066f,.075f,.08f));
            thigh.Oval(Shell,new(.046f*s,-.195f,-.029f),new(.051f,.132f,.076f),12,6);
            thigh.Shell(Seal,12,new(-.353f,.064f,.062f),new(-.328f,.068f,.074f));
            var lower=new SuitPart(thigh.Node,sideName+"胫",new(0,-.398f,0));
            lower.Oval(Seal,new(0,0,0),new(.065f,.074f,.063f),12,6);
            lower.Oval(Pearl,new(0,-.015f,-.051f),new(.063f,.08f,.033f),12,6);
            lower.Hose(Alloy,new(.061f*s,0,0),new(.071f*s,0,0),.034f,.032f,10);
            lower.Shell(Shell,14,new(-.364f,.042f,.045f),new(-.311f,.049f,.051f),
                new(-.177f,.067f,.077f,0,.013f),new(-.117f,.072f,.075f,0,.014f),
                new(-.078f,.062f,.065f),new(-.041f,.049f,.052f));
            lower.Oval(Steel,new(0,-.169f,.04f),new(.055f,.133f,.061f),12,6);
            lower.Shell(Carbon,12,new(-.405f,.041f,.039f),new(-.332f,.05f,.055f));
            lower.Shell(Alloy,12,new(-.372f,.049f,.05f),new(-.359f,.052f,.053f));
            var boot=new SuitPart(lower.Node,sideName+"足",new(0,-.398f,0));
            boot.Shell(Rubber,14,new(-.087f,.056f,.118f,0,-.058f),new(-.081f,.067f,.13f,0,-.058f),
                new(-.059f,.068f,.131f,0,-.058f));
            boot.Shell(Steel,14,new(-.06f,.066f,.13f,0,-.058f),new(-.036f,.066f,.13f,0,-.058f),
                new(-.012f,.058f,.102f,0,-.039f),new(.023f,.051f,.068f,0,-.004f),
                new(.046f,.047f,.049f));
            boot.Oval(Alloy,new(0,-.032f,-.122f),new(.06f,.028f,.065f),10,5);
            arm.Finish(); elbow.Finish(); hand.Finish(); thigh.Finish(); lower.Finish(); boot.Finish();
        }
        hip.Finish(); torso.Finish(); helmet.Finish();
        new DiverRig(scene).Pose(.75f,.82f);
    }
}
