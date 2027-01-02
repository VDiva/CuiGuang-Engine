using System.Numerics;
using System.Text.Json.Serialization;

namespace CuiGuang.Core;

public enum ClothMap { Mass, Damping, Wind, Bend, Distance }

/// <summary>Per control vertex multipliers. Negative distance means unlimited travel.</summary>
public sealed class ClothWeights
{
    public float[] Mass {get;set;}=[];
    public float[] Damping {get;set;}=[];
    public float[] Wind {get;set;}=[];
    public float[] Bend {get;set;}=[];
    public float[] Distance {get;set;}=[];
    public float[] Values(ClothMap map)=>map switch{
        ClothMap.Mass=>Mass,ClothMap.Damping=>Damping,ClothMap.Wind=>Wind,ClothMap.Bend=>Bend,
        ClothMap.Distance=>Distance,_=>throw new ArgumentOutOfRangeException(nameof(map))
    };
    public static float Default(ClothMap map)=>map==ClothMap.Distance ? -1 : 1;
    public static float Clamp(ClothMap map,float v)=>!float.IsFinite(v)?Default(map):
        map==ClothMap.Distance?(v<0?-1:Math.Min(v,100)):Math.Clamp(v,map==ClothMap.Mass?.25f:0,4);
    public float Sample(ClothMap map,int i){
        var a=Values(map);
        return a!=null && (uint)i<a.Length?Clamp(map,a[i]):Default(map);
    }
    public void Replace(ClothMap map,float[] data){
        switch(map){
            case ClothMap.Mass:Mass=data;break;
            case ClothMap.Damping:Damping=data;break;
            case ClothMap.Wind:Wind=data;break;
            case ClothMap.Bend:Bend=data;break;
            case ClothMap.Distance:Distance=data;break;
            default:throw new ArgumentOutOfRangeException(nameof(map));
        }
    }
    public ClothWeights Copy(){
        ClothWeights copy=new();
        foreach(var field in Enum.GetValues<ClothMap>())copy.Replace(field,[..Values(field)??[]]);
        return copy;
    }
}

public sealed partial class ClothComponent
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public ClothWeights? Weights {get;set;}
    public float WarpBend {get;set;}=1;
    public float WeftBend {get;set;}=1;
    public float DiagonalBend {get;set;}=1;
    public override Component Clone(){
        var clone=(ClothComponent)base.Clone();
        clone.Weights=Weights?.Copy();
        return clone;
    }
    internal float BendFactor(int a,int b)
    {
        float k=Columns<2?1:a%Columns==b%Columns?WarpBend:a/Columns==b/Columns?WeftBend:DiagonalBend;
        k=float.IsFinite(k)?Math.Clamp(k,0,4):1;
        return Weights is {} w ? k*.5f*(w.Sample(ClothMap.Bend,a)+w.Sample(ClothMap.Bend,b)):k;
    }

    // Points in normalized, unfolded grid coordinates. A single edit replaces the
    // array, avoiding mutation of a map in use by the simulation or an undo record.
    public void Paint(ClothMap map,ReadOnlySpan<Vector2> stroke,float radius,float value,float flow=1)
    {
        if(Columns<2||Rows<2||(long)Columns*Rows>FabricTopology.MaxPoints)
            throw new InvalidOperationException("请先设置布料控制网格的行数和列数。");
        if(!float.IsFinite(radius+value+flow)||radius<=0)throw new ArgumentOutOfRangeException(nameof(radius));
        if(stroke.IsEmpty)return;
        int n=Columns*Rows;
        var w=Weights??=new();
        float[] data=new float[n];flow=Math.Clamp(flow,0,1);
        value=ClothWeights.Clamp(map,value);
        for(int i=0;i<n;i++) data[i]=w.Sample(map,i);
        foreach(var centre in stroke){
            if(!float.IsFinite(centre.LengthSquared()))continue;
            for(int i=0;i<n;i++){
                var at=new Vector2((i%Columns)/(Columns-1f),(i/Columns)/(Rows-1f));
                float t=Vector2.Distance(at,centre)/radius;
                if(t>=1)continue;
                float a=flow*(1-t*t*(3-2*t));
                data[i]=map==ClothMap.Distance && (data[i]<0 || value<0) ? (a>=.5f?value:data[i]) :
                    data[i]+a*(value-data[i]);
            }
        }
        w.Replace(map,data);
    }
}
