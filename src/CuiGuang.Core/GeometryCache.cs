using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace CuiGuang.Core;

/// <summary>Process-independent, disposable acceleration data. Meshes remain the source of truth.</summary>
public static class GeometryCache
{
    const int Version = 1;
    const long MaxEntry = 256L << 20;
    public static long BudgetBytes { get; set; } = 1L << 30;
    public static string? DirectoryPath { get; set; } = OperatingSystem.IsBrowser() ? null :
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CuiGuang", "ClusterCache");
    static long hits, builds;
    public static long Hits => Interlocked.Read(ref hits);
    public static long Builds => Interlocked.Read(ref builds);
    static readonly object trimLock = new();

    static bool Recoverable(Exception e) => e is IOException or InvalidDataException or UnauthorizedAccessException
        or ArgumentException or NotSupportedException or OverflowException;
    internal static ClusterTree LoadOrBuild(Mesh source)
    {
        string? path = null;
        if (DirectoryPath is { Length: > 0 } root && BudgetBytes > 0 && !OperatingSystem.IsBrowser())
        {
            try
            {
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                hash.AppendData(BitConverter.GetBytes(source.VertexCount));
                hash.AppendData(MemoryMarshal.AsBytes(source.FrameVertices.AsSpan()));
                hash.AppendData(MemoryMarshal.AsBytes(source.Indices.AsSpan()));
                path = Path.Combine(root, $"v{Version}-{Convert.ToHexString(hash.GetHashAndReset())}.cgc");
                if (File.Exists(path))
                {
                    var loaded = Read(path, source);
                    Interlocked.Increment(ref hits);
                    try { File.SetLastWriteTimeUtc(path, DateTime.UtcNow); } catch (Exception e) when (Recoverable(e)) { }
                    return loaded;
                }
            }
            catch (Exception e) when (Recoverable(e)) { }
        }
        Interlocked.Increment(ref builds);
        var tree = ClusterTree.Build(source);
        if (path != null)
        {
            try { Save(path, tree); }
            catch (Exception e) when (Recoverable(e)) { /* Read-only disk or another writer. */ }
        }
        return tree;
    }

    static ClusterTree Read(string path, Mesh mesh)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        Span<byte> header = stackalloc byte[40];
        input.ReadExactly(header);
        int count = BitConverter.ToInt32(header), length = BitConverter.ToInt32(header[4..]);
        int expected = 0;
        for (int n = (mesh.Indices.Length / 3 + 127) / 128; ; n = (n+3)/4)
        {
            expected += n;
            if (n <= 1) break;
        }
        if (count != expected || length < mesh.Indices.Length || length % 3 != 0 || input.Length > MaxEntry ||
            input.Length != 40L + count * (long)Marshal.SizeOf<ClusterTree.Node>() + length * 4L)
            throw new InvalidDataException();
        var nodes = new ClusterTree.Node[count];
        var indices = new int[length];
        var a = MemoryMarshal.AsBytes(nodes.AsSpan());
        var b = MemoryMarshal.AsBytes(indices.AsSpan());
        input.ReadExactly(a);
        input.ReadExactly(b);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(a); hash.AppendData(b);
        if (!hash.GetHashAndReset().AsSpan().SequenceEqual(header[8..])) throw new InvalidDataException();
        int next = 1;
        foreach (ref readonly var node in nodes.AsSpan())
        {
            if (!float.IsFinite(node.Center.LengthSquared() + node.Extents.LengthSquared() + node.Error) ||
                node.Error < 0 || node.FirstIndex < 0 || node.IndexCount is < 0 or > VirtualGeometry.PageIndices ||
                node.IndexCount % 3 != 0 || node.FirstIndex > length - node.IndexCount ||
                node.ChildCount is < 0 or > 4 || (node.ChildCount > 0 && node.FirstChild != next) ||
                (node.ChildCount == 0 && node.IndexCount == 0)) throw new InvalidDataException();
            next += node.ChildCount;
        }
        if (next != count || indices.Any(i => (uint)i >= mesh.VertexCount)) throw new InvalidDataException();
        return new(nodes, indices);
    }

    static void Save(string path, ClusterTree tree)
    {
        var a = MemoryMarshal.AsBytes(tree.Nodes.AsSpan());
        var b = MemoryMarshal.AsBytes(tree.Indices.AsSpan());
        if (40L + a.Length + b.Length > Math.Min(MaxEntry, BudgetBytes)) return;
        var folder = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                hash.AppendData(a); hash.AppendData(b);
                output.Write(BitConverter.GetBytes(tree.Nodes.Length));
                output.Write(BitConverter.GetBytes(tree.Indices.Length));
                output.Write(hash.GetHashAndReset());
                output.Write(a); output.Write(b);
            }
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
        lock (trimLock)
        {
            long total = 0;
            foreach (var item in folder.EnumerateFiles("v*-*.cgc").OrderByDescending(f => f.LastWriteTimeUtc))
            {
                if (item.Name.Length < 71 || !item.Name.AsSpan(item.Name.Length - 68,64).ToString().All(Uri.IsHexDigit)) continue;
                if ((total += item.Length) > BudgetBytes) item.Delete();
            }
        }
    }
}
