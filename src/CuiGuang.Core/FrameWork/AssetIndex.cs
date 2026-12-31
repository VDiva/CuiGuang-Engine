using CuiGuang.Core;
using CuiGuang.Runtime;
using U = UnityEngine;

namespace FrameWork;

/// <summary>Typed local addresses. Indexing and packaging never open a project for writing.</summary>
public sealed record AssetAddress(string Path, string Type, string Id);

internal sealed class AssetIndex
{
    public const string Prefix = "Assets/";
    public const string LegacyPrefix = "Assets/FrameWork/Asset/";
    internal sealed record Entry(string Relative, string FullName, string Id, Type Kind, string? ScriptType = null)
    {
        // Keep the binary view for Load<byte[]> even when the host can play the file directly.
        public Type? UnityType => Kind == typeof(PrefabAsset) ? typeof(U.GameObject)
            : Kind == typeof(string) ? typeof(U.TextAsset)
            : Kind == typeof(byte[]) && RuntimeAssets.Video(Path.GetExtension(Relative).ToLowerInvariant())
                ? typeof(U.Video.VideoClip) : null;

        public bool Supports(Type requested)
        {
            if (ScriptType != null)
            {
                if (requested.IsAssignableFrom(typeof(U.ScriptableObject))) return true;
                if (!typeof(U.ScriptableObject).IsAssignableFrom(requested)) return false;
                return PlaySession.Current?.Scripts.AssetType(ScriptType) is { } actual
                    ? requested.IsAssignableFrom(actual) : requested.FullName == ScriptType;
            }
            if (requested == typeof(U.Object)) return UnityType != null;
            return requested.IsAssignableFrom(Kind) || requested == UnityType;
        }

        public object Read(Type requested)
        {
            if (requested == typeof(U.Video.VideoClip)) return new U.Video.VideoClip(Relative);
            if (requested == typeof(U.TextAsset))
                return new U.TextAsset(Path.GetFileNameWithoutExtension(FullName),File.ReadAllBytes(FullName));
            if (Kind == typeof(string)) return File.ReadAllText(FullName);
            if (Kind == typeof(byte[])) return File.ReadAllBytes(FullName);
            if (Kind == typeof(Scene)) return SceneFile.Load(FullName);
            if (Kind == typeof(MaterialAsset)) return MaterialAsset.Load(FullName);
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
            or ".cgworld" or ".cgfx" or ".cganim" or ".cgplay" or ".cgphys" or ".cgnav" or ".cg2d"
            or ".cgdisplay" or ".cgaudio" or ".cginput" or ".cgr" or ".cgw" => typeof(byte[]),
        ".asset" => typeof(U.ScriptableObject),
        ".prefab" => typeof(PrefabAsset),
        ".cgs" => typeof(Scene),
        ".cgmat" => typeof(MaterialAsset),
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

    enum Address { Project, Relative, Legacy, Short }
    readonly record struct Candidate(Entry File, Address Priority, bool WithoutExtension)
    {
        public int Rank => (int)Priority * 2 + (WithoutExtension ? 1 : 0);
    }
    readonly Lazy<Dictionary<string,List<Candidate>>> aliases;
    readonly Entry[] entries;
    readonly string? root;

    internal AssetIndex(string? projectRoot,bool scriptsOnly = false)
    {
        root = string.IsNullOrWhiteSpace(projectRoot) ? null : Path.GetFullPath(projectRoot);
        entries = root == null ? [] : RuntimeAssets.Enumerate(root,scriptsOnly)
            .OrderBy(e => e.Relative,StringComparer.OrdinalIgnoreCase).ToArray();
        // Inspection and packaging need only the physical entries.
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
            yield return (file.ScriptType,file.Relative,legacy != null && Find(typeof(U.ScriptableObject),legacy) == file
                ? legacy : null);
        }
    }

    static IEnumerable<(string Path,Address Priority)> Paths(Entry file)
    {
        yield return (file.Relative,Address.Project);
        string relative = file.Relative[Prefix.Length..];
        if (relative.Contains('/')) yield return (relative,Address.Relative);
        if (file.Relative.StartsWith(LegacyPrefix,StringComparison.OrdinalIgnoreCase))
            yield return (file.Relative[LegacyPrefix.Length..],Address.Legacy);
        if (RuntimeAssets.ResourceName(file.Relative) is { } resource) yield return (resource,Address.Legacy);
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
            foreach (var (path,priority) in Paths(file))
            {
                // A bare name is always a short address, including a file in the project root.
                if (priority == Address.Legacy && !path.Contains('/')) continue;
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
        // A real directory wins over a legacy folder or an unrelated file with the same short name.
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
