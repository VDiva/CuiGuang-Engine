using System.IO.Compression;
using System.Numerics;
using System.Text.Json;

namespace CuiGuang.Core;

/// <summary>A reusable tree whose instances own their transforms and share immutable meshes.</summary>
public sealed class PrefabAsset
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
    }

    public static void Save(Scene scene, GameObject root, string path)
    {
        if (!scene.Objects.Contains(root) || root.Source is World.Camera or World.Light)
            throw new InvalidOperationException("请选择普通对象或对象组。");
        var members = scene.DescendantsOf(root).ToHashSet();
        members.Add(root);
        var copies = scene.Objects.Where(members.Contains).ToDictionary(o => o, o => o.Clone());
        var package = World.Create(false);
        package.Objects.RemoveAll(o => o.Source is not (World.Camera or World.Light));
        package.Name = root.Name;
        foreach (var (original, copy) in copies)
        {
            if (original == root)
            {
                copy.Position = Vector3.Zero;
                copy.PrefabId = "";
            }
            else copy.Parent = copies[original.Parent!];
            package.Objects.Add(copy);
        }
        SceneFile.Save(package, path);
    }

    public static PrefabAsset Load(ProjectAsset asset)
    {
        var tree = SceneFile.Load(asset.Path);
        tree.Objects.RemoveAll(o => o.Source is World.Camera or World.Light);
        var prefab = new PrefabAsset(tree);
        prefab.Root.PrefabId = asset.Id;
        return prefab;
    }

    public PrefabAsset Clone() => new(Tree.Clone());

    public GameObject Instantiate(Scene target, GameObject? parent = null)
    {
        if (parent != null && !target.Objects.Contains(parent)) throw new InvalidOperationException("父级不属于当前场景。");
        var copy = Clone();
        ScriptReferences.Remap(copy.Tree.Objects);
        copy.Root.Parent = parent;
        target.Objects.AddRange(copy.Tree.Objects);
        return copy.Root;
    }

    public GameObject RefreshInstance(Scene target, GameObject old)
    {
        if (!target.Objects.Contains(old) || old.PrefabId != Root.PrefabId || old.Source is World.Camera or World.Light)
            throw new InvalidOperationException("请选择此预制体的实例。");
        var copy = Clone();
        ScriptReferences.Remap(copy.Tree.Objects, copy.Root, old.ScriptId);
        copy.Root.Parent = old.Parent;
        copy.Root.Name = old.Name;
        copy.Root.Enabled = old.Enabled;
        copy.Root.Position = old.Position;
        copy.Root.Rotation = old.Rotation;
        copy.Root.Scale = old.Scale;
        // Child records can precede the root in legacy scenes.
        var subtree = target.DescendantsOf(old).ToHashSet();
        int at = target.Objects.TakeWhile(o => o != old).Count(o => !subtree.Contains(o));
        target.RemoveTree(old);
        target.Objects.InsertRange(at, copy.Tree.Objects);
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
        Validate();
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = File.Create(temp))
            using (var stream = new GZipStream(file, CompressionLevel.Fastest))
                JsonSerializer.Serialize(stream, this, Json);
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public static MaterialAsset Load(string path)
    {
        using var file = File.OpenRead(path);
        using var stream = new GZipStream(file, CompressionMode.Decompress);
        var result = JsonSerializer.Deserialize<MaterialAsset>(stream, Json);
        return result?.Validate() ?? throw new InvalidDataException("材质文件无效。");
    }

    MaterialAsset Validate()
    {
        if (Slots == null || Slots.Any(s => s.Key < 0 || s.Value == null
            || s.Value.Albedo?.Valid == false || s.Value.Normal?.Valid == false || s.Value.Orm?.Valid == false))
            throw new InvalidDataException("材质文件无效。");
        if (Graphs == null || Graphs.Any(s => s.Key < 0 || s.Value == null)) throw new InvalidDataException("材质图无效。");
        if (OriginalAlbedo == null || OriginalAlbedo.Any(s => s.Key < 0 || s.Value?.Valid != true))
            throw new InvalidDataException("原始底色贴图无效。");
        foreach (var graph in Graphs.Values) graph.Validate();
        return this;
    }
}
