using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace CuiGuang.PlayKit.Effects;

// Values and handle heights are normalized to the source channel's own range.
internal sealed record FxCurveFile(int Version,FxChannel Channel,FxCurve.Block Curve)
{
    static readonly JsonSerializerOptions Settings=new()
    {
        WriteIndented=true,MaxDepth=8,Converters={new JsonStringEnumConverter(allowIntegerValues:false)}
    };
    void Validate()
    {
        if(Version!=1 || !Enum.IsDefined(Channel) || Curve?.Keys is not {Length:>=2 and <=32} points ||
            points[0].Time!=0 || points[^1].Time!=1)throw new InvalidDataException("曲线文件版本或端点无效。");
        float previous=-1;
        foreach(var p in points)
        {
            if(!(p.Time is >=0 and <=1 && p.Time-previous>=.00001f && p.Value is >=0 and <=1 && p.Low>=0 &&
                p.Low<=p.Value && p.In is >=0 and <=1 && p.Out is >=0 and <=1 &&
                p.Left is >=.01f and <=.99f && p.Right is >=.01f and <=.99f))
                throw new InvalidDataException("曲线关键帧、手柄或随机范围无效。");
            previous=p.Time;
        }
    }
    public static FxCurveFile Load(string path)
    {
        using var source=File.OpenRead(path);
        if(source.Length>64*1024)throw new InvalidDataException("曲线文件不能超过 64 KiB。");
        var result=JsonSerializer.Deserialize<FxCurveFile>(source,Settings)??throw new InvalidDataException("曲线文件为空。");
        result.Validate();return result;
    }
    public void Save(string path)
    {
        Validate();
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.WriteAllBytes(temp,JsonSerializer.SerializeToUtf8Bytes(this,Settings));
            File.Move(temp,path,true);
        }
        finally{if(File.Exists(temp))File.Delete(temp);}
    }
}

public sealed partial class EffectsPanel
{
    const string CurveFilter="生命周期曲线|*.cgcurve";
    internal static void SaveCurveFile(FxCurve curve,FxChannel channel)
    {
        var dialog=new SaveFileDialog{FileName=CurveNames[(int)channel],Filter=CurveFilter,DefaultExt=".cgcurve"};
        if(dialog.ShowDialog()==true)new FxCurveFile(1,channel,curve.CopyAll()).Save(dialog.FileName);
    }
    internal static void OpenCurveFile(FxCurve curve)
    {
        var dialog=new OpenFileDialog{Filter=CurveFilter};
        if(dialog.ShowDialog()==true)curve.Replace(FxCurveFile.Load(dialog.FileName).Curve);
    }
    public void ImportCurve(string path)
    {
        var preset=FxCurveFile.Load(path);
        int layer=column==2?row:graph.Layers[Lanes()[0]].Draw.From;
        var target=new FxCurve(graph.Layers[layer].Life,preset.Channel,()=>BeforeEdit(),()=>{});
        target.Replace(preset.Curve);
        dirty=null;Choose(layer,2);Reveal();
        status.Text=$"已应用曲线   ·   {graph.Layers[layer].Name} / {CurveNames[(int)preset.Channel]}";
    }
}
