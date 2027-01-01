using System.IO;
using System.Windows;
using System.Windows.Controls;
using CuiGuang.Core;
using CuiGuang.PlayKit;
using Microsoft.Win32;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

partial class Studio
{
    bool InspectAsset(StackPanel body, GameObject owner, Component component, string property, string? value)
    {
        if (SceneAssetField.Describe(component, property) is not { } field) return false;
        // Use the open project's index for display. Rebuilding an inspector must not
        // walk Assets on disk or rewrite a reference just because it was inspected.
        string? name = Guid.TryParse(value, out var id)
            ? project?.Find(id.ToString("N"))?.Name ?? "引用已丢失" : value;
        bool media = field.Kind is "AudioClip" or "VideoClip";
        FileField(body, field.Caption, name, field.Extensions, path =>
        {
            if (media && path != null && project != null && !FileReference.InProject(project, path))
            {
                path = field.ImportMedia(project, path);
                RebuildAssets();
            }
            var commit = field.Prepare(component, owner, ProjectRoot, path ?? "", () => project!);
            Remember();
            commit();
            if (playing && component is VideoPlayerComponent video)
            {
                if (path == null) video.Stop();
                else video.Play();
            }
            RebuildInspector();
        }, import: media);
        return true;
    }

    void FileField(StackPanel body, string caption, string? name, IReadOnlyList<string> extensions,
        Action<string?> change, bool embedded = false, bool import = false, string? hint = null,
        string? placeholder = null) =>
        Property(body, caption, new FileReference(project, caption, name, extensions,
            path => ProjectAction(() => change(path)), Log, embedded, import, hint, placeholder));

    // File references can also accept project tiles with no scene placement action.
    // Consume mismatches so they never fall through to the window's bulk importer.
    internal sealed class FileReference : Border
    {
        readonly Func<string, bool> accepts;
        readonly Action<string?> assign;

        public static bool InProject(ProjectDatabase project, string path) =>
            path.StartsWith(project.AssetRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

        public FileReference(ProjectDatabase? project, string caption, string? name, IReadOnlyList<string> extensions,
            Action<string?> change, Action<string> warn, bool embedded = false, bool import = false,
            string? hint = null, string? placeholder = null)
        {
            accepts = path => extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase) &&
                (embedded || project != null && (InProject(project, path) || import && !path.StartsWith(@"\\", StringComparison.Ordinal)));
            assign = change;
            void Choose()
            {
                if (!embedded && project == null) { warn("请先打开项目"); return; }
                var dialog = new OpenFileDialog
                {
                    Title = "选择" + caption + (import ? "（项目外的文件将自动导入）" : ""),
                    InitialDirectory = project?.AssetRoot ?? "",
                    Filter = caption + "|" + string.Join(";", extensions.Select(ext => "*" + ext))
                };
                if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
                if (accepts(dialog.FileName)) change(dialog.FileName);
                else warn($"请选择{(embedded || import ? "" : "项目内的")}{caption}文件。");
            }

            bool empty = string.IsNullOrWhiteSpace(name);
            string title = empty ? placeholder ?? "拖入或选择…" : Path.GetFileName(name!);
            string tip = $"拖入或点击选择{caption}  ·  {string.Join("  ", extensions)}";
            if (!empty) tip = title + "\n" + tip;
            if (hint != null) tip += "\n" + hint;
            var choose = Btn(Text(title, empty ? Soft : Fg, 11.5), tip, Choose);
            choose.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            choose.Background = B(Dark);
            var clear = Tool("close", "清除" + caption, () => change(null), 23);
            clear.IsEnabled = !empty;
            Child = Docked(null, clear, choose);
            AllowDrop = true;
            BorderThickness = new(1);
            BorderBrush = B(Dark);
            PreviewDragEnter += DragFile;
            PreviewDragOver += DragFile;
            PreviewDragLeave += (_, _) => BorderBrush = B(Dark);
            PreviewDrop += DragFile;
        }

        void DragFile(object sender, DragEventArgs e)
        {
            e.Handled = true;
            bool drop = e.RoutedEvent == DragDrop.PreviewDropEvent;
            bool valid = Transfer(e.Data, drop);
            BorderBrush = B(valid && !drop ? Accent : Dark);
            e.Effects = valid ? DragDropEffects.Copy : DragDropEffects.None;
        }

        public bool Transfer(IDataObject data, bool drop)
        {
            string? path = data.GetDataPresent(DragFormat) ? ArtAssetDrag.Path :
                data.GetData(DataFormats.FileDrop) is string[] { Length: 1 } paths ? paths[0] : null;
            if (path == null || !accepts(path) || drop && !File.Exists(path)) return false;
            if (drop) assign(path);
            return true;
        }
    }
}
