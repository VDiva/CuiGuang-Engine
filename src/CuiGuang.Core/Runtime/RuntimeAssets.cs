using System.IO.Enumeration;
using System.Text.Json;
using CuiGuang.Core;

namespace CuiGuang.Runtime;

/// <summary>Project-relative runtime content shared by preview, export and content updates.</summary>
public static class RuntimeAssets
{
    public static IReadOnlyList<AssetAddress> InspectAssets(string root) => new AssetIndex(root).Addresses();
    public static void ExportAssets(string? root, string destination) => new AssetIndex(root).CopyTo(destination);

    public static bool IsGameScript(string root, string path)
    {
        string relative = Path.GetRelativePath(root,path).Replace('\\','/');
        return IsRuntimePath(relative) && Names.Equals(Path.GetExtension(relative),".cs");
    }

    public static string[] GameScripts(string root)
    {
        string assets = Path.Combine(Path.GetFullPath(root),"Assets");
        if (!Directory.Exists(assets)) return [];
        if (!LocalRoot(assets)) throw new IOException("脚本目录必须位于本地项目内。");
        return Files(assets,"*.cs").Order(Names).ToArray();
    }

    // Validate every shipped copy, including the on-disk version of the current scene.
    public static void ValidateScripts(Scene snapshot, string? root, ScriptLibrary? library)
    {
        var missing = new List<string>();
        void Check(Scene scene, string path)
        {
            foreach (var obj in scene.Objects)
                foreach (var script in obj.Components.OfType<ScriptComponent>())
                    if (script.Enabled && ScriptLibrary.ResolveType(library, script.ClassName) == null)
                    {
                        missing.Add($"{path} · {obj.Name} · {script.ClassName}");
                        if (missing.Count >= 50) return;
                    }
        }
        Check(snapshot, "启动场景");
        if (!string.IsNullOrWhiteSpace(root))
            foreach (var entry in Enumerate(Path.GetFullPath(root)))
            {
                if (missing.Count >= 50) break;
                if (entry.Kind == typeof(Scene) || entry.Kind == typeof(PrefabAsset))
                    Check(SceneFile.Load(entry.FullName), entry.Relative);
            }
        if (missing.Count > 0)
            throw new InvalidDataException("以下对象缺少可运行的脚本，请检查项目和类名。\n" + string.Join("\n", missing));
    }

    static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    static readonly char[] InvalidChars = Path.GetInvalidFileNameChars();
    const FileAttributes Excluded = FileAttributes.Hidden | FileAttributes.ReparsePoint | FileAttributes.System;

    /// <summary>Validate a canonical project path independently of file format and disk access.</summary>
    internal static bool IsRuntimePath(string relative) =>
        relative.StartsWith(AssetIndex.Prefix,StringComparison.Ordinal) && !relative.Contains('\\') &&
        !relative.Contains(':') && !relative.Split('/').Any(p => p.Length == 0 || p.StartsWith('.') ||
            p.EndsWith(' ') || p.EndsWith('.') || Names.Equals(p,"Editor") || p.IndexOfAny(InvalidChars) >= 0);

    internal static bool LocalRoot(string root)
    {
        if (!Path.IsPathFullyQualified(root) || root.StartsWith(@"\\",StringComparison.Ordinal)) return false;
        // Browser projects live on the runtime's in-memory filesystem, which has no drives.
        if (!OperatingSystem.IsBrowser() && new DriveInfo(Path.GetPathRoot(root)!).DriveType
            is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram)) return false;
        var chain = new Stack<string>();
        for (var path = root; path != null; path = Path.GetDirectoryName(path)) chain.Push(path);
        foreach (var path in chain)
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return false;
        return true;
    }

    internal static readonly IReadOnlyList<string> AudioExtensions = [".wav", ".mp3", ".m4a", ".wma"];
    internal static readonly IReadOnlyList<string> VideoExtensions =
        [".mp4", ".m4v", ".wmv", ".avi", ".mov", ".mkv", ".webm", ".mpg", ".mpeg"];
    static bool Audio(string ext) => AudioExtensions.Contains(ext);
    public static bool Video(string ext) => VideoExtensions.Contains(ext);

    static EnumerationOptions FileOptions() => new()
    {
        RecurseSubdirectories=true, IgnoreInaccessible=false, AttributesToSkip=Excluded
    };

    internal static IEnumerable<string> Files(string assets,string pattern = "*") =>
        AllowedFiles(assets,Directory.EnumerateFiles(assets,pattern,FileOptions()));

    // Reject unrelated files before allocating full paths or validating segments.
    internal static IEnumerable<string> PickerFiles(string assets,HashSet<string> extensions)
    {
        var accepted = extensions.GetAlternateLookup<ReadOnlySpan<char>>();
        return AllowedFiles(assets,new FileSystemEnumerable<string>(assets,static (ref FileSystemEntry entry) =>
            entry.ToFullPath(),FileOptions())
        {
            ShouldIncludePredicate = (ref FileSystemEntry entry) =>
                !entry.IsDirectory && accepted.Contains(Path.GetExtension(entry.FileName))
        });
    }

    // Keep a bounded supplement of byte assets that aren't shown in any
    // picker. If it overflows, aliases must still check disk for ambiguity.
    internal static string[] PickerPaths(string root,HashSet<string> extensions,bool aliases,out string[]? otherBytes)
    {
        const int extraLimit = 8;
        string assets = Path.Combine(root,"Assets");
        var accepted = extensions.GetAlternateLookup<ReadOnlySpan<char>>();
        var kinds = new Dictionary<string,bool>(StringComparer.Ordinal);
        var known = kinds.GetAlternateLookup<ReadOnlySpan<char>>();
        List<string>? extra = aliases ? [] : null;
        string Relative(ref FileSystemEntry entry) => Path.GetRelativePath(root,entry.ToFullPath()).Replace('\\','/');
        var paths = new FileSystemEnumerable<string>(assets,Relative,FileOptions())
        {
            ShouldIncludePredicate = (ref FileSystemEntry entry) =>
            {
                if (entry.IsDirectory) return false;
                var ext = Path.GetExtension(entry.FileName);
                if (accepted.Contains(ext)) return true;
                if (extra == null || ext.Equals(".meta",StringComparison.OrdinalIgnoreCase)) return false;
                if (!known.TryGetValue(ext,out var bytes))
                {
                    // A folder of arbitrary extensions must not grow this cache.
                    if (kinds.Count >= 32) { extra=null; return false; }
                    string key = ext.ToString();
                    kinds[key] = bytes = AssetIndex.KindOf(key) == typeof(byte[]);
                }
                if (bytes)
                {
                    if (extra.Count >= extraLimit) { extra=null; return false; }
                    string path = Relative(ref entry);
                    if (IsRuntimePath(path)) extra.Add(path);
                }
                return false;
            }
        };
        var result = paths.Where(IsRuntimePath).Order(Names).ToArray();
        otherBytes = extra?.ToArray();
        return result;
    }

    // A legacy texture name can also match audio, meshes and other byte[]
    // assets. Use the runtime's extension rules, without opening sidecars.
    static IEnumerable<string> ByteAliasCandidates(string assets,string? leaf,string[]? menu = null)
    {
        if (!Directory.Exists(assets)) return [];
        if (!LocalRoot(assets)) throw new IOException("运行资源必须位于本地项目，不能使用链接目录。");
        var kinds = new Dictionary<string,bool>(StringComparer.Ordinal);
        var extensions = kinds.GetAlternateLookup<ReadOnlySpan<char>>();
        // Only a selectable file can change a label. Retain *all* byte assets
        // sharing a possible key with it, including types absent from the menu.
        var keys = new HashSet<string>(Names);
        if (menu != null)
            foreach (string path in menu)
            {
                keys.Add(Path.GetFileName(path));
                keys.Add(Path.GetFileNameWithoutExtension(path));
            }
        var possible = keys.GetAlternateLookup<ReadOnlySpan<char>>();
        return new FileSystemEnumerable<string>(assets,static (ref FileSystemEntry entry) =>
            entry.ToFullPath(),FileOptions())
        {
            ShouldIncludePredicate = (ref FileSystemEntry entry) =>
            {
                if (entry.IsDirectory) return false;
                // Every relative, Resources or short address ends in the file
                // name with either its full extension or just the last one removed.
                if (leaf != null && !entry.FileName.Equals(leaf,StringComparison.OrdinalIgnoreCase) &&
                    !Path.GetFileNameWithoutExtension(entry.FileName).Equals(leaf,StringComparison.OrdinalIgnoreCase))
                    return false;
                var ext = Path.GetExtension(entry.FileName);
                if (!extensions.TryGetValue(ext,out var accepted))
                {
                    string key = ext.ToString();
                    kinds[key] = accepted = AssetIndex.KindOf(key) == typeof(byte[]);
                }
                return accepted && (menu == null || possible.Contains(entry.FileName) ||
                    possible.Contains(Path.GetFileNameWithoutExtension(entry.FileName)));
            }
        };
    }

    // Group small picker menus on the first request to avoid a second disk
    // traversal. Keep large or unknown menus lazy for a single name.
    internal sealed class ByteAliasFiles(string root,string[]? menu,string[]? otherBytes)
    {
        readonly string assets = Path.Combine(root,"Assets");
        readonly Lazy<ILookup<string,string>> byStem = new(() =>
            (menu != null && otherBytes != null ? menu.Concat(otherBytes) :
                ByteAliasCandidates(Path.Combine(root,"Assets"),null,menu))
            .ToLookup(path => Path.GetFileNameWithoutExtension(path),Names));
        int requests;

        IEnumerable<string> LocalFiles(IEnumerable<string> paths,string leaf)
        {
            foreach (string path in paths)
            {
                if (!Path.GetFileNameWithoutExtension(path.AsSpan()).Equals(leaf,StringComparison.OrdinalIgnoreCase) &&
                    !Path.GetFileName(path.AsSpan()).Equals(leaf,StringComparison.OrdinalIgnoreCase)) continue;
                if (AssetIndex.KindOf(Path.GetExtension(path)) == typeof(byte[]))
                    yield return Path.GetFullPath(path,root);
            }
        }

        public IEnumerable<string> Match(string leaf)
        {
            const int eagerMenuLimit = 64;
            ++requests;
            if (menu != null && otherBytes != null)
            {
                // Most replies need one or two names. Scan the existing paths
                // without allocating a lookup for every selectable image.
                if (menu.Length <= eagerMenuLimit || requests <= 2)
                    return LocalFiles(menu.Concat(otherBytes),leaf);
            }
            else if (requests == 1 && menu is not { Length: <= eagerMenuLimit })
                return AllowedFiles(assets,ByteAliasCandidates(assets,leaf));
            // A leaf may mean both "water.png" and the stem of "water.png.wav".
            var files = byStem.Value[leaf];
            string stem = Path.GetFileNameWithoutExtension(leaf);
            if (stem != leaf)
                files = files.Concat(byStem.Value[stem].Where(path => Names.Equals(Path.GetFileName(path),leaf)));
            return menu != null && otherBytes != null ? LocalFiles(files,leaf) : AllowedFiles(assets,files);
        }
    }

    static IEnumerable<string> AllowedFiles(string assets,IEnumerable<string> files)
    {
        foreach (var path in files)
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
        if (IsRuntimePath(relative) && GameFiles.At(root) is { } pack)
            return pack.Open(pack.Find(relative) ?? throw new FileNotFoundException("资源不存在。",relative));
        return OpenLooseStream(root,relative) ?? throw new FileNotFoundException("资源不存在或不在本地项目内。",relative);
    }

    // A reused scene index must still point to a visible, unchanged local address.
    internal static Stream? OpenLooseStream(string root,string relative,string? expectedId=null)
    {
        if (!IsRuntimePath(relative) || !LocalRoot(root) ||
            ExactFile(root,relative.Split('/')) is not { } file ||
            expectedId != null && !Names.Equals(expectedId,ReadId(file))) return null;
        return new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024);
    }

    internal static string? Media(string? root,string? name,bool video,IReadOnlyDictionary<string,string?>? localNames=null)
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
        if (GameFiles.At(root) is { } pack)
        {
            string? Match(string relative) => pack.Find(relative) is { } record
                ? Path.GetFullPath(record.File.Path,pack.Root) : null;
            if (Names.Equals(parts[0],"Assets")) return Match(string.Join('/',parts));
            var key = string.Join('/',parts);
            if (video && Match("Assets/StreamingAssets/"+key) is { } stream) return stream;
            if (parts.Length > 1) return Match(AssetIndex.Prefix+key);
            var matches = pack.Records.Where(r=>Names.Equals(Path.GetFileName(r.File.Path),key)).Take(2).ToArray();
            return matches.Length == 1 ? Match(matches[0].File.Path) : null;
        }
        try
        {
            var assets = Path.Combine(root,"Assets");
            // Local picker names are display-only and have already passed the
            // root and visibility checks for this reply. Runtime callers always
            // validate the live filesystem, as do explicit and streaming paths.
            if (localNames == null || parts.Length > 1 || video)
            {
                if (!LocalRoot(root) || (File.GetAttributes(assets) & FileAttributes.ReparsePoint) != 0) return null;
                if (Names.Equals(parts[0],"Assets")) return ExactFile(assets,parts.Skip(1));
                // VideoPlayer treats non-project paths as relative to StreamingAssets.
                if (video && ExactFile(assets,parts.Prepend("StreamingAssets")) is { } stream) return stream;
                if (parts.Length > 1) return ExactFile(assets,parts);
            }
            // Legacy scenes stored just a file name. Never guess between two matches.
            if (localNames != null)
                return localNames.GetValueOrDefault(parts[0]) is {} relative && IsRuntimePath(relative)
                    ? Path.GetFullPath(relative,root) : null;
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
        catch (JsonException) { return null; } // Ignore unrelated binary assets.
    }

    /// <summary>Inspector choices must resolve to the same file in the game. Never load the script assembly here.</summary>
    public static IEnumerable<(string Type,string Path,string? Alias)> ScriptAddresses(string root) =>
        new AssetIndex(root,scriptsOnly:true).ScriptAddresses();

    internal static IEnumerable<AssetIndex.Entry> Enumerate(string root,bool scriptsOnly = false)
    {
        if (GameFiles.At(root) is { } pack)
        {
            foreach (var row in pack.Records)
            {
                var file = row.File;
                if (!file.Path.StartsWith(AssetIndex.Prefix,StringComparison.Ordinal) ||
                    scriptsOnly && file.ScriptType == null) continue;
                yield return new(file.Path,Path.GetFullPath(file.Path,pack.Root),file.Id,
                    AssetIndex.KindOf(Path.GetExtension(file.Path))!,file.ScriptType);
            }
            yield break;
        }
        var assets = Path.Combine(root,"Assets");
        if (!Directory.Exists(assets)) yield break;
        if (!LocalRoot(assets)) throw new IOException("运行资源必须位于本地项目，不能使用链接目录。");
        foreach (var file in Files(assets,scriptsOnly ? "*.asset" : "*"))
        {
            var relative = Path.GetRelativePath(root,file).Replace('\\','/');
            if (AssetIndex.KindOf(Path.GetExtension(file)) is not { } type) continue;
            string? scriptType = null;
            if (type == typeof(DataAsset) && (scriptType = ScriptAssetType(file)) == null) continue;
            yield return new(relative,file,ReadId(file),type,scriptType);
        }
    }

    // Build and playback share this ordering and the same exclusion of hidden,
    // linked and editor-only content. Scene paths are never supplied to File.Open by scripts.
    internal static IEnumerable<AssetIndex.Entry> SceneFiles(string root)
    {
        if (GameFiles.At(root) != null)
        {
            foreach (var file in Enumerate(root).Where(f=>f.Kind == typeof(Scene)).OrderBy(f=>f.Relative,Names))
                yield return file;
            yield break;
        }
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
        if (settings != new ProjectSettings()) settings.Write(staging);
        SceneFile.SaveBinary(scene,Path.Combine(staging,"Game.cgs"));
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

    internal static IReadOnlyCollection<AssetIndex.Entry> Collect(Scene scene,string? projectRoot)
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

        AssetIndex? stageIndex = null;
        var validatedRigs = new HashSet<string>(Names);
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
                    if (component is AnimatorComponent { MotionLibrary: { } library } animator)
                    {
                        if (!ids.TryGetValue(library.Asset,out var source) || source == null)
                            throw new InvalidDataException($"找不到唯一的引用动作 · {obj.Name} · {library.Asset}");
                        // Reject a renamed take or incompatible rig before shipping.
                        ((AnimatorComponent)animator.Clone()).UseMotionLibrary(library,MotionLibrary.Read(source.FullName));
                    }
                    if (component is Stage2DComponent { Asset.Length: > 0 } stage)
                    {
                        stageIndex ??= new AssetIndex(root);
                        var map = stageIndex.Find(typeof(byte[]),stage.Asset,true)!;
                        if (!map.FullName.EndsWith(".cg2d",StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("2D 场景需要 .cg2d 资源。");
                        using var input = File.OpenRead(map.FullName);
                        _ = Studio2D.Stage.Read(input);
                    }
                    if (component is Skeleton2DComponent { Asset.Length: > 0 } skeleton && validatedRigs.Add(skeleton.Asset))
                    {
                        stageIndex ??= new AssetIndex(root);
                        var rig = Skeleton2DComponent.Read(stageIndex, skeleton.Asset);
                        foreach (var slot in rig.Slots)
                            if (slot.Shape == "image")
                                MediaFile(stageIndex.Find(typeof(byte[]), slot.Texture)?.FullName, slot.Texture, "2D 骨骼贴图");
                    }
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
