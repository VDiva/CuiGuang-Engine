using System.Globalization;
using System.IO;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CuiGuang.PlayKit.Effects;

public enum FxShape { Point, Sphere, Cone, Box, Mesh, Ring, Line }
public enum FxStyle { Glow, Smoke, Streak, Ribbon, Decal, Shockwave, Dissolve, Spark, Lightning, Distortion, Mesh,
    Beam, VolumeSmoke, Fluid, Screen }
public enum FxBlend { Alpha, Additive, Multiply }
public enum FxTrigger { Birth, Death, Plane, SceneHit }
public enum FxPath { Fixed, Orbit, Slash, Spline }

public sealed class FxBurst
{
    public float Time {get;set;}
    public int Count {get;set;} = 12;
}

public sealed class FxImage
{
    public int Width {get;set;}
    public int Height {get;set;}
    // Straight alpha in BGRA byte order. Stored with the graph so exported scenes are self-contained.
    public byte[] Bgra {get;set;}=[];
}

public sealed partial class FxEmitter
{
    public FxShape Shape { get; set; } = FxShape.Cone;
    public FxPath Path { get; set; }
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
    public float Radius { get; set; } = .25f;
    public float Spread { get; set; } = 25;
    public float Speed { get; set; } = 2;
    public float Rate { get; set; } = 45;
    public int Burst { get; set; }
    public List<FxBurst> Bursts { get; set; } = [];
    public int ParentOutput { get; set; } = -1;
    public FxTrigger Trigger { get; set; } = FxTrigger.Death;
    public float TriggerHeight { get; set; }
    public int Children { get; set; } = 3;
    public float Delay { get; set; }
    public float Duration { get; set; } = 3;
    public float Lifetime { get; set; } = 1;
    // Rows are non-indexed triangles, three floats per vertex. Self-contained on save.
    public float[]? Triangles { get; set; }
    FxMesh? surface;
    internal FxMesh Surface() => surface!=null && surface.Matches(Triangles)
        ? surface : surface=new FxMesh(Triangles);
}

public enum FxUpdateKind
{
    Vortex, Attraction, Repulsion, Drift, Acceleration, Sway, Turbulence, Helix, PlaneReflect, SphereLimit
}

/// <summary>One ordered, emitter-local trajectory modifier. XYZ is a target, vector or amplitude depending on Kind.</summary>
public sealed class FxUpdate
{
    public FxUpdateKind Kind { get; set; }
    public bool Enabled { get; set; } = true;
    public float Strength { get; set; } = 1;
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }

    internal static (float Min,float Max) StrengthRange(FxUpdateKind kind)=>kind switch
    {
        FxUpdateKind.Vortex or FxUpdateKind.Helix => (-5,5),
        FxUpdateKind.PlaneReflect => (0,1),
        FxUpdateKind.SphereLimit => (.01f,10),
        _ => (0,10)
    };
}

public sealed partial class FxMotion
{
    internal FxMotion WithUpdate(FxUpdate update)
    {
        var copy=(FxMotion)MemberwiseClone();
        copy.Updates=[update];
        return copy;
    }
    public const int MaxUpdates = 8;
    public int From { get; set; }
    public float Gravity { get; set; } = -.7f;
    public float Drag { get; set; } = .4f;
    public float Wind { get; set; }
    public float Curl { get; set; } = .12f;
    public List<FxUpdate> Updates { get; set; } = [];
}

public sealed class FxColorStop
{
    public float Time { get;set; }
    public string Color { get;set; }="#FFFFFF";
}

public enum FxEasing { Linear, Smooth, EaseIn, EaseOut }
public enum FxChannel { Size, Opacity, Speed, ColorMix }

/// <summary>Horizontal handle weights are fractions of the adjoining segment.
/// Missing weights preserve the unweighted one-third handles in older effects.</summary>
public sealed class FxEnvelope
{
    public float[] Incoming { get; set; }=[];
    public float[] Outgoing { get; set; }=[];
    public float[]? InWeight {get;set;}
    public float[]? OutWeight {get;set;}
    public float[]? Lower { get; set; }
    public FxEnvelope Copy()=>new(){Incoming=Incoming.ToArray(),Outgoing=Outgoing.ToArray(),Lower=Lower?.ToArray(),
        InWeight=InWeight?.ToArray(),OutWeight=OutWeight?.ToArray()};
    public bool Valid(float[] values,float max)
    {
        bool Check(float[]? a)=>a!=null && a.Length==values.Length && a.All(x=>x>=0 && x<=max);
        bool Weights(float[]? a)=>a==null || a.Length==values.Length && a.All(x=>x is >=.01f and <=.99f);
        return Weights(InWeight) && Weights(OutWeight) && Check(Incoming) && Check(Outgoing) && (Lower==null ||
            Check(Lower) && Lower.Zip(values).All(v=>v.First<=v.Second));
    }

    static double Parameter(double x,double w0,double w1)
    {
        if(x<=0 || x>=1)return Math.Clamp(x,0,1);
        double lo=0,hi=1,u=x;
        // Bounded Newton iteration with a bisection fallback for nearly vertical handles.
        for(int i=0;i<24;i++)
        {
            double v=1-u;
            double delta=u*(3*v*v*w0+u*(3*v*(1-w1)+u))-x;
            if(Math.Abs(delta)<1e-8)break;
            if(delta>0)hi=u;else lo=u;
            double next=u-delta/(3*(v*v*w0+2*u*v*(1-w1-w0)+u*u*w1));
            u=next>lo && next<hi?next:(lo+hi)*.5;
        }
        return u;
    }
    internal float Evaluate(int i,float x,float a,float b,float c,float d,bool integral)
    {
        double w0=OutWeight?[i]??1d/3,w1=InWeight?[i+1]??1d/3;
        double u=Parameter(x,w0,w1);
        double Value(double t)
        {
            double v=1-t;
            return v*v*v*a+3*t*v*(v*b+t*c)+t*t*t*d;
        }
        if(!integral)return (float)Value(u);
        // y(t)*x'(t) has degree five. Three-node Gauss-Legendre integrates it exactly.
        double Sample(double t)
        {
            double v=1-t;
            return Value(t)*3*(v*v*w0+2*t*v*(1-w1-w0)+t*t*w1);
        }
        double half=u*.5,r=half*.7745966692414834;
        return (float)(half*(5*Sample(half-r)+8*Sample(half)+5*Sample(half+r))/9);
    }
}

public sealed class FxLife
{
    public Dictionary<FxChannel,FxEnvelope> Shapes {get;set;}=[];
    public static float Limit(FxChannel ch)=>ch is FxChannel.Speed or FxChannel.Size?2:1;
    public (float[] Values,float[]? Times) Keys(FxChannel ch)=>ch switch
    {
        FxChannel.Size=>(Size,SizeTimes),
        FxChannel.Opacity=>(Opacity,OpacityTimes),
        FxChannel.Speed=>(Speed,SpeedTimes),
        _=>(ColorMix,ColorTimes)
    };
    public void SetKeys(FxChannel ch,float[] values,float[]? times,FxEnvelope? shape)
    {
        switch(ch)
        {
            case FxChannel.Size:(Size,SizeTimes)=(values,times);break;
            case FxChannel.Opacity:(Opacity,OpacityTimes)=(values,times);break;
            case FxChannel.Speed:(Speed,SpeedTimes)=(values,times);break;
            default:(ColorMix,ColorTimes)=(values,times);break;
        }
        if(shape==null)Shapes.Remove(ch);else Shapes[ch]=shape;
    }
    public FxEnvelope Handles(FxChannel ch)
    {
        if(Shapes.TryGetValue(ch,out var custom))return custom;
        var (values,_)=Keys(ch);
        var shape=new FxEnvelope{Incoming=values.ToArray(),Outgoing=values.ToArray()};
        var (start,end)=Slopes(Easing);
        for(int i=1;i<values.Length;i++)
        {
            float delta=(values[i]-values[i-1])/3;
            shape.Outgoing[i-1]+=delta*start;
            shape.Incoming[i]-=delta*end;
        }
        return shape;
    }
    static (float A,float B,float C,float D) Controls(float[] values,FxEnvelope shape,int i,float pick)
    {
        float a=values[i],b=shape.Outgoing[i],c=shape.Incoming[i+1],d=values[i+1];
        if(shape.Lower is {} low)
        {
            float dropA=a-low[i],dropD=d-low[i+1],r=1-pick;
            a-=r*dropA;b-=r*Math.Min(b,dropA);c-=r*Math.Min(c,dropD);d-=r*dropD;
        }
        return (a,b,c,d);
    }
    public float Sample(FxChannel ch,float t,float pick=1)
    {
        var (values,times)=Keys(ch);
        if(!Shapes.TryGetValue(ch,out var shape))return Value(values,t,times,Easing);
        t=Math.Clamp(t,0,1);
        int i=times==null?(int)(t*4):Array.BinarySearch(times,t);
        i=Math.Min(values.Length-2,i>=0?i:~i-1);
        float from=times?[i]??i*.25f,to=times?[i+1]??(i+1)*.25f;
        float u=(t-from)/(to-from),v=1-u;
        var (a,b,c,d)=Controls(values,shape,i,pick);
        if(shape.InWeight!=null || shape.OutWeight!=null)return shape.Evaluate(i,u,a,b,c,d,false);
        return v*v*v*a+3*u*v*v*b+3*u*u*v*c+u*u*u*d;
    }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public FxEasing Easing { get; set; }
    public int From { get; set; }
    public float[] Size { get; set; } = [.4f, 1, .7f, .4f, .1f];
    public float[] Opacity { get; set; } = [.2f, 1, .8f, .4f, 0];
    public float[] Speed { get; set; } = [1,1,1,1,1];
    public float[] ColorMix { get; set; } = [0,.25f,.5f,.75f,1];
    public string Start { get; set; } = "#FFF2AA";
    public string End { get; set; } = "#FA4824";
    public List<FxColorStop> Gradient { get; set; } = [];
    // Missing times preserve the five evenly spaced keys in legacy graphs.
    public float[]? SizeTimes { get; set; }
    public float[]? SpeedTimes { get; set; }
    public float[]? OpacityTimes { get; set; }
    public float[]? ColorTimes { get; set; }
    public static float Value(float[] keys,float t)=>Value(keys,t,null);
    // Each normalized segment is a cubic Bezier with control abscissas 1/3 and 2/3.
    // The same slope pair drives the editor path, samples and the integral of velocity.
    public static (float Start, float End) Slopes(FxEasing mode) => mode switch
    {
        FxEasing.Smooth => (0, 0), FxEasing.EaseIn => (0, 2), FxEasing.EaseOut => (2, 0), _ => (1, 1)
    };
    static float Ease(float u, FxEasing mode) => mode switch
    {
        FxEasing.Smooth => u*u*(3-2*u), FxEasing.EaseIn => u*u, FxEasing.EaseOut => u*(2-u), _ => u
    };
    public static float Value(float[] keys, float t, float[]? times, FxEasing easing = FxEasing.Linear)
    {
        if(t>=1) return keys[^1];
        if(t<=0) return keys[0];
        if(times!=null)
        {
            int right=Array.BinarySearch(times,t);
            if(right>=0)return keys[right];
            right=~right;
            float mix=(t-times[right-1])/(times[right]-times[right-1]);
            return keys[right-1]+Ease(mix,easing)*(keys[right]-keys[right-1]);
        }
        float f=t*(keys.Length-1);
        int i=Math.Min(keys.Length-2,(int)f);
        return keys[i] + Ease(f-i,easing) * (keys[i+1]-keys[i]);
    }
    public float Travel(float t)=>Travel(t,1);
    public float Travel(float t,float pick)
    {
        float d=0;
        Shapes.TryGetValue(FxChannel.Speed,out var shape);
        for(int i=0;i<Speed.Length-1;i++)
        {
            float from=SpeedTimes?[i]??i*.25f, to=SpeedTimes?[i+1]??(i+1)*.25f;
            if(t<=from)break;
            float span=Math.Min(t,to)-from;
            float u=span/(to-from);
            if(shape!=null)
            {
                var (a,b,c,end)=Controls(Speed,shape,i,pick);
                if(shape.InWeight!=null || shape.OutWeight!=null)
                {
                    d+=(to-from)*shape.Evaluate(i,u,a,b,c,end,true);
                    continue;
                }
                d+=span*(a+u*(1.5f*(b-a)+u*(a-2*b+c+u*(end-a+3*(b-c))*.25f)));
                continue;
            }
            float average=Easing switch
            {
                FxEasing.Smooth => u*u*(1-.5f*u), FxEasing.EaseIn => u*u/3, FxEasing.EaseOut => u-u*u/3, _ => .5f*u
            };
            d+=span*(Speed[i]+average*(Speed[i+1]-Speed[i]));
        }
        return d;
    }
}

public sealed partial class FxOutput
{
    public int From { get; set; }
    public bool Enabled { get; set; } = true;
    public FxStyle Style { get; set; }
    public float Scale { get; set; } = .47f;
    public float Tail { get; set; } = .2f;
    public FxBlend Blend { get; set; }
    public int Columns { get; set; }=1;
    public int Rows { get; set; }=1;
    public float Fps { get; set; }
    public float Softness { get; set; }
    public float Emission { get; set; }
    public string MaterialPath { get; set; }="";
    public string TexturePath { get; set; }="";
    public FxImage? Texture { get; set; }
    public FxOutput Copy()=>(FxOutput)MemberwiseClone();
    public int Frame(float age,float normalized)
    {
        int frames=Columns*Rows;
        return Fps>0 ? (int)(Math.Max(0,age)*Fps)%frames : Math.Clamp((int)(normalized*frames),0,frames-1);
    }
}

public enum FxTrackProperty { Scale, Opacity, X, Y, Z, Emission }
public sealed class FxTrackKey
{
    public FxTrackProperty Property {get;set;}
    public float Time {get;set;}
    public float Value {get;set;}
    public static (float Min,float Max) Range(FxTrackProperty property)=>property switch
    {
        FxTrackProperty.Opacity=>(0,1),FxTrackProperty.Scale=>(0,8),FxTrackProperty.Emission=>(0,16),_=>(-20,20)
    };
    public bool Valid()
    {
        var (min,max)=Range(Property);
        return Enum.IsDefined(Property) && Time is >=0 and <=30 && Value>=min && Value<=max;
    }
}
public enum FxCue { Marker, Shake, Zoom, Flash, Split, Wave, Impact }
public sealed class FxMarker
{
    public string Label {get;set;}="事件";
    public float Time {get;set;}
    public FxCue Cue {get;set;}
    public float Length {get;set;}=.32f;
    public float Strength {get;set;}=.45f;
}

public sealed class FxPhase
{
    public string Label {get;set;}="蓄力";
    public float Start {get;set;}
    public float Length {get;set;}=.5f;
    public int[] Tracks {get;set;}=[];
}

public sealed class FxLayer
{
    public string Name { get; set; } = "新发射器";
    public string Group {get;set;}="";
    public List<FxTrackKey> Keys {get;set;}=[];
    public float At(FxTrackProperty property,float seconds)
    {
        FxTrackKey? left=null,right=null;
        foreach(var key in Keys)
        {
            if(key.Property!=property)continue;
            if(key.Time<=seconds){if(left==null || key.Time>left.Time)left=key;}
            else if(right==null || key.Time<right.Time)right=key;
        }
        if(left==null)return right?.Value??(property is FxTrackProperty.X or FxTrackProperty.Y or FxTrackProperty.Z?0:1);
        if(right==null)return left.Value;
        return left.Value+(right.Value-left.Value)*((seconds-left.Time)/(right.Time-left.Time));
    }
    public Vector3 Translation(float seconds)=>Keys.Count==0?default:
        new(At(FxTrackProperty.X,seconds),At(FxTrackProperty.Y,seconds),At(FxTrackProperty.Z,seconds));
    public FxEmitter Emit { get; set; } = new();
    public FxMotion Move { get; set; } = new();
    public FxLife Life { get; set; } = new();
    public FxOutput Draw { get; set; } = new();

    public int Source(int column) => column switch
    {
        1 => Move.From, 2 => Life.From, 3 => Draw.From, _ => throw new ArgumentOutOfRangeException(nameof(column))
    };

    internal void Link(int column,int row)
    {
        switch (column)
        {
            case 1: Move.From = row; break;
            case 2: Life.From = row; break;
            case 3: Draw.From = row; break;
            default: throw new ArgumentOutOfRangeException(nameof(column));
        }
    }
}

public sealed partial class FxGraph
{
    public const int MaxLayers = 8;
    public int Version { get; set; } = 1;
    public int Seed { get; set; } = 337;
    public float Duration { get; set; } = 4;
    public List<FxLayer> Layers { get; set; } = [];
    public List<FxMarker> Markers {get;set;}=[];
    public List<FxPhase> Phases {get;set;}=[];
    // Ordered notifications between two playhead positions. A decreasing time
    // denotes a wrap. Seeking in the editor deliberately does not fire markers.
    public IEnumerable<FxMarker> CrossedMarkers(float previous,float current,float start=0,float? end=null)
    {
        float until=end??Duration;
        return Markers.Where(m=>m.Time>=start && m.Time<=until &&
                (previous<=current?m.Time>previous && m.Time<=current:m.Time>previous || m.Time<=current))
            .OrderBy(m=>m.Time>previous?m.Time:m.Time+until-start);
    }
    internal FxGraph WithLayers(List<FxLayer> layers)
    {
        var result=(FxGraph)MemberwiseClone();
        result.Layers=layers;
        return result;
    }

    public int SourceOf(int output)
    {
        var life=Layers[Layers[output].Draw.From].Life;
        return Layers[life.From].Move.From;
    }

    // An event source must be a regular output. Limit fanout to one generation
    // so event cost stays independent of graph depth and cycles cannot form.
    public bool ValidEvents()=>Layers.All(l=>l.Emit.ParentOutput<0 ||
        Layers[SourceOf(l.Emit.ParentOutput)].Emit.ParentOutput<0);

    public FxLayer Add(string name,FxStyle style)
    {
        if (Layers.Count >= MaxLayers) throw new InvalidOperationException("最多八个发射器。");
        var row = new FxLayer { Name = name };
        row.Draw.Style = style;
        for (int column=1; column<=3; column++) row.Link(column,Layers.Count);
        Layers.Add(row);
        return row;
    }

    public bool CanConnect(int row,int column,int from)
    {
        if ((uint)row >= Layers.Count || (uint)from >= Layers.Count) throw new ArgumentOutOfRangeException(nameof(row));
        int previous=Layers[row].Source(column);
        Layers[row].Link(column,from);
        try{return ValidEvents();}
        finally{Layers[row].Link(column,previous);}
    }

    public void Connect(int row,int column,int from)
    {
        if(!CanConnect(row,column,from))throw new InvalidOperationException("子发射器不能循环或嵌套。");
        Layers[row].Link(column,from);
    }

    public void Remove(int index)
    {
        if (Layers.Count <= 1) throw new InvalidOperationException("请保留一个发射器。");
        Layers.RemoveAt(index);
        foreach(var phase in Phases)
            phase.Tracks=phase.Tracks.Where(t=>t!=index).Select(t=>t>index?t-1:t).ToArray();
        foreach(var layer in Layers)
        {
            var e=layer.Emit;
            if(e.ParentOutput==index)e.ParentOutput=-1;
            else if(e.ParentOutput>index)e.ParentOutput--;
        }
        for (int i=0; i<Layers.Count; i++)
        for (int c=1; c<=3; c++)
        {
            int from = Layers[i].Source(c);
            Layers[i].Link(c, from == index ? i : from > index ? from-1 : from);
        }
        foreach(var layer in Layers)
            if(layer.Emit.ParentOutput>=0 && Layers[SourceOf(layer.Emit.ParentOutput)].Emit.ParentOutput>=0)
                layer.Emit.ParentOutput=-1;
    }

    static readonly JsonSerializerOptions Format = new()
    {
        WriteIndented = true, MaxDepth = 12,
        Converters = { new JsonStringEnumConverter(allowIntegerValues:false) }
    };

    public void Validate()
    {
        static void Require(bool good,string field)
        {
            if (!good) throw new InvalidDataException($"特效文件无效 · {field}");
        }
        static bool Range(float n,float min,float max) => n>=min && n<=max;
        static bool Color(string? s) => s is { Length:7 } && s[0]=='#' && s.AsSpan(1).IndexOfAnyExcept("0123456789abcdefABCDEF")<0;
        static bool Curve(float[]? values,float[]? times,float max)
        {
            if(values is not {Length:>=2 and <=32} || !values.All(v=>Range(v,0,max)))return false;
            if(times==null)return values.Length==5;
            if(times.Length!=values.Length || times[0]!=0 || times[^1]!=1)return false;
            for(int i=1;i<times.Length;i++)if(!(times[i]-times[i-1]>=.00001f))return false;
            return true;
        }
        Require(Version==1 && Duration is >=.25f and <=30,"版本或时长");
        Require(Markers is {Count:<=128} && Markers.All(m=>m is {Time:>=0 and <=30,Label.Length:>=1 and <=64,
            Length:>=.01f and <=30,Strength:>=0 and <=1} && Enum.IsDefined(m.Cue)),"事件标记");
        if (Layers == null || Layers.Count is <1 or >MaxLayers) throw new InvalidDataException("发射器数目不正确。");
        Require(Phases is {Count:<=64} && Phases.All(p=>p is {Label.Length:>=1 and <=40,Start:>=0 and <=30,
            Length:>=.01f and <=30,Tracks.Length:<=MaxLayers} && p.Start+p.Length<=30.00001f &&
            p.Tracks.All(i=>(uint)i<Layers.Count) && p.Tracks.Distinct().Count()==p.Tracks.Length),"技能阶段");
        foreach (var layer in Layers)
        {
            if (layer is not { Name.Length: >=1 and <=40, Emit: {}, Life: {}, Move: {}, Draw: {} })
                throw new InvalidDataException("缺少特效节点或名称。");
            for (int c=1; c<=3; c++) Require((uint)layer.Source(c)<Layers.Count,"节点连接");
            var e=layer.Emit; var m=layer.Move; var l=layer.Life; var d=layer.Draw;
            Require(layer.Group is {Length:<=32} && layer.Keys is {Count:<=256} && layer.Keys.All(k=>k!=null && k.Valid()) &&
                layer.Keys.DistinctBy(k=>(k.Property,k.Time)).Count()==layer.Keys.Count,"轨道分组或关键帧");
            Require(Enum.IsDefined(e.Shape) && Enum.IsDefined(e.Path) && Enum.IsDefined(d.Style),"节点类型");
            Require(Range(e.X,-10,10) && Range(e.Y,-10,10) && Range(e.Z,-10,10) && Range(e.Spread,0,180)
                && Range(e.Radius,0,6) && Range(e.Speed,0,20) && Range(e.Rate,0,300) && e.Burst is >=0 and <=500
                && Range(e.Delay,0,30) && Range(e.Duration,0,30) && Range(e.Lifetime,.05f,10),"发射参数");
            Require(e.Bursts is {Count:<=32} && e.Bursts.All(b=>b is { Count:>=1 and <=500 } && Range(b.Time,0,30)),"多次爆发");
            Require(e.ParentOutput>=-1 && e.ParentOutput<Layers.Count && e.Children is >=1 and <=64 && Enum.IsDefined(e.Trigger)
                && Range(e.TriggerHeight,-10,10),"子发射器");
            if (e.Shape==FxShape.Mesh || e.Triangles!=null) _=e.Surface();
            Require(Range(m.Wind,-10,10) && Range(m.Drag,0,10) && Range(m.Gravity,-30,30) && Range(m.Curl,0,4),"运动");
            if(m.Updates is not {Count: <=FxMotion.MaxUpdates})throw new InvalidDataException("更新模块数量无效。");
            foreach(var u in m.Updates)
            {
                if(u==null || !Enum.IsDefined(u.Kind))throw new InvalidDataException("粒子更新模块类型无效。");
                var (min,max)=FxUpdate.StrengthRange(u.Kind);
                Require(Range(u.X,-10,10) && Range(u.Y,-10,10) && Range(u.Z,-10,10)
                    && Range(u.Strength,min,max),"粒子更新模块");
            }
            Require(Enum.IsDefined(l.Easing) && Color(l.Start) && Color(l.End) && Curve(l.Opacity,l.OpacityTimes,1) && Curve(l.ColorMix,l.ColorTimes,1)
                && Curve(l.Speed,l.SpeedTimes,2) && Curve(l.Size,l.SizeTimes,2),"曲线或颜色");
            Require(l.Shapes!=null && l.Shapes.All(s=>Enum.IsDefined(s.Key) && s.Value!=null &&
                s.Value.Valid(l.Keys(s.Key).Values,FxLife.Limit(s.Key))),"曲线切线或随机范围");
            Require(l.Gradient is {Count:<=16} && l.Gradient.All(stop=>stop!=null && stop.Time>0 && stop.Time<1 && Color(stop.Color))
                && l.Gradient.Zip(l.Gradient.Skip(1)).All(p=>p.First.Time<p.Second.Time),"渐变色标");
            Require(Range(d.Scale,.01f,5) && Range(d.Tail,0,1),"渲染");
            d.MaterialResponse?.Validate();
            d.ValidateMaterialControls();
            ValidateSimulation(e,m,d);
            Require(Enum.IsDefined(d.Blend) && d.Rows is >=1 and <=64 && d.Columns is >=1 and <=64 &&
                Range(d.Fps,0,120) && Range(d.Softness,0,1) && Range(d.Emission,0,16) &&
                d.MaterialPath is { Length:<=4096 } && d.TexturePath is { Length:<=4096 },"混合或序列帧");
            if(d.Texture is {} texture)
                Require(texture.Width is >=1 and <=512 && texture.Height is >=1 and <=512 &&
                    texture.Bgra?.Length==texture.Width*texture.Height*4,"粒子贴图");
        }
        Require(ValidEvents(),"子发射器不能循环或嵌套");
    }

    const int MaxBytes = 16 * 1024 * 1024;
    internal byte[] Snapshot()=>JsonSerializer.SerializeToUtf8Bytes(this,Format);
    internal static FxGraph Restore(byte[] snapshot)=>JsonSerializer.Deserialize<FxGraph>(snapshot,Format)!;
    public void Save(string path)=>WriteFile(path,true);
    internal byte[] WriteFile(string path,bool overwrite)
    {
        Validate();
        byte[] data=Snapshot();
        if (data.Length>MaxBytes) throw new InvalidDataException("特效文件超过 16 MiB。");
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try { File.WriteAllBytes(temp,data); File.Move(temp,path,overwrite); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        return data;
    }
    public static FxGraph Load(string path)
    {
        using var stream=File.OpenRead(path);
        if (stream.Length>MaxBytes) throw new InvalidDataException("特效文件超过 16 MiB。");
        var result=JsonSerializer.Deserialize<FxGraph>(stream,Format) ?? throw new InvalidDataException("特效为空。");
        result.Validate();
        return result;
    }
}

internal sealed class FxMesh
{
    const int MaxTriangles=2048;
    readonly float[] vertices;
    public bool Matches(float[]? data)=>data!=null && vertices.AsSpan().SequenceEqual(data);
    readonly float[] areas;
    Vector3 At(int i) => new(vertices[i],vertices[i+1],vertices[i+2]);
    public FxMesh(float[]? data)
    {
        if (data==null || data.Length is 0 or >MaxTriangles*9 || data.Length%9!=0 || data.Any(v=>!(Math.Abs(v)<=10000)))
            throw new InvalidDataException("网格应包含 1–2048 个有效三角形。");
        vertices=(float[])data.Clone();
        areas=new float[data.Length/9];
        float total=0;
        for (int i=0;i<data.Length;i+=9)
            areas[i/9]=total+=Vector3.Cross(At(i+3)-At(i),At(i+6)-At(i)).Length();
        if (!(total>0) || !float.IsFinite(total)) throw new InvalidDataException("网格表面积为零或超出范围。");
    }

    public Vector3 Sample(float face,float x,float y)
    {
        int i=Array.BinarySearch(areas,face*areas[^1]);
        if (i<0) i=~i;
        i*=9;
        if (x+y>1) (x,y)=(1-x,1-y);
        return At(i)*(1-x-y)+At(i+3)*x+At(i+6)*y;
    }

    public static float[] Import(string path)
    {
        if (new FileInfo(path).Length>4*1024*1024) throw new InvalidDataException("OBJ 最大 4 MiB。");
        var v=new List<Vector3>();
        var triangles=new List<float>();
        foreach (string line in File.ReadLines(path))
        {
            var parts=line.Split('#')[0].Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length<4) continue;
            if (parts[0]=="v")
            {
                float Read(int i)=>float.Parse(parts[i],CultureInfo.InvariantCulture);
                v.Add(new(Read(1),Read(2),Read(3)));
            }
            if (parts[0]!="f") continue;
            void Push(int i)
            {
                int n=int.Parse(parts[i].Split('/')[0],CultureInfo.InvariantCulture);
                var p=v[n<0?v.Count+n:n-1];
                triangles.Add(p.X); triangles.Add(p.Y); triangles.Add(p.Z);
            }
            for (int i=2; i+1<parts.Length; i++)
            {
                if (triangles.Count>=MaxTriangles*9) throw new InvalidDataException("请使用最多 2048 个三角形的 OBJ。");
                Push(1); Push(i); Push(i+1);
            }
        }
        var data=triangles.ToArray();
        _=new FxMesh(data);
        return data;
    }
}
