using System.IO.Compression;
using System.Numerics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using CuiGuang.Runtime;

namespace CuiGuang.Core;

public sealed class PrefabPropertyOverride
{
    /// <summary>Target node identifier (PrefabNodeId or relative hierarchy path from prefab root; "" for root).</summary>
    public string TargetPath { get; set; } = "";
    /// <summary>Optional component discriminator or CLR type name. Null/empty targets a GameObject property.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ComponentType { get; set; }
    /// <summary>Zero-based index among components matching ComponentType on the target object.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int ComponentIndex { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public Guid ComponentId { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BaseJson { get; set; }
    public string Property { get; set; } = "";
    public string ValueJson { get; set; } = "";

    public PrefabPropertyOverride Clone() => new()
    {
        TargetPath = TargetPath,
        ComponentType = ComponentType,
        ComponentIndex = ComponentIndex,
        ComponentId = ComponentId,
        BaseJson = BaseJson,
        Property = Property,
        ValueJson = ValueJson
    };
}

public sealed class PrefabAddedChild
{
    /// <summary>Parent node identifier within the prefab ("" for root).</summary>
    public string ParentPath { get; set; } = "";
    /// <summary>Child object name or ScriptId marker.</summary>
    public string ChildName { get; set; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ScriptId { get; set; }

    public PrefabAddedChild Clone() => new()
    {
        ParentPath = ParentPath,
        ChildName = ChildName,
        ScriptId = ScriptId
    };
}

public sealed record PrefabComponentChange(string TargetPath, string ComponentType, Guid Id, bool Added);

public sealed class PrefabOverrides
{
    public List<PrefabPropertyOverride> Properties { get; set; } = [];
    public List<string> RemovedPaths { get; set; } = [];
    public List<PrefabAddedChild> AddedChildren { get; set; } = [];
    public List<PrefabComponentChange> ComponentChanges { get; set; } = [];

    [JsonIgnore]
    public bool IsEmpty => Properties.Count == 0 && RemovedPaths.Count == 0 && AddedChildren.Count == 0 && ComponentChanges.Count == 0;

    public PrefabOverrides Clone() => new()
    {
        Properties = Properties.Select(p => p.Clone()).ToList(),
        RemovedPaths = [.. RemovedPaths],
        ComponentChanges = [.. ComponentChanges],
        AddedChildren = AddedChildren.Select(a => a.Clone()).ToList()
    };

    public void SetProperty(string targetPath, string property, object? value, string? componentType = null, int componentIndex = 0)
    {
        string json = JsonSerializer.Serialize(value, SceneFile.JsonOptions);
        var existing = Properties.FirstOrDefault(p =>
            string.Equals(p.TargetPath, targetPath, StringComparison.Ordinal) &&
            string.Equals(p.ComponentType, componentType, StringComparison.Ordinal) &&
            p.ComponentIndex == componentIndex &&
            string.Equals(p.Property, property, StringComparison.Ordinal));
        if (existing != null) existing.ValueJson = json;
        else Properties.Add(new PrefabPropertyOverride
        {
            TargetPath = targetPath,
            ComponentType = componentType,
            ComponentIndex = componentIndex,
            Property = property,
            ValueJson = json
        });
    }

    public bool RemoveProperty(string targetPath, string property, string? componentType = null, int componentIndex = 0) =>
        Properties.RemoveAll(p =>
            string.Equals(p.TargetPath, targetPath, StringComparison.Ordinal) &&
            string.Equals(p.ComponentType, componentType, StringComparison.Ordinal) &&
            p.ComponentIndex == componentIndex &&
            string.Equals(p.Property, property, StringComparison.Ordinal)) > 0;
}

/// <summary>A reusable tree whose instances own their transforms and share immutable meshes.</summary>
public sealed partial class PrefabAsset
{
    public Scene Tree { get; }
    public GameObject Root { get; }

    PrefabAsset(Scene tree)
    {
        Tree = tree;
        var roots = Tree.ChildrenOf(null).ToArray();
        if (roots.Length != 1 || Tree.Objects.Any(o => o.Parent != null && !Tree.Objects.Contains(o.Parent)))
            throw new InvalidDataException("预制体需要唯一的根对象。");
        Root = roots[0];
        EnsureNodeIds(Root);
        foreach (var node in tree.Objects) EnsureComponentIds(node, legacy: true);
    }

    // Children of a nested instance retain the IDs from their own template.
    // Only the nested root is assigned an ID in the containing template.
    static void EnsureNodeIds(GameObject root)
    {
        root.PrefabNodeId = "";
        var used = new HashSet<string>(StringComparer.Ordinal) { "" };
        var stack = new Stack<GameObject>();
        stack.Push(root);
        while (stack.TryPop(out var node))
        {
            foreach (var child in node.Children)
            {
                if (string.IsNullOrEmpty(child.PrefabNodeId) || !used.Add(child.PrefabNodeId))
                {
                    string segment = Uri.EscapeDataString(child.Name.Length == 0 ? "_" : child.Name);
                    string path = node == root ? segment : $"{node.PrefabNodeId}/{segment}";
                    string key = path;
                    for (int n = 1; !used.Add(key); n++) key = $"{path}#{n}";
                    child.PrefabNodeId = key;
                }
                if (string.IsNullOrEmpty(child.PrefabId)) stack.Push(child);
            }
        }
    }

    static Dictionary<string, GameObject> IndexNodesById(GameObject root)
    {
        var map = new Dictionary<string, GameObject>(StringComparer.Ordinal) { [""] = root };
        var stack = new Stack<(GameObject Node,string Scope)>();
        stack.Push((root,""));
        while (stack.TryPop(out var entry))
        {
            foreach (var child in entry.Node.Children)
            {
                if (string.IsNullOrEmpty(child.PrefabNodeId)) continue; // Added subtree.
                string key = entry.Scope + child.PrefabNodeId;
                if (map.TryAdd(key,child))
                    stack.Push((child,string.IsNullOrEmpty(child.PrefabId) ? entry.Scope : key + "::"));
            }
        }
        return map;
    }

    static GameObject? ResolveTarget(GameObject root, Dictionary<string, GameObject> byId, string targetPath)
    {
        if (string.IsNullOrEmpty(targetPath)) return root;
        if (byId.TryGetValue(targetPath, out var byNodeId)) return byNodeId;
        var current = root;
        foreach (var part in targetPath.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            int hash = part.LastIndexOf('#');
            string name = part;
            int ordinal = 0;
            if (hash > 0 && int.TryParse(part.AsSpan(hash + 1), out int parsed) && parsed >= 0)
            {
                name = part[..hash];
                ordinal = parsed;
            }
            GameObject? next = null;
            int seen = 0;
            foreach (var child in current.Children)
            {
                if (!string.Equals(child.Name, name, StringComparison.Ordinal)) continue;
                if (seen == ordinal) { next = child; break; }
                seen++;
            }
            if (next == null) return null;
            current = next;
        }
        return current;
    }

    public static void Save(Scene scene, GameObject root, string path) => Save(scene, root, path, preserveUiClass: true);

    // Saving a scene selection as an ordinary new prefab must not duplicate a window class.
    public static void Save(Scene scene, GameObject root, string path, bool preserveUiClass)
    {
        if (!scene.Objects.Contains(root) || root.Source is World.Camera or World.Light)
            throw new InvalidOperationException("请选择普通对象或对象组。");
        var members = scene.DescendantsOf(root).ToHashSet();
        members.Add(root);
        var copies = scene.Objects.Where(members.Contains).ToDictionary(o => o, o => o.Clone());
        var package = new Scene { Name = root.Name };
        foreach (var (original, copy) in copies)
        {
            if (original == root)
            {
                copy.Position = Vector3.Zero;
                copy.PrefabId = "";
                copy.PrefabOverrides = null;
                copy.PrefabRevision = null;
                copy.PrefabBaseline = null;
                if (!preserveUiClass) copy.UiClass = null;
            }
            else
            {
                copy.Parent = copies[original.Parent!];
            }
            package.Objects.Add(copy);
            EnsureComponentIds(copy);
        }
        // Keep the UI marker ahead of child data even if the scene was reparented or reordered.
        if (copies[root].UiClass != null && package.Objects[0] != copies[root])
        {
            package.Objects.Remove(copies[root]);
            package.Objects.Insert(0, copies[root]);
        }
        EnsureNodeIds(copies[root]);
        SceneFile.SavePrefab(package, path);
    }

    public static PrefabAsset Load(ProjectAsset asset) =>
        Load(asset,new SceneFile.ReadScope(SceneGuidIndex.ResolveStandalone));

    internal static PrefabAsset Load(ProjectAsset asset, SceneFile.ReadScope? scope)
    {
        // Hold the template file while computing its revision. Reopening a
        // replaced file here would attach the new revision to the old tree.
        using var file = GameFiles.OpenRead(asset.Path);
        var tree = SceneFile.LoadPrefabScene(file,asset.Path,out bool isLegacyCgs1,scope);
        if (isLegacyCgs1)
            tree.Objects.RemoveAll(o => o.Parent == null && o.Source is World.Camera or World.Light);
        var prefab = new PrefabAsset(tree);
        prefab.Root.PrefabId = asset.Id;
        // Mounted archives may provide a forward-only stream.
        using var replay = file.CanSeek ? null : GameFiles.OpenRead(asset.Path);
        if (file.CanSeek) file.Position = 0;
        prefab.Root.PrefabRevision = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(replay ?? file));
        return prefab;
    }

    // Called only after the newly created or replaced asset is committed to disk.
    public void Link(GameObject instance)
    {
        var members = new Stack<(GameObject Instance, GameObject Template)>();
        members.Push((instance, Root));
        while (members.TryPop(out var pair))
        {
            if (pair.Instance.Children.Count != pair.Template.Children.Count)
                throw new InvalidOperationException("实例层级与已保存的预制体不一致。");
            if (pair.Instance != instance || pair.Instance.PrefabNodeId == null)
                pair.Instance.PrefabNodeId = pair.Template.PrefabNodeId;
            if (pair.Instance.Components.Count != pair.Template.Components.Count)
                throw new InvalidOperationException("实例组件与已保存的预制体不一致。");
            for (int i=0; i<pair.Instance.Components.Count; i++)
                pair.Instance.Components[i].PrefabComponentId = pair.Template.Components[i].PrefabComponentId;
            pair.Instance.PrefabComponentsKeyed = true;
            for (int i = 0; i < pair.Instance.Children.Count; i++)
                members.Push((pair.Instance.Children[i], pair.Template.Children[i]));
        }
        instance.PrefabId = Root.PrefabId;
        instance.UiClass = Root.UiClass;
        instance.PrefabRevision = Root.PrefabRevision;
        instance.PrefabBaseline = Baseline;
        instance.PrefabOverrides = null;
    }

    public void CaptureInstances(Scene scene) => CaptureInstances(scene.Objects);

    internal void CaptureInstances(IEnumerable<GameObject> instances)
    {
        // Instances may still be based on different revisions of the same
        // template. Share comparisons only within each actual baseline.
        var comparisons = new Dictionary<GameObject,Comparison>();
        foreach (var instance in instances)
        {
            if (instance.PrefabId != Root.PrefabId) continue;
            var baseline = instance.PrefabRevision == Root.PrefabRevision ? this : instance.PrefabBaseline;
            if (baseline == null || baseline.Root.PrefabId != instance.PrefabId ||
                baseline.Root.PrefabRevision != instance.PrefabRevision) continue;
            if (!comparisons.TryGetValue(baseline.Root,out var comparison))
                comparisons[baseline.Root] = comparison = new(baseline.Root);
            baseline.CaptureOverrides(instance,comparison);
        }
    }

    sealed class Comparison(GameObject root)
    {
        public readonly Dictionary<string,GameObject> Nodes = IndexNodesById(root);
        public readonly Dictionary<TextureMap,TextureMap> Verified = new(ReferenceEqualityComparer.Instance);
    }

    public PrefabAsset Clone() => new(Tree.Clone());

    public GameObject Instantiate(Scene target, GameObject? parent = null)
    {
        if (parent != null && !target.Objects.Contains(parent)) throw new InvalidOperationException("父级不属于当前场景。");
        var copy = Clone();
        ScriptReferences.Remap(copy.Tree.Objects);
        copy.Root.PrefabBaseline = Baseline;
        copy.Root.Parent = parent;
        target.Objects.AddRange(copy.Tree.Objects);
        target.NotifyStructureChanged();
        return copy.Root;
    }

    /// <summary>Diff an instance against this prefab asset and store detected property overrides and added children on the instance.</summary>
    public PrefabOverrides CaptureOverrides(Scene scene, GameObject instance)
    {
        if (!scene.Objects.Contains(instance) || instance.PrefabId != Root.PrefabId)
            throw new InvalidOperationException("请选择此预制体的实例。");
        return CaptureOverrides(instance,new Comparison(Root));
    }

    PrefabOverrides CaptureOverrides(GameObject instance,Comparison comparison)
    {
        var overrides = new PrefabOverrides();
        var templateById = comparison.Nodes;
        var options = SceneFile.JsonOptions;

        void CompareNode(GameObject instNode, GameObject tmplNode, string nodeKey, bool isRoot)
        {
            void CheckObjectProp<T>(string prop, T instVal, T tmplVal)
            {
                string a = JsonSerializer.Serialize(instVal, options);
                string b = JsonSerializer.Serialize(tmplVal, options);
                if (!string.Equals(a, b, StringComparison.Ordinal))
                    overrides.Properties.Add(new PrefabPropertyOverride { TargetPath = nodeKey, Property = prop, ValueJson = a,
                        BaseJson = b.Length <= 2048 ? b : null });
            }

            if (!isRoot)
            {
                CheckObjectProp(nameof(GameObject.Name), instNode.Name, tmplNode.Name);
                CheckObjectProp(nameof(GameObject.Position), instNode.Position, tmplNode.Position);
                CheckObjectProp(nameof(GameObject.Rotation), instNode.Rotation, tmplNode.Rotation);
                CheckObjectProp(nameof(GameObject.Scale), instNode.Scale, tmplNode.Scale);
                CheckObjectProp(nameof(GameObject.Enabled), instNode.Enabled, tmplNode.Enabled);
            }
            CheckObjectProp(nameof(GameObject.Layer), instNode.Layer, tmplNode.Layer);
            // Keep the serialized override format (including dictionary order)
            // for differences, but don't encode identical maps twice per node.
            if (!instNode.MaterialSlots.Keys.SequenceEqual(tmplNode.MaterialSlots.Keys) ||
                !SceneFile.SameMaterialSlots(instNode.MaterialSlots,tmplNode.MaterialSlots,options,comparison.Verified))
                CheckObjectProp(nameof(GameObject.MaterialSlots),instNode.MaterialSlots,tmplNode.MaterialSlots);
            CheckObjectProp(nameof(GameObject.Tint), instNode.Tint, tmplNode.Tint);
            CheckObjectProp(nameof(GameObject.Roughness), instNode.Roughness, tmplNode.Roughness);
            CheckObjectProp(nameof(GameObject.Metallic), instNode.Metallic, tmplNode.Metallic);
            CheckObjectProp(nameof(GameObject.MaterialId), instNode.MaterialId, tmplNode.MaterialId);

            // Legacy instances are matched by type and ordinal once, then by stable ID.
            EnsureComponentIds(instNode, template: tmplNode);
            var instByType = instNode.Components.GroupBy(c => c.GetType()).ToDictionary(g => g.Key, g => g.ToList());
            var remaining = tmplNode.Components.ToDictionary(c => (c.GetType(), c.PrefabComponentId));
            foreach (var (compType, instList) in instByType)
            {
                string compKey = ComponentRegistry.TryGetDiscriminator(compType, out var disc) && disc != null ? disc : compType.Name;
                for (int idx = 0; idx < instList.Count; idx++)
                {
                    var ic = instList[idx];
                    if (!remaining.Remove((compType, ic.PrefabComponentId),out var tc))
                    {
                        overrides.ComponentChanges.Add(new(nodeKey, compKey, ic.PrefabComponentId, true));
                        continue;
                    }
                    foreach (var prop in compType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                    {
                        if (!prop.CanRead || !prop.CanWrite || prop.GetIndexParameters().Length != 0) continue;
                        if (prop.IsDefined(typeof(JsonIgnoreAttribute), true) || prop.Name == nameof(Component.ScriptId)) continue;
                        if (prop.SetMethod is not { IsPublic: true }) continue;
                        try
                        {
                            string a = JsonSerializer.Serialize(prop.GetValue(ic), prop.PropertyType, options);
                            string b = JsonSerializer.Serialize(prop.GetValue(tc), prop.PropertyType, options);
                            if (!string.Equals(a, b, StringComparison.Ordinal))
                            {
                                overrides.Properties.Add(new PrefabPropertyOverride
                                {
                                    TargetPath = nodeKey,
                                    ComponentType = compKey,
                                    ComponentIndex = idx,
                                    ComponentId = ic.PrefabComponentId,
                                    BaseJson = b.Length <= 2048 ? b : null,
                                    Property = prop.Name,
                                    ValueJson = a
                                });
                            }
                        }
                        catch (Exception ex) when (ex is JsonException or NotSupportedException) { }
                    }
                }
            }
            foreach (var missing in remaining.Values)
                overrides.ComponentChanges.Add(new(nodeKey, missing.GetType().Name, missing.PrefabComponentId, false));
        }

        var keys = IndexNodesById(instance).ToDictionary(kv => kv.Value, kv => kv.Key);
        var presentTemplateIds = new HashSet<string>(StringComparer.Ordinal);
        void Walk(GameObject instNode, string parentTemplateKey)
        {
            bool isRoot = instNode == instance;
            string? key = keys.GetValueOrDefault(instNode);
            if (key != null && templateById.TryGetValue(key, out var tmplNode))
            {
                presentTemplateIds.Add(key);
                CompareNode(instNode, tmplNode, key, isRoot);
                foreach (var child in instNode.Children) Walk(child, key);
            }
            else
            {
                overrides.AddedChildren.Add(new PrefabAddedChild
                {
                    ParentPath = parentTemplateKey,
                    ChildName = instNode.Name,
                    ScriptId = instNode.ScriptId
                });
            }
        }

        Walk(instance, "");
        foreach (var id in templateById.Keys)
            if (!string.IsNullOrEmpty(id) && !presentTemplateIds.Contains(id))
                overrides.RemovedPaths.Add(id);

        instance.PrefabOverrides = overrides.IsEmpty ? null : overrides;
        return overrides;
    }

    public static void ApplyOverrides(Scene scene, GameObject instanceRoot, PrefabOverrides? overrides)
    {
        if (overrides == null || overrides.IsEmpty) return;
        var byId = IndexNodesById(instanceRoot);
        var options = SceneFile.JsonOptions;

        foreach (var ov in overrides.Properties)
        {
            var target = ResolveTarget(instanceRoot, byId, ov.TargetPath);
            if (target == null) continue;
            if (string.IsNullOrEmpty(ov.ComponentType))
            {
                ApplyObjectProperty(target, ov.Property, ov.ValueJson, options);
            }
            else
            {
                var component = FindComponent(target, ov.ComponentType, ov.ComponentIndex, ov.ComponentId);
                if (component != null) ApplyComponentProperty(component, ov.Property, ov.ValueJson, options);
            }
        }

        foreach (var removedPath in overrides.RemovedPaths)
        {
            if (string.IsNullOrEmpty(removedPath)) continue;
            var target = ResolveTarget(instanceRoot, byId, removedPath);
            if (target != null && target != instanceRoot) scene.RemoveTree(target);
        }
    }

    static Component? FindComponent(GameObject target, string componentType, int index, Guid id = default)
    {
        ComponentRegistry.TryResolveType(componentType, out var resolved);
        int seen = 0;
        foreach (var c in target.Components)
        {
            var ct = c.GetType();
            bool match = (resolved != null && ct == resolved)
                || string.Equals(ct.Name, componentType, StringComparison.Ordinal)
                || string.Equals(ct.FullName, componentType, StringComparison.Ordinal);
            if (!match) continue;
            if (id != Guid.Empty ? c.PrefabComponentId == id : seen == index) return c;
            seen++;
        }
        return null;
    }

    static void ApplyObjectProperty(GameObject target, string property, string valueJson, JsonSerializerOptions options)
    {
        try
        {
            switch (property)
            {
                case nameof(GameObject.Name):
                    if (JsonSerializer.Deserialize<string>(valueJson, options) is { } name) target.Name = name;
                    break;
                case nameof(GameObject.Position):
                    target.Position = JsonSerializer.Deserialize<Vector3>(valueJson, options);
                    break;
                case nameof(GameObject.Rotation):
                    target.Rotation = JsonSerializer.Deserialize<Vector3>(valueJson, options);
                    break;
                case nameof(GameObject.Scale):
                    target.Scale = JsonSerializer.Deserialize<Vector3>(valueJson, options);
                    break;
                case nameof(GameObject.Enabled):
                    target.Enabled = JsonSerializer.Deserialize<bool>(valueJson, options);
                    break;
                case nameof(GameObject.Layer):
                    int layer = JsonSerializer.Deserialize<int>(valueJson, options);
                    if ((uint)layer < 32) target.Layer = layer;
                    break;
                case nameof(GameObject.MaterialSlots):
                    target.MaterialSlots = JsonSerializer.Deserialize<Dictionary<int,MaterialSlot>>(valueJson, options) ?? [];
                    break;
                case nameof(GameObject.Tint):
                    target.Tint = JsonSerializer.Deserialize<Vector4>(valueJson, options);
                    break;
                case nameof(GameObject.Roughness):
                    target.Roughness = JsonSerializer.Deserialize<float>(valueJson, options);
                    break;
                case nameof(GameObject.Metallic):
                    target.Metallic = JsonSerializer.Deserialize<float>(valueJson, options);
                    break;
                case nameof(GameObject.MaterialId):
                    target.MaterialId = JsonSerializer.Deserialize<string>(valueJson, options) ?? "";
                    break;
            }
        }
        catch (JsonException) { }
    }

    static void ApplyComponentProperty(Component component, string property, string valueJson, JsonSerializerOptions options)
    {
        var prop = component.GetType().GetProperty(property, BindingFlags.Public | BindingFlags.Instance);
        if (prop == null || prop.IsDefined(typeof(JsonIgnoreAttribute), true) || prop.Name == nameof(Component.ScriptId) || !prop.CanWrite || prop.SetMethod is not { IsPublic: true } || prop.GetIndexParameters().Length != 0)
            return;
        try
        {
            var value = JsonSerializer.Deserialize(valueJson, prop.PropertyType, options);
            prop.SetValue(component, value);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or TargetInvocationException) { }
    }

    public GameObject RefreshInstance(Scene target, GameObject old) => RefreshInstance(target, old, preserveOverrides: true);

    public GameObject RefreshInstance(Scene target, GameObject old, bool preserveOverrides)
    {
        if (!target.Objects.Contains(old) || old.PrefabId != Root.PrefabId || old.Source is World.Camera or World.Light)
            throw new InvalidOperationException("请选择此预制体的实例。");

        var copy = Clone();
        copy.Root.PrefabBaseline = Baseline;
        var oldById = IndexNodesById(old);
        var newNodesById = IndexNodesById(copy.Root);
        var prior = newNodesById.Where(p => oldById.ContainsKey(p.Key)).ToDictionary(p => p.Value, p => oldById[p.Key]);
        ScriptReferences.Remap(copy.Tree.Objects, copy.Root, old.ScriptId, prior);
        copy.Root.PrefabNodeId = old.PrefabNodeId;
        copy.Root.Parent = old.Parent;
        copy.Root.Name = old.Name;
        copy.Root.Enabled = old.Enabled;
        copy.Root.Position = old.Position;
        copy.Root.Rotation = old.Rotation;
        copy.Root.Scale = old.Scale;

        var keys = oldById.ToDictionary(p => p.Value, p => p.Key);
        var preservedAdded = new List<(GameObject AddedRoot, string ParentNodeId)>();
        var nestedOverrides = new List<(string NodeId, string PrefabId, PrefabOverrides Overrides)>();

        if (preserveOverrides)
        {
            // Collect user-added child subtrees (not originating from this prefab) and nested prefab overrides.
            void ScanOld(GameObject node, string currentTemplateId)
            {
                foreach (var child in node.Children.ToArray())
                {
                    if (keys.TryGetValue(child, out var key) && newNodesById.ContainsKey(key))
                    {
                        if (!string.IsNullOrEmpty(child.PrefabId) && child.PrefabOverrides is { IsEmpty: false } nested)
                            nestedOverrides.Add((key, child.PrefabId, nested.Clone()));
                        ScanOld(child, key);
                    }
                    else if (!keys.ContainsKey(child))
                    {
                        // User-added child on the instance: detach before old tree removal so it survives refresh.
                        child.Parent = null;
                        preservedAdded.Add((child, currentTemplateId));
                    }
                }
            }
            ScanOld(old, "");
        }

        // Child records can precede the root in legacy scenes.
        var subtree = target.DescendantsOf(old).ToHashSet();
        int at = target.Objects.TakeWhile(o => o != old).Count(o => !subtree.Contains(o));
        target.RemoveTree(old);
        target.Objects.InsertRange(at, copy.Tree.Objects);

        if (preserveOverrides)
        {
            if (old.PrefabOverrides is { IsEmpty: false } rootOverrides)
            {
                var clonedOverrides = rootOverrides.Clone();
                copy.Root.PrefabOverrides = clonedOverrides;
                ReconcileComponents(copy.Root, old, clonedOverrides);
                ApplyOverrides(target, copy.Root, clonedOverrides);
            }

            foreach (var (nodeId, prefabId, nested) in nestedOverrides)
            {
                if (newNodesById.TryGetValue(nodeId, out var nestedNode) && target.Objects.Contains(nestedNode))
                {
                    nestedNode.PrefabId = prefabId;
                    nestedNode.PrefabOverrides = nested;
                    ReconcileComponents(nestedNode, oldById[nodeId], nested);
                    ApplyOverrides(target, nestedNode, nested);
                }
            }

            foreach (var (addedRoot, parentNodeId) in preservedAdded)
            {
                var newParent = newNodesById.TryGetValue(parentNodeId, out var matched) && target.Objects.Contains(matched)
                    ? matched : copy.Root;
                addedRoot.Parent = newParent;
            }
        }

        target.NotifyStructureChanged();
        return copy.Root;
    }
}

/// <summary>The material is independent of the source mesh and embeds texture data.</summary>
public sealed record MaterialAsset(Vector4 Tint, float Metallic, float Roughness, Dictionary<int, MaterialSlot> Slots)
{
    static readonly JsonSerializerOptions Json = new() { IncludeFields = true };
    // Optional in .cgmat files saved before editable graphs were supported.
    public Dictionary<int, SurfaceGraph> Graphs { get; init; } = [];
    public Dictionary<int, TextureMap> OriginalAlbedo { get; init; } = [];

    public static MaterialAsset Create()
    {
        var graph = SurfaceGraph.Create();
        return new(Vector4.One, graph.Metallic, graph.Roughness, new() { [0] = graph.BuildSlot(null) })
            { Graphs = new() { [0] = graph } };
    }

    public static MaterialAsset Capture(GameObject obj)
    {
        var component = obj.Components.OfType<MaterialGraphComponent>().FirstOrDefault();
        return new(obj.Tint, obj.Metallic, obj.Roughness, obj.MaterialSlots.ToDictionary(x => x.Key, x => x.Value.Clone()))
        {
            Graphs = component?.Graphs.ToDictionary(x => x.Key, x => x.Value.Copy()) ?? [],
            OriginalAlbedo = component == null ? [] : new(component.OriginalAlbedo)
        };
    }

    public void Apply(GameObject obj, string id)
    {
        obj.MaterialId = id;
        obj.Tint = Tint; obj.Metallic = Metallic; obj.Roughness = Roughness;
        obj.MaterialSlots.Clear();
        foreach (var pair in Slots)
            if ((uint)pair.Key < obj.Meshes.Count) obj.MaterialSlots.Add(pair.Key, pair.Value.Clone());
        obj.Components.RemoveAll(c => c is MaterialGraphComponent);
        var graphs = Graphs.Where(p => (uint)p.Key < obj.Meshes.Count).ToDictionary(p => p.Key, p => p.Value.Copy());
        if (graphs.Count > 0) obj.Add(new MaterialGraphComponent { Graphs = graphs,
            OriginalAlbedo = OriginalAlbedo.Where(p => graphs.ContainsKey(p.Key)).ToDictionary() });
    }

    public void Save(string path)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = File.Create(temp))
                WriteTo(file);
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal void WriteTo(Stream file)
    {
        Validate();
        using var stream = new GZipStream(file, CompressionLevel.Fastest, leaveOpen: true);
        JsonSerializer.Serialize(stream, this, Json);
    }

    public static MaterialAsset Load(string path)
    {
        using var file = GameFiles.OpenRead(path);
        using var stream = new GZipStream(file, CompressionMode.Decompress);
        return ReadJson(stream);
    }

    internal static MaterialAsset ReadJson(Stream stream)
    {
        var result = JsonSerializer.Deserialize<MaterialAsset>(stream, Json);
        return result?.Validate() ?? throw new InvalidDataException("材质文件无效。");
    }

    MaterialAsset Validate()
    {
        if (Slots == null || Slots.Any(s => s.Key < 0 || s.Value == null
            || s.Value.Albedo?.Valid == false || s.Value.Normal?.Valid == false || s.Value.Orm?.Valid == false
            || s.Value.EmissionMap?.Valid == false || s.Value.GraphEmissionSource?.Original?.Valid == false
            || s.Value.GraphNormalSource?.Original?.Valid == false || s.Value.GraphOrmSource?.Original?.Valid == false))
            throw new InvalidDataException("材质文件无效。");
        foreach (var slot in Slots.Values){slot.Animation?.Validate();slot.Finish?.Validate();}
        if (Graphs == null || Graphs.Any(s => s.Key < 0 || s.Value == null)) throw new InvalidDataException("材质图无效。");
        if (OriginalAlbedo == null || OriginalAlbedo.Any(s => s.Key < 0 || s.Value?.Valid != true))
            throw new InvalidDataException("原始底色贴图无效。");
        foreach (var (index, graph) in Graphs)
        {
            graph.Validate();
            if (Slots.TryGetValue(index, out var slot))
                slot.Shader = graph.UsesShader ? graph.CompileShader() : null;
        }
        return this;
    }
}
