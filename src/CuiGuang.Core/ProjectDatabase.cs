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
    readonly record struct MetaStamp(long Created, long Modified, long Length)
    {
        public static MetaStamp From(FileInfo file) =>
            new(file.CreationTimeUtc.Ticks, file.LastWriteTimeUtc.Ticks, file.Length);
    }
    Dictionary<string, MetaStamp> metadata = new(Names);
    readonly List<(string From, string To)> pendingRenames = [];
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
        if (Runtime.GameFiles.Length(path) > 1024 * 1024) throw new InvalidDataException("资源描述文件过大。");
        return JsonSerializer.Deserialize<T>(Runtime.GameFiles.ReadAllText(path), Json) ?? throw new InvalidDataException("资源描述文件无效。");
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

    static IEnumerable<FileSystemInfo> AssetFiles(string root, string assetRoot, Dictionary<string, FileInfo>? sidecars = null)
    {
        Inside(root, assetRoot);
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System, IgnoreInaccessible = true };
        string dotFolder = Path.DirectorySeparatorChar + ".";
        foreach (var file in new DirectoryInfo(assetRoot).EnumerateFileSystemInfos("*", options))
        {
            if (file is FileInfo meta && file.Name.EndsWith(".meta", StringComparison.OrdinalIgnoreCase))
            {
                // Windows returns the timestamps and length with the directory entry.
                if (sidecars != null) sidecars[meta.FullName[..^5]] = meta;
                continue;
            }
            if (!Ignore(file.Name) && !file.FullName.AsSpan(assetRoot.Length).Contains(dotFolder, StringComparison.Ordinal))
                yield return file;
        }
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

    // Missing metadata may be created. Never replace invalid metadata or follow a link.
    static bool ReadSidecar(FileInfo meta, out string? id)
    {
        id = null;
        if (!meta.Exists) return true;
        if ((meta.Attributes & FileAttributes.ReparsePoint) != 0) return false;
        try
        {
            if (!Guid.TryParse(Read<Sidecar>(meta.FullName).Guid, out var parsed) || parsed == Guid.Empty) return false;
            id = parsed.ToString("N");
            return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException) { return false; }
    }

    static void WriteSidecar(FileInfo meta, string id)
    {
        Write(meta.FullName, new Sidecar(id), replace: meta.Exists);
        meta.Refresh();
    }

    // The WPF watcher posts to the UI thread. A save or import can refresh the index
    // before its debounce timer fires, so handle pending moves before any scan.
    internal void QueueExternalRename(string from, string to) => pendingRenames.Add((from, to));
    internal void InvalidateSidecar(string path) => metadata.Remove(path);
    public bool Refresh() => RefreshIndex(reuseMetadata: true);

    // Visit existing paths first so a copy with a duplicate GUID cannot steal the original's identity.
    bool RefreshIndex(bool reuseMetadata)
    {
        if (pendingRenames.Count != 0)
        {
            try { TrackExternalRenames(pendingRenames); }
            finally { pendingRenames.Clear(); }
        }
        var paths = new Dictionary<string, ProjectAsset>(byPath.Count, Names);
        var ids = new Dictionary<string, ProjectAsset>(byPath.Count, Names);
        var stamps = new Dictionary<string, MetaStamp>(byPath.Count, Names);
        var sidecars = new Dictionary<string, FileInfo>(byPath.Count, Names);
        var files = AssetFiles(Root, AssetRoot, sidecars)
            .OrderBy(f => byPath.ContainsKey(f.FullName) ? 0 : 1).ThenBy(f => f.FullName, Names);
        bool changed = false;
        foreach (var file in files)
        {
            string path = file.FullName;
            var prior = byPath.GetValueOrDefault(path);
            var meta = sidecars.GetValueOrDefault(path) ?? new FileInfo(path + ".meta");
            bool folder = file is DirectoryInfo;
            string? id;
            if (reuseMetadata && prior != null && meta.Exists && (meta.Attributes & FileAttributes.ReparsePoint) == 0 &&
                metadata.TryGetValue(path, out var stamp) && stamp == MetaStamp.From(meta)) id = prior.Id;
            else if (!ReadSidecar(meta, out id)) continue;
            if (id == null || ids.ContainsKey(id))
            {
                id = prior != null && !ids.ContainsKey(prior.Id) ? prior.Id : Guid.NewGuid().ToString("N");
                WriteSidecar(meta, id);
            }
            long modified = folder ? 0 : file.LastWriteTimeUtc.Ticks;
            long size = file is FileInfo info ? info.Length : 0;
            var entry = prior;
            if (entry == null || entry.Id != id || entry.Path != path || entry.IsFolder != folder ||
                entry.Modified != modified || entry.Size != size)
            {
                entry = new ProjectAsset(id, path, folder, modified, size);
                changed = true;
            }
            stamps.Add(path, MetaStamp.From(meta));
            ids.Add(id, entry); paths.Add(path, entry);
        }
        changed |= paths.Count != byPath.Count;
        byPath = paths; byId = ids; metadata = stamps;
        return changed;
    }

    // Single-file imports and inspector edits know exactly which path needs indexing.
    // Re-read its actual sidecar even if the writer preserved the timestamp.
    internal ProjectAsset? RefreshFile(string path)
    {
        Inside(Root, AssetRoot);
        path = Inside(AssetRoot, path);
        var file = new FileInfo(path);
        var parent = file.DirectoryName!;
        var old = byPath.GetValueOrDefault(path);
        var meta = new FileInfo(path + ".meta");
        if (pendingRenames.Count != 0 || !file.Exists || old is { IsFolder: true } || Ignore(file.Name) ||
            (file.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0 ||
            (!Names.Equals(parent, AssetRoot) && At(parent) is not { IsFolder: true }) ||
            !ReadSidecar(meta, out var id) || id != null && Find(id) is {} owner && owner != old)
        {
            RefreshIndex(reuseMetadata: false);
            return At(path);
        }
        if (id == null)
        {
            id = old?.Id ?? Guid.NewGuid().ToString("N");
            WriteSidecar(meta, id);
        }
        var entry = new ProjectAsset(id, path, false, file.LastWriteTimeUtc.Ticks, file.Length);
        metadata[path] = MetaStamp.From(meta);
        if (old != null && old.Id != id) byId.Remove(old.Id);
        byId[id] = byPath[path] = entry;
        return entry;
    }

    public void TrackExternalRename(string oldPath, string newPath)
    {
        if (At(oldPath) == null || Path.Exists(oldPath) || !Path.Exists(newPath) || Ignore(Path.GetFileName(newPath))) return;
        var from = Inside(AssetRoot, oldPath + ".meta");
        var to = Inside(AssetRoot, newPath + ".meta");
        if (File.Exists(from) && !Path.Exists(to)) File.Move(from, to);
    }

    // A watcher batch can contain A -> B -> C when B no longer exists. Only follow
    // unambiguous chains from an indexed source. Never guess across swaps or reused names.
    internal void TrackExternalRenames(IEnumerable<(string From, string To)> renames)
    {
        var next = new Dictionary<string, string>(Names);
        var destinations = new HashSet<string>(Names);
        var conflicted = new HashSet<string>(Names);
        foreach (var pair in renames)
        {
            if (Ignore(Path.GetFileName(pair.From)) || Ignore(Path.GetFileName(pair.To))) continue;
            string from = Inside(AssetRoot, pair.From), to = Inside(AssetRoot, pair.To);
            if (Names.Equals(from, to)) continue;
            if (!next.TryAdd(from, to))
            {
                if (Names.Equals(next[from], to)) continue;
                conflicted.Add(from);
            }
            if (!destinations.Add(to)) conflicted.Add(to);
        }
        foreach (var (from, first) in next)
        {
            if (destinations.Contains(from) || conflicted.Contains(from) || At(from) == null) continue;
            string target = first;
            while (!conflicted.Contains(target) && At(target) == null)
            {
                if (!next.TryGetValue(target, out var following))
                {
                    TrackExternalRename(from, target);
                    break;
                }
                if (Path.Exists(target) || Path.Exists(target + ".meta")) break;
                target = following;
            }
        }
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
        return RefreshFile(path) ?? throw new IOException("资源无法添加到索引。");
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
