using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

sealed class InstancePanel : MaterialWorkspace
{
    protected override int ActiveSlot => slot;
    readonly ProjectDatabase? project;
    MaterialInstanceAsset draft;
    int slot;
    bool allSlots;
    MaterialAsset? parent;
    string? parentPath;
    DateTime parentWrite;

    public InstancePanel(MaterialInstanceAsset asset, ProjectDatabase? project)
        : base("材质实例", "编辑数值可覆盖父材质参数，点击「恢复继承」可再次跟随父材质变化。", 512)
    {
        this.project = project;
        draft = asset;
        allSlots = asset.SlotOverrides.Count == 0 && !asset.Global().IsEmpty();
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

    void Scrub(MaterialInstanceAsset next)
    {
        if (parent == null) return;
        try
        {
            var updated = next.ResolveFrom(parent, 128);
            preview.Show(updated, updated.Slots.GetValueOrDefault(slot));
        }
        catch (InvalidDataException e) { Error(e.Message); }
    }

    FrameworkElement ParameterSlider(float value, SurfaceControl range, Func<float, MaterialInstanceAsset> next)
    {
        var number = Number(value, v => Change(next(range.Snap(v))), range.Min, range.Max);
        number.Width = 48;
        var slider = new Slider
        {
            Minimum = range.Min, Maximum = range.Max, Value = value, VerticalAlignment = VerticalAlignment.Center,
            IsMoveToPointEnabled = true, TickFrequency = range.Step > 0 ? range.Step : .01f, IsSnapToTickEnabled = range.Step > 0,
            SmallChange = range.Step > 0 ? range.Step : .01, ToolTip = $"范围 {F(range.Min)} – {F(range.Max)}    " +
                (range.Step == 0 ? "连续" : $"步长 {F(range.Step)}"), Margin = new(0, 0, 4, 0)
        };
        MaterialInstanceAsset? pending = null;
        long renderAfter = 0;
        void Finish()
        {
            if (pending == null) return;
            var complete = pending;
            pending = null;
            Change(complete);
        }
        slider.ValueChanged += (_, _) =>
        {
            float v = range.Snap((float)slider.Value);
            number.Text = F(v);
            pending = next(v);
            if (!slider.IsMouseCaptureWithin && Mouse.LeftButton != MouseButtonState.Pressed) Finish();
            else if (Environment.TickCount64 >= renderAfter)
            {
                Scrub(pending);
                renderAfter = Environment.TickCount64 + 35;
            }
        };
        slider.AddHandler(Mouse.LostMouseCaptureEvent, new MouseEventHandler((_, _) => Finish()), true);
        slider.AddHandler(Mouse.MouseUpEvent, new MouseButtonEventHandler((_, _) => Finish()), true);
        slider.LostKeyboardFocus += (_, _) => Finish();
        return Docked(null, number, slider);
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
        Tools.Children.Add(Btn(Caption("rotate", "刷新预览"), "重新读取父材质", () => { parent = null; Refresh(); }));
        Tools.Children.Add(Line());
        Tools.Children.Add(Btn("全部继承", "重置所有参数", () => Change(new() { ParentId = draft.ParentId })));
        Tools.Children.Add(Btn("导出 PBR…", "导出实例当前解析的各槽贴图", () =>
        {
            try
            {
                if (parent != null && !missing) ExportMaps(draft.ResolveFrom(parent), slot);
                else Error("请先选择有效父材质。");
            }
            catch (InvalidDataException ex) { Error(ex.Message); }
        }));
        MaterialAsset resolved;
        try
        {
            if (missing) throw new InvalidDataException("找不到父材质，请重新选择项目中的材质。");
            string path = index == 0 ? "" : parents[index - 1].Path;
            var stamp = path == "" ? default : File.GetLastWriteTimeUtc(path);
            if (parent == null || parentPath != path || stamp != parentWrite)
            {
                parent = path == "" ? new(System.Numerics.Vector4.One, 0, .65f, []) : MaterialAsset.Load(path);
                parentPath = path;
                parentWrite = stamp;
            }
            resolved = draft.ResolveFrom(parent);
        }
        catch (Exception ex)
        {
            Error(ex.Message); preview.Visibility = Visibility.Hidden; context.Text = "请选择有效的父材质";
            return;
        }
        Status();
        var slots = resolved.Slots.Keys.Union(resolved.Graphs.Keys).Append(0).Distinct().Order().ToArray();
        if (!slots.Contains(slot)) slot = 0;
        if (slots.Length > 1)
            Tools.Children.Add(Choice(slots.Select(i => $"槽 {i + 1}" + (draft.SlotOverrides.ContainsKey(i) ? "  ●" : "")).ToArray(), Array.IndexOf(slots, slot),
                i => { slot = slots[i]; Refresh(); }, 90));
        var surface = resolved.Slots.GetValueOrDefault(slot);
        preview.Visibility = Visibility.Visible;
        preview.Show(resolved, surface);
        context.Text = names[index];
        context.ToolTip = names[index];
        var local = draft.SlotOverrides.GetValueOrDefault(slot) ?? new();
        var values = allSlots ? draft.Global() : local;
        var fields = Group("表面覆盖");
        Property(fields, "编辑范围", Choice(["当前槽 " + (slot + 1), "全部槽"], allSlots ? 1 : 0, i =>
        {
            allSlots = i == 1;
            Refresh();
        }));
        fields.Children.Add(Text("当前槽的覆盖优先于全部槽。", Muted, 11).Margin(0, 3));
        MaterialInstanceAsset Next(MaterialSlotOverride next) => allSlots
            ? draft with { Tint = next.Tint, Metallic = next.Metallic, Roughness = next.Roughness, Emission = next.Emission }
            : draft.WithSlot(slot, next);
        Button Inherit(bool active, Action reset)
        {
            var b = Btn(active ? "恢复继承" : "已继承", "", reset, 66);
            b.IsEnabled = active;
            b.Foreground = B(Blue);
            return b;
        }
        var shown = allSlots ? parent.Slots.GetValueOrDefault(slot) : surface;
        var tint = values.Tint ?? shown?.Tint ?? resolved.Tint;
        var sample = surface?.Clone() ?? new MaterialSlot();
        var original = ColorPicker.Hex(tint, tint.W != 1);
        Property(fields, "底色", ColorEntry(original, true, text =>
            Change(Next(values with { Tint = UiRichText.SceneColor(text) })), text =>
            {
                sample.Tint = UiRichText.SceneColor(text);
                preview.Show(resolved, text == original || allSlots && local.Tint != null ? surface : sample);
            }), Inherit(values.Tint != null, () => Change(Next(values with { Tint = null }))));
        Property(fields, "金属度", ParameterSlider(values.Metallic ?? (shown is { Metallic: >= 0 } ? shown.Metallic : Math.Max(0, resolved.Metallic)),
            new(0,1,.01f), v => Next(values with { Metallic = v })), Inherit(values.Metallic != null, () => Change(Next(values with { Metallic = null }))));
        Property(fields, "粗糙度", ParameterSlider(values.Roughness ?? (shown is { Roughness: >= 0 } ? shown.Roughness : resolved.Roughness >= 0 ? resolved.Roughness : .65f),
            new(0,1,.01f), v => Next(values with { Roughness = v })), Inherit(values.Roughness != null, () => Change(Next(values with { Roughness = null }))));
        Property(fields, "自发光", ParameterSlider(values.Emission ?? Math.Max(0, shown?.Emission ?? 0), new(), v => Next(values with { Emission = v })),
            Inherit(values.Emission != null, () => Change(Next(values with { Emission = null }))));
        if (!local.IsEmpty()) fields.Children.Add(Btn($"恢复槽 {slot + 1} 的全部继承", "包括当前槽的节点参数", () => Change(draft.WithSlot(slot, new()))));

        var nodes = resolved.Graphs.GetValueOrDefault(slot)?.Nodes.Where(n => n.Parameter != null).ToArray() ?? [];
        if (nodes.Length == 0) return;
        foreach (var group in nodes.GroupBy(n => n.Control?.Group ?? ""))
        {
        var parameters = Group((group.Key.Length == 0 ? "节点参数" : group.Key) + $" · 槽 {slot + 1}");
        foreach (var node in group)
        {
            string name = node.Parameter!;
            MaterialInstanceAsset Scalar(float? value)
            {
                var scalars = new Dictionary<string, float>(local.Scalars);
                if (value == null) scalars.Remove(name); else scalars[name] = value.Value;
                return draft.WithSlot(slot, local with { Scalars = scalars });
            }
            MaterialInstanceAsset Color(uint? value)
            {
                var colors = new Dictionary<string, uint>(local.Colors);
                if (value == null) colors.Remove(name); else colors[name] = value.Value;
                return draft.WithSlot(slot, local with { Colors = colors });
            }
            if (node.Kind == SurfaceNodeKind.Scalar)
                Property(parameters, name, ParameterSlider(node.Value, node.Control ?? new(), v => Scalar(v)),
                    Inherit(local.Scalars.ContainsKey(name), () => Change(Scalar(null))));
            else
                Property(parameters, name, ColorEntry($"#{node.Rgb:X6}", false, text => Change(Color(Convert.ToUInt32(text[1..], 16))),
                    text => Scrub(Color(Convert.ToUInt32(text[1..], 16)))),
                    Inherit(local.Colors.ContainsKey(name), () => Change(Color(null))));
        }
        }
    }

    protected override string Snapshot() => Pack(draft);
    protected override void Restore(string state) { draft = Unpack<MaterialInstanceAsset>(state); Refresh(); }
    protected override void SaveFile(string path) { draft.Resolve(project); draft.Save(path); }
    public override void Exercise()
    {
        var field = (DockPanel)ParameterSlider(0, new(0,1,.01f), v => draft with { Metallic = v });
        field.Children.OfType<Slider>().Single().Value = .811;
        if (Math.Abs(draft.Metallic.GetValueOrDefault() - .81f) > .0001f)
            throw new InvalidOperationException("实例滑杆未按指定步长提交。");
    }
}
