using System.Numerics;
using System.Runtime.CompilerServices;
using CuiGuang.Core;

namespace CuiGuang.Rendering;

/// <summary>Cached, linear light data for immutable equirectangular maps.</summary>
internal sealed class ImageLighting
{
    internal const int Width = 128, Height = 64, Levels = 6, LutSize = 64;
    public readonly Half[][] Mips = new Half[Levels][];
    public readonly Vector3[] Diffuse = new Vector3[9];
    static readonly ConditionalWeakTable<TextureMap,ImageLighting> panoramas = new(), captures = new();
    internal static ImageLighting Get(TextureMap map, bool captured) =>
        captured ? captures.GetValue(map,static x => new(x,true)) : panoramas.GetValue(map,static x => new(x,false));
    internal static readonly Lazy<Half[]> Brdf = new(Integrate);

    // Hammersley point set mapped to the GGX half-vector distribution.
    static Vector3 HalfVector(int i, int samples, float roughness)
    {
        float u = 0;
        for (int j=i, bit=2; j!=0; j>>=1,bit<<=1) u += (j&1)/(float)bit;
        float a = roughness*roughness;
        float z = MathF.Sqrt((1-u)/(1+(a*a-1)*u));
        float r = MathF.Sqrt(Math.Max(0,1-z*z));
        var (s,c) = MathF.SinCos(MathF.Tau*(i+.5f)/samples);
        return new(c*r,s*r,z);
    }

    static Half[] Integrate()
    {
        var output = new Half[2*LutSize*LutSize];
        const int count = 128;
        Parallel.For(0,LutSize,y =>
        {
            float rough = (y+.5f)/LutSize;
            float a = rough*rough;
            var vectors = new Vector3[count];
            for (int k=0;k<count;k++) vectors[k] = HalfVector(k,count,rough);
            for (int x=0;x<LutSize;x++)
            {
                float nv=(x+.5f)/LutSize, vx=MathF.Sqrt(1-nv*nv);
                float scale=0, bias=0;
                foreach (var h in vectors)
                {
                    float vh=Math.Max(0,vx*h.X+nv*h.Z), nl=2*vh*h.Z-nv;
                    if (nl<=0) continue;
                    float denominator = nl*MathF.Sqrt(nv*nv*(1-a*a)+a*a)+nv*MathF.Sqrt(nl*nl*(1-a*a)+a*a);
                    float weight = 2*nl*vh / Math.Max(.00001f,h.Z*denominator);
                    float f = MathF.Pow(1-vh,5);
                    scale += (1-f)*weight;
                    bias += f*weight;
                }
                int index=2*(x+y*LutSize);
                output[index]=(Half)(scale/count);
                output[index+1]=(Half)(bias/count);
            }
        });
        return output;
    }

    static Vector3 Direction(float u, float v)
    {
        var (s,c) = MathF.SinCos((u-.5f)*MathF.Tau);
        var (r,y) = MathF.SinCos(v*MathF.PI);
        return new(s*r,y,-c*r);
    }
    static void Write(Half[] output,int i, Vector3 color)
    {
        output[i]=(Half)Math.Min(65504,color.X);
        output[i+1]=(Half)Math.Min(65504,color.Y);
        output[i+2]=(Half)Math.Min(65504,color.Z);
        output[i+3]=(Half)1;
    }

    ImageLighting(TextureMap map, bool captured)
    {
        var image = new LightSampling(map,!captured);
        // Baked probes use +X at the centre, scene panoramas use -Z.
        float shift = captured ? -.25f : 0;
        var baseLevel = Mips[0] = new Half[4*Width*Height];
        float total = 0;
        int samples = Math.Clamp(map.Width/Width,1,4);
        for (int y=0;y<Height;y++)
        for (int x=0;x<Width;x++)
        {
            float u = (x+.5f)/Width, v = (y+.5f)/Height;
            var d = Direction(u,v);
            Vector3 c = default;
            for (int j=0;j<samples;j++)
            for (int i=0;i<samples;i++)
                c+=image.Sample((x+(i+.5f)/samples)/Width+shift,(y+(j+.5f)/samples)/Height);
            c/=samples*samples;
            Write(baseLevel,4*(x+y*Width),c);
            // Real SH to degree 2, already convolved by clamped cosine / pi.
            float area=MathF.Sin(v*MathF.PI);
            total+=area; c*=area;
            Diffuse[0]+=c;
            Diffuse[1]+=c*(2*d.X); Diffuse[2]+=c*(2*d.Y); Diffuse[3]+=c*(2*d.Z);
            Diffuse[4]+=c*(3.75f*d.X*d.Y); Diffuse[5]+=c*(3.75f*d.Y*d.Z);
            Diffuse[6]+=c*(3.75f*d.Z*d.X);
            Diffuse[7]+=c*(.9375f*(d.X*d.X-d.Y*d.Y));
            Diffuse[8]+=c*(.3125f*(3*d.Z*d.Z-1));
        }
        for (int i=0;i<Diffuse.Length;i++) Diffuse[i]/=total;
        for (int mip=1;mip<Levels;mip++)
        {
            int w=Width>>mip, h=Height>>mip;
            var output=Mips[mip]=new Half[w*h*4];
            int count = 32 << Math.Min(mip-1,3);
            var directions=new Vector3[count];
            float sum=0;
            for (int k=0;k<count;k++)
            {
                var half=HalfVector(k,count,mip/(float)(Levels-1));
                var d=2*half.Z*half-Vector3.UnitZ;
                if (d.Z<=0) continue;
                directions[k]=d;
                sum+=d.Z;
            }
            Parallel.For(0,h,y =>
            {
                for (int x=0;x<w;x++)
                {
                    var n=Direction((x+.5f)/w,(y+.5f)/h);
                    var t=Vector3.Normalize(Vector3.Cross(Vector3.UnitY,n));
                    var b=Vector3.Cross(n,t);
                    Vector3 color=default;
                    foreach (var d in directions)
                    {
                        if (d.Z<=0) continue;
                        var ray=t*d.X+b*d.Y+n*d.Z;
                        color+=image.Panorama(ray,shift*MathF.Tau)*d.Z;
                    }
                    Write(output,4*(x+y*w),color/sum);
                }
            });
        }
    }
}
