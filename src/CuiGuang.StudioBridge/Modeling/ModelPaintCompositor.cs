using System.Numerics;
using System.Windows.Media;

namespace CuiGuang.StudioBridge.Modeling;
internal sealed record PaintDab(Vector2 UV,float Radius,float Opacity,int Channel,Vector3 Rgb,float Amount,
    float Metallic=.15f,float Rough=.65f,float Relief=.5f,ModelTexture? Stamp=null);
internal sealed record SurfaceLayer(string Name,bool Visible,float Opacity,int Blend,PaintDab[] Dabs,ModelTexture? Mask=null);
internal sealed record SurfacePaint(ModelTexture? Color,ModelTexture? Orm,Vector4 Tint,float Metal,float Rough,SurfaceLayer[] Layers,
    int Resolution=512,ModelTexture? Normal=null,bool Tiles=false)
{
    public const int Size=512;
    public static SurfacePaint Start(ModelMaterial m)=>new(m.Albedo,m.MetallicRoughness,m.BaseColor,m.Metallic,m.Roughness,[],Normal:m.Normal);
    public SurfacePaint Add()=>Layers.Length>=16?throw new InvalidOperationException("每个材质最多 16 层。"):
        this with{Layers=[..Layers,new("图层 "+(Layers.Length+1),true,1,0,[])]};
    public SurfacePaint Change(int id,SurfaceLayer layer)=>this with{Layers=Layers.Select((x,i)=>i==id?layer:x).ToArray()};
    public static byte Unit(float v)=>(byte)Math.Clamp((int)Math.Round(255*v),0,255);
    public static int Tile(Vector2 uv)=>1001+(int)MathF.Floor(uv.X)+10*(int)MathF.Floor(uv.Y);
    internal static byte[] Pixels(ModelTexture? tex,Vector3 factor,int size,bool normal=false)
    {
        int w=1,h=1;
        byte[] src=tex==null?normal?[255,128,128,255]:[255,255,255,255]:Core.ImageDecoder.Decode(tex.Data,out w,out h,size,true)??throw new InvalidDataException("无法读取绘制底图。");
        if(w==size && h==size && factor==Vector3.One)return src;
        var data=new byte[size*size*4];
        Parallel.For(0,size,y=>
        {
            for(int x=0;x<size;x++)
            {
                int k=((y*h/size)*w+x*w/size)*4,p=(y*size+x)*4;
                data[p]=Unit(src[k]*factor.Z/255);data[p+1]=Unit(src[k+1]*factor.Y/255);data[p+2]=Unit(src[k+2]*factor.X/255);
                data[p+3]=src[k+3];
            }
        });
        return data;
    }
    internal static Vector3 Srgb(Vector4 tint)
    {
        var c=System.Windows.Media.Color.FromScRgb(1,tint.X,tint.Y,tint.Z);return new Vector3(c.R,c.G,c.B)/255;
    }
    // Compose one channel group at a time. An 8K working surface is 256 MiB.
    // Keep the mask at one byte per texel and allocate it only if painted.
    ModelTexture Composite(int group,int tile)
    {
        int size=Resolution;
        byte[] image=group switch{0=>Pixels(Color,Srgb(Tint),size),1=>Pixels(Orm,new(1,Rough,Metal),size),_=>Pixels(Normal,Vector3.One,size,true)};
        foreach(var layer in Layers)
        {
            if(!layer.Visible || layer.Opacity<=0)continue;
            int mw=0,mh=0;
            var smart=layer.Mask==null?null:Core.ImageDecoder.Decode(layer.Mask.Data,out mw,out mh,1024,true);
            byte[]? mask=null;
            foreach(var d in layer.Dabs)
            {
                if(d.Channel is <0 or >5 || !(d.Radius>0 && d.Radius<=.25f) || !float.IsFinite(d.UV.LengthSquared()))throw new InvalidDataException("无效笔触。");
                if(Tiles && Tile(d.UV)!=tile)continue;
                if(d.Channel==3)mask??=new byte[size*size];
                else if(d.Channel!=5 && (d.Channel switch{0=>0,4=>2,_=>1})!=group)continue;
                var c=(d.UV-new Vector2(MathF.Floor(d.UV.X),MathF.Floor(d.UV.Y)))*size;
                float radius=d.Radius*size;
                int sw=0,sh=0;
                var stamp=d.Stamp==null?null:Core.ImageDecoder.Decode(d.Stamp.Data,out sw,out sh,2048,true);
                for(int y=(int)(c.Y-radius);y<=c.Y+radius;y++)
                for(int x=(int)(c.X-radius);x<=c.X+radius;x++)
                {
                    if(Tiles && ((uint)x>=size || (uint)y>=size))continue;
                    var delta=(new Vector2(x+.5f,y+.5f)-c)/radius;
                    float fall=1-delta.Length();
                    Vector3 color=d.Rgb;
                    float a=d.Opacity;
                    if(stamp!=null)
                    {
                        int px=(int)((delta.X+1)*.5f*sw),py=(int)((delta.Y+1)*.5f*sh);
                        if((uint)px>=sw || (uint)py>=sh)continue;
                        int j=4*(py*sw+px);
                        a*=stamp[j+3]/255f;color*=new Vector3(stamp[j+2],stamp[j+1],stamp[j])/255;
                    }
                    else a*=Math.Min(1,fall*3);
                    if(a<=0)continue;
                    int u=(x+size)%size,v=(y+size)%size,i=v*size+u;
                    if(d.Channel==3){mask![i]=Unit(float.Lerp(mask[i]/255f,d.Amount,a));continue;}
                    a*=layer.Opacity*(mask==null?1:1-mask[i]/255f);
                    if(smart!=null)a*=smart[(v*mh/size*mw+u*mw/size)*4]/255f;
                    void Mix(int k,float value)
                    {
                        float start=image[4*i+k]/255f;
                        float end=layer.Blend switch{1=>start*value,2=>Math.Min(1,start+value),_=>value};
                        image[4*i+k]=Unit(float.Lerp(start,end,a));
                    }
                    if(group==0){Mix(0,color.Z);Mix(1,color.Y);Mix(2,color.X);}
                    else if(group==2)
                    {
                        var normal=Vector3.Normalize(new(delta.X*d.Relief,-delta.Y*d.Relief,1))*.5f+new Vector3(.5f);
                        Mix(0,normal.Z);Mix(1,normal.Y);Mix(2,normal.X);
                    }
                    else if(d.Channel==5){Mix(0,d.Metallic);Mix(1,d.Rough);}
                    else Mix(d.Channel==1?0:1,d.Amount);
                }
            }
        }
        return ModelTexture.Encode(new(new[]{"绘制底色","绘制金属粗糙","绘制法线"}[group],size,size,image))!;
    }
    public ModelMaterial Render(ModelMaterial m,int tile=1001)
    {
        if(Resolution is not (512 or 1024 or 2048 or 4096 or 8192))throw new InvalidDataException("绘制分辨率无效。");
        if(Layers.Length==0)return m with{Albedo=Color,MetallicRoughness=Orm,Normal=Normal,BaseColor=Tint,Metallic=Metal,Roughness=Rough,Paint=null};
        bool Uses(params int[] channels)=>Layers.Any(l=>l.Visible && l.Dabs.Any(d=>channels.Contains(d.Channel) && (!Tiles || Tile(d.UV)==tile)));
        bool albedo=Uses(0,5),orm=Uses(1,2,5);
        return m with{Paint=this,Albedo=albedo?Composite(0,tile):Color,BaseColor=albedo?new(1,1,1,Tint.W):Tint,
            MetallicRoughness=orm?Composite(1,tile):Orm,Metallic=orm?1:Metal,Roughness=orm?1:Rough,
            Normal=Uses(4,5)?Composite(2,tile):Normal};
    }
}
