using System.Numerics;
using CuiGuang.Core;

internal static class ProjectTests
{
    static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    static void CheckAssetIndex(string scratch)
    {
        var db = ProjectDatabase.Create(Path.Combine(scratch, "Index"));
        string PathOf(string file) => Path.Combine(db.AssetRoot, file);
        string a = PathOf("a.obj"), b = PathOf("b.obj"), c = PathOf("c.obj"), d = PathOf("d.obj");
        File.WriteAllText(a, "a");
        File.WriteAllText(d, "d");
        var id = db.RefreshFile(a)!.Id;
        Check(db.At(d) == null && !File.Exists(d + ".meta"), "Single-file indexing touched another asset");
        Check(db.Refresh() && !db.Refresh() && db.Find(id)?.Path == a, "Index should stabilize after a scan");
        File.AppendAllText(a, "2");
        Check(db.RefreshFile(a)?.Size == 2 && db.Find(id) == db.At(a) && !db.Refresh(), "File update");
        File.Delete(a + ".meta");
        Check(db.RefreshFile(a)?.Id == id && File.Exists(a + ".meta"), "Restore missing sidecar");

        File.Move(a, b);
        File.Move(b, c);
        db.TrackExternalRenames([(a,b), (b,c)]);
        Check(db.Refresh() && db.Find(id)?.Path == c && !File.Exists(a + ".meta"), "Chained external rename");
        File.Move(c, b);
        File.Move(b, c);
        db.TrackExternalRenames([(c,b), (b,c)]);
        Check(!db.Refresh() && db.Find(id)?.Path == c, "Round trip rename");
        File.Move(c, b);
        File.Move(b, a);
        db.QueueExternalRename(c, b);
        db.QueueExternalRename(b, a);
        Check(db.RefreshFile(d) != null && db.Find(id)?.Path == a, "Save before watcher debounce lost GUID");
        File.Move(a, c);
        db.TrackExternalRenames([(a,c)]);
        db.Refresh();
        File.Move(c, b);
        File.Move(b, a);
        var other = Guid.NewGuid().ToString("N");
        File.WriteAllText(a + ".meta", "{\"Guid\":\"" + other + "\"}");
        db.TrackExternalRenames([(c,b), (b,a)]);
        Check(File.Exists(c + ".meta") && db.Refresh() && db.At(a)?.Id == other && db.Find(id) == null,
            "Preserve conflicting target metadata");

        File.Copy(a, b);
        File.Copy(a + ".meta", b + ".meta");
        Check(db.RefreshFile(b)!.Id != other && db.Find(other)?.Path == a, "Duplicate GUID lost its original owner");
        var stamp = File.GetLastWriteTimeUtc(a + ".meta");
        File.WriteAllText(a + ".meta", "{\"Guid\":\"" + id + "\"}");
        File.SetLastWriteTimeUtc(a + ".meta", stamp);
        Check(db.RefreshFile(a)?.Id == id && db.Find(other) == null && db.Find(id)?.Path == a,
            "An explicit file refresh must read the GUID even for a matching stamp");
        File.WriteAllText(a + ".meta", "invalid");
        Check(db.Refresh() && db.At(a) == null && db.Find(id) == null && File.ReadAllText(a + ".meta") == "invalid",
            "Invalid sidecar must not be replaced");
        File.Delete(d);
        Check(db.RefreshFile(d) == null && db.At(d) == null, "Deleted asset stayed indexed");
    }

    public static void Run()
    {
        string work = Path.GetFullPath("work");
        string scratch = Path.Combine(work, "project-check-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            CheckAssetIndex(scratch);
            var project = ProjectDatabase.Create(Path.Combine(scratch, "星港"));
            var models = project.Folder("Models");
            string src = Path.Combine(scratch, "test.obj");
            File.WriteAllText(src, "v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3");
            var item = project.Import(src, models);
            Check(Guid.TryParse(item.Id, out _) && File.Exists(item.Path + ".meta"), "Imported sidecar");
            var obj = ModelLoader.Load(item.Path);
            obj.AssetId = item.Id;
            var folder = project.CreateFolder(project.AssetRoot, "道具");
            var moved = project.Move(item, folder.Path, "模型.obj");
            Check(item.Id == moved.Id && File.Exists(src) && !File.Exists(item.Path), "Move leaves source file alone");
            var renamed = Path.Combine(folder.Path, "外部修改.obj");
            File.Move(moved.Path, renamed);
            project.TrackExternalRename(moved.Path, renamed);
            Check(project.Refresh() && project.At(renamed)?.Id == item.Id, "External rename");
            var duplicate = Path.Combine(folder.Path, "copy.obj");
            File.Copy(renamed, duplicate);
            File.Copy(renamed + ".meta", duplicate + ".meta");
            project.Refresh();
            Check(project.At(duplicate)?.Id != item.Id && project.At(renamed)?.Id == item.Id, "Duplicate GUID handling");
            var removed = project.Trash(folder);
            Check(project.Find(item.Id) == null && project.TrashEntries().Single() == removed, "Soft deletion");
            project = ProjectDatabase.Open(project.ProjectFile);
            Check(project.Restore(removed).Id == folder.Id && project.Find(item.Id)?.Path == renamed, "Folder recovery");
            bool escaped = false;
            try { project.Move(project.Find(item.Id)!, scratch); } catch (IOException) { escaped = true; }
            Check(escaped && File.Exists(renamed), "Reject path escape");

            File.WriteAllBytes(Path.Combine(scratch, "data.bin"), [1, 2, 3]);
            string json = Path.Combine(scratch, "portable.gltf");
            File.WriteAllText(json, """{"buffers":[{"uri":"data.bin","byteLength":3}]}""");
            var portable = project.Import(json, models);
            Check(File.ReadAllText(portable.Path).Contains("base64,AQID"), "Bundle local glTF dependencies");

            var scene = World.Create(false);
            var group = new GameObject("房屋") { Position = new(2, 3, 4) };
            obj.Components.Add(new RotateComponent());
            obj.Tint = new Vector4(.4f, .7f, .8f, 1);
            obj.MaterialSlots[0] = new() { Roughness = .37f, Albedo = new("小图", 1, 1, [255, 0, 128, 255]) };
            var materialPath = project.Destination(project.Folder("Materials"), "湖蓝.cgmat");
            MaterialAsset.Capture(obj).Save(materialPath);
            project.Refresh();
            var material = project.At(materialPath)!;
            var other = World.Primitive("球体");
            MaterialAsset.Load(materialPath).Apply(other, material.Id);
            Check(other.Tint == obj.Tint && other.MaterialSlots[0].Albedo?.Bgra[2] == 128 &&
                other.MaterialSlots[0] != obj.MaterialSlots[0] && other.MaterialId == material.Id, "Independent PBR material");
            scene.Objects.AddRange([obj, group]);
            scene.Reparent(obj, group, false);
            var prefabPath = project.Destination(project.Folder("Prefabs"), "房屋.prefab");
            PrefabAsset.Save(scene, group, prefabPath);
            project.Refresh();
            var template = PrefabAsset.Load(project.At(prefabPath)!);
            var target = World.Create(false);
            var instance = template.Instantiate(target);
            var child = target.ChildrenOf(instance).Single();
            Check(child.AssetId == item.Id && child.Components.Single() is RotateComponent
                && instance.PrefabId == project.At(prefabPath)?.Id, "Cross-scene prefab");
            var another = template.Instantiate(target, target.Objects[2]);
            var secondChild = target.ChildrenOf(another).Single();
            Check(child.Meshes[0] == secondChild.Meshes[0] && child != secondChild && child.Components[0] != secondChild.Components[0],
                "Instance ownership");
            instance.Position = new(7, 1, 3);
            child.Name = "未保存的修改";
            var fresh = template.RefreshInstance(target, instance);
            Check(fresh.Position == new Vector3(7, 1, 3) && target.ChildrenOf(fresh).Single().Name == obj.Name
                && !target.Objects.Contains(child), "Prefab refresh keeps pose");
            string file = project.Destination(project.Folder("Scenes"), "初始.cgs");
            SceneFile.Save(target, file);
            project.Refresh();
            project.RememberScene(file);
            var last = project.Move(project.At(file)!, project.AssetRoot, "更名.cgs");
            var reopened = ProjectDatabase.Open(project.Root);
            Check(reopened.LastScene()?.Id == last.Id && reopened.LastScene()?.Path == last.Path, "Remember scene by GUID");
            string backup = reopened.Backup(target);
            var restored = SceneFile.Load(reopened.Backups().First());
            Check(File.Exists(backup) && restored.Objects.Any(o => o.PrefabId == fresh.PrefabId)
                && restored.Objects.Any(o => o.AssetId == item.Id), "Backup and restore resource links");
        }
        finally
        {
            if (Path.GetDirectoryName(scratch) == work && Directory.Exists(scratch))
                Directory.Delete(scratch, true);
        }
    }
}
