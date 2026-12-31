using System.Collections.Concurrent;
using CuiGuang.Core;

namespace CuiGuang.Runtime;

// Keep the disk graph separate from the unsaved, live scene. Binding a row to
// this immutable asset catalogue also covers GUID moves and ambiguous filenames.
internal sealed class ReferenceCache
{
    sealed record Entry(long Stamp, long Size, AuditRow[] Rows);
    readonly ConcurrentDictionary<string, Entry> entries = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string,ProjectAsset> catalogue;
    static ReferenceCache? current;
    static int reads;
    internal static int Reads => Volatile.Read(ref reads);
    ReferenceCache(ProjectAsset[] files) => catalogue = files.ToDictionary(a=>a.Path,StringComparer.OrdinalIgnoreCase);

    internal static ReferenceCache For(ProjectAsset[] files)
    {
        var old = Volatile.Read(ref current);
        if (old != null && old.catalogue.Count == files.Length && files.All(f=>
            old.catalogue.TryGetValue(f.Path,out var before) && before.Id==f.Id && before.Path==f.Path &&
            (f.Extension!=".prefab" || before.Modified==f.Modified && before.Size==f.Size))) return old;
        var next = new ReferenceCache(files);
        Volatile.Write(ref current,next);
        return next;
    }
    internal bool TryRead(ProjectAsset file, List<AuditRow> result)
    {
        if (entries.TryGetValue(file.Path,out var cached) && cached.Stamp==file.Modified && cached.Size==file.Size)
        {
            result.AddRange(cached.Rows);
            return true;
        }
        Interlocked.Increment(ref reads);
        return false;
    }
    internal void Remember(ProjectAsset file, List<AuditRow> rows, int start)
    {
        if (rows.Count>start && rows[^1] is {Level:Finding.Error,Kind:"文件"}) return;
        var info=new FileInfo(file.Path);
        if(info.Exists && info.LastWriteTimeUtc.Ticks==file.Modified && info.Length==file.Size)
            entries[file.Path]=new(file.Modified,file.Size,rows.GetRange(start,rows.Count-start).ToArray());
    }
}
