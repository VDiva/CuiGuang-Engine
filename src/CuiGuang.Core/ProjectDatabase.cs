using System.Text.Json;
using System.Text.Json.Nodes;

namespace CuiGuang.Core;

public sealed record ProjectAsset(string Id, string Path, bool IsFolder, long Modified, long Size)
{
    public string Name => System.IO.Path.GetFileName(Path);
    public string Extension => IsFolder ? "" : System.IO.Path.GetExtension(Path).ToLowerInvariant();
    public bool IsModel => Extension is ".obj" or ".glb" or ".gltf";
}

/// <summary>Metadata travels with source files. Library holds only local state and recovery copies.</summary>
public sealed class ProjectDatabase
{
    public const string AutoXlsxFolder = "Auto/autoXlsx";
    public const string AutoScriptFolder = "Auto/AutoScript";

    sealed record Manifest(int Version, string Name, string? Template = null);
    sealed record Sidecar(string Guid);
    sealed record TrashRecord(string RelativePath);
    public sealed record RemovedAsset(string Folder, string RelativePath);
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    public string Name { get; }
    public string Template { get; }
    public string Root { get; }
    public string ProjectFile { get; }
    public string AssetRoot { get; }
    public string Library { get; }
    Dictionary<string, ProjectAsset> byPath = new(Names), byId = new(Names);
    public IEnumerable<ProjectAsset> Items => byPath.Values;
    public ProjectAsset? Find(string? id) => string.IsNullOrEmpty(id) ? null : byId.GetValueOrDefault(id);
    public ProjectAsset? At(string? path) => string.IsNullOrEmpty(path) ? null : byPath.GetValueOrDefault(Path.GetFullPath(path));

    ProjectDatabase(string path, Manifest manifest)
    {
        ProjectFile = path; Root = Path.GetDirectoryName(path)!; Name = manifest.Name;
        Template = Names.Equals(manifest.Template, "2d") ? "2d" : "3d";
        AssetRoot = Path.Combine(Root, "Assets");
        Library = Path.Combine(Root, "Library");
        foreach (var dir in new[] { AssetRoot, Path.Combine(AssetRoot, "Xlsx"),
            Path.Combine(AssetRoot, AutoXlsxFolder), Path.Combine(AssetRoot, AutoScriptFolder),
            Library, Local("Trash"), Local("Thumbnails"), Local("Backups") })
        {
            Inside(Root, dir);
            Directory.CreateDirectory(dir);
        }
        Refresh();
    }

    string Local(string name) => Path.Combine(Library, name);

    public static string ValidName(string value)
    {
        var name = value.Trim();
        if (name.Length is 0 or > 160 || name.EndsWith('.') || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || name.EndsWith(".meta", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)
            || name.Contains('\\') || name.Contains('/')) throw new ArgumentException("请使用有效的文件或目录名。");
        return name;
    }

    // Fail closed on symlinks and junctions. Never follow one while indexing or moving user data.
    public static string Inside(string root, string path, bool allowRoot = false)
    {
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        string relative = Path.GetRelativePath(root, path);
        if ((!allowRoot && relative == ".") || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar)
            || Path.IsPathRooted(relative) || relative.Contains(':')) throw new IOException("路径必须位于指定目录中。");
        for (var at = path; at != null; at = Path.GetDirectoryName(at))
        {
            try
            {
                if ((File.GetAttributes(at) & FileAttributes.ReparsePoint) != 0) throw new IOException("项目不支持链接目录或文件。");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            if (Names.Equals(at, root)) break;
        }
        return path;
    }

    public static ProjectDatabase Create(string directory) => Create(directory,"3d");
    public static ProjectDatabase Create(string directory,string template)
    {
        if (template is not ("2d" or "3d")) throw new ArgumentException("项目模板只能是 2d 或 3d。");
        var dir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        string name = ValidName(Path.GetFileName(dir));
        if (Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any())
            throw new IOException("请选择空目录，或输入一个新的项目名。");
        Directory.CreateDirectory(dir);
        string path = Inside(dir, Path.Combine(dir, name + ".cgproject"));
        var manifest = new Manifest(1, name,template);
        Write(path, manifest, false);
        foreach (string folder in new[] { "Scenes", "Models", "Materials", "Prefabs", "Scripts" })
            Directory.CreateDirectory(Path.Combine(dir, "Assets", folder));
        using (var file = new FileStream(Path.Combine(dir, ".gitignore"),FileMode.CreateNew,FileAccess.Write))
            file.Write("/Library/\n/Build/\n*.tmp\n"u8);
        return new(path, manifest);
    }

    public static ProjectDatabase Open(string path)
    {
        if (Directory.Exists(path))
        {
            var choices = Directory.GetFiles(path, "*.cgproject");
            if (choices.Length != 1) throw new IOException("请选择一个 .cgproject 项目文件。");
            path = choices[0];
        }
        path = Path.GetFullPath(path);
        if (!Path.GetExtension(path).Equals(".cgproject", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("项目文件扩展名无效。");
        var manifest = Read<Manifest>(path);
        if (manifest.Version != 1 || string.IsNullOrWhiteSpace(manifest.Name)) throw new InvalidDataException("未知的淬光项目格式。");
        return new(path, manifest);
    }

    internal static T Read<T>(string path) where T : class
    {
        if (new FileInfo(path).Length > 1024 * 1024) throw new InvalidDataException("资源描述文件过大。");
        return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json) ?? throw new InvalidDataException("资源描述文件无效。");
    }

    internal static void Write<T>(string path, T value, bool replace = true)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(value, Json));
            File.Move(temporary, path, replace);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    static bool Ignore(string name) => name.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) || name.StartsWith('.')
        || (name.StartsWith("~$", StringComparison.Ordinal) && name.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase));

    static IEnumerable<FileSystemInfo> AssetFiles(string root, string assetRoot)
    {
        Inside(root, assetRoot);
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System, IgnoreInaccessible = true };
        return new DirectoryInfo(assetRoot).EnumerateFileSystemInfos("*", options)
            .Where(f => !Ignore(f.Name) && !Path.GetRelativePath(assetRoot, f.FullName).Split(Path.DirectorySeparatorChar).Any(s => s.StartsWith('.')));
    }

    // Reference browsing must not create Library, repair duplicate identifiers
    // or write metadata to another editor's in-progress project.
    public static ProjectAsset[] ReadAssetIndex(string root, CancellationToken token = default)
    {
        var files = new List<ProjectAsset>();
        var ids = new HashSet<string>(Names);
        var ambiguous = new HashSet<string>(Names);
        foreach (var file in AssetFiles(root, Path.Combine(root, "Assets")).OfType<FileInfo>())
        {
            token.ThrowIfCancellationRequested();
            string meta = file.FullName + ".meta";
            // A path-only entry remains useful for scene and glTF fallback.
            string id = "path:" + file.FullName;
            try
            {
                if (File.Exists(meta) && !File.GetAttributes(meta).HasFlag(FileAttributes.ReparsePoint)
                    && Guid.TryParse(Read<Sidecar>(meta).Guid, out var parsed) && parsed != Guid.Empty)
                {
                    id = parsed.ToString("N");
                    if (!ids.Add(id)) ambiguous.Add(id);
                }
                files.Add(new(id, file.FullName, false, file.LastWriteTimeUtc.Ticks, file.Length));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException) { }
        }
        return files.Select(x => ambiguous.Contains(x.Id) ? x with { Id = "path:" + x.Path } : x).ToArray();
    }

    // Reuse parsed sidecars when unchanged. Keep the original owner of a GUID if
    // somebody duplicated a file and its .meta together in the file manager.
    public bool Refresh()
    {
        var paths = new Dictionary<string, ProjectAsset>(Names);
        var ids = new Dictionary<string, ProjectAsset>(Names);
        var files = AssetFiles(Root, AssetRoot)
            .OrderBy(f => byPath.ContainsKey(f.FullName) ? 0 : 1).ThenBy(f => f.FullName, Names);
        foreach (var file in files)
        {
            string path = file.FullName, meta = path + ".meta";
            bool folder = file is DirectoryInfo;
            string? id = null;
            if (File.Exists(meta))
            {
                if ((File.GetAttributes(meta) & FileAttributes.ReparsePoint) != 0) continue;
                try
                {
                    string guid = Read<Sidecar>(meta).Guid;
                    if (!Guid.TryParse(guid, out var parsed) || parsed == Guid.Empty) continue;
                    id = parsed.ToString("N");
                }
                catch (Exception ex) when (ex is JsonException or InvalidDataException) { continue; }
            }
            if (id == null || ids.ContainsKey(id))
            {
                string? prior = At(path)?.Id;
                id = prior != null && !ids.ContainsKey(prior) ? prior : Guid.NewGuid().ToString("N");
                Write(meta, new Sidecar(id));
            }
            var entry = new ProjectAsset(id, path, folder, folder ? 0 : file.LastWriteTimeUtc.Ticks, file is FileInfo info ? info.Length : 0);
            ids.Add(id, entry); paths.Add(path, entry);
        }
        bool changed = paths.Count != byPath.Count || paths.Values.Any(asset => At(asset.Path) != asset);
        byPath = paths; byId = ids;
        return changed;
    }

    public void TrackExternalRename(string oldPath, string newPath)
    {
        if (At(oldPath) == null || Path.Exists(oldPath) || !Path.Exists(newPath) || Ignore(Path.GetFileName(newPath))) return;
        var from = Inside(AssetRoot, oldPath + ".meta");
        var to = Inside(AssetRoot, newPath + ".meta");
        if (File.Exists(from) && !Path.Exists(to)) File.Move(from, to);
    }

    public string Destination(string folder, string name, bool unique = false)
    {
        string path = Inside(AssetRoot, Path.Combine(Inside(AssetRoot, folder, true), ValidName(name)));
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("目录不存在。");
        if (!unique) return path;
        string stem = Path.GetFileNameWithoutExtension(path), extension = Path.GetExtension(path);
        for (int i = 1; Path.Exists(path) || Path.Exists(path + ".meta"); i++)
            path = Path.Combine(folder, $"{stem} ({i}){extension}");
        return path;
    }

    public string Folder(string name)
    {
        var path = Destination(AssetRoot, name);
        if (!Directory.Exists(path)) { Directory.CreateDirectory(path); Refresh(); }
        return path;
    }

    public ProjectAsset CreateFolder(string folder, string name)
    {
        string path = Destination(folder, name);
        if (Path.Exists(path) || Path.Exists(path + ".meta")) throw new IOException("目录已存在。");
        Directory.CreateDirectory(path);
        Refresh();
        return At(path) ?? throw new IOException("无法索引目录。");
    }

    public ProjectAsset Import(string source, string folder)
    {
        source = Path.GetFullPath(source);
        if (!File.Exists(source)) throw new FileNotFoundException("找不到要导入的资源。", source);
        if (At(source) is { } already) return already;
        var path = Destination(folder, Path.GetFileName(source), true);
        // Self-contained glTF remains usable after moving it to a different folder.
        if (Path.GetExtension(source).Equals(".gltf", StringComparison.OrdinalIgnoreCase))
        {
            var doc = JsonNode.Parse(File.ReadAllText(source))?.AsObject() ?? throw new InvalidDataException("glTF 文件无效。");
            foreach (var field in new[] { "buffers", "images" })
            {
                if (doc[field] is not JsonArray entries) continue;
                foreach (var item in entries)
                {
                    if (item?["uri"]?.GetValue<string>() is not string uri || uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) continue;
                    string parent = Path.GetDirectoryName(source)!;
                    string reference = Inside(parent, Path.Combine(parent, Uri.UnescapeDataString(uri)));
                    var mime = Path.GetExtension(reference).ToLowerInvariant() switch
                    {
                        ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".webp" => "image/webp",
                        ".ktx2" => "image/ktx2", _ => "application/octet-stream"
                    };
                    item["uri"] = $"data:{mime};base64," + Convert.ToBase64String(File.ReadAllBytes(reference));
                }
            }
            Write(path, doc, false);
        }
        else File.Copy(source, path);
        Refresh();
        return At(path) ?? throw new IOException("资源无法添加到索引。");
    }

    static void Relocate(string from, string to)
    {
        if (Path.Exists(to) || Path.Exists(to + ".meta")) throw new IOException("目标名称已存在。");
        bool directory = Directory.Exists(from);
        void Transfer(string source, string destination)
        {
            if (directory) Directory.Move(source, destination);
            else File.Move(source, destination);
        }
        Transfer(from, to);
        try { File.Move(from + ".meta", to + ".meta"); }
        catch { Transfer(to, from); throw; }
    }

    string Validate(ProjectAsset item)
    {
        if (At(item.Path)?.Id != item.Id) throw new IOException("资源已移动，请刷新后再试。");
        Inside(AssetRoot, item.Path + ".meta");
        return Inside(AssetRoot, item.Path);
    }

    public ProjectAsset Move(ProjectAsset item, string folder, string? newName = null)
    {
        string path = Validate(item);
        string destination = Destination(folder, newName ?? item.Name);
        if (Names.Equals(path, destination)) return item;
        if (item.IsFolder && destination.StartsWith(path + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("不能将目录移动到自身内部。");
        Relocate(path, destination);
        Refresh();
        return Find(item.Id) ?? throw new IOException("找不到移动后的资源。");
    }

    public RemovedAsset Trash(ProjectAsset item)
    {
        string path = Validate(item);
        var removed = new RemovedAsset(DateTime.UtcNow.ToString("yyyyMMddHHmmssfff") + "-" + item.Id, Path.GetRelativePath(AssetRoot, path));
        string dir = Inside(Library, Path.Combine(Local("Trash"), removed.Folder));
        Directory.CreateDirectory(dir);
        Write(Path.Combine(dir, "entry.json"), new TrashRecord(removed.RelativePath), false);
        Relocate(path, Path.Combine(dir, "data"));
        Refresh();
        return removed;
    }

    public IEnumerable<RemovedAsset> TrashEntries()
    {
        string trash = Inside(Library, Local("Trash"));
        foreach (var dir in Directory.EnumerateDirectories(trash).OrderDescending(Names))
        {
            if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0 || !Path.Exists(Path.Combine(dir, "data"))) continue;
            var entry = Path.Combine(dir, "entry.json");
            if (File.Exists(entry)) yield return new(Path.GetFileName(dir), Read<TrashRecord>(entry).RelativePath);
        }
    }

    public ProjectAsset Restore(RemovedAsset removed)
    {
        string dir = Inside(Library, Path.Combine(Local("Trash"), ValidName(removed.Folder)));
        string source = Inside(dir, Path.Combine(dir, "data"));
        Inside(dir, source + ".meta");
        string target = Inside(AssetRoot, Path.Combine(AssetRoot, removed.RelativePath));
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        Relocate(source, target);
        Refresh();
        return At(target) ?? throw new IOException("无法还原资源。");
    }

    public string ThumbnailPath(ProjectAsset item) =>
        Inside(Library, Path.Combine(Local("Thumbnails"), item.Id + ".png"));

    public void RememberScene(string path)
    {
        if (At(path) is { Extension: ".cgs" } item) Write(Inside(Library, Local("LastScene.json")), new Sidecar(item.Id));
    }

    public ProjectAsset? LastScene()
    {
        string path = Inside(Library, Local("LastScene.json"));
        if (!File.Exists(path)) return null;
        try { return Find(Read<Sidecar>(path).Guid) is { Extension: ".cgs" } scene ? scene : null; }
        catch (Exception ex) when (ex is JsonException or InvalidDataException) { return null; }
    }

    public string Backup(Scene snapshot)
    {
        string folder = Inside(Library, Local("Backups"));
        string path = Path.Combine(folder, $"auto-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}.cgs");
        SceneFile.SaveBinary(snapshot, path);
        foreach (var old in Backups().Skip(10)) File.Delete(old);
        return path;
    }

    public IEnumerable<string> Backups() =>
        Directory.EnumerateFiles(Inside(Library, Local("Backups")), "auto-*.cgs")
            .Where(p => Guid.TryParseExact(Path.GetFileNameWithoutExtension(p).Split('-').Last(), "N", out _))
            .OrderByDescending(File.GetLastWriteTimeUtc);
}
