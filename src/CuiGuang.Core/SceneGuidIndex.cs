using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace CuiGuang.Core;

// Read-only project index. ProjectDatabase.Refresh may repair IDs by
// writing sidecars, which would hide a duplicate during scene save/open.
// Validate the directory on each operation, even before watcher delivery.
internal sealed class SceneGuidIndex
{
    readonly record struct Stamp(long FileId,long Changed,long Written,long Size);
    readonly record struct Entry(Stamp Stamp,string? Guid);
    sealed record Snapshot(string Root,Dictionary<string,Entry> Entries,
        Dictionary<string,string> Absolute,Dictionary<string,string> Relative);
    Snapshot? current;

    sealed class Scan
    {
        public Dictionary<string,Entry> Pending = new(StringComparer.Ordinal);
        public readonly HashSet<string> Files = new(StringComparer.OrdinalIgnoreCase);
        public readonly Stack<string> Directories = new();
        public readonly byte[] Buffer = new byte[64*1024];
    }

    // Published dictionaries are never mutated. Bound shared metadata to two
    // projects and cap both entry count and string storage for each one.
    // Larger projects still benefit from their document's own local index.
    const int MaxEntries = 16_384, MaxCharacters = 4 * 1024 * 1024;
    static readonly object gate = new();
    static Snapshot? recent, previous;
    static Scan? idle;

    static Snapshot? Find(string root)
    {
        lock (gate)
        {
            if (recent?.Root == root) return recent;
            if (previous?.Root != root) return null;
            (recent,previous)=(previous,recent);
            return recent;
        }
    }

    static void Publish(Snapshot snapshot,long characters)
    {
        lock (gate)
        {
            if (recent?.Root == snapshot.Root) recent = null;
            if (previous?.Root == snapshot.Root) previous = null;
            if (snapshot.Entries.Count > MaxEntries || characters > MaxCharacters) return;
            if (recent != null) previous = recent;
            recent = snapshot;
        }
    }

    internal static IReadOnlyDictionary<string,string>? ResolveStandalone(string root,bool relative) =>
        Read(null,root,relative);

    // The runtime also reads hidden sidecars on visible assets. Defer to its
    // alias resolver whenever a scene snapshot cannot establish uniqueness.
    internal static IReadOnlyDictionary<string,string>? RuntimePaths(string root)
    {
        if (string.IsNullOrWhiteSpace(root) || Runtime.GameFiles.At(root) != null) return null;
        try { return Read(null,root,true,runtime:true); }
        catch (InvalidDataException) { return null; } // AssetIndex resolves duplicates by type and priority.
    }

    public IReadOnlyDictionary<string,string>? Resolve(string projectRoot,bool relativePaths) =>
        Read(this,projectRoot,relativePaths);

    // Return null on unsupported volumes or failed enumeration. SceneFile
    // then uses the ordinary uncached resolver, never a partial snapshot.
    static IReadOnlyDictionary<string,string>? Read(SceneGuidIndex? owner,string projectRoot,bool relativePaths,bool runtime=false)
    {
        if (!OperatingSystem.IsWindows() || !Path.IsPathFullyQualified(projectRoot) ||
            projectRoot.StartsWith(@"\\",StringComparison.Ordinal)) return null;
        // A thumbnail worker can load while the editor is reading another
        // project. Share only snapshots, never a live traversal or its buffers.
        var scan = Interlocked.Exchange(ref idle,null) ?? new Scan();
        try
        {
            string assets = Path.Combine(projectRoot,"Assets");
            if ((File.GetAttributes(assets) & FileAttributes.ReparsePoint) != 0 ||
                new DriveInfo(projectRoot) is not { DriveType: DriveType.Fixed, DriveFormat: "NTFS" })
                return null;
            var current = owner?.current;
            var prior = current?.Root == projectRoot ? current : Find(projectRoot);
            scan.Directories.Push(assets);
            while (scan.Directories.TryPop(out string? folder))
                if (!ReadDirectory(scan,folder,prior,runtime)) return null;

            var pending=scan.Pending;
            bool changed = prior == null;
            // Orphaned sidecars must not make a missing asset appear valid.
            foreach (var (path,item) in pending)
            {
                if (!scan.Files.Contains(path) && !(path.EndsWith(".meta",StringComparison.OrdinalIgnoreCase) &&
                    File.Exists(path) && (File.GetAttributes(path)&FileAttributes.ReparsePoint)==0))
                { pending.Remove(path); continue; }
                if (prior != null && prior.Entries.TryGetValue(path,out var old) && old.Stamp==item.Stamp)
                    pending[path]=old;
                else
                {
                    changed=true;
                    string? guid;
                    try { guid=SceneFile.ReadSceneGuid(path+".meta"); }
                    catch(JsonException) { guid=null; }
                    pending[path]=item with { Guid=guid };
                }
            }
            if (changed || prior == null || prior.Entries.Count!=pending.Count)
            {
                // Build privately. A failed refresh must leave other readers'
                // maps intact, and duplicates must fail on every retry.
                var absolute = new Dictionary<string,string>(pending.Count,StringComparer.OrdinalIgnoreCase);
                var relative = new Dictionary<string,string>(pending.Count,StringComparer.OrdinalIgnoreCase);
                long characters=projectRoot.Length;
                foreach(var (path,item) in pending)
                {
                    characters+=path.Length;
                    if (item.Guid is not {} guid) continue;
                    if (!absolute.TryAdd(guid,path)) throw new InvalidDataException($"资源 GUID 重复 · {path}");
                    var local=Path.GetRelativePath(projectRoot,path).Replace('\\','/');
                    relative.Add(guid,local);
                    characters+=guid.Length+local.Length;
                }
                prior=new(projectRoot,pending,absolute,relative);
                scan.Pending=new(StringComparer.Ordinal);
                Publish(prior,characters);
            }
            if (owner != null) owner.current=prior;
            return relativePaths ? prior.Relative : prior.Absolute;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
        finally
        {
            scan.Pending.Clear();
            scan.Files.Clear();
            scan.Directories.Clear();
            if (scan.Files.EnsureCapacity(0)<=4*MaxEntries && scan.Pending.EnsureCapacity(0)<=2*MaxEntries &&
                scan.Directories.EnsureCapacity(0)<=MaxEntries)
                Interlocked.CompareExchange(ref idle,scan,null);
        }
    }

    // FileIdBothDirectoryInfo supplies NTFS ChangeTime and FileId with the
    // directory entry. Unlike LastWriteTime and length alone these detect an
    // in-place same-size rewrite with restored mtime, or atomic replacement.
    const int headerBytes=104;
    [StructLayout(LayoutKind.Explicit,Size=headerBytes)]
    struct DirectoryEntry
    {
        [FieldOffset(0)] public int Next;
        [FieldOffset(24)] public long Written;
        [FieldOffset(32)] public long Changed;
        [FieldOffset(40)] public long Size;
        [FieldOffset(56)] public FileAttributes Attributes;
        [FieldOffset(60)] public int NameBytes;
        [FieldOffset(96)] public long FileId;
    }

    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern SafeFileHandle CreateFile(string path,int access,FileShare share,IntPtr security,
        FileMode mode,int flags,IntPtr template);

    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle handle,int info,[Out] byte[] data,int length);

    // A warm scan should not allocate another full path for every known file.
    static string PathKey(string folder,ReadOnlySpan<char> name,Snapshot? prior)
    {
        if (prior != null)
        {
            Span<char> path = stackalloc char[512];
            if (Path.TryJoin(folder,name,path,out int length) &&
                prior.Entries.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(path[..length],out var key,out _))
                return key;
        }
        return Path.Join(folder,name);
    }

    static bool ReadDirectory(Scan scan,string folder,Snapshot? prior,bool runtime)
    {
        const int listDirectory=1, backupSemantics=0x02000000, fileIdBothDirectoryInfo=10, noMoreFiles=18;
        using var handle=CreateFile(folder,listDirectory,FileShare.ReadWrite|FileShare.Delete,IntPtr.Zero,
            FileMode.Open,backupSemantics,IntPtr.Zero);
        if(handle.IsInvalid) return false;
        var buffer=scan.Buffer;
        while(GetFileInformationByHandleEx(handle,fileIdBothDirectoryInfo,buffer,buffer.Length))
        {
            ReadOnlySpan<byte> remaining=buffer;
            while(true)
            {
                if(!MemoryMarshal.TryRead(remaining,out DirectoryEntry entry) || entry.NameBytes<=0 ||
                    (entry.NameBytes&1)!=0 || entry.NameBytes>remaining.Length-headerBytes) return false;
                var name=MemoryMarshal.Cast<byte,char>(remaining.Slice(headerBytes,entry.NameBytes));
                var attr=entry.Attributes;
                if ((attr&FileAttributes.ReparsePoint)==0 && !name.SequenceEqual(".") && !name.SequenceEqual(".."))
                {
                    bool visible=(attr&(FileAttributes.Hidden|FileAttributes.System))==0;
                    if ((attr&FileAttributes.Directory)!=0)
                    {
                        if(visible) scan.Directories.Push(Path.Join(folder,name));
                    }
                    else if(name.EndsWith(".meta",StringComparison.OrdinalIgnoreCase))
                    {
                        if(runtime && !visible && entry.Size<=4096) return false;
                        if(visible && entry.Size<=4096 && !scan.Pending.TryAdd(PathKey(folder,name[..^5],prior),
                            new(new(entry.FileId,entry.Changed,entry.Written,entry.Size),null))) return false;
                    }
                    // AssetIndex treats full paths as case insensitive, including
                    // in NTFS folders configured to allow case-only duplicates.
                    else if (!scan.Files.Add(PathKey(folder,name,prior)) && runtime) return false;
                }
                if(entry.Next==0) break;
                if(entry.Next<headerBytes+entry.NameBytes || entry.Next>=remaining.Length) return false;
                remaining=remaining[entry.Next..];
            }
        }
        return Marshal.GetLastPInvokeError()==noMoreFiles;
    }
}
