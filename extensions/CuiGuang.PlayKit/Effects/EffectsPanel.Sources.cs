using System.IO;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Input;

namespace CuiGuang.PlayKit.Effects;

public sealed partial class EffectsPanel
{
    internal static EffectsPanel FromPreset(int index) => new(FxPresets.Create(index));
    internal void SaveRecovery(string path)
    {
        var copy=Draft.Capture(graph).Open();
        foreach (var layer in copy.Layers)
        {
            var d=layer.Draw;
            if(d.MaterialPath.Length!=0)d.MaterialPath=AssetFile(d.MaterialPath);
            if(d.TexturePath.Length!=0)d.TexturePath=AssetFile(d.TexturePath);
        }
        copy.Save(path);
    }

    readonly Dictionary<string, DateTime> watchStamps=new(StringComparer.OrdinalIgnoreCase);
    bool liveSources=true;
    void TrackSources()
    {
        var option=new MenuItem { Header="跟随材质和贴图文件更新", IsCheckable=true, IsChecked=true };
        var timer=new DispatcherTimer(DispatcherPriority.Background,Dispatcher){Interval=TimeSpan.FromSeconds(1)};
        option.Click+=(_,_)=>{liveSources=option.IsChecked; if(liveSources) PollSources();};
        previewOptions.Items.Add(option);
        timer.Tick+=(_,_)=>{if(IsVisible && liveSources && Mouse.LeftButton==MouseButtonState.Released) PollSources();};
        Loaded+=(_,_)=>{PollSources(initial:true);timer.Start();};
        Unloaded+=(_,_)=>timer.Stop();
    }

    internal void PollSources(bool initial=false)
    {
        try
        {
            var changed=new List<(int index,FxOutput output)>();
            var stamps=new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            // Never follow remote paths supplied by imported assets.
            for(int i=0;i<graph.Layers.Count;++i)
            {
                var draw=graph.Layers[i].Draw;
                string relative=draw.MaterialPath.Length!=0?draw.MaterialPath:draw.TexturePath;
                if(string.IsNullOrEmpty(relative))continue;
                string path=AssetFile(relative);
                if (path.StartsWith(@"\\",StringComparison.Ordinal) || !File.Exists(path)) continue;
                DateTime stamp=stamps[path]=File.GetLastWriteTimeUtc(path);
                if (!watchStamps.TryGetValue(path,out var last) || stamp==last || initial && !liveSources) continue;
                var copy=draw.Copy();
                if(draw.MaterialPath.Length!=0)
                {
                    FxMaterialBinding.Bind(copy,path,assetPath);
                    (copy.Columns,copy.Rows,copy.Fps)=(draw.Columns,draw.Rows,draw.Fps);
                }
                else copy.Texture=ReadTexture(path);
                if(Draft.SameGraph(copy.ParticleGraph,draw.ParticleGraph) &&
                    copy.MaterialResponse==draw.MaterialResponse && copy.Emission==draw.Emission &&
                    draw.Texture is {} a && copy.Texture is {} b && a.Width==b.Width && a.Height==b.Height &&
                    a.Bgra.AsSpan().SequenceEqual(b.Bgra)) continue;
                changed.Add((i,copy));
            }
            if(changed.Count>0)
            {
                Revise(()=>{foreach(var (i,next) in changed) graph.Layers[i].Draw=next;});
                status.Text=$"已更新 {changed.Count} 个绑定图层，Ctrl+Z 可撤销";
            }
            watchStamps.Clear();
            foreach(var pair in stamps)watchStamps[pair.Key]=pair.Value;
        }
        catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or System.Text.Json.JsonException or FormatException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        { status.Text="保留当前贴图，未能同步源文件 · "+e.Message; }
    }
}
