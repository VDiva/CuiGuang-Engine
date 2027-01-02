using static SandBank;
using System;
using System.Collections.Generic;
using CuiGuang.Core;
using System.Numerics;
using V = System.Numerics.Vector3;
using static System.MathF;

static partial class Ocean
{
    static void Reef() => new ReefBuilder().Build();

    sealed class ReefBuilder
    {
        readonly Random rng = new(731595);
        float R(float a=0, float b=1) => a + rng.NextSingle()*(b-a);
        static V RGB(int c) => new V(c >> 16 & 255, c >> 8 & 255, c & 255)/255;
        static V Direction(float t) => new(Cos(t),0,Sin(t));
        static float Clamp(float x) => Math.Clamp(x,0,1);

        readonly List<Vertex> vs = new();
        readonly List<int> ix = new();
        void Put(V p, V n, V c, Vector2 uv) => vs.Add(new(p,n,new Vector4(c,1),uv));
        void Face(int a, int b, int c) { ix.Add(a); ix.Add(b); ix.Add(c); }
        void Flush(string label, V origin, MaterialSlot slot)
        {
            var owner = Ocean.Add(label,origin);
            var vertices = vs.ToArray();
            for (int i=0;i<vertices.Length;i++) vertices[i]=vertices[i] with { Position=vertices[i].Position-origin };
            owner.Meshes.Add(new Mesh(vertices,ix.ToArray(),new Material(label,slot.Roughness,0,0)));
            owner.MaterialSlots[0]=slot;
            vs.Clear(); ix.Clear();
        }

        // Periodic mineral grain, generated in material coordinates. The same
        // height function supplies both rough albedo variation and tangent normals.
        static float Hash(int x, int z)
        {
            uint k=unchecked((uint)x*0xa511e9b3u+(uint)z*0x63d83595u);
            k=unchecked((k^(k>>16))*0x7feb352du);
            k=unchecked((k^(k>>15))*0x846ca68bu);
            return ((k^(k>>16)) & 0xffffff) / 16777216f;
        }
        static float Noise(float x,float z,int n=512)
        {
            int i=(int)Floor(x),j=(int)Floor(z);
            float a=x-i,b=z-j; a=a*a*(3-2*a); b=b*b*(3-2*b);
            float H(int p,int q)=>Hash(p&(n-1),q&(n-1));
            return float.Lerp(float.Lerp(H(i,j),H(i+1,j),a),float.Lerp(H(i,j+1),H(i+1,j+1),a),b);
        }
        static MaterialSlot Mineral(bool basalt)
        {
            int size=basalt?256:512;
            byte[] color=new byte[size*size*4], normals=new byte[color.Length];
            float[] depth=new float[size*size];
            void Write(byte[] dst,int i,V c)
            {
                dst[4*i]=(byte)(255*Clamp(c.Z));
                dst[4*i+1]=(byte)(255*Clamp(c.Y));
                dst[4*i+2]=(byte)(255*Clamp(c.X));
                dst[4*i+3]=255;
            }
            for(int j=0;j<size;j++) for(int i=0;i<size;i++)
            {
                float u=i/(float)size,v=j/(float)size;
                int k=i+size*j;
                float N(int s)=>Noise(u*s,v*s,s)-.5f;
                float coarse=N(4), middle=N(16), grit=N(64), grain=Hash(i,j)-.5f;
                float shade;
                if (basalt)
                {
                    float stratum=v*6+u*2+.22f*coarse+.066f*middle;
                    float seam=Exp(-14*Abs(Sin(PI*stratum)));
                    float fracture=Exp(-23*Abs(Sin(PI*(u*3-v+.17f*middle+.07f*grit))));
                    float f=.47f*coarse+.47f*middle+.42f*grit+.22f*grain;
                    depth[k]=f-.23f*seam-.35f*fracture;
                    shade=.85f+.91f*f-.34f*seam-.43f*fracture;
                }
                else
                {
                    // Keep sun caustics distinct from the much finer, stationary sand grain.
                    float ridge=Sin(Tau*(v*13+u*3+.66f*coarse+.14f*middle));
                    float fines=.36f*N(256)+.64f*grain;
                    depth[k]=.014f*ridge+.025f*grit+.04f*fines;
                    shade=.899f+.012f*ridge+.024f*middle+.041f*grit+.30f*fines;
                }
                Write(color,k,new V(shade+.03f*grit,shade,shade-.04f*grit));
            }
            float D(int i,int j)=>depth[(i&(size-1))+size*(j&(size-1))];
            for(int j=0;j<size;j++) for(int i=0;i<size;i++)
            {
                V n=V.Normalize(new(D(i-1,j)-D(i+1,j),D(i,j-1)-D(i,j+1),basalt?.42f:.265f));
                Write(normals,i+j*size,.5f*n+new V(.5f));
            }
            string name=basalt?"玄武岩":"潮沙";
            return new MaterialSlot{
                DoubleSided=true,AlphaMode=MaterialAlphaMode.Opaque,Roughness=basalt?.69f:.97f,
                Albedo=new TextureMap(name+" · 矿粒",size,size,color),
                Normal=new TextureMap(name+" · 起伏",size,size,normals),
                NormalStrength=basalt?.91f:.36f,Metallic=0,Emission=0,
                Surface=basalt?new SurfaceSettings{Model=SurfaceModel.Stone,GrainStrength=.28f,WetLine=.12f}:null
            };
        }

        readonly record struct Bed(float X,float Z,float Long,float Short,float Angle,float Height,int Number);
        static readonly Bed[] beds=[
            new(-5.32f,3.22f,1.48f,.71f,-.78f,.68f,74),
            new(-4.51f,2.32f,1.22f,.69f,-.69f,.63f,71),
            new(-3.49f,1.38f,1.28f,.62f,-.74f,.69f,62),
            new(-2.74f,.82f,1.04f,.59f,-.34f,.73f,52),
            new(-2.19f,1.98f,1.20f,.50f,-.45f,.48f,44),
            new(-1.05f,4.15f,.94f,.46f,.15f,.41f,40),
            new(.15f,4.61f,.64f,.31f,-.22f,.33f,12)
        ];
        static float RootOcclusion(float x, float z)
        {
            float sum=0;
            foreach (var bed in beds)
            {
                float dx=x-bed.X,dz=z-bed.Z;
                var (s,c)=SinCos(bed.Angle);
                float u=(dx*c+dz*s)/bed.Long,v=(dz*c-dx*s)/bed.Short;
                sum+=Exp(-1.45f*(u*u+v*v));
            }
            return Clamp(sum);
        }
        void FloorMesh()
        {
            // Non-uniform spacing keeps most of the vertices in the ankle-deep foreground.
            const int nx=192,nz=142;
            float X(int i) {
                float u=i-nx*.5f;
                return u*.088f+CopySign(.00265f*Pow(Max(0,Abs(u)-62),3),u);
            }
            float Z(int i) {
                float q=Max(0,i-87);
                return 7.5f-i*.092f-.00074f*q*q*q;
            }
            for(int j=0;j<=nz;j++) for(int i=0;i<=nx;i++)
            {
                float x=X(i),z=Z(j),y=Bottom(x,z);
                V n=V.Normalize(new(Bottom(x-.036f,z)-Bottom(x+.036f,z),.072f,Bottom(x,z-.036f)-Bottom(x,z+.036f)));
                float tint=.49f*Noise(.63f*x, .73f*z)+.32f*Noise(1.6f*x,1.73f*z)+.19f*Noise(5*x,4*z);
                float damp=RootOcclusion(x,z);
                V color=V.Lerp(RGB(0x6c8269),RGB(0x849471),Clamp(tint*1.14f-.08f));
                color=V.Lerp(color,RGB(0x273535),.89f*damp);
                color*=1-.39f*Clamp((-y-1.2f)*.47f);
                Put(new(x,y,z),n,color,new(x*.26f+.038f*Sin(z*1.3f),z*.26f+.026f*Sin(x*.88f+z*.84f)));
                if(i==nx||j==nz)continue;
                int k=i+j*(nx+1),l=k+nx+1;
                Face(k,k+1,l);Face(k+1,l+1,l);
            }
            Flush("浅滩 · 沙脊与潮沟",new(0,-.78f,0),Mineral(false));
        }

        void Rock(V origin, V size, float yaw, float tip, int tint, int sides=8)
        {
            // Fractured facets, a split bevel near the tide line and an inclined top.
            var u=Direction(yaw);var v=Direction(yaw+PI*.5f);
            float pitch=R(-.38f,.20f), bank=R(-.16f,.18f);
            V[,] rings=new V[4,sides];
            float[] level=[-1.1f,-.09f,.69f,1f];
            float[] diameter=[.86f,1,.89f,.56f];
            var baseColor=RGB(tint);
            for(int i=0;i<sides;i++)
            {
                float theta=(i+R(-.21f,.21f))*Tau/sides;
                float a=Cos(theta),b=Sin(theta),radius=R(.80f,1.12f);
                for(int j=0;j<4;j++)
                {
                    float k=diameter[j]*radius*R(.9f,1.1f);
                    float h=level[j]+R(-.08f,.08f)+(pitch*a+bank*b)*k;
                    rings[j,i]=origin+(k*a+tip*h)*size.X*u+k*b*size.Z*v+size.Y*h*V.UnitY;
                }
            }
            void Facet(V p,V q,V r)
            {
                var n=V.Normalize(V.Cross(q-p,r-p));
                int start=vs.Count;
                V color=baseColor*R(.78f,1.12f);
                float scale=Math.Clamp(size.Y*.63f,.72f,2.85f);
                V x=V.Normalize(V.Cross(Abs(n.Y)>.86f?V.UnitZ:V.UnitY,n));
                var y=V.Cross(x,n);
                void Corner(V a)
                {
                    // Exposed fracture planes weather pale. Soaked, recessed faces
                    // retain the blue-black colour of the basalt around the tide line.
                    float weather=Clamp(a.Y*1.45f-.1f)*Clamp((n.Y-.33f)*2.4f);
                    var c=color*(.74f+.21f*Clamp(n.Y+.2f)+.18f*Noise(a.X*3,a.Z*3));
                    c=V.Lerp(c,RGB(0xadb4c0),.48f*weather);
                    Put(a,n,c,new(V.Dot(x,a)/scale,V.Dot(y,a)/scale));
                }
                Corner(p);Corner(q);Corner(r);Face(start,start+1,start+2);
            }
            var cap=origin+tip*size.X*u+size.Y*1.03f*V.UnitY;
            for(int i=0;i<sides;i++)
            {
                int m=(i+1)%sides;
                for(int j=0;j<3;j++) {
                    Facet(rings[j,i],rings[j+1,i],rings[j,m]);
                    Facet(rings[j,m],rings[j+1,i],rings[j+1,m]);
                }
                Facet(rings[3,i],cap,rings[3,m]);
                Facet(rings[0,m],origin-size.Y*1.1f*V.UnitY,rings[0,i]);
            }
        }

        void StoneBeds()
        {
            var mineral=Mineral(true);
            Rock(new(-42.1f,-.86f,-57),new(3.32f,9.3f,3.67f),.06f,-.78f,0x28334e,10);
            Rock(new(-39.9f,.14f,-55.5f),new(2.67f,3.27f,2.88f),.48f,-.58f,0x283344);
            Rock(new(-50.2f,-.24f,-58),new(2.85f,1.12f,2.4f),-.26f,-.14f,0x323942);
            Rock(new(-52.2f,-.12f,-57),new(1.44f,.99f,2.73f),.62f,.04f,0x434854);
            Rock(new(-32.2f,-.24f,-32),new(4.13f,2.57f,3.31f),-.49f,-.17f,0x313c52);
            Rock(new(-29.8f,-.12f,-31.8f),new(1.98f,1.93f,2.95f),.28f,-.29f,0x2e3541);
            Rock(new(-33.2f,.12f,-32.8f),new(2.85f,2.18f,2.6f),.63f,.2f,0x4a5874);
            Rock(new(-28.7f,-.16f,-32.2f),new(1.65f,1.35f,2.42f),.22f,-.21f,0x202733);
            Rock(new(-31.1f,.59f,-30.5f),new(2.52f,1.18f,1.43f),-.38f,.28f,0x8896a5,6);
            Rock(new(-29.5f,.17f,-29.7f),new(1.18f,1.5f,1.27f),.14f,-.26f,0x768397,6);
            for(int i=0;i<16;i++)
            {
                float r=R(.18f,.83f);
                Rock(new(-44+R(-2.4f,4.1f),-.1f,-53+R(-1.6f,1.6f)),new(r,r*R(.61f,1.77f),r),
                    R(-.7f,.5f),R(-.44f,.1f),0x2b3541,6);
            }
            Flush("黑礁 · 断崖",new(-39,0,-44),mineral);
            Rock(new(-18,-.08f,-42),new(.49f,.42f,.66f),-.52f,.3f,0x5a6166);
            Rock(new(4.37f,-.12f,-23.67f),new(.69f,.73f,.82f),.27f,.18f,0x494c53);
            Rock(new(4.07f,-.04f,-23.61f),new(.34f,.39f,.29f),-.8f,.21f,0x434a4d);
            Rock(new(15.94f,-.08f,-14.1f),new(.94f,.59f,.92f),-.38f,.22f,0x47494d);
            Rock(new(15.66f,-.09f,-13.76f),new(.77f,.26f,.63f),.14f,.23f,0x62615a);
            Flush("黑礁 · 潮顶",new(0,0,-20),mineral);

            foreach(var bed in beds)
            for(int i=0;i<(bed.Height>.45f?12:4);i++)
            {
                float t=R(0,Tau), dist=Sqrt(R())*1.22f;
                var p=new V(bed.X,0,bed.Z)+Direction(bed.Angle)*(bed.Long*dist*Cos(t))+Direction(bed.Angle+PI*.5f)*(bed.Short*dist*Sin(t));
                float r=R(.07f,.29f);
                p.Y=Bottom(p.X,p.Z);
                Rock(p,new(r,r*R(.34f,.86f),r*R(.57f,1.02f)),R(-PI,PI),R(-.17f,.17f),rng.Next(3) switch {0=>0x464f41,1=>0x535141,_=>0x646964},6);
            }
            Rock(new(-5.16f,-.86f,.52f),new(.56f,.32f,.37f),-.46f,.18f,0x4b5353);
            Rock(new(-4.71f,-.79f,.85f),new(.73f,.37f,.34f),-.61f,.14f,0x4f5145);
            Rock(new(-2.66f,-.70f,1.93f),new(.47f,.25f,.32f),-.32f,.05f,0x5c6051);
            Flush("碎岩 · 水下石床",new(-3,-.8f,2),mineral);
        }

        void Frond(V root,float height,float width,V drift,V tint,float theta)
        {
            V horizontal=Direction(theta);
            float lean=R(.05f,.50f), phase=R(0,Tau), twist=R(-1.38f,1.38f);
            V bow=Direction(theta+.81f)*(.071f*height);
            for(int k=0;k<=4;k++)
            {
                float t=k*.25f;
                V mid=root+drift*t*t+horizontal*(height*lean*t*t)+V.UnitY*(height*(t-.21f*lean*t*t))
                    +bow*(t*Sin(phase+t*5));
                V axis=Direction(theta+PI*.5f+twist*t);
                V n=V.Normalize(Direction(theta+twist*t)*(-1)+V.UnitY*(.19f+t*.63f));
                float w=width*(.025f+.98f*Pow(Max(0,Sin(.68f+t*2.46f)),.72f));
                int i=vs.Count;
                Put(mid-axis*w,n,tint*(.23f+.68f*t),new(0,t));
                Put(mid+axis*w,n,tint*(.35f+.83f*t),new(1,t));
                if(k==0)continue;
                Face(i-2,i-1,i); Face(i-1,i+1,i);
            }
        }

        // Thin branching antler corals grow between the eelgrass rosettes.
        void Antlers(V root, float height, V lateral, V tint)
        {
            void Branch(V p,V q,float a,float b,V c)
            {
                var forward=V.Normalize(q-p);
                var u=V.Normalize(V.Cross(forward,V.UnitZ));
                var v=V.Cross(forward,u);
                int start=vs.Count;
                for (int j=0;j<4;j++)
                {
                    V n=j switch {0=>u,1=>v,2=>-u,_=>-v};
                    Put(p+a*n,n,c*.68f,new(0,0));
                    Put(q+b*n,n,c,new(1,1));
                    int k=start+2*j,l=start+2*((j+1)%4);
                    Face(k,l,k+1); Face(k+1,l,l+1);
                }
            }
            void Fork(V p,V span,float r,int count)
            {
                V end=p+span;
                Branch(p,end,r, r*(count==0?.27f:.7f),tint*(1.2f-count*.18f));
                if (count==0) return;
                Fork(end,span*.63f+lateral*R(.046f,.13f)*height,.68f*r,count-1);
                Fork(end,(V.UnitY*R(.15f,.24f)-lateral*R(.083f,.19f))*height,.65f*r,count-1);
            }
            Fork(root,(V.UnitY*.34f+lateral*.06f)*height,.021f,3);
        }

        void Grass(Bed bed,int index)
        {
            var anchor=new V(bed.X,Bottom(bed.X,bed.Z),bed.Z);
            for(int j=0;j<bed.Number;j++)
            {
                float t=R(0,Tau), d=Sqrt(R());
                V p=anchor+Direction(bed.Angle)*(bed.Long*d*Cos(t))+Direction(bed.Angle+PI*.5f)*(bed.Short*d*Sin(t));
                p.Y=Bottom(p.X,p.Z)-.021f;
                float height=Min(-p.Y*.89f,bed.Height*R(.79f,1.31f)*(1.12f-.30f*d));
                var drift=new V(.13f+.21f*Sin(p.Z*2),0,-.1f+.09f*Cos(p.X))*height;
                bool amber=Noise(p.X*2.3f,p.Z*2.5f)>.46f;
                V pigment=amber?RGB(0x7c361c):RGB(0x373d20);
                if(index>=5) pigment=V.Lerp(pigment,RGB(0x57712b),.73f);
                float theta=R(0,Tau);
                int count=rng.Next(10,16);
                for(int i=0;i<count;i++)
                {
                    theta+=2.39996f;
                    V start=p+Direction(theta)*R(.008f,.065f);
                    V tint=V.Lerp(pigment,RGB(0x928039),R(0,.24f))*R(.65f,1.18f);
                    Frond(start,height*R(.64f,1.03f),R(.012f,.025f),drift,tint,theta);
                }
                if(j%6==0 && index<5) Antlers(p,height,Direction(theta),amber?RGB(0x9c4322):RGB(0x76441f));
            }
            Flush($"鳗草 · {index+1}",anchor,new MaterialSlot{
                DoubleSided=true,AlphaMode=MaterialAlphaMode.Opaque,Roughness=.91f,Metallic=0,Emission=.015f,
                Surface=new SurfaceSettings{Model=SurfaceModel.Foliage,Transmission=new(.21f,.105f,.028f)}
            });
        }
        public void Build()
        {
            FloorMesh();
            StoneBeds();
            for(int i=0;i<beds.Length;i++) Grass(beds[i],i);
        }
    }
}
