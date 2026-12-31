using System.Text.Json;
using CuiGuang.Core;
using FrameWork;

namespace CuiGuang.Runtime;

/// <summary>Project-relative runtime content shared by preview, export and content updates.</summary>
public static class RuntimeAssets
{
    static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    static readonly char[] InvalidChars = Path.GetInvalidFileNameChars();
    const FileAttributes Excluded = FileAttributes.Hidden | FileAttributes.ReparsePoint | FileAttributes.System;

    /// <summary>Validate a canonical project path independently of file format and disk access.</summary>
    internal static bool IsRuntimePath(string relative) =>
        relative.StartsWith(AssetIndex.Prefix,StringComparison.Ordinal) && !relative.Contains('\\') &&
        !relative.Contains(':') && !relative.Split('/').Any(p => p.Length == 0 || p.StartsWith('.') ||
            p.EndsWith(' ') || p.EndsWith('.') || Names.Equals(p,"Editor") || p.IndexOfAny(InvalidChars) >= 0);

    static bool LocalRoot(string root)
    {
        if (!Path.IsPathFullyQualified(root) || root.StartsWith(@"\\",StringComparison.Ordinal)) return false;
        var drive = new DriveInfo(Path.GetPathRoot(root)!);
        if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram)) return false;
        var chain = new Stack<string>();
        for (var path = root; path != null; path = Path.GetDirectoryName(path)) chain.Push(path);
        foreach (var path in chain)
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return false;
        return true;
    }

    static bool Audio(string ext) => ext is ".wav" or ".mp3" or ".m4a" or ".wma";
    public static bool Video(string ext) => ext is
        ".mp4" or ".m4v" or ".wmv" or ".avi" or ".mov" or ".mkv" or ".webm" or ".mpg" or ".mpeg";

    static IEnumerable<string> Files(string assets,string pattern = "*")
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories=true, IgnoreInaccessible=false,
            AttributesToSkip=Excluded
        };
        foreach (var path in Directory.EnumerateFiles(assets,pattern,options))
        {
            if (path.EndsWith(".meta",StringComparison.OrdinalIgnoreCase)) continue;
            if (IsRuntimePath(AssetIndex.Prefix + Path.GetRelativePath(assets,path).Replace('\\','/')))
                yield return path;
        }
    }

    static string? ExactFile(string folder,IEnumerable<string> parts)
    {
        foreach (var part in parts)
        {
            folder = Path.Combine(folder,part);
            if (!Path.Exists(folder) || (File.GetAttributes(folder) & Excluded) != 0) return null;
        }
        return File.Exists(folder) ? folder : null;
    }

    internal static Stream OpenStream(string root,string relative)
    {
        if (!IsRuntimePath(relative) || !LocalRoot(root) ||
            ExactFile(root,relative.Split('/')) is not { } file)
            throw new FileNotFoundException("资源不存在或不在本地项目内。",relative);
        return new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024);
    }

    static string? Media(string? root,string? name,bool video)
    {
        if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(name) || Path.IsPathRooted(name) ||
            name.Contains(':') || name.Contains('\0')) return null;
        var parts = name.Replace('\\','/').Split('/');
        // VideoPlayerComponent validates before dispatching a request, so export must
        // reject the same invalid paths even when a normalized file would exist.
        if (video && parts.Any(p => p.Length == 0 || p == ".")) return null;
        if (!video) parts = parts.Where(p => p.Length != 0 && p != ".").ToArray();
        if (parts.Length == 0 || !IsRuntimePath(AssetIndex.Prefix + string.Join('/',parts))) return null;
        var ext = Path.GetExtension(name).ToLowerInvariant();
        if (video ? !Video(ext) : !Audio(ext)) return null;
        try
        {
            if (!LocalRoot(root)) return null;
            var assets = Path.Combine(root,"Assets");
            if ((File.GetAttributes(assets) & FileAttributes.ReparsePoint) != 0) return null;
            if (Names.Equals(parts[0],"Assets")) return ExactFile(assets,parts.Skip(1));
            // VideoPlayer treats non-project paths as relative to StreamingAssets.
            if (video && ExactFile(assets,parts.Prepend("StreamingAssets")) is { } stream) return stream;
            if (parts.Length > 1) return ExactFile(assets,parts);
            // Legacy scenes stored just a file name. Never guess between two matches.
            string? found = null;
            foreach (var file in Files(assets))
            {
                if (!Names.Equals(Path.GetFileName(file),parts[0])) continue;
                if (found != null) return null;
                found = file;
            }
            return found;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return null; }
    }

    public static string? AudioPath(string? root,string? file) => Media(root,file,false);
    public static string? VideoPath(string? root,string? file) => Media(root,file,true);

    static string ReadId(string path)
    {
        var meta = new FileInfo(path + ".meta");
        if (!meta.Exists || (meta.Attributes & FileAttributes.ReparsePoint) != 0 || meta.Length > 4096) return "";
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(meta.FullName));
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("Guid",out var id) && id.ValueKind == JsonValueKind.String &&
                Guid.TryParse(id.GetString(),out var parsed) && parsed != Guid.Empty) return parsed.ToString("N");
        }
        catch (JsonException) { }
        return "";
    }

    internal static string? ResourceName(string relative)
    {
        var parts = relative.Split('/');
        int marker = Array.FindIndex(parts,part => Names.Equals(part,"Resources"));
        if (marker < 0 || marker == parts.Length-1 || parts.Any(p => Names.Equals(p,"Editor"))) return null;
        return string.Join('/',parts.Skip(marker+1));
    }

    static string? ScriptAssetType(string path)
    {
        try
        {
            using var input = File.OpenRead(path);
            using var doc = JsonDocument.Parse(input);
            var root = doc.RootElement;
            return root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("type",out var type) && type.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(type.GetString()) &&
                root.TryGetProperty("fields",out var fields) && fields.ValueKind == JsonValueKind.Object
                    ? type.GetString() : null;
        }
        catch (JsonException) { return null; } // Ignore Unity YAML and unrelated binary assets.
    }

    /// <summary>Inspector choices must resolve to the same file in the game. Never load the script assembly here.</summary>
    public static IEnumerable<(string Type,string Path,string? Alias)> ScriptAddresses(string root) =>
        new AssetIndex(root,scriptsOnly:true).ScriptAddresses();

    internal static IEnumerable<AssetIndex.Entry> Enumerate(string root,bool scriptsOnly = false)
    {
        var assets = Path.Combine(root,"Assets");
        if (!Directory.Exists(assets)) yield break;
        if (!LocalRoot(assets)) throw new IOException("运行资源必须位于本地项目，不能使用链接目录。");
        foreach (var file in Files(assets,scriptsOnly ? "*.asset" : "*"))
        {
            var relative = Path.GetRelativePath(root,file).Replace('\\','/');
            if (AssetIndex.KindOf(Path.GetExtension(file)) is not { } type) continue;
            string? scriptType = null;
            if (type == typeof(UnityEngine.ScriptableObject) && (scriptType = ScriptAssetType(file)) == null) continue;
            yield return new(relative,file,ReadId(file),type,scriptType);
        }
    }

    // Build and playback share this ordering and the same exclusion of hidden,
    // linked and editor-only content. Scene paths are never supplied to File.Open by scripts.
    internal static IEnumerable<AssetIndex.Entry> SceneFiles(string root)
    {
        string assets = Path.Combine(root,"Assets");
        if (!Directory.Exists(assets) || !LocalRoot(assets)) yield break;
        foreach (var path in Files(assets,"*.cgs").Order(Names))
        {
            string relative = Path.GetRelativePath(root,path).Replace('\\','/');
            yield return new(relative,path,ReadId(path),typeof(Scene));
        }
    }

    /// <summary>Validate dependencies before staging all runtime files, including script-only addresses.</summary>
    public static void Export(Scene scene,string? projectRoot,string staging)
    {
        foreach (var entry in Collect(scene,projectRoot)) entry.CopyTo(staging);
    }

    // Use the same scene snapshot, player defaults and script bytes for a build and a standalone patch.
    public static void ExportGameData(Scene scene,string? projectRoot,string staging,byte[]? scripts)
    {
        var entries = StageSnapshot(scene,projectRoot,staging,scripts);
        foreach (var entry in entries) entry.CopyTo(staging);
    }

    internal static IReadOnlyCollection<AssetIndex.Entry> StageSnapshot(Scene scene,string? projectRoot,string staging,byte[]? scripts)
    {
        var entries = Collect(scene,projectRoot);
        // Game.cgs already contains the selected snapshot, which may override the project's default.
        var settings = ProjectSettings.Load(projectRoot) with { StartScene = "" };
        if (settings != new ProjectSettings()) settings.Save(staging);
        SceneFile.Save(scene,Path.Combine(staging,"Game.cgs"));
        _ = SceneFile.Load(Path.Combine(staging,"Game.cgs"));
        if (scripts != null) File.WriteAllBytes(Path.Combine(staging,"Scripts.dll"),scripts);
        if (projectRoot != null && scene.SourcePath != null)
        {
            var source = Path.GetRelativePath(projectRoot,scene.SourcePath).Replace('\\','/');
            if (entries.Any(e=>Names.Equals(e.Relative,source)))
                File.WriteAllText(Path.Combine(staging,"Game.scene"),source);
        }
        return entries;
    }

    static IReadOnlyCollection<AssetIndex.Entry> Collect(Scene scene,string? projectRoot)
    {
        var root = string.IsNullOrWhiteSpace(projectRoot) ? null : Path.GetFullPath(projectRoot);
        var files = new Dictionary<string,AssetIndex.Entry>(Names);
        var ids = new Dictionary<string,AssetIndex.Entry?>(Names);
        if (root != null)
        {
            foreach (var entry in Enumerate(root))
            {
                files.Add(entry.FullName,entry);
                if (entry.Id != "" && !ids.TryAdd(entry.Id,entry)) ids[entry.Id] = null;
            }
        }

        void Link(string id)
        {
            if (string.IsNullOrWhiteSpace(id) || !ids.TryGetValue(id,out var file)) return; // Embedded geometry remains usable.
            if (file == null) throw new InvalidDataException("多个项目资源共用了同一个 GUID  ·  " + id);
        }

        void MediaFile(string? path,string name,string label)
        {
            if (path == null || !files.ContainsKey(path))
                throw new FileNotFoundException($"{label}缺失、重名或路径无效，请使用 Assets/ 下的完整路径  ·  {name}");
        }

        void Visit(Scene data)
        {
            foreach (var obj in data.Objects)
            {
                Link(obj.AssetId);
                Link(obj.PrefabId);
                Link(obj.MaterialId);
                foreach (var (ext,id) in obj.AssetLinks)
                    if (ext.StartsWith(".cg",StringComparison.OrdinalIgnoreCase)) Link(id);
                foreach (var component in obj.Components)
                {
                    if (component is AudioSourceComponent sound && !string.IsNullOrWhiteSpace(sound.File))
                        MediaFile(AudioPath(root,sound.File),sound.File,"音频");
                    if (component is VideoPlayerComponent movie && !string.IsNullOrWhiteSpace(movie.File))
                        MediaFile(VideoPath(root,movie.File),movie.File,"视频");
                }
            }
        }
        Visit(scene);
        foreach (var entry in files.Values)
        {
            var extension = Path.GetExtension(entry.FullName).ToLowerInvariant();
            if (extension is ".prefab" or ".cgs") Visit(SceneFile.Load(entry.FullName));
            else if (extension == ".cgmi")
            {
                var id = MaterialInstanceAsset.Load(entry.FullName).ParentId;
                if (id.Length == 0) continue;
                if (!ids.TryGetValue(id,out var parent) || parent == null ||
                    !Names.Equals(Path.GetExtension(parent.FullName),".cgmat"))
                    throw new InvalidDataException($"找不到唯一的父材质  ·  {entry.Relative}  ·  {id}");
            }
            else if (extension == ".gltf")
            {
                foreach (var uri in GltfReferences(entry.FullName))
                {
                    if (!files.ContainsKey(uri))
                        throw new FileNotFoundException($"glTF 缺少项目内图像或缓冲区  ·  {entry.Relative}  ·  {Path.GetFileName(uri)}");
                }
            }
        }
        return files.Values;
    }

    internal static IEnumerable<string> GltfReferences(string path)
    {
        using var stream = File.OpenRead(path);
        using var doc = JsonDocument.Parse(stream);
        foreach (var field in new[] { "buffers", "images" })
        {
            if (!doc.RootElement.TryGetProperty(field,out var list) || list.ValueKind != JsonValueKind.Array) continue;
            foreach (var item in list.EnumerateArray())
            {
                if (!item.TryGetProperty("uri",out var raw) || raw.GetString() is not { } uri ||
                    uri.StartsWith("data:",StringComparison.OrdinalIgnoreCase)) continue;
                uri = Uri.UnescapeDataString(uri);
                if (Path.IsPathRooted(uri) || uri.Contains(':') ||
                    Path.GetExtension(uri).ToLowerInvariant() is not (".bin" or ".png" or ".jpg" or ".jpeg" or ".webp" or ".ktx2" or ".bmp"))
                    throw new InvalidDataException("glTF 外部引用必须是项目内的图像或缓冲区。");
                yield return Path.GetFullPath(uri,Path.GetDirectoryName(path)!);
            }
        }
    }
}
