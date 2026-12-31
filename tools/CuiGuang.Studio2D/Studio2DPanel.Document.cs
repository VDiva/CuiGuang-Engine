using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace CuiGuang.Studio2D;

public partial class Studio2DPanel
{
    readonly bool document;

    // Project tabs own file operations, revision prompts and keyboard shortcuts.
    // The parameterless constructor remains available for the standalone toolbox.
    public Studio2DPanel(string file) : this()
    {
        document = true;
        Resources[typeof(Slider)] = new Style(typeof(Slider));
        Resources[typeof(ScrollBar)] = new Style(typeof(ScrollBar));
        foreach (var button in new[] { newStage, open, save, saveAs, undo, redo })
            button.Visibility = Visibility.Collapsed;
        sample.Content = "恢复示例";
        sample.ToolTip = "用示例替换当前内容，可以撤销";
        LoadStage(Stage.Read(file), file);
        Info(Tip);
    }

    public static void CreateAsset(string file) => Stage.Demo().Save(file, overwrite: false);
    public bool IsDirty => revision != savedRevision;
    public void Undo() => History(history, future);
    public void Redo() => History(future, history);

    public void SaveAsset(string target)
    {
        EndStroke();
        stage.Save(target);
        path = target;
        savedRevision = revision;
        Caption();
        Info("已保存工程  ·  " + target);
    }
}
