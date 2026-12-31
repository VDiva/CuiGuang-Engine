using System.IO;
using System.Windows;
using System.Windows.Controls;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

sealed class InstancePanel : CreativePanel
{
    readonly ProjectDatabase? project;
    readonly MaterialPreview image = new(340);
    readonly TextBlock summary = Text("", Soft, 12);
    MaterialInstanceAsset draft;
    int slot;

    public InstancePanel(MaterialInstanceAsset asset, ProjectDatabase? project)
        : base("材质实例", "material", "选择父材质后可单独覆盖参数  ·  恢复继承后，参数会跟随父材质变化")
    {
        this.project = project;
        draft = asset;
        var preview = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        preview.Children.Add(image);
        preview.Children.Add(summary.Margin(0, 16));
        Stage.Children.Add(preview);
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
        Document.Text = missing ? "父材质丢失" : names[index];
        Tools.Children.Add(Text("父材质", Soft).Margin(6));
        Tools.Children.Add(Choice(names, missing ? -1 : index, i =>
        {
            slot = 0;
            Change(draft with { ParentId = i == 0 ? "" : parents[i - 1].Id });
        }, 220));
        Tools.Children.Add(Btn("刷新预览", "重新读取父材质", Refresh));
        Tools.Children.Add(Btn("全部继承", "重置所有参数", () => Change(new() { ParentId = draft.ParentId })));
        MaterialAsset resolved;
        try { resolved = draft.Resolve(project); }
        catch (Exception ex)
        {
            Error(ex.Message); image.Source = null; summary.Text = "请选择有效的父材质。";
            return;
        }
        Status();
        var slots = resolved.Slots.Keys.Append(0).Distinct().Order().ToArray();
        if (!slots.Contains(slot)) slot = 0;
        if (slots.Length > 1)
            Tools.Children.Add(Choice(slots.Select(i => $"槽 {i + 1}").ToArray(), Array.IndexOf(slots, slot),
                i => { slot = slots[i]; Refresh(); }, 90));
        var surface = resolved.Slots.GetValueOrDefault(slot);
        image.Show(resolved, surface);
        summary.Text = "拖动旋转材质球    /    右键查看底色贴图";
        Section("参数覆盖");
        var tint = surface?.Tint ?? resolved.Tint;
        Field("底色", Entry(Hex(tint), text =>
        {
            if (ParseColor(text, tint.W) is { } color) Change(draft with { Tint = color });
            else { Refresh(); Error("颜色格式应为 #RRGGBB。"); }
        }));
        void Inherit(bool active, Action reset)
        {
            var b = Btn(active ? "恢复继承" : "已继承", "", reset); b.IsEnabled = active;
            Inspector.Children.Add(b.Margin(0, 0, 0, 9));
        }
        Inherit(draft.Tint != null, () => Change(draft with { Tint = null }));
        Field("金属度", Number(surface is { Metallic: >= 0 } ? surface.Metallic : Math.Max(0, resolved.Metallic),
            v => Change(draft with { Metallic = v }), 0, 1));
        Inherit(draft.Metallic != null, () => Change(draft with { Metallic = null }));
        Field("粗糙度", Number(surface is { Roughness: >= 0 } ? surface.Roughness : resolved.Roughness >= 0 ? resolved.Roughness : .65f,
            v => Change(draft with { Roughness = v }), 0, 1));
        Inherit(draft.Roughness != null, () => Change(draft with { Roughness = null }));
        Field("自发光", Number(Math.Max(0, surface?.Emission ?? 0), v => Change(draft with { Emission = v }), 0, 16));
        Inherit(draft.Emission != null, () => Change(draft with { Emission = null }));
    }

    protected override string Snapshot() => Pack(draft);
    protected override void Restore(string state) { draft = Unpack<MaterialInstanceAsset>(state); Refresh(); }
    protected override void SaveFile(string path) { draft.Resolve(project); draft.Save(path); }
    public override void Exercise() => Change(draft with { Metallic = .81f });
}
