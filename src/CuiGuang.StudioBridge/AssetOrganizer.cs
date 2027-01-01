using System.Text.Json;
using CuiGuang.Core;
using CuiGuang.Runtime;

namespace CuiGuang.StudioBridge;

internal sealed partial class StudioDocument
{
    internal void TrackAssetRenames(JsonElement data)
    {
        if (ProjectRoot.Length == 0 || data.GetProperty("root").GetString() != ProjectRoot) return;
        var db = projectDb ?? directAssets;
        if (db == null) return;
        db.TrackExternalRenames(data.GetProperty("renames").EnumerateArray()
            .Select(pair => (pair[0].GetString()!, pair[1].GetString()!)));
        db.Refresh();
    }

    internal object OrganizeAsset(JsonElement data,nint hwnd=0)
    {
        string Get(string key) => data.TryGetProperty(key, out var value) ? value.GetString() ?? "" : "";
        if (ProjectRoot.Length == 0 || !string.Equals(Get("root"), ProjectRoot, StringComparison.OrdinalIgnoreCase))
            throw new IOException("项目已经切换，请重新选择资源。");
        var db = ResourceDatabase();
        string action = Get("action");
        if(hwnd!=0 && action is ("rename" or "move") && diskVersion.HasValue && Stamp(FilePath)!=diskVersion)
            throw new IOException("当前场景已在磁盘变化，请先处理场景差异。");
        db.Refresh();
        var result = AssetOrganizer.Apply(db, Scene, FilePath, action, Get("path"), Get("folder"), Get("name"), Get("guid"),
            hwnd==0 ? null : text=>SettingsHost.ConfirmChange(hwnd,"移动资源并修复引用",text),
            ()=> {if (File.Exists(FilePath)) diskVersion=Stamp(FilePath);},
            undo.Concat(redo).OfType<State>().Select(s=>s.Scene).Concat(collaborationBase==null ? [] : new[]{collaborationBase}));
        return new { kind = "assetOrganized", action, path = result, source = Get("path") };
    }
}

internal static partial class AssetOrganizer
{
    static bool Within(string path, string parent) =>
        path.Equals(parent, StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(parent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    internal static string Apply(ProjectDatabase db, Scene scene, string openScene, string action,
        string source = "", string folder = "", string name = "", string expected = "",
        Func<string,bool>? repair=null,Action? refreshed=null,IEnumerable<Scene>? history=null)
    {
        if (action == "restore")
        {
            var removed = db.TrashEntries().FirstOrDefault() ?? throw new IOException("项目回收站为空。");
            return db.Restore(removed).Path;
        }
        if (action is not ("rename" or "move" or "copy" or "trash")) throw new IOException("未知资源操作。");
        source = ProjectDatabase.Inside(db.AssetRoot, source);
        var item = db.At(source) ?? throw new IOException("资源不存在或元数据无效，请刷新后重试。");
        if (ResourceFiles.ReadId(source) != item.Id ||
            expected.Length != 0 && !item.Id.Equals(expected, StringComparison.OrdinalIgnoreCase))
            throw new IOException("资源标识已改变，请重新选择。");
        if (action != "copy" && Within(openScene, source))
            throw new IOException("请先切换到其他场景，再整理当前场景文件或其父目录。");

        string parent = Path.GetDirectoryName(source)!;
        bool relocate = action is "move" or "copy";
        folder = relocate ? ProjectDatabase.Inside(db.AssetRoot, folder, true) : parent;
        if (item.IsFolder && Within(folder, source)) throw new IOException("不能把文件夹放入自身或其子目录。");
        if (action == "rename")
        {
            string extension = item.IsFolder ? "" : Path.GetExtension(item.Name);
            if (extension.Length != 0 && name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                name = name[..^extension.Length];
            if (name.StartsWith('.')) throw new IOException("资源名称不可用点开头。");
            name = ProjectDatabase.ValidName(name) + extension;
        }
        else name = item.Name;

        bool newParent = !parent.Equals(folder, StringComparison.OrdinalIgnoreCase);
        if (action == "move" && !newParent) throw new IOException("资源已在目标文件夹中。");
        if (action != "copy" || newParent && (item.IsFolder || item.Extension == ".gltf"))
        {
            // GUID-backed links survive relocation. Relative paths cannot be
            // silently rewritten, and removing a live dependency is unsafe.
            var affected=new List<AuditRow>();
            foreach (var row in ProjectAudit.References(scene, repair==null ? openScene : null, db.Root, default))
            {
                if (row.Level != Finding.Link || row.AssetPath == null) continue;
                bool target = Within(row.AssetPath, source);
                bool owner = row.Document != ProjectAudit.Active && Within(Path.Combine(db.Root, row.Document), source);
                bool broken = action switch
                {
                    "trash" => target && !owner,
                    _ when row.Kind == "glTF" => (target && action != "copy" && !owner) || (owner && !target && newParent),
                    _ => action != "copy" && target && row.Kind is "音频" or "视频"
                };
                if (!broken) continue;
                if (repair==null || action is not ("move" or "rename"))
                    throw new IOException($"操作会使「{row.Document}」的{row.Kind}引用失效，请先处理引用关系。");
                affected.Add(row);
            }
            if(affected.Count!=0) return RepairMove(db,item,folder,name,scene,openScene,affected,repair!,refreshed,history);
        }
        if (action == "trash") { db.Trash(item); return ""; }
        if (action != "copy") return db.Move(item, folder, name).Path;

        // New owners get fresh GUIDs; never duplicate another asset's sidecar.
        string destination = db.Destination(folder, name, unique: true);
        if (!item.IsFolder) File.Copy(source, destination, overwrite: false);
        else
        {
            string staging = ProjectDatabase.Inside(db.AssetRoot, Path.Combine(folder, ".copy-" + Guid.NewGuid().ToString("N")));
            Directory.CreateDirectory(staging);
            try
            {
                foreach (var child in db.Items.Where(x => x.Path != item.Path && Within(x.Path, source)))
                {
                    var input = ProjectDatabase.Inside(source, child.Path);
                    string output = ProjectDatabase.Inside(staging, Path.Combine(staging, Path.GetRelativePath(source, input)));
                    if (child.IsFolder) Directory.CreateDirectory(output);
                    else
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                        File.Copy(input, output, overwrite: false);
                    }
                }
                Directory.Move(staging, destination);
            }
            finally
            {
                if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
            }
        }
        db.Refresh();
        // Editable models carry their own mesh, animation and textures. Copy
        // only the import preferences, never a link to another runtime GLB.
        foreach (var model in db.Items.Where(a => a.Extension == ".cgmodel" && Within(a.Path,source)))
        {
            var copy = item.IsFolder ? Path.Combine(destination,Path.GetRelativePath(source,model.Path)) : destination;
            if (db.At(copy) is { Extension: ".cgmodel" }) Modeling.ModelImports.CopySettings(db,model.Path,copy);
        }
        return db.At(destination)?.Path ?? throw new IOException("无法索引复制后的资源。");
    }
}
