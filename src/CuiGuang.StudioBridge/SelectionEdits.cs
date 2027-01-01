using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using CuiGuang.Core;
using CuiGuang.Editor;

namespace CuiGuang.StudioBridge;

internal sealed partial class StudioDocument
{
    // ViewId follows the same object through history. Never retain scene objects in a clipboard.
    sealed record InspectorId(long Key);
    readonly ConditionalWeakTable<object, InspectorId> inspectorIds = new();
    long nextInspectorId;
    long InspectorKey(GameObject node) => inspectorIds.GetValue(ViewId(node), _ => new(++nextInspectorId)).Key;
    sealed record RootPlacement(int Index, object? Parent, Matrix4x4 World);
    sealed record ObjectBuffer(string Project, Scene Tree, RootPlacement[] Roots);
    sealed record ComponentBuffer(string Project, string Name, Component Value);
    ObjectBuffer? objects;
    ComponentBuffer? componentValues;
    public string ClipboardText { get; private set; } = "";

    void EditSelection(string op, GameObject target, JsonElement data)
    {
        int[] ids = data.TryGetProperty("ids",out var array) && array.GetArrayLength() > 0
            ? array.EnumerateArray().Select(i=>i.GetInt32()).Distinct().ToArray()
            : [Scene.Objects.IndexOf(target)];
        if (!ids.Contains(Scene.Objects.IndexOf(target)) || ids.Any(i=>(uint)i >= Scene.Objects.Count))
            throw new InvalidOperationException("所选对象已改变，请重新选择。");
        var group = ids.Select(i=>Scene.Objects[i]).ToArray();
        if (data.TryGetProperty("viewKeys",out var keys) &&
            !keys.EnumerateArray().Select(v=>v.GetInt64()).SequenceEqual(group.Select(InspectorKey)))
            throw new InvalidOperationException("场景或所选对象已改变，已取消操作。");
        int slot = data.TryGetProperty("index",out var index) ? index.GetInt32() : -1;
        if (op == "copyObjects")
        {
            var selected = group.ToHashSet();
            bool HasAncestor(GameObject item)
            {
                for (var p = item.Parent; p != null; p = p.Parent)
                    if (selected.Contains(p)) return true;
                return false;
            }
            var roots = group.Where(o=>!HasAncestor(o)).ToArray();
            foreach (var item in roots) selected.UnionWith(Scene.DescendantsOf(item));
            if (selected.Any(o=>o.Source is World.Camera or World.Light))
                throw new InvalidOperationException("请排除主摄像机和平行光后复制。");
            var subset = new Scene();
            subset.Objects.AddRange(Scene.Objects.Where(selected.Contains));
            var indices = subset.Objects.Select((item,index)=>(item,index)).ToDictionary(p=>p.item,p=>p.index);
            var placements = roots.Select(item=>new RootPlacement(indices[item],
                item.Parent == null ? null : ViewId(item.Parent), item.World)).ToArray();
            objects = new(ProjectRoot, subset.Clone(), placements);
            ClipboardText = $"已复制 {roots.Length} 个对象及其子级，可在当前项目中连续粘贴";
            return;
        }
        if (op == "copyComponent")
        {
            if ((uint)slot >= target.Components.Count) throw new InvalidOperationException("组件已不存在。");
            var source = target.Components[slot];
            componentValues = new(ProjectRoot,ComponentName(target, source),source.Clone());
            ClipboardText = $"已复制「{target.Name}」的组件值，可粘贴到同类组件";
            return;
        }

        // Resolve dependencies and matching slots before mutating any object.
        Action run;
        if (op == "pasteObjects") run = PasteObjects;
        else if (op == "attachScript")
        {
            var source = Asset(data.GetProperty("path").GetString() ?? "");
            if (source.Id=="" && source.Extension==".cs" && ExplicitProject)
                source=ProjectDatabase.Open(ProjectFile).At(source.Path) ?? source;
            if (source.Extension!=".cs" || source.Id=="") throw new InvalidDataException("请打开工程，将脚本放入 Assets 后刷新资源索引。");
            if (!Runtime.RuntimeAssets.IsGameScript(ProjectRoot,source.Path))
                throw new InvalidDataException("编辑器专用脚本不能挂到运行时对象上。");
            properties.Remember(source);
            var registry=ScriptCatalog();
            var selected=data.TryGetProperty("className",out var className) ? className.GetString() : null;
            var requested=registry.FromFile(source.Path,selected);
            var plans = group.Select(owner=>(owner, additions:registry.Plan(owner,(ScriptComponent)requested.Clone()))).ToArray();
            run = () => { foreach (var (owner, additions) in plans) owner.Components.AddRange(additions); };
        }
        else
        {
            var matches = MatchingComponents(target,group,slot);
            if (op == "applyComponentPreset")
            {
                var preset = data.GetProperty("preset");
                var fields = preset.GetProperty("fields").EnumerateArray().Select(p=>(
                    Name:p.GetProperty("name").GetString()!, Kind:p.GetProperty("kind").GetString()!,
                    Value:p.GetProperty("value").GetString()!)).ToArray();
                if (preset.GetProperty("version").GetInt32()!=1 || fields.Length is <1 or >512 ||
                    fields.DistinctBy(f=>f.Name).Count()!=fields.Length ||
                    fields.Any(f=>f.Name is "Enabled" or "IsMain" || f.Kind is not ("float" or "int" or "bool" or "enum" or "rgb" or "argb")))
                    throw new InvalidDataException("无效的组件预设。");
                var references = new ReferenceChoices(Scene);
                foreach (var (owner,component) in matches)
                {
                    string type = ComponentName(owner,component);
                    string name = component is ScriptComponent script ? script.ClassName : type;
                    if (preset.GetProperty("component").GetString()!=type || preset.GetProperty("name").GetString()!=name)
                        throw new InvalidDataException("预设与所选组件类型不符。");
                    var current = properties.Describe(component,ProjectRoot,Asset,references,owner.Get<RectTransformComponent>()!=null,owner)
                        .Select(p=>(p.name,p.type)).ToHashSet();
                    if (fields.Any(f=>!current.Contains((f.Name,f.Kind))))
                        throw new InvalidDataException("预设包含未知或已更改的字段。");
                }
                run = () => {
                    foreach (var (owner,component) in matches)
                        foreach (var field in fields)
                            properties.Set(component,field.Name,field.Value,ProjectRoot,Asset,Scene,owner);
                };
            }
            else if (op == "resetProperty")
            {
                var names = data.GetProperty("names").EnumerateArray().Select(p=>p.GetString() ?? "").Distinct().ToArray();
                if (names.Length is < 1 or > 4 || names.Any(name=>name.Length==0))
                    throw new InvalidDataException("请指定要重置的字段。");
                var references = new ReferenceChoices(Scene);
                var plan = new List<(GameObject Owner, Component Component, InspectorProperty Default)>();
                foreach (var (owner,component) in matches)
                {
                    var defaults = Replacement(owner,component,true);
                    bool anchored = owner.Get<RectTransformComponent>() != null;
                    var rows = properties.Describe(defaults,ProjectRoot,Asset,references,anchored,owner).ToArray();
                    foreach (var name in names)
                    {
                        var field = rows.FirstOrDefault(p=>p.name==name)
                            ?? throw new InvalidOperationException($"「{owner.Name}」上的 {name} 没有可用默认值。");
                        plan.Add((owner,component,field));
                    }
                }
                run = () => {
                    foreach (var (owner,component,field) in plan)
                        properties.Set(component,field.name,field.value,ProjectRoot,Asset,Scene,owner);
                };
            }
            else if (op == "removeComponent")
            {
                var registry = matches.Any(m => m.obj.Components.Any(c=>c is ScriptComponent)) ? ScriptCatalog() : new ComponentCatalog();
                foreach (var (owner,c) in matches) registry.CheckRemoval(owner,c);
                run = () => {
                    foreach (var (owner,c) in matches)
                    {
                        SceneAssetApplication.Detach(owner,c);
                        owner.Components.Remove(c);
                    }
                };
            }
            else
            {
                var replacements = matches.Select(m=>(m.obj,m.component,
                    next:Replacement(m.obj,m.component,op == "resetComponent"))).ToArray();
                run = () => {
                    foreach (var (owner,prior,next) in replacements)
                    {
                        SceneAssetApplication.Detach(owner,prior);
                        if (next is Skeleton2DComponent skeleton) owner.AssetLinks[".cgrig2d"] = skeleton.Asset;
                        owner.Components[owner.Components.IndexOf(prior)] = next;
                    }
                };
            }
        }

        var before = Capture(true);
        try
        {
            run();
            if (op != "pasteObjects")
            {
                Selected = Scene.Objects.IndexOf(target);
                affected = ids.Length > 1 ? ids : null;
            }
            Commit(before);
        }
        catch { Restore(before); throw; }
    }

    void PasteObjects()
    {
        if (objects is not { } saved || !StringComparer.OrdinalIgnoreCase.Equals(saved.Project, ProjectRoot))
            throw new InvalidOperationException("请先在当前项目中复制对象。");
        if (Scene.Objects.Count + saved.Tree.Objects.Count > 10000)
            throw new InvalidOperationException("场景最多支持 10000 个对象。");
        var tree = saved.Tree.Clone();
        ScriptReferences.Remap(tree.Objects);
        foreach (var node in tree.Objects)
        {
            if (node.CollaborationId != Guid.Empty) node.CollaborationId = Guid.NewGuid();
            foreach (var c in node.Components)
                if (c.CollaborationId != Guid.Empty) c.CollaborationId = Guid.NewGuid();
        }
        var parents = Scene.Objects.ToDictionary(ViewId);
        var siblingNames = new Dictionary<object, HashSet<string>>();
        var suffixes = new Dictionary<(object Parent,string Name),int>();
        int start = Scene.Objects.Count;
        foreach (var entry in saved.Roots)
        {
            var child = tree.Objects[entry.Index];
            var parent = entry.Parent == null ? null : parents.GetValueOrDefault(entry.Parent);
            object scope = (object?)parent ?? Scene;
            if (!siblingNames.TryGetValue(scope,out var names))
                siblingNames[scope] = names = Scene.ChildrenOf(parent).Select(item=>item.Name).ToHashSet();
            if (entry.Parent != null)
            {
                if (parent != null) child.Parent = parent;
                else
                {
                    if (!Matrix4x4.Decompose(entry.World,out var scale,out var rotation,out var translation))
                        throw new InvalidOperationException("原父级已不存在，无法无损保留倾斜变换。");
                    child.Position = translation;
                    child.Rotation = GameObject.ToEulerDegrees(rotation);
                    child.Scale = scale;
                }
            }
            string basis = child.Name;
            int suffix = suffixes.GetValueOrDefault((scope,basis));
            while (!names.Add(child.Name)) child.Name = $"{basis} ({++suffix})";
            suffixes[(scope,basis)] = suffix;
        }
        Scene.Objects.AddRange(tree.Objects);
        Scene.NotifyStructureChanged();
        affected = saved.Roots.Select(e=>start+e.Index).ToArray();
        Selected = affected[0];
    }

    Component Replacement(GameObject owner, Component prior, bool reset)
    {
        Component fresh;
        if (!reset)
        {
            if (componentValues is not { } copy || !StringComparer.OrdinalIgnoreCase.Equals(copy.Project, ProjectRoot)
                || copy.Value.GetType() != prior.GetType() || copy.Name != ComponentName(owner,prior)
                || prior is ScriptComponent script && copy.Value is ScriptComponent source &&
                    (script.ClassName != source.ClassName || script.AssetPath != source.AssetPath))
                throw new InvalidOperationException("请先复制当前项目中同类型的组件值。");
            fresh = copy.Value.Clone();
        }
        else
        {
            fresh = prior switch
            {
                ScriptComponent c => new ScriptComponent { AssetPath = c.AssetPath, ClassName = c.ClassName },
                Skeleton2DComponent skeleton => skeleton.Defaults(),
                UiControllerComponent ui => SceneObjectFactory.CreateUIComponent(ui.Kind.ToString()),
                HudComponent {Widget: { } widget} => SceneObjectFactory.CreateUIComponent(widget.Kind.ToString()),
                HudComponent {Kind: HudKind.Label} when owner.Get<RectTransformComponent>() != null => SceneObjectFactory.CreateUIComponent("Text"),
                HudComponent hud => new HudComponent { Kind = hud.Kind },
                EnvironmentComponent => EnvironmentComponent.ForPreset(Settings?.RenderPipeline.Preset ?? RenderPipelinePreset.BuiltIn),
                ClimateComponent when owner.Source != "world.climate" => ClimateComponent.CreateWeather(),
                _ => (Component)Activator.CreateInstance(prior.GetType())!
            };
            if (prior is AnimatorComponent old && fresh is AnimatorComponent anim) anim.Data = old.Data;
            if (prior is WaterFlowComponent river && fresh is WaterFlowComponent water) water.FollowRiver = river.FollowRiver;
        }
        if (prior is CameraComponent camera && fresh is CameraComponent lens) lens.IsMain = camera.IsMain;
        if (prior is ClimateComponent) fresh.Enabled = prior.Enabled;
        fresh.ScriptId = prior.ScriptId;
        fresh.PrefabComponentId = prior.PrefabComponentId;
        fresh.CollaborationId = prior.CollaborationId;
        return fresh;
    }
}
