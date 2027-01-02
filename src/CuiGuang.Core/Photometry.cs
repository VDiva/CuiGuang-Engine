using System.Globalization;
using System.Numerics;
using CuiGuang.Runtime;

namespace CuiGuang.Core;

public enum LightIntensityUnit { Legacy, Candela, Lumen }
public enum LightBakeMode { Auto, Static, Stationary, Movable }

/// <summary>Linear light parameters shared by the rasterizer, indirect rays and offline baker.</summary>
public static class Photometry
{
    public static Vector3 Tint(float kelvin)
    {
        if (!(kelvin>0) || !float.IsFinite(kelvin)) return Vector3.One;
        // Planckian locus fit in xy, then XYZ to linear sRGB. Preserve photopic luminance.
        float t=1000/Math.Clamp(kelvin,1667,25000);
        float x=kelvin<=4000 ? ((-.2661239f*t-.2343589f)*t+.8776956f)*t+.179910f :
            ((-3.0258469f*t+2.1070379f)*t+.2226347f)*t+.240390f;
        float y=kelvin<=2222 ? ((-1.1063814f*x-1.3481102f)*x+2.1855583f)*x-.20219683f :
            kelvin<=4000 ? ((-.9549476f*x-1.3741859f)*x+2.0913702f)*x-.16748867f :
            ((3.081758f*x-5.8733867f)*x+3.75113f)*x-.37001483f;
        float a=x/y, b=(1-x-y)/y;
        var rgb=Vector3.Max(Vector3.Zero,new(3.24045f*a-1.53714f-.49853f*b,
            -.96927f*a+1.87601f+.04156f*b,.05564f*a-.20403f+1.05723f*b));
        return rgb/Vector3.Dot(rgb,new(.2126f,.7152f,.0722f));
    }

    public static float Candela(LocalLightComponent light)
    {
        float power=light.Intensity;
        if (!(power>0) || !float.IsFinite(power)) return 0;
        if (light.IntensityUnit!=LightIntensityUnit.Lumen) return power;
        // Before optional filtering by a cookie, IES distribution or barn doors.
        if (light is RectLightComponent) return power/MathF.PI;
        if (light is not SpotLightComponent spot) return power/(4*MathF.PI);
        float outer=Math.Clamp(spot.OuterAngle,1,179);
        float inner=Math.Clamp(spot.InnerAngle,0,outer-.1f);
        float solidAngle=MathF.PI*(2-MathF.Cos(outer*.5f*GameObject.Rad)-MathF.Cos(inner*.5f*GameObject.Rad));
        return power/Math.Max(.00001f,solidAngle);
    }

    // Symmetric four-door approximation. xy are tangents of the cutoff angles,
    // zw give reciprocal penumbra widths in slope space.
    internal static Vector4 Doors(RectLightComponent? rect)
    {
        if (rect is not {BarnDoorAngle:>0,BarnDoorLength:>0}) return default;
        float half=Math.Clamp(rect.BarnDoorAngle,1,89)*GameObject.Rad;
        float d=Math.Clamp(rect.BarnDoorLength,.001f,100f);
        var slope=MathF.Tan(half);
        var x=Math.Clamp(rect.Width,.01f,1000)/d;
        var y=Math.Clamp(rect.Height,.01f,1000)/d;
        return new(slope+x,slope+y,1/x,1/y);
    }

    internal static float Filter(Vector3 ray,Vector3 forward,Vector3 right,Vector3 up,Vector4 doors,IesDistribution? ies)
    {
        float z=Vector3.Dot(ray,forward);
        float x=Vector3.Dot(ray,right),y=Vector3.Dot(ray,up);
        float amount=ies?.Gain(z,x,y)??1;
        if (doors.Z<=0) return amount;
        if (z<=0) return 0;
        return amount*Math.Clamp((doors.X-Math.Abs(x)/z)*doors.Z,0,1)*
            Math.Clamp((doors.Y-Math.Abs(y)/z)*doors.W,0,1);
    }
}

/// <summary>Normalized Type C photometry. Samples use the light's local -Z axis as nadir.</summary>
public sealed class IesDistribution
{
    internal const int Rows=16, Columns=32;
    internal readonly float[] Gains=new float[Rows*Columns];
    private IesDistribution() {}

    public float Gain(float cosine,float x=0,float y=0)
    {
        float u=MathF.Acos(Math.Clamp(cosine,-1,1))*((Columns-1)/MathF.PI);
        float v=MathF.Atan2(y,x)*(Rows/MathF.Tau)+Rows;
        int j=(int)v%Rows, k=(j+1)%Rows, i=Math.Min((int)u,Columns-2);
        float Row(int n) => float.Lerp(Gains[n*Columns+i],Gains[n*Columns+i+1],u-i);
        return float.Lerp(Row(j),Row(k),v-MathF.Floor(v));
    }

    public static IesDistribution Load(string root,string relative)
    {
        string path=relative.Replace('\\','/');
        if (!path.EndsWith(".ies",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请选择 .ies 配光文件。");
        if (!path.StartsWith("Assets/",StringComparison.Ordinal)) path="Assets/"+path;
        using var stream=RuntimeAssets.OpenStream(Path.GetFullPath(root),path);
        using var reader=new StreamReader(stream);
        var buffer=new char[1024*1024+1];
        int read=reader.ReadBlock(buffer,0,buffer.Length);
        if (read==buffer.Length) throw new InvalidDataException("配光文件超过 1 MiB。");
        return Parse(new(buffer,0,read));
    }

    public static IesDistribution Parse(string text)
    {
        int start=text.IndexOf("TILT=",StringComparison.OrdinalIgnoreCase);
        if (start<0 || text.Length>1024*1024) throw new InvalidDataException("无效的 IES 文件。");
        int end=text.IndexOfAny(['\r','\n'],start);
        if (end<0 || !text.AsSpan(start+5,end-start-5).Trim().Equals("NONE",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("仅支持 TILT=NONE 的 IES 配光。");
        string[] parts=text[(end+1)..].Split([' ',',','\r','\n','\t'],StringSplitOptions.RemoveEmptyEntries);
        float Number(int i)
        {
            if(i>=parts.Length || !float.TryParse(parts[i],NumberStyles.Float,CultureInfo.InvariantCulture,out var f) || !float.IsFinite(f))
                throw new InvalidDataException("IES 数据不完整或含无效数字。");
            return f;
        }
        int n=(int)Number(3),m=(int)Number(4);
        if(Number(5)!=1 || Number(2)<=0 || n is <2 or >2048 || m is <1 or >1024 ||
            n!=Number(3) || m!=Number(4) || parts.Length<13+n+m+n*m)
            throw new InvalidDataException("需要有效的 C 型光度数据。");
        float[] Angles(int offset,int length,float max)
        {
            var values=new float[length];
            for (int i=0;i<length;i++)
            {
                float value=Number(offset+i);
                if (value<0 || value>max || i>0 && value<=values[i-1])
                    throw new InvalidDataException("IES 角度必须单调递增。");
                values[i]=value;
            }
            return values;
        }
        float[] v=Angles(13,n,180),h=Angles(13+n,m,360);
        if(h[0]!=0 || m>1 && h[^1] is not (90 or 180 or 360))
            throw new InvalidDataException("水平角需由 0 度开始，支持轴对称、四分之一、半周或整周数据。");
        float[] table=new float[m*n];
        float peak=0;
        for(int i=0;i<table.Length;i++) peak=Math.Max(peak,table[i]=Math.Max(0,Number(13+n+m+i)));
        if(peak<=0) throw new InvalidDataException("配光不能全部为零。");
        static int Segment(float[] data,float value,out float t)
        {
            int i=Array.BinarySearch(data,value);
            i=Math.Clamp(i<0 ? ~i-1 : i,0,data.Length-2);
            t=(value-data[i])/(data[i+1]-data[i]);
            return i;
        }
        var result=new IesDistribution();
        for (int j=0;j<Rows;j++)
        {
            float phi=j*(360f/Rows);
            if (h[^1]<=180 && phi>180) phi=360-phi;
            if (h[^1]<=90 && phi>90) phi=180-phi;
            float t=0;
            int row=m==1?0:Segment(h,phi,out t);
            for (int i=0;i<Columns;i++)
            {
                float a=i*180f/(Columns-1);
                if (a<v[0] || a>v[^1]) continue;
                int col=Segment(v,a,out float s);
                float Read(int r) => float.Lerp(table[r*n+col],table[r*n+col+1],s);
                result.Gains[j*Columns+i]=(m==1?Read(0):float.Lerp(Read(row),Read(row+1),t))/peak;
            }
        }
        return result;
    }
}
