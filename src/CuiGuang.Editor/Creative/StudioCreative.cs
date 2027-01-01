using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

partial class Studio
{
    void OpenTimeline()
    {
        var owner = lockedObject ?? selected;
        ShowInlinePage(".cgtimeline", owner, "时间轴与运镜", () =>
            new TimelinePanel(scene, owner, camera, renderer.IsSoftware).Page(ApplyDraft));
    }

    void OpenHudDesigner()
    {
        var owner = lockedObject ?? selected;
        if (owner.Components.Any(c => c is RectTransformComponent))
        {
            for (var node = owner; node != null; node = node.Parent)
                if (project?.Find(node.PrefabId) is { Extension: ".prefab" } template)
                {
                    UseResource(template);
                    return;
                }
            Log("该控件由画布锚点定位。请在场景中编辑，或保存为预制体后打开界面设计器。");
            return;
        }
        ShowInlinePage(".cgui", owner, "游戏界面", () => new HudPanel(scene, owner, renderer).Page(ApplyDraft));
    }

    void OpenMaterialGraph()
    {
        var owner = lockedObject ?? selected;
        if (owner.Meshes.Count == 0) { Log("请先选择带有网格的对象，再打开节点材质。"); return; }
        var extension = project?.Find(owner.MaterialId)?.Extension == ".cgmi" ? ".cgmi" : ".cgmat";
        ShowInlinePage(extension, owner, "节点材质", () =>
            new GraphPanel(owner) { ScenePreviewSource = () => PreviewSelection(owner) }.Page(ApplyDraft));
    }

    // Resolve the scene lazily. A standalone material tab should not load the project
    // scene until the artist explicitly switches to a scene preview.
    (Scene Scene, GameObject Target) PreviewSelection(GameObject? owner = null)
    {
        var live = scene;
        int i = live.Objects.IndexOf(owner ?? lockedObject ?? selected);
        if (i < 0) throw new InvalidOperationException("请选择场景对象后重试。");
        var snapshot = live.Clone();
        return (snapshot, snapshot.Objects[i]);
    }

    void ApplyDraft(Action change)
    {
        Remember();
        change();
        RefreshAll();
    }

    void CreateCreativeAsset(string path)
    {
        switch (System.IO.Path.GetExtension(path).ToLowerInvariant())
        {
            case ".cgmat": MaterialAsset.Create().Save(path); break;
            case ".cgmi": new MaterialInstanceAsset().Save(path); break;
            case ".cgworld": new WorldAsset(WorldPlan.Generate(73)).Save(path); break;
            case ".cgtimeline": new TimelineAsset(new TimelineComponent()).Save(path); break;
            case ".cgui": new HudAsset([new HudComponent()]).Save(path); break;
            default: throw new InvalidOperationException("未知的创作资源类型。");
        }
    }

    EditorPage EditCreativeAsset(ProjectAsset item)
    {
        return item.Extension switch
        {
            ".cgmat" => new GraphPanel(MaterialAsset.Load(item.Path), item.Name) { ScenePreviewSource = () => PreviewSelection() }.Page(),
            ".cgmi" => new InstancePanel(MaterialInstanceAsset.Load(item.Path), project) { ScenePreviewSource = () => PreviewSelection() }.Page(),
            ".cgworld" => WorldPage(item.Name, WorldAsset.Load(item.Path)),
            ".cgtimeline" => new TimelinePanel(scene, selected, camera, renderer.IsSoftware, TimelineAsset.Load(item.Path)).Page(),
            ".cgui" => new HudPanel(scene, selected, renderer, HudAsset.Load(item.Path)).Page(),
            _ => throw new InvalidOperationException("未知的创作资源类型。")
        };
    }

    GameObject ApplyCreativeAsset(ProjectAsset item, GameObject target)
    {
        switch (item.Extension)
        {
            case ".cgworld" or ".cgtimeline" or ".cgui": return SceneAssetApplication.Apply(scene, item, target);
            case ".cgmat":
            case ".cgmi":
                if (target.Meshes.Count == 0) throw new InvalidOperationException("请先选择带有网格的对象。");
                var surface = item.Extension == ".cgmat" ? MaterialAsset.Load(item.Path)
                    : MaterialInstanceAsset.Load(item.Path).Resolve(project);
                surface.Apply(target, item.Id);
                break;
            default: throw new InvalidOperationException("未知的创作资源类型。");
        }
        return target;
    }

    void CheckCreativeTools()
    {
        // Only operate on a separate scene. Tests exercise the same WPF panels and apply callbacks as the menus.
        var sample = World.Create(false);
        var target = World.Primitive("立方体");
        sample.Objects.Add(target);
        foreach (var (suffix, factory) in new (string, Func<CreativePanel>)[]
        {
            (".cgtimeline", () => new TimelinePanel(sample, target, camera, renderer.IsSoftware)),
            (".cgmat", () => new GraphPanel(target)),
            (".cgui", () => new HudPanel(sample, target, renderer)),
            (".cgmi", () => new InstancePanel(new(), null))
        })
        {
            var panel = factory();
            using var page = panel.Page(change => change());
            panel.Measure(new Size(1120, 700)); panel.Arrange(new Rect(0, 0, 1120, 700)); panel.UpdateLayout();
            if (page.Dirty()) throw new InvalidOperationException("打开文档时出现多余修改。");
            panel.Exercise();
            if (!page.Dirty()) throw new InvalidOperationException(panel.Title + " 缺少修改标记。");
            if (suffix != ".cgmi") page.Save("");
            string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N") + suffix);
            try
            {
                page.Save(path);
                if (page.Dirty()) throw new InvalidOperationException(panel.Title + " 保存标记错误。");
                page.Undo!();
                if (!page.Dirty()) throw new InvalidOperationException(panel.Title + " 撤销错误。");
                page.Redo!();
                if (page.Dirty()) throw new InvalidOperationException(panel.Title + " 重做错误。");
                using var reopened = EditCreativeAsset(new("", path, false, 0, 0));
                reopened.Save(path);
            }
            finally { System.IO.File.Delete(path); }
        }
        if (target.Get<TimelineComponent>()?.Tracks.Count != 9 ||
            target.Get<MaterialGraphComponent>()?.Graphs.Count != 1 ||
            target.MaterialSlots[0].Albedo?.Valid != true || target.Get<HudComponent>()?.Kind != HudKind.Button)
            throw new InvalidOperationException("创作面板未写回场景。");
        if (sample.Clone().Objects[^1].Get<TimelineComponent>()?.Tracks.Count != 9)
            throw new InvalidOperationException("时间轴副本不完整。");
    }
}
