using System.Text.Json;
using CuiGuang.Core;

namespace FrameWork;

/// <summary>Typed local addresses. Indexing and packaging never open a project for writing.</summary>
public sealed record AssetAddress(string Path, string Type, string Id);

internal sealed class AssetIndex
{
    public const string Prefix = "Assets/FrameWork/Asset/";
    internal sealed record Entry(string Relative, string FullName, string Id, Type Kind)
    {
        public object Read()
        {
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
    }

    internal static Type? KindOf(string ext) => ext.ToLowerInvariant() switch
    {
        ".txt" or ".json" or ".xml" or ".csv" or ".tsv" or ".yaml" => typeof(string),
        ".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp" or ".wav" or ".mp3" or ".m4a"
            or ".wma" or ".ogg" or ".glb" or ".obj" or ".gltf" or ".bin"
            or ".mp4" or ".m4v" or ".wmv" or ".avi" => typeof(byte[]),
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

    readonly Dictionary<(Type, string), Entry?> aliases = [];
    internal readonly List<Entry> Entries = [];
    internal AssetAddress[] Addresses() =>
        Entries.Select(e => new AssetAddress(Prefix + e.Relative, e.Kind.Name, e.Id)).ToArray();

    static string Key(string value) => value.Replace('\\','/').ToUpperInvariant();

    internal Entry? Find(Type type, string name, bool throwing = false)
    {
        if (!string.IsNullOrWhiteSpace(name) && aliases.TryGetValue((type, Key(name)), out var entry))
        {
            if (entry != null || !throwing) return entry;
            throw new InvalidDataException($"同类型资源重名，请使用完整路径  ·  {name}");
        }
        if (throwing) throw new FileNotFoundException($"找不到 {type.Name} 资源  ·  {name}");
        return null;
    }

    static string? ReadId(string path)
    {
        if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return null;
        if (new FileInfo(path).Length > 4096) return null;
        try
        {
            using var meta = JsonDocument.Parse(File.ReadAllBytes(path));
            if (meta.RootElement.ValueKind == JsonValueKind.Object &&
                meta.RootElement.TryGetProperty("Guid", out var id) && id.ValueKind == JsonValueKind.String &&
                Guid.TryParse(id.GetString(), out var guid) && guid != Guid.Empty) return guid.ToString("N");
        }
        catch (JsonException) { /* Unrelated sidecar formats have no CuiGuang GUID. */ }
        return null;
    }

    internal AssetIndex(string? projectRoot)
    {
        if (string.IsNullOrWhiteSpace(projectRoot)) return;
        var root = Path.GetFullPath(projectRoot);
        foreach (var part in Prefix.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            root = Path.Combine(root, part);
            if (!Directory.Exists(root)) return;
            if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("框架资源目录不能是链接。");
        }
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true, IgnoreInaccessible = false,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System
        };
        foreach (var path in Directory.EnumerateFiles(root, "*", options).Order(StringComparer.OrdinalIgnoreCase))
        {
            if (KindOf(Path.GetExtension(path)) is not { } kind) continue;
            var relative = Path.GetRelativePath(root, path).Replace('\\','/');
            if (relative.Split('/').Any(s => s.StartsWith('.'))) continue;
            var entry = new Entry(relative, path, ReadId(path + ".meta") ?? "", kind);
            Entries.Add(entry);
            void Register(Type t, string alias)
            {
                var key = (t, Key(alias));
                if (aliases.TryGetValue(key, out var other) && other != entry)
                    aliases[key] = null;
                else aliases[key] = entry;
            }
            void AddAliases(Type t)
            {
                Register(t, relative);
                Register(t, Prefix + relative);
                Register(t, Path.GetFileName(path));
                Register(t, Path.GetFileNameWithoutExtension(path));
                if (entry.Id != "") Register(t, entry.Id);
            }
            AddAliases(kind);
            if (kind == typeof(PrefabAsset)) AddAliases(typeof(UnityEngine.GameObject));
        }
    }

    internal void CopyTo(string destination)
    {
        foreach (var entry in Entries)
        {
            var path = Path.Combine(destination, Prefix, entry.Relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            // An audio file referenced by the scene may already have been staged.
            if (!File.Exists(path)) File.Copy(entry.FullName, path);
            if (entry.Id != "") ProjectDatabase.Write(path + ".meta", new { Guid = entry.Id }, false);
        }
    }
}
