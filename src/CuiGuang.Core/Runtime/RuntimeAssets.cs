using System.Text.Json;
using CuiGuang.Core;
using FrameWork;

namespace CuiGuang.Runtime;

/// <summary>Project-relative media lookup and dependency collection shared by preview and export.</summary>
public static class RuntimeAssets
{
    static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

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
    static bool Video(string ext) => ext is ".mp4" or ".m4v" or ".wmv" or ".avi";

    static IEnumerable<string> Files(string assets)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories=true, IgnoreInaccessible=false,
            AttributesToSkip=FileAttributes.Hidden | FileAttributes.ReparsePoint | FileAttributes.System
        };
        foreach (var path in Directory.EnumerateFiles(assets,"*",options))
        {
            if (path.EndsWith(".meta",StringComparison.OrdinalIgnoreCase)) continue;
            if (!Path.GetRelativePath(assets,path).Split(Path.DirectorySeparatorChar).Any(s => s.StartsWith('.')))
                yield return path;
        }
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
        if (parts.Length == 0 || parts.Any(p => p.StartsWith('.') || p.EndsWith(' ') || p.EndsWith('.') ||
            p.IndexOfAny(Path.GetInvalidFileNameChars())>=0)) return null;
        var ext = Path.GetExtension(name).ToLowerInvariant();
        if (video ? !Video(ext) : !Audio(ext)) return null;
        try
        {
            if (!LocalRoot(root)) return null;
            var assets = Path.Combine(root,"Assets");
            if ((File.GetAttributes(assets) & FileAttributes.ReparsePoint) != 0) return null;
            string? Exact(IEnumerable<string> folders)
            {
                var here = assets;
                foreach (var part in folders)
                {
                    here = Path.Combine(here,part);
                    if (!Path.Exists(here) || (File.GetAttributes(here) & FileAttributes.ReparsePoint) != 0) return null;
                }
                return File.Exists(here) ? here : null;
            }
            if (Names.Equals(parts[0],"Assets")) return Exact(parts.Skip(1));
            // VideoPlayer treats non-project paths as relative to StreamingAssets.
            if (video && Exact(parts.Prepend("StreamingAssets")) is { } stream) return stream;
            if (parts.Length > 1) return Exact(parts);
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

    static bool IsScriptAsset(string path)
    {
        try
        {
            using var input = File.OpenRead(path);
            using var doc = JsonDocument.Parse(input);
            var root = doc.RootElement;
            return root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("type",out var type) && type.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(type.GetString()) &&
                root.TryGetProperty("fields",out var fields) && fields.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException) { return false; } // Ignore Unity YAML and unrelated binary assets.
    }

    internal static IEnumerable<AssetIndex.Entry> Enumerate(string root)
    {
        var assets = Path.Combine(root,"Assets");
        if (!Directory.Exists(assets)) yield break;
        if (!LocalRoot(assets)) throw new IOException("运行资源必须位于本地项目，不能使用链接目录。");
        foreach (var file in Files(assets))
        {
            var relative = Path.GetRelativePath(root,file).Replace('\\','/');
            var ext = Path.GetExtension(file).ToLowerInvariant();
            var type = AssetIndex.KindOf(ext);
            if (ext == ".asset" && ResourceName(relative) != null && IsScriptAsset(file)) type = typeof(UnityEngine.ScriptableObject);
            if (type == null && ext is ".cgworld" or ".cgfx" or ".cganim" or ".cgplay" or ".ktx2" or ".mtl"
                or ".cgphys" or ".cgnav" or ".cg2d")
                type = typeof(byte[]);
            if (type != null) yield return new(relative,file,ReadId(file),type);
        }
    }

    // Build and playback share this ordering and the same exclusion of hidden,
    // linked and editor-only content. Scene paths are never supplied to File.Open by scripts.
    internal static bool IsScene(string relative) =>
        relative.EndsWith(".cgs",StringComparison.OrdinalIgnoreCase) && !relative.Split('/').Any(p => Names.Equals(p,"Editor"));

    internal static IEnumerable<AssetIndex.Entry> SceneFiles(string root)
    {
        string assets = Path.Combine(root,"Assets");
        if (!Directory.Exists(assets) || !LocalRoot(assets)) yield break;
        foreach (var path in Files(assets).Where(p => p.EndsWith(".cgs",StringComparison.OrdinalIgnoreCase)).Order(Names))
        {
            string relative = Path.GetRelativePath(root,path).Replace('\\','/');
            if (IsScene(relative)) yield return new(relative,path,ReadId(path),typeof(Scene));
        }
    }

    /// <summary>Copy reachable local data into a new staging directory. Never open the project for writing.</summary>
    public static void Export(Scene scene,string? projectRoot,string staging)
    {
        var root = string.IsNullOrWhiteSpace(projectRoot) ? null : Path.GetFullPath(projectRoot);
        var files = new Dictionary<string,AssetIndex.Entry>(Names);
        var ids = new Dictionary<string,AssetIndex.Entry?>(Names);
        var pending = new Queue<AssetIndex.Entry>();
        var selected = new HashSet<string>(Names);
        void Include(AssetIndex.Entry entry)
        {
            if (selected.Add(entry.FullName)) pending.Enqueue(entry);
        }
        if (root != null)
        {
            foreach (var entry in Enumerate(root))
            {
                files.Add(entry.FullName,entry);
                if (entry.Id != "" && !ids.TryAdd(entry.Id,entry)) ids[entry.Id] = null;
                var name = entry.Relative;
                var ext = Path.GetExtension(name).ToLowerInvariant();
                // Only designated runtime data directories are implicit. No project-wide
                // sweep of text files, scripts, local settings, editor backups or binaries.
                if (IsScene(name) || name.StartsWith(AssetIndex.Prefix,StringComparison.OrdinalIgnoreCase) ||
                    ResourceName(name) != null ||
                    (name.StartsWith("Assets/StreamingAssets/",StringComparison.OrdinalIgnoreCase) && (Video(ext) || Audio(ext))))
                    Include(entry);
            }
        }

        void Link(string id,params string[] allowed)
        {
            if (string.IsNullOrWhiteSpace(id) || !ids.TryGetValue(id,out var file)) return; // Embedded geometry remains usable.
            if (file == null) throw new InvalidDataException("多个项目资源共用了同一个 GUID  ·  " + id);
            if (allowed.Contains(Path.GetExtension(file.FullName),Names)) Include(file);
        }

        void MediaFile(string? path,string name,string label)
        {
            if (path == null || !files.TryGetValue(path,out var item))
                throw new FileNotFoundException($"{label}缺失、重名或路径无效，请使用 Assets/ 下的完整路径  ·  {name}");
            Include(item);
        }

        void Visit(Scene data)
        {
            foreach (var obj in data.Objects)
            {
                Link(obj.AssetId,".gltf",".glb",".obj");
                Link(obj.PrefabId,".prefab");
                Link(obj.MaterialId,".cgmat",".cgmi");
                foreach (var (ext,id) in obj.AssetLinks)
                    if (ext.StartsWith(".cg",StringComparison.OrdinalIgnoreCase)) Link(id,ext);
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
        while (pending.TryDequeue(out var entry))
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
                Include(parent);
            }
            else if (extension == ".gltf")
            {
                foreach (var uri in GltfReferences(entry.FullName))
                {
                    if (!files.TryGetValue(uri,out var external))
                        throw new FileNotFoundException($"glTF 缺少项目内图像或缓冲区  ·  {entry.Relative}  ·  {Path.GetFileName(uri)}");
                    Include(external);
                }
            }
        }
        foreach (var path in selected)
        {
            var entry = files[path];
            var target = Path.Combine(staging,entry.Relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(entry.FullName,target,false);
            if (entry.Id != "") ProjectDatabase.Write(target+".meta",new { Guid = entry.Id },false);
        }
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
