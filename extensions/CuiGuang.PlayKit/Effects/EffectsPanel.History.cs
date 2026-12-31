using System.Windows.Controls;
using System.Windows.Input;

namespace CuiGuang.PlayKit.Effects;

public sealed partial class EffectsPanel
{
    sealed record Edit(byte[] Data,int Row,int Column,int UpdateIndex);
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
        target.Add(new(graph.Snapshot(),row,column,updateIndex));
        // A mesh emitter may include thousands of triangles.
        while(target.Count>1 && (target.Count>64 || target.Sum(e=>e.Data.Length)>16*1024*1024))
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
        graph=view.Graph=FxGraph.Restore(edit.Data);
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
