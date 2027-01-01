using System.Windows;
using System.Windows.Controls;
using CuiGuang.Core;
using CuiGuang.Editor;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.StudioBridge;

internal sealed partial class StudioDocument
{
    void RememberPrefabBaselines(SceneFile.ReadScope links)
    {
        if (projectDb == null) return;
        foreach (var group in Scene.Objects.Where(o=>o.PrefabRevision!=null && o.PrefabId.Length!=0)
                     .GroupBy(o=>o.PrefabId))
        {
            if (projectDb.Find(group.Key) is not {Extension:".prefab"} asset) continue;
            try
            {
                // Share one immutable baseline across all instances and undo records.
                var template=PrefabAsset.Load(asset,links);
                foreach (var root in group)
                    if (root.PrefabRevision==template.Root.PrefabRevision) root.PrefabBaseline=template;
            }
            catch(Exception e) when(e is IOException or ArgumentException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException)
            {
                CuiGuang.Debug.Log($"预制体基准未载入，仍可使用场景中的副本 · {asset.Name} · {e.Message}");
            }
        }
    }

    EditorPage PrefabPage(int index)
    {
        var work = Capture(true).Scene;
        var target = work.Objects[index];
        var path = PrefabPath(target) ?? throw new InvalidOperationException("请先选择已关联的预制体实例。");
        var asset = Asset(path);
        if (asset.Id != target.PrefabId || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("请重新选择项目中的预制体。");
        var stamp = Stamp(path);
        var template = PrefabAsset.Load(asset);
        bool oldRevision = target.PrefabRevision != template.Root.PrefabRevision && target.PrefabBaseline == null;
        template.CaptureInstances(work);
        var changes = target.PrefabOverrides ?? new PrefabOverrides();
        var rows = template.PreviewOverrides(changes);
        var header = new StackPanel();
        var body = new StackPanel();
        var choices = new List<(CheckBox Box,Action<PrefabOverrides> Keep)>();
        int conflicts = rows.Count(r=>r.Conflict);
        header.Children.Add(Text($"同步  /  {target.Name}     ·     {Path.GetFileName(path)}     ·     {conflicts} 项属性冲突",
            Fg,18,true).Margin(14));
        header.Children.Add(Text("勾选保留实例修改，取消勾选采用磁盘模板。根节点的名称、启用状态与变换、实例新增子树会保留。",Soft).Margin(14,4));
        if (oldRevision)
            header.Children.Add(Text("模板已更新。仅能恢复上次保存时记录的覆写，建议先另存场景。", "#FFBE69").Margin(14,4));
        void Add(string label, string local, string disk, Action<PrefabOverrides> keep, bool conflict=false, bool missing=false)
        {
            var check = new CheckBox { Content = (conflict ? "冲突  ·  " : "") + label,
                IsChecked = true, Foreground = B(conflict ? "#FFBE69" : Fg), Margin = new Thickness(12,10,10,4) };
            choices.Add((check,keep));
            var item = new StackPanel();
            item.Children.Add(check);
            item.Children.Add(Text(missing ? "模板已删除目标，请取消勾选此项或取消同步。" :
                $"实例    {local}         /         模板    {disk}",missing ? "#FFBE69" : Soft).Margin(33,5,8,9));
            if (missing) check.Tag = "missing";
            body.Children.Add(Box(item, choices.Count % 2 == 0 ? "#232529" : "#2B2D31"));
        }
        for (int i=0;i<rows.Count;i++)
        {
            var change=changes.Properties[i];
            var row=rows[i];
            Add(row.Path,row.Local,row.Template,selection=>selection.Properties.Add(change),row.Conflict,row.Missing);
        }
        foreach(var c in changes.ComponentChanges)
            Add($"{(c.TargetPath == "" ? target.Name : c.TargetPath)} · {c.ComponentType} · {c.Id.ToString("N")[..6]}",
                c.Added ? "新增组件" : "移除组件",c.Added ? "无此组件" : "恢复组件",selection=>selection.ComponentChanges.Add(c));
        foreach(var removed in changes.RemovedPaths)
            Add(removed,"删除子节点","恢复子节点",selection=>selection.RemovedPaths.Add(removed));
        foreach(var child in changes.AddedChildren)
            body.Children.Add(Text($"新增子树   {child.ChildName}    ·    自动保留",Accent).Margin(14));
        if (changes.IsEmpty) body.Children.Add(Text("没有已记录的实例覆写，应用后同步最新模板。",Soft).Margin(16));
        void Toggle(bool value) { foreach(var c in choices) c.Box.IsChecked = value; }
        header.Children.Add(Row(Btn("全部保留","勾选所有覆写",()=>Toggle(true)),
            Btn("全部取消","采用模板中的属性与组件",()=>Toggle(false))).Margin(12,8));
        return new EditorPage(Below(header,Scroll(body)),()=>false,_=>
        {
            if (Asset(path).Id != target.PrefabId || Stamp(path) != stamp)
                throw new IOException("模板已在外部修改，请关闭窗口重新同步。");
            if (choices.Any(c=>c.Box.Tag is "missing" && c.Box.IsChecked == true))
                throw new InvalidOperationException("存在已删除的目标。请先取消勾选缺失项。");
            var filtered = new PrefabOverrides { AddedChildren=changes.AddedChildren };
            foreach(var choice in choices)
                if(choice.Box.IsChecked == true) choice.Keep(filtered);
            target.PrefabOverrides = filtered.IsEmpty ? null : filtered;
            var updated = template.RefreshInstance(work,target,true);
            int selected = work.Objects.IndexOf(updated);
            if (work.Objects.Count > 10000) throw new InvalidOperationException("同步后场景超过 10000 个对象的限制。");
            Commit(Capture(false));
            Scene=work;
            Selected=selected;
            prefabVersions[asset.Id]=stamp;
        });
    }
}
