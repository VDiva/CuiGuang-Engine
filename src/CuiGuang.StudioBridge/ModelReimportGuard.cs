using CuiGuang.Core;
using CuiGuang.StudioBridge.Modeling;
using SharpGLTF.Schema2;

namespace CuiGuang.StudioBridge;

internal sealed partial class StudioDocument
{
    // DescribeNode runs once for every instance, so use the existing project
    // index here. Verify the receipt and bytes before rebinding an instance.
    internal string? SceneModelSource(GameObject node)
    {
        var db = projectDb ?? directAssets;
        if (node.ImportedModel == null || db?.Find(node.AssetId) is not { IsModel: true } asset) return null;
        if (asset.Extension == ".glb" && string.Equals(Path.GetDirectoryName(asset.Path),
                Path.Combine(db.AssetRoot,"Auto","ModelImports"), StringComparison.OrdinalIgnoreCase) &&
            Guid.TryParseExact(Path.GetFileNameWithoutExtension(asset.Path),"N",out var guid))
            return db.Find(guid.ToString("N")) is { Extension: ".cgmodel" or ".fbx" or ".gltf" or ".glb" } author
                ? author.Path : null;
        return asset.Path;
    }

    void MakeVariant(string path, int? index)
    {
        var db = ResourceDatabase();
        GameObject? owner = null;
        if (index is int id)
        {
            if ((uint)id >= Scene.Objects.Count || !string.Equals(SceneModelSource(Scene.Objects[id]),path,
                StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("选中的实例已改变。");
            owner = Scene.Objects[id];
            if (owner.ImportedModel == null || !owner.Meshes.SequenceEqual(owner.ImportedModel.Meshes))
                throw new InvalidOperationException("该实例有独立的网格修改，无法直接切换工程。");
        }
        var clone = ModelImports.Variant(db,path,owner?.AssetId);
        if (owner != null)
        {
            var runtime = PublishModel(db,clone);
            // Bytes match the current import. Change only the asset link, so
            // overrides, controller state and object references stay intact.
            Commit(Capture(true));
            owner.AssetId = runtime.Id;
            Selected = index!.Value;
        }
        createdAsset = clone.Path;
    }

    // A generated model can be referenced by multiple scene instances. Test
    // the new contents against all of them before replacing the runtime file.
    ProjectAsset PublishModel(ProjectDatabase db, ProjectAsset source,
        IDictionary<string,GameObject>? checkedModels = null, PreparedLink? ready = null) =>
        ModelImports.Publish(db, source, (previous, candidate) =>
        {
            var owners = Scene.Objects.Where(o => o.AssetId == previous.Id &&
                o.ImportedModel is { } baseline && o.Meshes.SequenceEqual(baseline.Meshes)).ToArray();
            if (owners.Length == 0) return;
            var replacement = ready?.Item ?? ModelLoader.Load(candidate);
            bool shared = MotionLink.ForModel(ProjectRoot,source.Path) != null;
            var sockets = new Lazy<string?[]>(() => JointTable(null,candidate));
            foreach (var owner in owners)
            {
                GuardSlots(owner,replacement,sockets);
                ReimportModel(owner.Clone(),replacement,shared);
            }
            if (checkedModels != null) checkedModels[previous.Id] = replacement;
        }, ready);

    static string?[] JointTable(string? root, string path)
    {
        if (Path.GetExtension(path).Equals(".obj",StringComparison.OrdinalIgnoreCase)) return [];
        var model = ModelInspection.LoadAnimationSource(root,path);
        var joints = model.LogicalSkins.SelectMany(s => s.Joints).ToHashSet();
        return Node.Flatten(model.DefaultScene ?? model.LogicalScenes.First())
            .Select(n => joints.Contains(n) ? n.Name ?? "" : null).ToArray();
    }

    // Compiled shaders are rebuilt from their graph after a scene reload.
    // Compare the editable graph separately and compare buffers by content.
    static readonly System.Reflection.PropertyInfo[] ImportedSlotProperties = typeof(MaterialSlot).GetProperties()
        .Where(p => p.CanRead && p.SetMethod?.IsPublic == true && p.Name != nameof(MaterialSlot.Shader)).ToArray();
    static bool SameSlotValue(object? value, object? baseline) => Equals(value, baseline) || (value, baseline) switch
    {
        (TextureMap a, TextureMap b) => SceneFile.SameMap(a,b),
        (MaterialFinish a, MaterialFinish b) => a with { Height = b.Height } == b && SceneFile.SameMap(a.Height,b.Height),
        (System.Numerics.Vector2[] a, System.Numerics.Vector2[] b) => a.AsSpan().SequenceEqual(b),
        _ => false
    };
    static bool SameImportedSlot(MaterialSlot slot, MaterialSlot baseline) =>
        ImportedSlotProperties.All(p => SameSlotValue(p.GetValue(slot),p.GetValue(baseline)));

    static void GuardSlots(GameObject owner, GameObject incoming, Lazy<string?[]> sockets)
    {
        foreach (var child in owner.Children)
        {
            if (child.GetComponent<BoneAttachmentComponent>() is not { } socket) continue;
            var table = sockets.Value;
            if ((uint)socket.NodeIndex < table.Length && table[socket.NodeIndex] == socket.Bone) continue;
            var matches = table.Index().Where(pair => pair.Item == socket.Bone).Take(2).ToArray();
            if (string.IsNullOrEmpty(socket.Bone) || matches.Length != 1)
                throw new InvalidDataException($"无法重新匹配骨骼挂点 {owner.Name} / {child.Name}，请先确认骨骼名称和层级。");
        }
        if (owner.ImportedModel is not { } original) return;
        foreach (var (index,slot) in owner.MaterialSlots)
        {
            if ((uint)index >= original.Meshes.Length) continue;
            string before = original.Meshes[index].Material.Name;
            if (index < incoming.Meshes.Count &&
                (incoming.Meshes[index].Material.Name == before || !incoming.Meshes.Any(m => m.Material.Name == before)))
                continue;
            if (owner.MaterialId == "" && original.Slots.TryGetValue(index,out var baseline) &&
                SameImportedSlot(slot, baseline) && SceneFile.SameModelGraph(
                    owner.GetComponent<MaterialGraphComponent>(), original.Graphs, index)) continue;
            throw new InvalidDataException($"已编辑的材质槽被移除或换序 · {owner.Name} / {before}。请核对源模型。");
        }
    }
}
