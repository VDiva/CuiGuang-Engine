using System.Windows.Controls;
using System.Windows.Input;

namespace CuiGuang.PlayKit.Effects;

public sealed partial class EffectsPanel
{
    // An imported image is replaced as a unit. Keep it out of JSON while dragging a
    // control, and share the immutable image until the corresponding edit falls off.
    sealed record Draft(byte[] Data, FxImage?[] Images, CuiGuang.Core.SurfaceGraph?[] Graphs)
    {
        public static Draft Capture(FxGraph graph)
        {
            var copy = graph.WithLayers([]);
            var images = new FxImage?[graph.Layers.Count];
            var graphs = new CuiGuang.Core.SurfaceGraph?[graph.Layers.Count];
            foreach (var layer in graph.Layers)
            {
                var draw = layer.Draw.Copy();
                images[copy.Layers.Count] = draw.Texture;
                graphs[copy.Layers.Count] = draw.ParticleGraph;
                draw.Texture = null;
                draw.ParticleGraph = null;
                copy.Layers.Add(new FxLayer { Name = layer.Name,Group=layer.Group,Keys=layer.Keys, Emit = layer.Emit, Move = layer.Move,
                    Life = layer.Life, Draw = draw });
            }
            return new(copy.Snapshot(), images, graphs);
        }

        public FxGraph Open()
        {
            var graph = FxGraph.Restore(Data);
            for (int i = 0; i < Images.Length; i++)
            {
                graph.Layers[i].Draw.Texture = Images[i];
                graph.Layers[i].Draw.ParticleGraph=Graphs[i];
            }
            return graph;
        }

        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CuiGuang.Core.SurfaceGraph,byte[]> fingerprints=new();
        internal static bool SameGraph(CuiGuang.Core.SurfaceGraph? a,CuiGuang.Core.SurfaceGraph? b)
        {
            // Source graphs are immutable once linked. Do not serialize their images on each UI tick.
            if(ReferenceEquals(a,b))return true;
            if(a==null||b==null)return false;
            static byte[] Key(CuiGuang.Core.SurfaceGraph graph)=>
                System.Security.Cryptography.SHA256.HashData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(graph,DraftOptions));
            return fingerprints.GetValue(a,Key).AsSpan().SequenceEqual(fingerprints.GetValue(b,Key));
        }
        public bool Matches(Draft other)
        {
            if (Images.Length != other.Images.Length || !Data.AsSpan().SequenceEqual(other.Data)) return false;
            for (int i = 0; i < Images.Length; i++)
            {
                if(!SameGraph(Graphs[i],other.Graphs[i]))return false;
                if (ReferenceEquals(Images[i], other.Images[i])) continue;
                if (Images[i] is not { } a || other.Images[i] is not { } b || a.Width != b.Width || a.Height != b.Height
                    || !a.Bgra.AsSpan().SequenceEqual(b.Bgra)) return false;
            }
            return true;
        }
    }

    static readonly System.Text.Json.JsonSerializerOptions DraftOptions=new(){IncludeFields=true};
    sealed record Edit(Draft State,int Row,int Column,int UpdateIndex,string? File,string Caption);
    public (string[] Past,string[] Future) EditHistory()=>(undo.Select(x=>x.Caption).ToArray(),redo.Select(x=>x.Caption).ToArray());
    readonly List<Edit> undo=[],redo=[];
    readonly Button undoButton,redoButton;
    object? gesture;

    public bool CanUndo=>undo.Count!=0;
    public bool CanRedo=>redo.Count!=0;
    public void Undo()=>Restore(undo,redo);
    public void Redo()=>Restore(redo,undo);

    void HistoryState()
    {
        undoButton.IsEnabled=CanUndo;
        redoButton.IsEnabled=CanRedo;
    }

    void ClearHistory()
    {
        undo.Clear(); redo.Clear(); gesture=null;
        HistoryState();
    }

    void Push(List<Edit> target)
    {
        var name=row>=0 && row<graph.Layers.Count ? graph.Layers[row].Name : "全局";
        var module=column switch {0=>"发射源",1=>"运动",2=>"生命周期",3=>"渲染",_=>"特效"};
        target.Add(new(Draft.Capture(graph),row,column,updateIndex,assetPath,$"{name} · {module}  {view.Seconds:0.00} s"));
        while(target.Count>1 && (target.Count>64 || target.Sum(e=>e.State.Data.Length)>16*1024*1024 ||
            target.SelectMany(e=>e.State.Images).Distinct().Sum(t=>t?.Bgra.Length ?? 0)>32*1024*1024))
            target.RemoveAt(0);
    }

    // Record once per slider drag, curve stroke or continuous text edit.
    void BeforeEdit(object? source=null)
    {
        if(source!=null && ReferenceEquals(gesture,source))return;
        gesture=source;
        Push(undo);
        redo.Clear();
        HistoryState();
    }

    void Restore(List<Edit> source,List<Edit> destination)
    {
        if(source.Count==0)return;
        Push(destination);
        var edit=source[^1]; source.RemoveAt(source.Count-1);
        gesture=null;
        graph=view.Graph=edit.State.Open();
        laneSelection.Clear();
        if (assetPath != null && !string.Equals(edit.File,assetPath,StringComparison.OrdinalIgnoreCase))
        {
            string Rebase(string path)
            {
                if (path.Length == 0) return path;
                try
                {
                    string full = edit.File == null ? System.IO.Path.GetFullPath(path)
                        : System.IO.Path.GetFullPath(path,System.IO.Path.GetDirectoryName(edit.File)!);
                    return System.IO.Path.GetRelativePath(System.IO.Path.GetDirectoryName(assetPath)!,full);
                }
                catch (Exception e) when (e is ArgumentException or System.IO.IOException or NotSupportedException)
                { return path; }
            }
            foreach (var layer in graph.Layers)
            {
                layer.Draw.MaterialPath=Rebase(layer.Draw.MaterialPath);
                layer.Draw.TexturePath=Rebase(layer.Draw.TexturePath);
            }
        }
        if(!assetMode)drafts[presets.SelectedIndex]=graph;
        row=edit.Row; column=edit.Column; updateIndex=edit.UpdateIndex;
        if(solo>=graph.Layers.Count || (solo>=0 && !graph.Layers[solo].Draw.Enabled))solo=-1;
        Seek(view.Seconds); Refresh(); Reveal(); HistoryState();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if(e.Handled || Keyboard.Modifiers!=ModifierKeys.Control || e.OriginalSource is TextBox)return;
        if(e.Key==Key.Z && CanUndo){Undo();e.Handled=true;}
        if(e.Key==Key.Y && CanRedo){Redo();e.Handled=true;}
    }
}
