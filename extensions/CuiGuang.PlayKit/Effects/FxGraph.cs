using System.Globalization;
using System.IO;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CuiGuang.PlayKit.Effects;

public enum FxShape { Point, Sphere, Cone, Box, Mesh, Ring, Line }
public enum FxStyle { Glow, Smoke, Streak, Ribbon, Decal, Shockwave, Dissolve, Spark }
public enum FxPath { Fixed, Orbit, Slash }

public sealed class FxEmitter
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
    public float Delay { get; set; }
    public float Duration { get; set; } = 3;
    public float Lifetime { get; set; } = 1;
    // Rows are non-indexed triangles, three floats per vertex. Self-contained on save.
    public float[]? Triangles { get; set; }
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

public sealed class FxMotion
{
    public const int MaxUpdates = 8;
    public int From { get; set; }
    public float Gravity { get; set; } = -.7f;
    public float Drag { get; set; } = .4f;
    public float Wind { get; set; }
    public float Curl { get; set; } = .12f;
    public List<FxUpdate> Updates { get; set; } = [];
}

public sealed class FxLife
{
    public int From { get; set; }
    public float[] Size { get; set; } = [.4f, 1, .7f, .4f, .1f];
    public float[] Opacity { get; set; } = [.2f, 1, .8f, .4f, 0];
    public float[] Speed { get; set; } = [1,1,1,1,1];
    public float[] ColorMix { get; set; } = [0,.25f,.5f,.75f,1];
    public string Start { get; set; } = "#FFF2AA";
    public string End { get; set; } = "#FA4824";
    public static float Value(float[] keys, float t)
    {
        if(t>=1) return keys[4];
        float f = Math.Clamp(t,0,1) * 4;
        int i = Math.Min(3,(int)f);
        return keys[i] + (f - i) * (keys[i+1]-keys[i]);
    }
    public float Travel(float t)
    {
        float d=0;
        for(int i=0;i<4;i++)
        {
            float span=Math.Clamp(t-i*.25f,0,.25f);
            d+=span*(Speed[i]+span*2*(Speed[i+1]-Speed[i]));
        }
        return d;
    }
}

public sealed class FxOutput
{
    public int From { get; set; }
    public bool Enabled { get; set; } = true;
    public FxStyle Style { get; set; }
    public float Scale { get; set; } = .47f;
    public float Tail { get; set; } = .2f;
}

public sealed class FxLayer
{
    public string Name { get; set; } = "新发射器";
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

public sealed class FxGraph
{
    public const int MaxLayers = 8;
    public int Version { get; set; } = 1;
    public int Seed { get; set; } = 337;
    public float Duration { get; set; } = 4;
    public List<FxLayer> Layers { get; set; } = [];

    public FxLayer Add(string name,FxStyle style)
    {
        if (Layers.Count >= MaxLayers) throw new InvalidOperationException("最多八个发射器。");
        var row = new FxLayer { Name = name };
        row.Draw.Style = style;
        for (int column=1; column<=3; column++) row.Link(column,Layers.Count);
        Layers.Add(row);
        return row;
    }

    public void Connect(int row,int column,int from)
    {
        if ((uint)row >= Layers.Count || (uint)from >= Layers.Count) throw new ArgumentOutOfRangeException(nameof(row));
        Layers[row].Link(column,from);
    }

    public void Remove(int index)
    {
        if (Layers.Count <= 1) throw new InvalidOperationException("请保留一个发射器。");
        Layers.RemoveAt(index);
        for (int i=0; i<Layers.Count; i++)
        for (int c=1; c<=3; c++)
        {
            int from = Layers[i].Source(c);
            Layers[i].Link(c, from == index ? i : from > index ? from-1 : from);
        }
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
        Require(Version==1 && Duration is >=.25f and <=30,"版本或时长");
        if (Layers == null || Layers.Count is <1 or >MaxLayers) throw new InvalidDataException("发射器数目不正确。");
        foreach (var layer in Layers)
        {
            if (layer is not { Name.Length: >=1 and <=40, Emit: {}, Life: {}, Move: {}, Draw: {} })
                throw new InvalidDataException("缺少特效节点或名称。");
            for (int c=1; c<=3; c++) Require((uint)layer.Source(c)<Layers.Count,"节点连接");
            var e=layer.Emit; var m=layer.Move; var l=layer.Life; var d=layer.Draw;
            Require(Enum.IsDefined(e.Shape) && Enum.IsDefined(e.Path) && Enum.IsDefined(d.Style),"节点类型");
            Require(Range(e.X,-10,10) && Range(e.Y,-10,10) && Range(e.Z,-10,10) && Range(e.Spread,0,180)
                && Range(e.Radius,0,6) && Range(e.Speed,0,20) && Range(e.Rate,0,300) && e.Burst is >=0 and <=500
                && Range(e.Delay,0,30) && Range(e.Duration,0,30) && Range(e.Lifetime,.05f,10),"发射参数");
            if (e.Shape==FxShape.Mesh || e.Triangles!=null) _=new FxMesh(e.Triangles);
            Require(Range(m.Wind,-10,10) && Range(m.Drag,0,10) && Range(m.Gravity,-30,30) && Range(m.Curl,0,4),"运动");
            if(m.Updates is not {Count: <=FxMotion.MaxUpdates})throw new InvalidDataException("更新模块数量无效。");
            foreach(var u in m.Updates)
            {
                if(u==null || !Enum.IsDefined(u.Kind))throw new InvalidDataException("粒子更新模块类型无效。");
                var (min,max)=FxUpdate.StrengthRange(u.Kind);
                Require(Range(u.X,-10,10) && Range(u.Y,-10,10) && Range(u.Z,-10,10)
                    && Range(u.Strength,min,max),"粒子更新模块");
            }
            Require(Color(l.Start) && Color(l.End) && l.Opacity is {Length:5} && l.Opacity.All(k=>Range(k,0,1))
                && l.ColorMix is {Length:5} && l.ColorMix.All(k=>Range(k,0,1))
                && l.Speed is {Length:5} && l.Speed.All(k=>Range(k,0,2))
                && l.Size is {Length:5} && l.Size.All(k=>Range(k,0,2)),"曲线或颜色");
            Require(Range(d.Scale,.01f,5) && Range(d.Tail,0,1),"渲染");
        }
    }

    const int MaxBytes = 8 * 1024 * 1024;
    internal byte[] Snapshot()=>JsonSerializer.SerializeToUtf8Bytes(this,Format);
    internal static FxGraph Restore(byte[] snapshot)=>JsonSerializer.Deserialize<FxGraph>(snapshot,Format)!;
    public void Save(string path)=>WriteFile(path,true);
    internal byte[] WriteFile(string path,bool overwrite)
    {
        Validate();
        byte[] data=Snapshot();
        if (data.Length>MaxBytes) throw new InvalidDataException("特效文件超过 8 MiB。");
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try { File.WriteAllBytes(temp,data); File.Move(temp,path,overwrite); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        return data;
    }
    public static FxGraph Load(string path)
    {
        using var stream=File.OpenRead(path);
        if (stream.Length>MaxBytes) throw new InvalidDataException("特效文件超过 8 MiB。");
        var result=JsonSerializer.Deserialize<FxGraph>(stream,Format) ?? throw new InvalidDataException("特效为空。");
        result.Validate();
        return result;
    }
}

internal sealed class FxMesh
{
    const int MaxTriangles=2048;
    readonly float[] vertices;
    readonly float[] areas;
    Vector3 At(int i) => new(vertices[i],vertices[i+1],vertices[i+2]);
    public FxMesh(float[]? data)
    {
        if (data==null || data.Length is 0 or >MaxTriangles*9 || data.Length%9!=0 || data.Any(v=>!(Math.Abs(v)<=10000)))
            throw new InvalidDataException("网格应包含 1–2048 个有效三角形。");
        vertices=data;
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
