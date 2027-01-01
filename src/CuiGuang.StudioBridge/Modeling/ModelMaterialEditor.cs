using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CuiGuang.Core;
using CuiGuang.Editor;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.StudioBridge.Modeling;

// The model owns slot assignment and undo. The shared editor owns the draft,
// the material graph, its preview and its own undo history until acceptance.
internal static class ModelMaterialEditor
{
    internal static MaterialAsset? Edit(Window owner, MaterialAsset source, string name,
        Func<(Scene Scene, GameObject Target)>? preview = null)
    {
        var panel = new GraphPanel(source, name, singleSlot: true) { ScenePreviewSource = preview };
        using var page = panel.Page();
        MaterialAsset? result = null;
        Show(owner, panel, page, name, "应用到当前槽", () => result = page.Dirty() ? panel.Build() : source);
        return result;
    }

    internal static bool EditFile(Window owner, string path, ProjectDatabase? project)
    {
        var stamp = File.GetLastWriteTimeUtc(path);
        var name = Path.GetFileName(path);
        MaterialWorkspace panel = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".cgmat" => new GraphPanel(MaterialAsset.Load(path), name),
            ".cgmi" => new InstancePanel(MaterialInstanceAsset.Load(path), project),
            _ => throw new InvalidDataException("请选择淬光材质或材质实例。")
        };
        using var page = panel.Page();
        return Show(owner, panel, page, name, "保存到资源", () =>
        {
            if (!File.Exists(path) || File.GetLastWriteTimeUtc(path) != stamp)
                throw new IOException("资源已在外部更改，请取消并重新打开材质。");
            page.Save(path);
        });
    }

    static bool Show(Window owner, MaterialWorkspace panel, EditorPage page, string name, string command, Action commit)
    {
        var dialog = new Window
        {
            Owner = owner, Title = $"{panel.Title}  ·  {name}", WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = Math.Min(SystemParameters.WorkArea.Width * .96, 1480),
            Height = Math.Min(SystemParameters.WorkArea.Height * .94, 910), MinWidth = 820, MinHeight = 540,
            Background = owner.Background, Foreground = owner.Foreground, FontFamily = owner.FontFamily,
            ShowInTaskbar = false, UseLayoutRounding = true
        };
        // ModelStudio also runs on an independent STA without an Application.
        foreach (var resource in owner.Resources.MergedDictionaries) dialog.Resources.MergedDictionaries.Add(resource);
        void Save()
        {
            try
            {
                Keyboard.ClearFocus();
                commit();
                dialog.DialogResult = true;
            }
            catch (Exception e) { panel.Error(e.GetBaseException().Message); }
        }
        void Undo() => page.Undo?.Invoke();
        void Redo() => page.Redo?.Invoke();
        var save = Btn(command, "Ctrl+S", Save);
        Highlight(save, true);
        var left = Row(Caption("material", panel.Title, Accent), Line(),
            Btn("撤销", "Ctrl+Z", Undo), Btn("重做", "Ctrl+Y", Redo));
        var cancel = Btn("取消", "放弃本次更改", dialog.Close);
        cancel.IsCancel = true;
        var right = Row(cancel, save);
        var bar = Docked(left, right, Text(name, Soft).Margin(12)).Margin(12);
        dialog.Content = Below(Box(bar, Header, 42), page.Content);
        dialog.PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            if (e.Key == Key.S) Save();
            else if (e.OriginalSource is TextBox) return;
            else if (e.Key == Key.Z) Undo();
            else if (e.Key == Key.Y) Redo();
            else return;
            e.Handled = true;
        };
        return dialog.ShowDialog() == true;
    }

    internal static void Check()
    {
        var source = MaterialAsset.Create();
        var original = source.Slots[0];
        var panel = new GraphPanel(source, "模型材质", singleSlot: true);
        using var page = panel.Page();
        panel.ReplaceGraph(GraphPanel.Patina());
        page.Undo!();
        if (page.Dirty() || panel.Build().Slots[0] != original)
            throw new InvalidDataException("撤销材质图更改后应保留原槽。");
        page.Redo!();
        var edited = panel.Build();
        if (!page.Dirty() || edited.Graphs.Count != 1 || edited.Graphs[0].MetallicInput != 3 ||
            edited.Slots[0].Orm == null || source.Slots[0] != original || source.Graphs[0].MetallicInput == 3)
            throw new InvalidDataException("模型材质应使用独立的引擎材质图草稿并保留烘焙结果。");
        Console.WriteLine("PASS model material graph, undo, redo and isolated draft");

        // An unused middle slot means the mesh batch index differs from the slot.
        var model = new ModelDocument();
        model.AddPrimitive("cube", default);
        model.AddMaterial(ModelMaterial.Default with { Name = "空槽" });
        model.FaceMaterials[0] = model.AddMaterial(ModelMaterial.Default with { Name = "选区", Metallic = .8f });
        var view = new ModelView { EngineEnabled = false };
        view.Configure(null);
        view.UpdateMesh(model, null, false, false);
        var preview = new PlayKit.EnginePreview(false) { SceneSource = () => view.MaterialPreview(2) };
        preview.Material(edited, edited.Slots[0], 0);
        preview.UseSelection();
        var target = preview.Subject!;
        if (target.Meshes[0].Indices.Length != 3 || target.MaterialSlots[0].Orm != edited.Slots[0].Orm ||
            target.MaterialSlots[1].Metallic != model.Materials[0].Metallic ||
            preview.EnvironmentSettings.Panorama != view.Sky.LightingMap ||
            view.MaterialPreview(2).Target.MaterialSlots[0].Metallic != .8f)
            throw new InvalidDataException("场景预览应只覆盖所选槽，保留工作台环境和原模型。");
        try { view.MaterialPreview(1); throw new InvalidDataException("空槽不应覆盖模型的其他材质。"); }
        catch (InvalidOperationException) { }
        Console.WriteLine("PASS workbench scene preview and sparse material assignments");
    }
}
