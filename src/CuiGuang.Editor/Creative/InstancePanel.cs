using System.IO;
using System.Windows;
using System.Windows.Controls;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

sealed class InstancePanel : MaterialWorkspace
{
    readonly ProjectDatabase? project;
    MaterialInstanceAsset draft;
    int slot;

    public InstancePanel(MaterialInstanceAsset asset, ProjectDatabase? project)
        : base("材质实例", "编辑数值可覆盖父材质参数，点击「恢复继承」可再次跟随父材质变化。", 512)
    {
        this.project = project;
        draft = asset;
        Stage.ColumnDefinitions.Add(new() { MinWidth = 248 });
        Stage.ColumnDefinitions.Add(new() { Width = new(5) });
        Stage.ColumnDefinitions.Add(new() { Width = new(340), MinWidth = 290, MaxWidth = 440 });
        Stage.Children.Add(PreviewPane());
        var splitter = Splitter(GridResizeDirection.Columns);
        var pane = DetailsPane();
        Grid.SetColumn(splitter, 1); Grid.SetColumn(pane, 2);
        Stage.Children.Add(splitter);
        Stage.Children.Add(pane);
        Refresh();
    }

    void Change(MaterialInstanceAsset next)
    {
        draft = next; Checkpoint(); Refresh();
    }

    void Refresh()
    {
        Tools.Children.Clear();
        Inspector.Children.Clear();
        var parents = project?.Items.Where(a => a.Extension == ".cgmat").OrderBy(a => a.Name).ToArray() ?? [];
        string[] names = ["默认表面", .. parents.Select(p => Path.GetRelativePath(project!.AssetRoot, p.Path))];
        int index = draft.ParentId == "" ? 0 : Array.FindIndex(parents, p => p.Id == draft.ParentId) + 1;
        bool missing = draft.ParentId != "" && index == 0;
        Tools.Children.Add(Caption("material", "父材质").Margin(6));
        Tools.Children.Add(Choice(names, missing ? -1 : index, i =>
        {
            slot = 0;
            Change(draft with { ParentId = i == 0 ? "" : parents[i - 1].Id });
        }, 204));
        Tools.Children.Add(Btn(Caption("rotate", "刷新预览"), "重新读取父材质", Refresh));
        Tools.Children.Add(Line());
        Tools.Children.Add(Btn("全部继承", "重置所有参数", () => Change(new() { ParentId = draft.ParentId })));
        MaterialAsset resolved;
        try { resolved = draft.Resolve(project); }
        catch (Exception ex)
        {
            Error(ex.Message); preview.Visibility = Visibility.Hidden; context.Text = "请选择有效的父材质";
            return;
        }
        Status();
        var slots = resolved.Slots.Keys.Append(0).Distinct().Order().ToArray();
        if (!slots.Contains(slot)) slot = 0;
        if (slots.Length > 1)
            Tools.Children.Add(Choice(slots.Select(i => $"槽 {i + 1}").ToArray(), Array.IndexOf(slots, slot),
                i => { slot = slots[i]; Refresh(); }, 90));
        var surface = resolved.Slots.GetValueOrDefault(slot);
        preview.Visibility = Visibility.Visible;
        preview.Show(resolved, surface);
        context.Text = names[index];
        context.ToolTip = names[index];
        var fields = Group("参数覆盖");
        Button Inherit(bool active, Action reset)
        {
            var b = Btn(active ? "恢复继承" : "已继承", "", reset, 66);
            b.IsEnabled = active;
            b.Foreground = B(Blue);
            return b;
        }
        var tint = surface?.Tint ?? resolved.Tint;
        var sample = surface?.Clone() ?? new MaterialSlot();
        var original = ColorPicker.Hex(tint, tint.W != 1);
        Property(fields, "底色", ColorEntry(original, true, text =>
            Change(draft with { Tint = UiRichText.SceneColor(text) }), text =>
            {
                sample.Tint = UiRichText.SceneColor(text);
                preview.Show(resolved, text == original ? surface : sample);
            }), Inherit(draft.Tint != null, () => Change(draft with { Tint = null })));
        Property(fields, "金属度", Number(surface is { Metallic: >= 0 } ? surface.Metallic : Math.Max(0, resolved.Metallic),
            v => Change(draft with { Metallic = v }), 0, 1), Inherit(draft.Metallic != null, () => Change(draft with { Metallic = null })));
        Property(fields, "粗糙度", Number(surface is { Roughness: >= 0 } ? surface.Roughness : resolved.Roughness >= 0 ? resolved.Roughness : .65f,
            v => Change(draft with { Roughness = v }), 0, 1), Inherit(draft.Roughness != null, () => Change(draft with { Roughness = null })));
        Property(fields, "自发光", Number(Math.Max(0, surface?.Emission ?? 0), v => Change(draft with { Emission = v }), 0, 16),
            Inherit(draft.Emission != null, () => Change(draft with { Emission = null })));
    }

    protected override string Snapshot() => Pack(draft);
    protected override void Restore(string state) { draft = Unpack<MaterialInstanceAsset>(state); Refresh(); }
    protected override void SaveFile(string path) { draft.Resolve(project); draft.Save(path); }
    public override void Exercise() => Change(draft with { Metallic = .81f });
}
