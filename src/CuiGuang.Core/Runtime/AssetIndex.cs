using CuiGuang.Core;

namespace CuiGuang.Runtime;

/// <summary>Typed local addresses. Indexing and packaging never open a project for writing.</summary>
public sealed record AssetAddress(string Path, string Type, string Id);

internal sealed class AssetIndex
{
    public const string Prefix = "Assets/";
    internal sealed record Entry(string Relative, string FullName, string Id, Type Kind, string? ScriptType = null)
    {
        public bool Supports(Type requested)
        {
            if (ScriptType != null)
            {
                if (requested.IsAssignableFrom(typeof(DataAsset))) return true;
                if (!typeof(DataAsset).IsAssignableFrom(requested)) return false;
                return PlaySession.Current?.Scripts.AssetType(ScriptType) is { } actual
                    ? requested.IsAssignableFrom(actual) : requested.FullName == ScriptType;
            }
            return requested.IsAssignableFrom(Kind);
        }

        public object Read(Type requested)
        {
            if (Kind == typeof(string)) return GameFiles.ReadAllText(FullName);
            if (Kind == typeof(byte[])) return GameFiles.ReadAllBytes(FullName);
            if (Kind == typeof(Scene)) return SceneFile.Load(FullName);
            if (Kind == typeof(MaterialAsset)) return MaterialAsset.Load(FullName);
            if (Kind == typeof(PostProcessProfile)) return PostProcessProfile.Load(FullName);
            if (Kind == typeof(MaterialInstanceAsset)) return MaterialInstanceAsset.Load(FullName);
            if (Kind == typeof(TimelineAsset)) return TimelineAsset.Load(FullName);
            if (Kind == typeof(HudAsset)) return HudAsset.Load(FullName);
            if (Kind == typeof(PrefabAsset))
                return PrefabAsset.Load(new ProjectAsset(Id, FullName, false, 0, 0));
            return LogicAsset.Load(FullName);
        }

        public void CopyTo(string destination)
        {
            var path = Path.Combine(destination,Relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Copy(FullName,path,false);
            if (Id != "") ProjectDatabase.Write(path + ".meta", new { Guid = Id }, false);
        }
    }

    internal static Type? KindOf(string ext) => ext.ToLowerInvariant() switch
    {
        ".txt" or ".json" or ".xml" or ".csv" or ".tsv" or ".yaml" or ".yml" or ".ini" => typeof(string),
        ".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp" or ".gif" or ".tif" or ".tiff" or ".hdr"
            or ".wav" or ".mp3" or ".m4a"
            or ".wma" or ".ogg" or ".opus" or ".glb" or ".obj" or ".gltf" or ".bin" or ".bytes"
            or ".mp4" or ".m4v" or ".wmv" or ".avi" or ".aac" or ".flac" or ".mov"
            or ".mkv" or ".webm" or ".mpeg" or ".mpg" or ".ttf" or ".otf" or ".ktx2" or ".mtl"
            or ".cgworld" or ".cgfx" or ".cganim" or ".cgplay" or ".cgphys" or ".cgnav" or ".cg2d" or ".cgrig2d"
            or ".cgdisplay" or ".cgaudio" or ".cginput" or ".cgr" or ".cgw" => typeof(byte[]),
        ".asset" => typeof(DataAsset),
        ".prefab" => typeof(PrefabAsset),
        ".cgs" => typeof(Scene),
        ".cgmat" => typeof(MaterialAsset),
        ".cgvolume" => typeof(PostProcessProfile),
        ".cube" or ".ies" => typeof(byte[]),
        ".cgmi" => typeof(MaterialInstanceAsset),
        ".cgtimeline" => typeof(TimelineAsset),
        ".cgui" => typeof(HudAsset),
        ".cgtable" => typeof(TableAsset),
        ".cgbp" => typeof(BlueprintAsset),
        ".cgclip" => typeof(ClipAsset),
        ".cgstate" => typeof(StateMachineAsset),
        ".cgbt" => typeof(BehaviorAsset),
        ".cgbb" => typeof(BlackboardAsset),
        ".cgdialogue" => typeof(DialogueAsset),
        ".cgquest" => typeof(QuestAsset),
        ".cgskill" => typeof(SkillAsset),
        _ => null
    };

    enum Address { Project, Relative, Resource, Short, Legacy }
    readonly record struct Candidate(Entry File, Address Priority, bool WithoutExtension)
    {
        public int Rank => (int)Priority * 2 + (WithoutExtension ? 1 : 0);
    }
    readonly Lazy<Dictionary<string,List<Candidate>>> aliases;
    readonly Entry[] entries;
    readonly string? root;
    internal string? Root => root;

    internal AssetIndex(string? projectRoot,bool scriptsOnly = false)
    {
        root = string.IsNullOrWhiteSpace(projectRoot) ? null : Path.GetFullPath(projectRoot);
        entries = root == null ? [] : RuntimeAssets.Enumerate(root,scriptsOnly)
            .OrderBy(e => e.Relative,StringComparer.OrdinalIgnoreCase).ToArray();
        // Inspection and packaging need only the physical entries.
        aliases = new(BuildAliases);
    }

    // For byte[] aliases in a single inspector reply, including GUID-shaped
    // names only when a validated snapshot ruled out a matching byte ID.
    internal sealed class ByteAliases(string projectRoot,Lazy<AssetIndex> fallback,string[]? menu,string[]? otherBytes)
    {
        readonly Dictionary<string,Lazy<AssetIndex>> names = new(StringComparer.OrdinalIgnoreCase);
        RuntimeAssets.ByteAliasFiles? files;

        internal Lazy<AssetIndex> For(string address)
        {
            string leaf = Path.GetFileName(address.Replace('\\','/'));
            if (!names.TryGetValue(leaf,out var index))
                names[leaf] = index = new(() => Create(leaf));
            return index;
        }

        AssetIndex Create(string leaf)
        {
            if (string.IsNullOrWhiteSpace(projectRoot) || GameFiles.At(projectRoot) != null)
                return fallback.Value;
            string root = Path.GetFullPath(projectRoot);
            files ??= new(root,menu,otherBytes);
            return new(root,files.Match(leaf));
        }
    }

    AssetIndex(string projectRoot,IEnumerable<string> byteFiles)
    {
        root = projectRoot;
        entries = byteFiles.Select(file => new Entry(
            Path.GetRelativePath(projectRoot,file).Replace('\\','/'),file,"",typeof(byte[]))).ToArray();
        aliases = new(BuildAliases);
    }

    internal Stream OpenStream(string name)
    {
        // Address resolution is shared with Load<T>, but each consumer needs its
        // own cursor. Recheck the path in case it changed after indexing.
        var entry = Find(typeof(object),name,true)!;
        return RuntimeAssets.OpenStream(root!,entry.Relative);
    }

    internal AssetAddress[] Addresses() =>
        entries.Select(e => new AssetAddress(e.Relative,e.Kind.Name,e.Id)).ToArray();

    internal IEnumerable<(string Type,string Path,string? Alias)> ScriptAddresses()
    {
        foreach (var file in entries)
        {
            if (file.ScriptType == null) continue;
            var legacy = Path.ChangeExtension(RuntimeAssets.ResourceName(file.Relative),null);
            yield return (file.ScriptType,file.Relative,legacy != null && Find(typeof(DataAsset),legacy) == file
                ? legacy : null);
        }
    }

    static IEnumerable<(string Path,Address Priority)> Paths(Entry file)
    {
        yield return (file.Relative,Address.Project);
        string relative = file.Relative[Prefix.Length..];
        if (relative.Contains('/')) yield return (relative,Address.Relative);
        if (RuntimeAssets.ResourceName(file.Relative) is { } resource) yield return (resource,Address.Resource);
        yield return (Path.GetFileName(file.Relative),Address.Short);
    }

    Dictionary<string,List<Candidate>> BuildAliases()
    {
        var result = new Dictionary<string,List<Candidate>>(StringComparer.OrdinalIgnoreCase);
        void Add(string name,Candidate candidate)
        {
            if (!result.TryGetValue(name,out var group)) result.Add(name,group = []);
            group.Add(candidate);
        }
        foreach (var file in entries)
        {
            if (file.Id != "") Add(file.Id,new(file,Address.Project,false));
            // Existing scripts may load a generated table by its former full path.
            // An actual asset at that path always takes precedence.
            const string generated = Prefix + ProjectDatabase.AutoXlsxFolder + "/";
            if (file.Kind == typeof(TableAsset) && file.Relative.StartsWith(generated + "XlsxAsset_", StringComparison.OrdinalIgnoreCase)
                && !file.Relative.AsSpan(generated.Length).Contains('/'))
            {
                string name = Path.GetFileName(file.Relative);
                foreach (string oldPath in new[] { "Assets/Tables/" + name, "Assets/FrameWork/Asset/Xlsx/" + name })
                {
                    Add(oldPath,new(file,Address.Legacy,false));
                    Add(Path.ChangeExtension(oldPath,null),new(file,Address.Legacy,true));
                }
            }
            foreach (var (path,priority) in Paths(file))
            {
                // A bare name is always a short address, including a file in the project root.
                if (priority == Address.Resource && !path.Contains('/')) continue;
                if (priority != Address.Project && path.StartsWith(Prefix,StringComparison.OrdinalIgnoreCase)) continue;
                Add(path,new(file,priority,false));
                Add(Path.ChangeExtension(path,null),new(file,priority,true));
            }
        }
        foreach (var group in result.Values)
            if (group.Count > 1) group.Sort((a,b) => a.Rank.CompareTo(b.Rank));
        return result;
    }

    // Only consider aliases at the best matching priority for the requested type.
    IEnumerable<Entry> Matches(Type type,string name)
    {
        if (string.IsNullOrWhiteSpace(name) || !aliases.Value.TryGetValue(name.Replace('\\','/'),out var matches)) yield break;
        int rank = int.MaxValue;
        foreach (var match in matches)
        {
            if (match.Rank > rank) yield break;
            if (!match.File.Supports(type)) continue;
            rank = match.Rank;
            yield return match.File;
        }
    }

    internal Entry? Find(Type type,string name,bool throwing = false)
    {
        Entry? found = null;
        foreach (var file in Matches(type,name))
        {
            if (found == null || found == file) { found = file; continue; }
            if (throwing) throw new InvalidDataException($"同类型资源重名，请使用完整的 Assets/ 路径  ·  {name}");
            return null;
        }
        if (throwing && found == null) throw new FileNotFoundException($"找不到 {type.Name} 资源  ·  {name}");
        return found;
    }

    internal IEnumerable<Entry> FindAll(Type type,string path)
    {
        var key = path.Replace('\\','/');
        if (key.StartsWith('/')) return [];
        key = key.TrimEnd('/');
        if (key == "" || key.Equals("Assets",StringComparison.OrdinalIgnoreCase))
            return entries.Where(file => file.Supports(type));
        var folder = key + "/";
        bool explicitPath = folder.StartsWith(Prefix,StringComparison.OrdinalIgnoreCase);
        // A real directory wins over a resource folder or an unrelated file with the same short name.
        var matches = new List<Entry>();
        var best = Address.Short;
        foreach (var file in entries)
        {
            foreach (var (candidate,priority) in Paths(file))
            {
                if (priority > best || explicitPath && priority != Address.Project) break;
                if (!candidate.StartsWith(folder,StringComparison.OrdinalIgnoreCase)) continue;
                if (priority < best) { best = priority; matches.Clear(); }
                if (file.Supports(type)) matches.Add(file);
                break;
            }
        }
        return best == Address.Short ? Matches(type,key).Distinct() : matches;
    }

    internal void CopyTo(string destination)
    {
        foreach (var entry in entries) entry.CopyTo(destination);
    }
}
