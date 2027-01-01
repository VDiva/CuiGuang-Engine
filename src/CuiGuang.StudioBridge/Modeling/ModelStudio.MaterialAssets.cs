using System.Windows;
using System.Windows.Controls;
using CuiGuang.Core;
using Microsoft.Win32;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelStudio
{
    // A modal window runs a nested dispatcher. Keep MCP edits and file switches
    // out of the model until the draft has either been accepted or discarded.
    void MaterialDialog(Action run)
    {
        Stop();
        adjustingMaterial = true;
        try { run(); }
        finally { adjustingMaterial = false; }
    }

    void EditSurface(bool create) => MaterialDialog(() =>
    {
        var current = CurrentMaterial;
        var name = create ? $"材质 {model.Materials.Count + 1}" : current.Name;
        var source = create ? ModelMaterial.Default.ToAsset() : current.ToAsset();
        var result = ModelMaterialEditor.Edit(this, source, name, () => view.MaterialPreview(activeSlot));
        if (result == null || !create && ReferenceEquals(source, result)) return;
        var next = ModelMaterial.FromEngine(name, result);
        if (create) NewSlot(next);
        else
        {
            var prior = source.Slots[0];
            var updated = result.Slots[0];
            bool samePaint = prior.Albedo == updated.Albedo && prior.Normal == updated.Normal &&
                prior.Orm == updated.Orm && prior.Tint == updated.Tint &&
                prior.Metallic == updated.Metallic && prior.Roughness == updated.Roughness;
            ChangeMaterial(next with { Source = current.Source, Paint = samePaint ? current.Paint : null });
            if (current.Paint != null && !samePaint) Tell("已应用材质并合并绘制图层。撤销可恢复图层。");
        }
    });

    ModelMaterial? PickMaterial(string file)
    {
        var (asset, id) = ModelMaterial.LoadAsset(file, projectRoot);
        var slots = ModelMaterial.SlotIds(asset);
        int index = slots[0];
        string name = Path.GetFileNameWithoutExtension(file);
        if (slots.Length > 1)
        {
            var box = new ComboBox
            {
                ItemsSource = slots.Select(i => $"槽 {(long)i + 1}   ·   " +
                    (asset.Graphs.ContainsKey(i) ? "材质图" : asset.Slots[i].Albedo?.Name ?? "表面")),
                SelectedIndex = Math.Max(0, Array.IndexOf(slots, activeSlot)), Height = 30
            };
            var dialog = new Window
            {
                Owner = this, Title = name, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Width = 340, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
                Background = Background, Foreground = Foreground, FontFamily = FontFamily
            };
            dialog.Resources.MergedDictionaries.Add(new ResourceDictionary
                { Source = new Uri("/CuiGuang.StudioBridge;component/Styles.xaml", UriKind.Relative) });
            var body = new StackPanel { Margin = new(14) };
            body.Children.Add(Note("此材质包含多个槽，请选择要使用的源槽。"));
            body.Children.Add(box);
            Duo(body, Wrap("取消", () => dialog.DialogResult = false), Wrap("使用此槽", () => dialog.DialogResult = true, true));
            dialog.Content = body;
            if (dialog.ShowDialog() != true || box.SelectedIndex < 0) return null;
            index = slots[box.SelectedIndex];
            name += $" · {(long)index+1}";
        }
        return ModelMaterial.FromEngine(name, asset, index, id);
    }

    void ChooseMaterial(bool add) => MaterialDialog(() =>
    {
        var dialog = new OpenFileDialog { InitialDirectory = assets, Title = add ? "从资源新增槽" : "替换当前槽",
            Filter = "淬光材质和实例|*.cgmat;*.cgmi" };
        if (dialog.ShowDialog(this) != true || PickMaterial(dialog.FileName) is not { } next) return;
        if (add) NewSlot(next);
        else ChangeMaterial(next);
    });

    void RefreshSource(bool edit) => MaterialDialog(() =>
    {
        if (CurrentMaterial.Source is not { } link || projectRoot == null) return;
        var db = ProjectDatabase.Open(projectRoot);
        if (db.Find(link.Id.ToString("N")) is not { Extension: ".cgmat" or ".cgmi" } source)
            throw new InvalidDataException("项目中找不到源材质，已保留内嵌副本。可重新选择材质或实例。");
        if (edit && !ModelMaterialEditor.EditFile(this, source.Path, db)) return;
        var (id, asset) = ResourceFiles.LoadSurface(db, source.Path);
        if (Guid.Parse(id) != link.Id) throw new InvalidDataException("源材质标识已变更，已保留当前槽。");
        ChangeMaterial(ModelMaterial.FromEngine(CurrentMaterial.Name, asset, link.Slot, link.Id));
        Tell(edit ? "已保存共享资源并重读当前槽。模型撤销只恢复槽的副本。" : "已从项目重读 · " + source.Name);
    });

    void SaveMaterial() => MaterialDialog(() =>
    {
        var name = string.Concat(CurrentMaterial.Name.Split(Path.GetInvalidFileNameChars()));
        var dialog = new SaveFileDialog { InitialDirectory = assets, FileName = name + ".cgmat",
            Filter = "淬光材质|*.cgmat", DefaultExt = ".cgmat", AddExtension = true, OverwritePrompt = true };
        if (dialog.ShowDialog(this) != true) return;
        var file = dialog.FileName;
        if (!Path.GetExtension(file).Equals(".cgmat", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请使用 .cgmat 扩展名。");
        CurrentMaterial.ToAsset().Save(file);
        if (projectRoot != null && ProjectPath(file) != null)
        {
            ProjectDatabase.Open(projectRoot).RefreshFile(file);
            Console.WriteLine("saved");
            Console.Out.Flush();
        }
        Tell("已保存独立材质 · " + file);
    });
}
