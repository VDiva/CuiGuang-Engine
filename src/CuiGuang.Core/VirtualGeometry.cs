using System.Runtime.CompilerServices;

namespace CuiGuang.Core;

/// <summary>Optional precomputation for immutable static meshes. No graphics device is needed.</summary>
public static class VirtualGeometry
{
    public const int MinimumTriangles = 1024;
    internal const int PageIndices = 3 * 32768;
    static readonly ConditionalWeakTable<Mesh, Lazy<Task<ClusterData>>> Cache = new();
    // Keep background imports from competing with each other for unbounded scratch space.
    static readonly SemaphoreSlim Workers = new(Math.Clamp(Environment.ProcessorCount / 4, 1, 2));

    internal static bool Supports(Mesh mesh) => mesh.Pose == null && mesh.VertexCount > 0 &&
        mesh.Indices.Length >= MinimumTriangles * 3 && mesh.Indices.Length % 3 == 0;

    /// <summary>Call during loading to avoid displaying the distance LOD while the first build runs.</summary>
    public static Task PrepareAsync(Mesh mesh)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        return Supports(mesh) ? Request(mesh) : Task.CompletedTask;
    }

    internal static Task<ClusterData> Request(Mesh mesh) =>
        Cache.GetValue(mesh, static source => new(() => BuildAsync(source))).Value;

    static async Task<ClusterData> BuildAsync(Mesh source)
    {
        await Workers.WaitAsync().ConfigureAwait(false);
        try { return await Task.Run(() => new ClusterData(GeometryCache.LoadOrBuild(source))).ConfigureAwait(false); }
        finally { Workers.Release(); }
    }
}

// A page can be uploaded independently. Rebase once on the worker, keeping only
// source vertex IDs so the cache never duplicates the complete vertex payload.
internal sealed class ClusterData
{
    internal readonly record struct Page(int[] VertexIds, int[] Indices);
    public ClusterTree.Node[] Nodes { get; }
    public int[] PageOf { get; }
    public Page[] Pages { get; }

    public ClusterData(ClusterTree tree)
    {
        Nodes = (ClusterTree.Node[])tree.Nodes.Clone();
        PageOf = new int[Nodes.Length];
        var pages = new List<Page>();
        var remap = new Dictionary<int, int>();
        var vertices = new List<int>();
        var indices = new List<int>();

        void Flush()
        {
            if (indices.Count == 0) return;
            pages.Add(new(vertices.ToArray(), indices.ToArray()));
            remap.Clear();
            vertices.Clear();
            indices.Clear();
        }

        for (int i = 0; i < Nodes.Length; i++)
        {
            ref var node = ref Nodes[i];
            if (node.IndexCount == 0) continue;
            if (indices.Count + node.IndexCount > VirtualGeometry.PageIndices) Flush();
            PageOf[i] = pages.Count;
            var source = tree.Indices.AsSpan(node.FirstIndex, node.IndexCount);
            node = node with { FirstIndex = indices.Count };
            foreach (int id in source)
            {
                if (!remap.TryGetValue(id, out int local))
                {
                    local = vertices.Count;
                    vertices.Add(id);
                    remap.Add(id, local);
                }
                indices.Add(local);
            }
        }
        Flush();
        Pages = pages.ToArray();
    }
}
