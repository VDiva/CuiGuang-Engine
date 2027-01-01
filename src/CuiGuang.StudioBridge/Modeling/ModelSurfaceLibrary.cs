using System.Numerics;
using CuiGuang.Core;
using AlphaMode = SharpGLTF.Schema2.AlphaMode;

namespace CuiGuang.StudioBridge.Modeling;

internal static partial class ModelSurfaceLibrary
{
    internal enum Kind
    {
        Walnut, Oak, Slate, Terrazzo, Marble, Granite, Porcelain, Jade, Brushed, Hammered,
        Rust, Gold, Denim, Twill, Velvet, Silk, Carbon, Lacquer, Frost, Neon
    }

    // RGB multiplies the sRGB dye. The other channels are linear and independent of it.
    readonly record struct Sample(Vector3 Color,float Height,float Roughness,float Metallic=0);
    internal sealed record Preset(Kind Id,string Name,string Group,string Hex,MaterialFinish Finish,
        float Bump=0,float Rough=.5f,float Metal=0,float Glow=0)
    {
        internal readonly Lazy<ModelMaterial> Template=new(()=>Build(Id,Name,Hex,Bump,Rough,Metal,Glow));
    }

    internal static readonly Preset[] All =
    [
        new(Kind.Walnut,"胡桃木","木石","#DB965D",new(.34f,.32f),1.3f),
        new(Kind.Oak,"白橡木","木石","#FFDB98",new(),1.45f),
        new(Kind.Slate,"板岩","木石","#8293A5",new(),1.85f),
        new(Kind.Terrazzo,"水磨石","木石","#F4E5CE",new(.31f,.23f),.68f),
        new(Kind.Marble,"大理石","木石","#FFFAF1",new(.48f,.2f),.56f),
        new(Kind.Granite,"花岗岩","木石","#CDC9C4",new(),.85f),
        new(Kind.Porcelain,"青瓷","釉面与透光","#99D2CA",new(.92f,.13f,Subsurface:.15f),Rough:.23f),
        new(Kind.Jade,"翡翠","釉面与透光","#46BB89",new(.63f,.21f,Subsurface:.9f),.28f),
        new(Kind.Brushed,"拉丝银","金属","#E5EBF0",new(.42f,.34f,Anisotropy:.78f),.7f),
        new(Kind.Hammered,"锤纹铜","金属","#FFA56A",new(.22f,.25f),2.3f),
        new(Kind.Rust,"锈钢","金属","#E7BD92",new(),1.3f),
        new(Kind.Gold,"黄金","金属","#FFBE43",new(.24f,.19f),Rough:.23f,Metal:1),
        new(Kind.Denim,"牛仔布","织物","#B8D0EB",new(Sheen:.28f){FiberScatter=.46f},2.1f),
        new(Kind.Twill,"斜纹呢","织物","#EAC398",new(Sheen:.38f){FiberScatter=.67f},2.3f),
        new(Kind.Velvet,"丝绒","织物","#A12551",new(Sheen:.9f){FiberScatter=.96f},.67f),
        new(Kind.Silk,"绸缎","织物","#B388D8",new(.63f,.38f,.82f,-.74f){FiberScatter=.31f},.36f),
        new(Kind.Carbon,"碳纤维","复合与涂装","#64707C",new(.87f,.19f),1.1f),
        new(Kind.Lacquer,"烤漆","复合与涂装","#BE2B21",new(1,.11f),Rough:.21f,Metal:.32f),
        new(Kind.Frost,"雾面玻璃","釉面与透光","#70A1DCEF",new(.77f,.28f),Rough:.36f),
        new(Kind.Neon,"霓虹灯","复合与涂装","#29BEFF",new(.24f,.28f),Rough:.3f,Glow:3)
    ];

    internal static ModelMaterial Apply(Preset preset,ModelMaterial? target=null,bool keepColor=false)
    {
        // A preset replaces the surface, including graph outputs. Keep local
        // geometry settings, paint strokes and optionally the original dye.
        var result=preset.Template.Value;
        if(target!=null)
        {
            var tint=target.Paint?.Tint??target.BaseColor;
            result=result with { Name=target.Name,DoubleSided=target.DoubleSided,Toon=target.Toon,
                BaseColor=keepColor ? tint with { W=result.BaseColor.W } : result.BaseColor };
            if(target.Paint is {} layers)
            {
                var paint=layers with { Color=result.Albedo,Normal=result.Normal,Orm=result.MetallicRoughness,
                    Tint=result.BaseColor,Metal=result.Metallic,Rough=result.Roughness };
                result=paint.Render(result);
            }
        }
        var asset=result.ToAsset();
        var slot=asset.Slots[0];
        slot.Finish=preset.Finish;
        if(target?.Engine?.Slots[0] is {} old)
        {
            slot.Tiling=old.Tiling;
            slot.Offset=old.Offset;
        }
        return result with {Engine=asset};
    }

    static float Hash(int x,int y,int seed=0)
    {
        unchecked
        {
            uint h=(uint)x*0x8da6b343u ^ (uint)y*0xd8163841u ^ (uint)seed*0xcb1ab31fu;
            h=(h^(h>>16))*0x7feb352du;
            h=(h^(h>>15))*0x846ca68bu;
            return (h^(h>>16))*(1f/4294967296f);
        }
    }

    static float Noise(float u,float v,int nx,int ny,int seed=0)
    {
        float x=(u-MathF.Floor(u))*nx, y=(v-MathF.Floor(v))*ny;
        int i=(int)x,j=(int)y;
        float a=x-i,b=y-j;
        i%=nx;j%=ny;
        int r=(i+1)%nx,s=(j+1)%ny;
        a*=a*(3-2*a);b*=b*(3-2*b);
        return float.Lerp(float.Lerp(Hash(i,j,seed),Hash(r,j,seed),a),
            float.Lerp(Hash(i,s,seed),Hash(r,s,seed),a),b);
    }

    static Sample Pattern(Kind kind,float u,float v)
    {
        switch(kind)
        {
            case Kind.Oak: case Kind.Walnut: case Kind.Marble: case Kind.Granite: case Kind.Slate: case Kind.Terrazzo:
                return Natural(kind,u,v);
            case Kind.Denim: case Kind.Twill: case Kind.Rust: case Kind.Brushed: case Kind.Hammered: case Kind.Carbon:
                return Craft(kind,u,v);
            case Kind.Jade:
                float cloud=.51f*Noise(u,v,5,4)+.28f*Noise(u,v,13,17,2)+.21f*Noise(u,v,37,33,3);
                return new(new(.32f+.68f*cloud,.49f+.5f*cloud,.36f+.64f*cloud),cloud,.21f+.16f*cloud);
            case Kind.Velvet:
                float nap=.37f*Noise(u,v,12,12,2)+.63f*Noise(u,v,384,256,3);
                return new(new(.59f+.41f*nap),nap,.78f+.17f*nap);
            case Kind.Silk:
                float strand=.5f+.5f*MathF.Sin(2*MathF.PI*(v*115+Noise(u,v,3,4,8)));
                return new(new(.86f+.14f*strand),strand,.31f+.13f*strand);
            default: return new(Vector3.One,.5f,1);
        }
    }

    const int Size=512;
    static ModelMaterial Build(Kind id,string name,string hex,float bump,float rough,float metal,float glow)
    {
        var color=ModelMaterial.ParseColor(hex);
        var basis=new ModelMaterial(name,color,metal,rough,Emission:glow,
            Alpha:color.W<1?AlphaMode.BLEND:AlphaMode.OPAQUE);
        if(bump==0)return basis;
        var samples=new Sample[Size*Size];
        Parallel.For(0,Size,y=>
        {
            for(int x=0;x<Size;x++)samples[y*Size+x]=Pattern(id,(x+.5f)/Size,(y+.5f)/Size);
        });
        var rgb=new byte[Size*Size*4];
        var normal=new byte[rgb.Length];
        var orm=new byte[rgb.Length];
        float Height(int x,int y)=>samples[(y&(Size-1))*Size+(x&(Size-1))].Height;
        // Normalize each map by its peak so that factor sliders still have a
        // useful range. A zero metallic factor leaves a white multiplier.
        float peakR=samples.Max(s=>s.Roughness),peakM=samples.Max(s=>s.Metallic);
        static void Pixel(byte[] map,int p,float r,float g,float b)
        {
            map[p]=SurfacePaint.Unit(b);map[p+1]=SurfacePaint.Unit(g);map[p+2]=SurfacePaint.Unit(r);map[p+3]=255;
        }
        for(int y=0;y<Size;y++)
        for(int x=0;x<Size;x++)
        {
            int i=y*Size+x,p=4*i;
            var s=samples[i];
            var n=Vector3.Normalize(new Vector3(bump*(Height(x-1,y)-Height(x+1,y)),
                bump*(Height(x,y-1)-Height(x,y+1)),1));
            Pixel(rgb,p,s.Color.X,s.Color.Y,s.Color.Z);
            Pixel(normal,p,.5f+.5f*n.X,.5f+.5f*n.Y,.5f+.5f*n.Z);
            Pixel(orm,p,.84f+.16f*s.Height,s.Roughness/peakR,peakM>0?s.Metallic/peakM:1);
        }
        ModelTexture Map(string label,byte[] pixels)=>ModelTexture.Encode(new(name+" · "+label,Size,Size,pixels))!;
        var packed=Map("ORM",orm);
        return basis with { Albedo=Map("底色",rgb),Normal=Map("法线",normal),
            MetallicRoughness=packed,Occlusion=packed,Metallic=peakM,Roughness=peakR };
    }
}
