using CuiGuang.Core;
using CuiGuang.Tables;

namespace CuiGuang.Editor;

partial class Studio
{
    static void CreateSheetAsset(string path) => TablesPanel.CreateAsset(path);

    EditorPage EditSheetAsset(ProjectAsset item)
    {
        var panel = new TablesPanel(item.Path);
        if (panel.ReadOnlyAsset)
            return new EditorPage(panel, panel.AssetDirty, panel.SaveAsset) { ReadOnly = true };
        return new EditorPage(panel, panel.AssetDirty, panel.SaveAsset, undo: panel.UndoAsset, redo: panel.RedoAsset);
    }
}
