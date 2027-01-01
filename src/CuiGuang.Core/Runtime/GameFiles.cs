using System.Collections.Concurrent;
using CuiGuang.Core;

namespace CuiGuang.Runtime;

/// <summary>Read-only view of game data. Only explicitly mounted game roots replace disk reads.</summary>
public static class GameFiles
{
    sealed class Mounted(GameArchive archive)
    {
        internal readonly GameArchive Archive = archive;
        internal int References;
    }

    sealed class Lease(Mounted mount) : IDisposable
    {
        bool disposed;
        public void Dispose()
        {
            lock (mounts)
            {
                if (disposed) return;
                disposed = true;
                if (--mount.References == 0) mounts.TryRemove(mount.Archive.Root,out _);
            }
        }
    }

    static readonly ConcurrentDictionary<string,Mounted> mounts = new(StringComparer.OrdinalIgnoreCase);

    public static IDisposable? Mount(string root)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        lock (mounts)
        {
            if (!mounts.TryGetValue(root,out var lease))
            {
                if (!File.Exists(GameArchive.Location(root))) return null; // legacy loose distribution
                mounts[root] = lease = new(new GameArchive(root));
            }
            lease.References++;
            return new Lease(lease);
        }
    }

    public static ProjectSettings Build(Scene scene,string? projectRoot,string outputRoot,byte[]? scripts)
    {
        // Only the generated snapshot needs scratch space. Project files stream directly into the pack.
        var scratch = Directory.CreateTempSubdirectory("CuiGuang-Snapshot-");
        try
        {
            var assets = RuntimeAssets.StageSnapshot(scene,projectRoot,scratch.FullName,scripts);
            using var writer = new GameArchive.Writer(outputRoot);
            foreach (var (file,path) in GameArchive.Sources(scratch.FullName,assets))
            {
                using var input = File.OpenRead(path);
                writer.Add(file,input);
            }
            writer.Finish();
            return ProjectSettings.Load(scratch.FullName);
        }
        finally { scratch.Delete(true); }
    }

    internal static GameArchive? At(string root) => mounts.IsEmpty ? null :
        mounts.GetValueOrDefault(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)))?.Archive;

    static GameArchive? Resolve(string path, out string relative)
    {
        relative = "";
        if (mounts.IsEmpty) return null;
        var full = Path.GetFullPath(path);
        for (var dir = Path.GetDirectoryName(full); dir != null; dir = Path.GetDirectoryName(dir))
        {
            if (!mounts.TryGetValue(dir,out var lease)) continue;
            relative = Path.GetRelativePath(dir,full).Replace('\\','/');
            if (relative.StartsWith("Assets/",StringComparison.OrdinalIgnoreCase) ||
                relative.StartsWith("ProjectSettings/",StringComparison.OrdinalIgnoreCase) ||
                relative.Equals("Game.cgs",StringComparison.OrdinalIgnoreCase) ||
                relative.Equals("Game.scene",StringComparison.OrdinalIgnoreCase) ||
                relative.Equals("Scripts.dll",StringComparison.OrdinalIgnoreCase))
                return lease.Archive;
            break;
        }
        return null;
    }

    public static string? RootFor(string path) => Resolve(path,out _)?.Root;
    public static bool IsPacked(string path) => Resolve(path,out var name)?.Find(name) != null;
    public static bool Exists(string path) => Resolve(path,out var name) is { } pack
        ? pack.Find(name) != null : File.Exists(path);
    public static long Length(string path) => Resolve(path,out var name) is { } pack
        ? (pack.Find(name) ?? throw new FileNotFoundException("包内资源不存在。",name)).File.Length : new FileInfo(path).Length;

    public static Stream OpenRead(string path) => Resolve(path,out var name) is { } pack
        ? pack.Open(pack.Find(name) ?? throw new FileNotFoundException("包内资源不存在。",name)) : File.OpenRead(path);

    public static byte[] ReadAllBytes(string path)
    {
        using var input = OpenRead(path);
        var bytes = new byte[checked((int)input.Length)];
        input.ReadExactly(bytes);
        return bytes;
    }

    public static string ReadAllText(string path)
    {
        using var reader = new StreamReader(OpenRead(path));
        return reader.ReadToEnd();
    }

    public static IEnumerable<string> ReadLines(string path)
    {
        using var reader = new StreamReader(OpenRead(path));
        while (reader.ReadLine() is { } line) yield return line;
    }
}
