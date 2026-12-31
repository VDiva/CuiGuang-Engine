using CuiGuang.Core;
using CuiGuang.Studio2D;

namespace CuiGuang.Editor;

partial class Studio
{
    static void Create2DAsset(string path) => Studio2DPanel.CreateAsset(path);

    EditorPage Edit2DAsset(ProjectAsset item)
    {
        var panel = new Studio2DPanel(item.Path);
        return new EditorPage(new PlayViewport { Child = panel }, () => panel.IsDirty, panel.SaveAsset,
            undo: panel.Undo, redo: panel.Redo);
    }
}
