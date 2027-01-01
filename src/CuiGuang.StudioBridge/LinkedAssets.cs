using System.Text.Json;
using CuiGuang.Core;
using CuiGuang.Editor;

namespace CuiGuang.StudioBridge;

internal sealed partial class StudioDocument
{
    // Rebuild after a document change, including undo and edits to a link. Repeated
    // saves in a resource editor can then look up owners without scanning the scene.
    readonly Dictionary<string,List<int>> linkedOwners = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> instanceIds = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string,byte[]> syncedFiles = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string,string[]> modelDependencies = new(StringComparer.OrdinalIgnoreCase);
    WeakReference<Scene>? indexedScene;
    long indexedRevision;
    void IndexOwners(ProjectDatabase db)
    {
        if (indexedRevision==revision && indexedScene!=null && indexedScene.TryGetTarget(out var cached) && cached==Scene) return;
        linkedOwners.Clear(); instanceIds.Clear(); syncedFiles.Clear(); modelDependencies.Clear();
        for (int i=0;i<Scene.Objects.Count;i++)
        {
            var obj=Scene.Objects[i];
            void Add(string key)
            {
                if (!linkedOwners.TryGetValue(key,out var owners)) linkedOwners[key]=owners=[];
                owners.Add(i);
            }
            if (obj.ImportedModel is { } source && obj.Meshes.SequenceEqual(source.Meshes) &&
                db.Find(obj.AssetId) is { IsModel: true }) Add(obj.AssetId);
            if (obj.GetComponent<AnimatorComponent>()?.MotionLibrary is { } library && library.Asset != obj.AssetId)
                Add(library.Asset);
            if (db.Find(obj.MaterialId) is {Extension: ".cgmi" or ".cgmat"} material)
            {
                Add(material.Id);
                if(material.Extension==".cgmi") instanceIds.Add(material.Id);
            }
            foreach (var (type,key) in obj.AssetLinks)
                if(type is not (".cgmat" or ".cgmi") && db.Find(key)?.Extension==type) Add(key);
        }
        indexedScene=new(Scene); indexedRevision=revision;
    }

    // Only updates whose target set can be determined from a stable link are
    // eligible. In particular, never regenerate a world or replace prefab trees.
    HashSet<string> LinkedPaths(IEnumerable<string> paths)
    {
        if (ProjectRoot.Length == 0) return [];
        var incoming = paths.Where(LinkedAssetWatcher.Supports).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (incoming.Count == 0) return [];
        var db = ResourceDatabase();
        // A Rig link can be created before Studio's first directory notification
        // for its model and controller. Include their GUIDs on first edit.
        foreach (var path in incoming)
            if (Path.GetExtension(path).ToLowerInvariant() is ".cgstate" or ".glb" or ".cganim" or ".gltf" or ".fbx" or ".cgmodel" && db.At(path) == null &&
                File.Exists(path) && ResourceFiles.ReadId(ProjectDatabase.Inside(db.AssetRoot, path)) != null &&
                db.RefreshFile(path) != null) indexedScene = null;
        IndexOwners(db);
        // glTF buffers and textures can be saved without touching the parent file.
        // Parse the dependency list lazily and invalidate it on the next glTF save.
        string[] Dependencies(ProjectAsset model)
        {
            if (modelDependencies.TryGetValue(model.Id,out var known)) return known;
            VerifyLinked(db, model);
            return modelDependencies[model.Id] = Runtime.RuntimeAssets.GltfReferences(model.Path)
                .Select(p => ProjectDatabase.Inside(db.AssetRoot,p)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }
        if (incoming.Any(LinkedAssetWatcher.IsModelDependency))
        {
            foreach (var id in linkedOwners.Keys)
            {
                // Auto/ModelImports/<authoring GUID>.glb embeds all textures.
                // Consult the import receipt for dependencies of its source.
                if (db.Find(id) is { Extension: ".glb" } generated &&
                    Guid.TryParseExact(Path.GetFileNameWithoutExtension(generated.Path), "N", out var guid) &&
                    db.Find(guid.ToString("N")) is { } authoring && !incoming.Contains(authoring.Path))
                {
                    try
                    {
                        if (Modeling.ModelImports.Published(db, authoring)?.Id == id &&
                            Modeling.ModelImports.InputsOf(db, authoring).Any(incoming.Contains)) incoming.Add(authoring.Path);
                    }
                    catch (Exception e) when (e is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
                    { /* An unrelated model must not block this refresh. */ }
                }
                if (db.Find(id) is not { Extension: ".gltf" } model || incoming.Contains(model.Path)) continue;
                try { if (Dependencies(model).Any(incoming.Contains)) incoming.Add(model.Path); }
                catch (Exception e) when (e is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
                { /* An unrelated malformed model must not prevent refreshing other assets. */ }
            }
            incoming.RemoveWhere(LinkedAssetWatcher.IsModelDependency);
        }
        return incoming;
    }

    static void VerifyLinked(ProjectDatabase db, ProjectAsset asset)
    {
        var path = ProjectDatabase.Inside(db.AssetRoot, asset.Path);
        if (!File.Exists(path) || ResourceFiles.ReadId(path) != asset.Id)
            throw new IOException($"资源已移走或标识发生变化，保留场景中的数据 · {asset.Name}");
    }

    internal int[] RefreshLinkedAssets(IEnumerable<string> paths, bool force=false) =>
        ApplyLinkedAssets(LinkedPaths(paths), force, null);

    internal int[] ApplyLinkedAssets(HashSet<string> incoming, bool force, PreparedLinks? prepared)
    {
        if (incoming.Count == 0) return [];
        var db = ResourceDatabase();
        if (prepared != null && !prepared.Current(db))
            throw new IOException("读取过程中模型或依赖已改变，未更新场景。");
        var checkedModels = new Dictionary<string,GameObject>();
        var readyStamps = new Dictionary<string,byte[]>();
        if (prepared != null)
        {
            foreach (var (id, model) in prepared.Models)
            {
                readyStamps[id] = model.Stamp;
                if (model.Source.Extension == ".gltf") modelDependencies[id] = model.Dependencies;
                if (!model.Cooked && model.Item != null) checkedModels[id] = model.Item;
            }
        }
        foreach (var source in incoming.Select(db.At).OfType<ProjectAsset>()
            .Where(a => a.Extension is ".fbx" or ".gltf" or ".glb" or ".cgmodel").ToArray())
        {
            if (Modeling.ModelImports.Published(db, source) is not { } runtime || !linkedOwners.ContainsKey(runtime.Id))
                continue;
            Verify(source);
            var cached = prepared?.Models.GetValueOrDefault(source.Id);
            var published = PublishModel(db, source, checkedModels, cached);
            incoming.Add(published.Path);
            if (cached is { Cooked:true, Item:not null })
            {
                checkedModels[published.Id] = cached.Item;
                readyStamps[published.Id] = cached.RuntimeStamp;
            }
        }
        var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var stamps = new Dictionary<string,byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in incoming.Select(db.At).OfType<ProjectAsset>())
        {
            if (file.IsFolder || (!linkedOwners.ContainsKey(file.Id) && !(file.Extension==".cgmat" && instanceIds.Count>0))) continue;
            Verify(file);
            if (!readyStamps.TryGetValue(file.Id, out var stamp))
            {
                var inputs = LinkedInputs(db.AssetRoot, file);
                if (file.Extension == ".gltf") modelDependencies[file.Id] = inputs;
                stamp = LinkedStamp(file, inputs);
            }
            if (!force && syncedFiles.TryGetValue(file.Id, out var last) && last.AsSpan().SequenceEqual(stamp)) continue;
            stamps[file.Id]=stamp;
            changed.Add(file.Id);
        }
        if (changed.Count==0) return [];

        void Verify(ProjectAsset asset) => VerifyLinked(db, asset);

        var jobs = new Dictionary<ProjectAsset,List<int>>();
        bool NeedsMaterial(ProjectAsset asset)
        {
            if (changed.Contains(asset.Id)) return true;
            if (asset.Extension != ".cgmi") return false;
            try
            {
                Verify(asset);
                return changed.Contains(MaterialInstanceAsset.Load(asset.Path).ParentId);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
            {
                // An unrelated, unavailable instance cannot block edits to another material.
                return false;
            }
        }

        foreach (var key in changed)
            if (linkedOwners.TryGetValue(key,out var owners) && db.Find(key) is {} entry) jobs[entry]=owners;
        if (changed.Any(id=>db.Find(id)?.Extension==".cgmat"))
            foreach (var key in instanceIds)
                if (db.Find(key) is {} instance && NeedsMaterial(instance)) jobs[instance]=linkedOwners[key];
        if (jobs.Count == 0) return [];

        // Work on a copy until every affected object has passed validation.
        // A truncated write or an incompatible animation leaves history untouched.
        // Carry the editor-only identity map across a sync just as undo/redo do.
        var next = Capture(true).Scene;
        bool rebound = false;
        foreach (var (asset, ids) in jobs)
        {
            Verify(asset);
            MaterialAsset? material = null;
            // Applying geometry settings for the first time also moves
            // existing linked instances to the cooked model. Their per-object
            // transforms, colliders and material overrides remain untouched.
            var cached = prepared?.Models.GetValueOrDefault(asset.Id);
            var runtime = asset.Extension is ".glb" or ".gltf" && Modeling.ModelImports.Read(ProjectRoot, asset.Path).Geometry
                ? PublishModel(db,asset,checkedModels,cached) : asset;
            if (runtime.Id != asset.Id)
                stamps[runtime.Id] = cached?.RuntimeStamp ?? FileDigest(runtime.Path);
            if (runtime != asset && cached is { Cooked:true, Item:not null }) checkedModels[runtime.Id] = cached.Item;
            var model = runtime.IsModel && ids.Any(i => next.Objects[i].AssetId == asset.Id)
                ? checkedModels.GetValueOrDefault(runtime.Id) ?? ModelLoader.Load(runtime.Path) : null;
            var joints = new Lazy<string?[]>(() => JointTable(ProjectRoot,runtime.Path));
            var linked = model == null ? null : Modeling.MotionLink.ForModel(ProjectRoot,asset.Path);
            var shared = linked != null;
            if (asset.Extension == ".cgmat") material = MaterialAsset.Load(asset.Path);
            if (asset.Extension == ".cgmi")
            {
                var instance = MaterialInstanceAsset.Load(asset.Path);
                if (instance.ParentId.Length != 0 && db.Find(instance.ParentId) is { } parent) Verify(parent);
                material = instance.Resolve(db);
            }
            foreach (int i in ids)
            {
                var target = next.Objects[i];
                var animator = target.GetComponent<AnimatorComponent>();
                if (animator?.MotionLibrary is { } direct && direct.Asset == asset.Id)
                {
                    // Motion-only FBX/GLB assets need no meshes. Only replace
                    // the borrowed curves, retaining the target and its state.
                    animator.UseMotionLibrary(direct,MotionLibrary.Read(asset.Path));
                    continue;
                }
                if (model != null)
                {
                    var reference = animator?.MotionLibrary;
                    GuardSlots(target,model,joints);
                    ReimportModel(target, model, shared);
                    rebound |= target.AssetId != runtime.Id;
                    target.AssetId = runtime.Id;
                    if (reference != null)
                    {
                        animator!.Data = model.GetComponent<AnimatorComponent>()?.Data ?? MotionLibrary.Read(runtime.Path);
                        if (db.Find(reference.Asset) is not { } origin) throw new InvalidDataException("找不到引用的动作文件。");
                        animator.UseMotionLibrary(reference, MotionLibrary.Read(origin.Path));
                    }
                    else if (linked?.Direct != null) Modeling.MotionLink.ApplyController(ProjectRoot,asset.Path,target);
                    if (shared && target.AssetLinks.TryGetValue(".cgstate", out var controller) &&
                        db.Find(controller) is { } state)
                        Modeling.MotionLink.ApplyController(ProjectRoot, asset.Path, target, state);
                }
                else if (material != null) material.Apply(target, asset.Id);
                else if (asset.Extension == ".cgfx") ParticleAsset.Apply(asset.Path, target);
                else if (asset.Extension != ".cgstate" ||
                    !Modeling.MotionLink.ApplyController(ProjectRoot, db.Find(target.AssetId)?.Path, target, asset))
                    SceneAssetApplication.Apply(next, asset, target);
            }
        }
        Commit(Capture(false));
        Scene = next;
        // First-time cooking changes the owner key from the authoring file
        // to a generated GLB. Rebuild the reverse map before the next event.
        if (rebound) IndexOwners(db);
        else { indexedScene=new(Scene); indexedRevision=revision; }
        foreach (var (id,stamp) in stamps) syncedFiles[id]=stamp;
        return jobs.Values.SelectMany(ids => ids).Distinct().ToArray();
    }

    // Preserve the object, script references and any per-instance material edits.
    // Motion/controller clip indices must still address the same clips.
    static void ReimportModel(GameObject target, GameObject source, bool shared)
    {
        var previous = target.ImportedModel!;
        var motion = target.GetComponent<AnimatorComponent>();
        var updated = source.GetComponent<AnimatorComponent>();
        if (motion is { MotionLibrary: null } && previous.Motion != null && ReferenceEquals(motion.Data,previous.Motion))
        {
            // Display labels include duration. A refreshed shared take can change
            // length while still referring to the same controller state.
            static IEnumerable<string?> Names(AnimatorComponent a) =>
                SharpGLTF.Schema2.ModelRoot.ParseGLB(a.Data).LogicalAnimations.Select(c => c.Name);
            if (updated == null || !updated.Clips.Take(motion.Clips.Length).SequenceEqual(motion.Clips)
                && !(shared && Names(updated).Take(motion.Clips.Length).SequenceEqual(Names(motion))))
                throw new InvalidDataException($"动画片段已删除或调序，请检查控制器后手动导入 · {target.Name}");
            motion.Data = updated.Data;
        }
        else if (motion == null && previous.Motion == null && updated != null)
            target.Components.Add(updated.Clone());

        if (target.MaterialId.Length == 0)
        {
            // Graphs own their generated shader, source maps and baked maps.
            // Never mix a locally edited graph with another graph's output.
            var localGraphs = target.GetComponent<MaterialGraphComponent>();
            var incomingGraphs = source.GetComponent<MaterialGraphComponent>();
            foreach (int index in source.MaterialSlots.Keys.Union(previous.Slots.Keys))
            {
                if (!SceneFile.SameModelGraph(localGraphs, previous.Graphs, index)) continue;
                var local = target.MaterialSlots.GetValueOrDefault(index);
                var original = previous.Slots.GetValueOrDefault(index);
                if ((local == null) != (original == null)) continue;
                if (source.MaterialSlots.TryGetValue(index,out var incoming))
                {
                    // Start from the new slot to retain its internal graph
                    // sources, then restore only the instance's own edits.
                    var merged = incoming.Clone();
                    if (local != null)
                        foreach (var property in ImportedSlotProperties)
                        {
                            var value = property.GetValue(local);
                            if (!SameSlotValue(value,property.GetValue(original))) property.SetValue(merged,value);
                        }
                    target.MaterialSlots[index] = merged;
                }
                else if (local != null && SameImportedSlot(local,original!))
                    target.MaterialSlots.Remove(index);
                else continue;

                localGraphs?.Graphs.Remove(index);
                localGraphs?.OriginalAlbedo.Remove(index);
                if (incomingGraphs != null && (incomingGraphs.Graphs.ContainsKey(index) || incomingGraphs.OriginalAlbedo.ContainsKey(index)))
                {
                    localGraphs ??= target.Add(new MaterialGraphComponent());
                    if (incomingGraphs.Graphs.TryGetValue(index,out var graph)) localGraphs.Graphs[index] = graph.Copy();
                    if (incomingGraphs.OriginalAlbedo.TryGetValue(index,out var originalMap))
                        localGraphs.OriginalAlbedo[index] = originalMap;
                }
            }
            if (localGraphs is { Graphs.Count: 0, OriginalAlbedo.Count: 0 } && previous.Graphs != null)
                target.Components.Remove(localGraphs);
        }
        target.Meshes.Clear();
        target.Meshes.AddRange(source.Meshes);
        target.ImportedModel = source.ImportedModel;
    }
}

static partial class Program
{
    sealed partial class Viewport
    {
        LinkedAssetWatcher? linkedFiles;

        void WatchLinkedAssets()
        {
            CancelLinkedRead();
            linkedFiles?.Dispose();
            linkedFiles = null;
            var root = doc.ProjectRoot;
            if (root.Length == 0) return;
            try
            {
                bool syncUi = doc.ExplicitProject;
                linkedFiles = new LinkedAssetWatcher(root, (paths, structural, renames) =>
                {
                    Reply(new { kind = "linkedFiles", root, paths, structural, renames });
                    if (!syncUi) return;
                    try
                    {
                        int count = LinkedAssetWatcher.SyncUiChanges(root, paths, structural);
                        if (count > 0)
                            Reply(new { kind = "log", message = $"已自动更新 {count} 个 UI 窗口的绑定。" });
                    }
                    catch (Exception ex)
                    {
                        Reply(new { kind = "syncWarning", message = "UI 绑定未更新 · " + ex.GetBaseException().Message });
                    }
                });
                if (syncUi) linkedFiles.WatchMotionLinks((message, warning) =>
                    Reply(new { kind = warning ? "syncWarning" : "log", message }));
            }
            catch (Exception e)
            {
                Reply(new { kind = "log", message = "无法监听项目资源 · " + e.GetBaseException().Message });
            }
        }

        void UpdateLinkedAssets(JsonElement request)
        {
            if (request.GetProperty("root").GetString() != doc.ProjectRoot || session != null) return;
            try
            {
                var paths = request.GetProperty("paths").Deserialize<string[]>() ?? [];
                bool manualUpdate=request.TryGetProperty("manual",out var flag) && flag.GetBoolean();
                QueueLinkedRead(paths,manualUpdate);
            }
            catch (Exception ex)
            {
                Reply(new { kind = "syncWarning", message = "资源同步失败，保留当前场景 · " + ex.GetBaseException().Message });
            }
        }

        void CommitLinkedAssets(HashSet<string> incoming,bool manualUpdate,StudioDocument.PreparedLinks? prepared)
        {
            var ids = doc.ApplyLinkedAssets(incoming,manualUpdate,prepared);
            if (ids.Length == 0)
            {
                if (manualUpdate)
                    Reply(new { kind = "log", message = "当前场景没有引用这项资源的对象。" });
                return;
            }
            var selected = multi?.Select(o => scene!.Objects.IndexOf(o)).Where(i => i >= 0).ToArray();
            Bind(doc.Scene);
            dirty = auxDirty = true;
            multi = selected?.Select(i => doc.Scene.Objects[i]).ToArray();
            Reply(doc.NodeUpdatedMessage(ids, background:true, message:
                $"已同步 {ids.Length} 个关联对象    ·    Ctrl+Z 撤销    ·    Ctrl+S 保存场景"));
        }

        void ShowReferences(string path)
        {
            if (doc.ProjectRoot.Length == 0) throw new InvalidOperationException("请先打开项目。");
            var snapshot = new ReferenceSnapshot(doc.ProjectRoot, doc.FilePath, doc.Scene.Clone());
            tools.ShowReferences(snapshot,path,
                reason => Reply(new { kind = "log", message = "无法打开引用关系图 · " + reason }));
        }
    }
}
