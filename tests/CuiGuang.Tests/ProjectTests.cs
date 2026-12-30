using System.Numerics;
using CuiGuang.Core;

internal static class ProjectTests
{
    static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    public static void Run()
    {
        string work = Path.GetFullPath("work");
        string scratch = Path.Combine(work, "project-check-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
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
