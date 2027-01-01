using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

partial class Studio
{
    static string PlacementLabel(ProjectAsset file) => file.Extension switch
    {
        ".prefab" => "实例化预制体",
        ".cs" => "挂载到所选对象",
        ".cgworld" => "生成 / 更新地形",
        _ => file.IsModel ? "添加到场景" : "应用到所选对象"
    };

    static bool ReferencesAsset(GameObject obj, ProjectAsset asset) =>
        obj.AssetId == asset.Id || obj.PrefabId == asset.Id || obj.MaterialId == asset.Id ||
        obj.AssetLinks.ContainsValue(asset.Id) || obj.Components.OfType<ScriptComponent>().Any(c => c.AssetPath == asset.Id);

    void LocateReferences(ProjectAsset item)
    {
        var hits = scene.Objects.Where(o => ReferencesAsset(o, item)).ToArray();
        if (hits.Length == 0) { Log("当前场景未引用  ·  " + item.Name); return; }
        ActivatePage(null);
        Select(hits[0]);
        Log(item.Name + "  ·  " + hits.Length + " 处引用    " + string.Join("、", hits.Select(o => o.Name)));
        if (hits.Length > 1) Menu(null, hits.Select(o => (o.Name, "", (Action)(() => Select(o)))).ToArray());
    }

    void ShowAssetLinks(GameObject obj)
    {
        if (project == null) return;
        var links = new Dictionary<string,string>(obj.AssetLinks);
        if (!string.IsNullOrEmpty(obj.MaterialId)) links[".cgmat"] = obj.MaterialId;
        if (!string.IsNullOrEmpty(obj.PrefabId)) links[".prefab"] = obj.PrefabId;
        if (!string.IsNullOrEmpty(obj.AssetId)) links["model"] = obj.AssetId;
        if (links.Count == 0) return;
        var section = Section("folder", "关联资源", "Assets");
        foreach (var (type, id) in links)
        {
            var item = project.Find(id);
            var edit = Btn(item?.Name ?? "资源已移走", item?.Path ?? id, () => { if (item != null) ProjectAction(() => UseResource(item)); });
            edit.IsEnabled = item != null;
            var actions = Row(Tool("close", "解除关联，保留对象当前数据", () =>
            {
                Remember();
                if (type == ".cgmat") obj.MaterialId = "";
                else if (type == ".prefab") obj.PrefabId = "";
                else if (type == "model") obj.AssetId = "";
                else obj.AssetLinks.Remove(type);
                RebuildInspector();
            }, 22));
            Property(section, AssetKindOf(type)?.Label ?? "模型", Docked(null, actions, edit));
        }
    }

    void ApplyToScene(ProjectAsset file, GameObject target)
    {
        if (playing) { Log("请先停止运行。"); return; }
        if (project?.Find(file.Id) is not { } current || !scene.Objects.Contains(target))
            throw new InvalidOperationException("资源或场景对象已变更。");
        switch (Resource(current))
        {
            case GameObject model: SpawnModel(model, null); break;
            case PrefabAsset prefab: SpawnPrefab(prefab, null); break;
            case Swatch mat: ApplySwatch(mat, target); break;
            case ScriptAsset script: AttachScript(script.Path, target); break;
            case ProjectAsset item:
                Remember();
                bool create = item.Extension == ".cganim" && target.Meshes.Count == 0;
                if (create) target = new GameObject(Path.GetFileNameWithoutExtension(item.Name));
                var owner = ApplyLinked(item, target);
                if (create) scene.Objects.Add(owner);
                selected = owner; RevealSelected(); RefreshAll();
                Log(item.Name + "  →  " + owner.Name);
                break;
        }
        ActivatePage(null);
    }

    GameObject ApplyLinked(ProjectAsset file, GameObject obj)
    {
        switch (AssetKindOf(file.Extension)?.Family)
        {
            case AssetFamily.Native when file.Extension == ".cg2d": Stage2DComponent.Attach(obj,file); break;
            case AssetFamily.Native when file.Extension == ".cgrig2d": Skeleton2DComponent.Attach(obj,file); break;
            case AssetFamily.Creative: obj = ApplyCreativeAsset(file, obj); break;
            case AssetFamily.Logic: obj = SceneAssetApplication.ApplyLogicAsset(file, obj); break;
            case AssetFamily.Play: ApplyPlayAsset(file, obj); break;
            default: throw new InvalidOperationException("此资源不支持应用到对象。");
        }
        SceneAssetApplication.Link(obj, file);
        return obj;
    }

    void RefreshInstances(ProjectAsset file, bool explicitUpdate = false, IReadOnlySet<string>? excludedInstances = null)
    {
        if (playing || !SupportsPlacement(file) || file.IsModel || file.Extension is ".cs" or ".prefab") return;
        // World generation can remove descendants. Require explicit application to rebuild it.
        if (file.Extension == ".cgworld" && !explicitUpdate) return;
        var updates = new List<(ProjectAsset file, GameObject obj)>();
        foreach (var obj in scene.Objects)
        {
            if (ReferencesAsset(obj, file)) updates.Add((file, obj));
            else if (file.Extension == ".cgmat" && excludedInstances?.Contains(obj.MaterialId)!=true &&
                project?.Find(obj.MaterialId) is { Extension: ".cgmi" } instance &&
                MaterialInstanceAsset.Load(instance.Path).ParentId == file.Id) updates.Add((instance, obj));
        }
        if (updates.Count == 0) return;
        // Preflight the whole external update before creating an undo entry or touching a scene object.
        if (excludedInstances != null)
            foreach (var item in updates.Select(u => u.file).Distinct())
                ValidateArtUpdate(item);
        Remember();
        foreach (var (item, obj) in updates)
        {
            if (!scene.Objects.Contains(obj)) continue;
            ApplyLinked(item, obj);
        }
        if (!scene.Objects.Contains(selected)) selected = updates[0].obj;
        RefreshAll();
        Log("已更新关联对象  ·  " + updates.Count);
    }
}
