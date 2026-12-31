using System.Text.Json;
using System.Security.Cryptography;
using System.Windows.Interop;
using System.Windows.Threading;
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
    internal int[] RefreshLinkedAssets(IEnumerable<string> paths, bool force=false)
    {
        if (ProjectRoot.Length == 0) return [];
        var incoming = paths.Where(LinkedAssetWatcher.Supports).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (incoming.Count == 0) return [];
        var db = ResourceDatabase();
        IndexOwners(db);
        // glTF buffers and textures can be saved without touching the parent file.
        // Parse the dependency list lazily and invalidate it on the next glTF save.
        string[] Dependencies(ProjectAsset model)
        {
            if (modelDependencies.TryGetValue(model.Id,out var known)) return known;
            Verify(model);
            return modelDependencies[model.Id] = Runtime.RuntimeAssets.GltfReferences(model.Path)
                .Select(p => ProjectDatabase.Inside(db.AssetRoot,p)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }
        if (incoming.Any(LinkedAssetWatcher.IsModelDependency))
        {
            foreach (var id in linkedOwners.Keys)
            {
                if (db.Find(id) is not { Extension: ".gltf" } model || incoming.Contains(model.Path)) continue;
                try { if (Dependencies(model).Any(incoming.Contains)) incoming.Add(model.Path); }
                catch (Exception e) when (e is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
                { /* An unrelated malformed model must not prevent refreshing other assets. */ }
            }
            incoming.RemoveWhere(LinkedAssetWatcher.IsModelDependency);
        }
        var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var stamps = new Dictionary<string,byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in incoming.Select(db.At).OfType<ProjectAsset>())
        {
            if (file.IsFolder || (!linkedOwners.ContainsKey(file.Id) && !(file.Extension==".cgmat" && instanceIds.Count>0))) continue;
            Verify(file);
            using var stream = File.OpenRead(file.Path);
            var stamp = SHA256.HashData(stream);
            if (file.Extension == ".gltf")
            {
                modelDependencies.Remove(file.Id);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                hash.AppendData(stamp);
                foreach (var path in Dependencies(file))
                {
                    using var dependency = File.OpenRead(path);
                    hash.AppendData(SHA256.HashData(dependency));
                }
                stamp = hash.GetHashAndReset();
            }
            if (!force && syncedFiles.TryGetValue(file.Id, out var last) && last.AsSpan().SequenceEqual(stamp)) continue;
            stamps[file.Id]=stamp;
            changed.Add(file.Id);
        }
        if (changed.Count==0) return [];

        void Verify(ProjectAsset asset)
        {
            var path = ProjectDatabase.Inside(db.AssetRoot, asset.Path);
            if (!File.Exists(path) || ResourceFiles.ReadId(path) != asset.Id)
                throw new IOException($"资源已移走或标识发生变化，保留场景中的数据 · {asset.Name}");
        }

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
        foreach (var (asset, ids) in jobs)
        {
            Verify(asset);
            MaterialAsset? material = null;
            var model = asset.IsModel ? ModelLoader.Load(asset.Path) : null;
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
                if (model != null) ReimportModel(target, model);
                else if (material != null) material.Apply(target, asset.Id);
                else if (asset.Extension == ".cgfx") ParticleAsset.Apply(asset.Path, target);
                else SceneAssetApplication.Apply(next, asset, target);
            }
        }
        Commit(Capture(false));
        Scene = next;
        indexedScene=new(Scene); indexedRevision=revision;
        foreach (var (id,stamp) in stamps) syncedFiles[id]=stamp;
        return jobs.Values.SelectMany(ids => ids).Distinct().ToArray();
    }

    // Preserve the object, script references and any per-instance material edits.
    // Motion/controller clip indices must still address the same clips.
    static void ReimportModel(GameObject target, GameObject source)
    {
        var previous = target.ImportedModel!;
        var motion = target.GetComponent<AnimatorComponent>();
        var updated = source.GetComponent<AnimatorComponent>();
        if (motion != null && previous.Motion != null && ReferenceEquals(motion.Data,previous.Motion))
        {
            if (updated == null || !updated.Clips.Take(motion.Clips.Length).SequenceEqual(motion.Clips))
                throw new InvalidDataException($"动画片段已删除或调序，请检查控制器后手动导入 · {target.Name}");
            motion.Data = updated.Data;
        }
        else if (motion == null && previous.Motion == null && updated != null)
            target.Components.Add(updated.Clone());

        if (target.MaterialId.Length == 0)
        {
            // Copy only fields that still match the previous import. Texture
            // maps and immutable surface descriptions are shared by clones.
            var properties = typeof(MaterialSlot).GetProperties()
                .Where(p=>p.CanRead && p.SetMethod?.IsPublic == true).ToArray();
            foreach (var (index, incoming) in source.MaterialSlots)
            {
                if (!target.MaterialSlots.TryGetValue(index,out var local))
                {
                    if (!previous.Slots.ContainsKey(index)) target.MaterialSlots[index] = incoming.Clone();
                    continue;
                }
                if (!previous.Slots.TryGetValue(index,out var original)) continue;
                foreach (var property in properties)
                    if (Equals(property.GetValue(local),property.GetValue(original)))
                        property.SetValue(local,property.GetValue(incoming));
            }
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
                var ids = doc.RefreshLinkedAssets(paths, manualUpdate);
                if (ids.Length == 0)
                {
                    if (request.TryGetProperty("manual", out var manual) && manual.GetBoolean())
                        Reply(new { kind = "log", message = "当前场景没有引用这项资源的对象。" });
                    return;
                }
                var selected = multi?.Select(o => scene!.Objects.IndexOf(o)).Where(i => i >= 0).ToArray();
                Bind(doc.Scene);
                multi = selected?.Select(i => doc.Scene.Objects[i]).ToArray();
                Reply(doc.NodeUpdatedMessage(ids, background:true, message:
                    $"已同步 {ids.Length} 个关联对象    ·    Ctrl+Z 撤销    ·    Ctrl+S 保存场景"));
            }
            catch (Exception ex)
            {
                Reply(new { kind = "syncWarning", message = "资源同步失败，保留当前场景 · " + ex.GetBaseException().Message });
            }
        }

        void ShowReferences(string path)
        {
            if (doc.ProjectRoot.Length == 0) throw new InvalidOperationException("请先打开项目。");
            var snapshot = new ReferenceSnapshot(doc.ProjectRoot, doc.FilePath, doc.Scene.Clone());
            var owner = SettingsHost.OwnerOf(hwnd);
            var thread = new Thread(() =>
            {
                try
                {
                    var window = new ReferenceExplorer(snapshot, path);
                    if (owner != 0) new WindowInteropHelper(window).Owner = owner;
                    window.ShowDialog();
                }
                catch (Exception ex) { Reply(new { kind = "log", message = "无法打开引用关系图 · " + ex.GetBaseException().Message }); }
                finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
            }) { IsBackground = true, Name = "Asset reference viewer" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }
    }
}
