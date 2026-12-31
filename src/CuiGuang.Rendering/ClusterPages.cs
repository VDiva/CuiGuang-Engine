using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using CuiGuang.Core;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    /// <summary>Main view before GPU occlusion. Page counters include shadows and reflections.</summary>
    public readonly record struct ClusterStatistics(int Meshes, int Building, int Failed, int SourceTriangles,
        int Clusters, int Triangles, int LoadedPages, int ResidentPages, long ResidentBytes, int IndirectDraws);

    public ClusterStatistics ClusterStats => new(_clusterMeshes, _clusterBuilding, _clusterFailed, _clusterSource,
        _candidateClusters.Count, _clusterTriangles, _loadedPages, _pages.Count, _residentBytes, _indirectDraws);

    /// <summary>Soft upload limit per frame. A complete coarse surface always takes priority.</summary>
    public long ClusterUploadBudgetBytes { get; set; } = 8L << 20;
    public bool HasPendingGeometry => _clusterBuilding > 0 || _refining;
    private bool _refining;
    private long _uploadedBytes;

    private int _clusterMeshes, _clusterBuilding, _clusterFailed, _clusterSource, _clusterTriangles, _loadedPages, _indirectDraws;
    private long _residentBytes;
    private readonly Dictionary<ClusterData.Page, LinkedListNode<ResidentPage>> _pages = new();
    private readonly LinkedList<ResidentPage> _recentPages = new();
    private readonly List<int> _cut = new();
    private readonly List<IndexSet> _clusterRanges = new();

    private static bool CanCluster(GameObject obj, Mesh mesh, LodGroupComponent? lod, bool animated,
        MaterialSlot? slot, SurfaceModel model) =>
        lod is { Enabled: true, VirtualGeometry: true } && !animated && VirtualGeometry.Supports(mesh) &&
        model is >= SurfaceModel.Standard and <= SurfaceModel.Distant && model != SurfaceModel.Water &&
        !Blended(slot, (slot?.Tint ?? obj.Tint).W, model);

    private ClusterData? ReadyClusters(Mesh mesh)
    {
        var task = VirtualGeometry.Request(mesh);
        if (task.IsCompletedSuccessfully) return task.Result;
        if (task.IsFaulted) { _ = task.Exception; _clusterFailed++; }
        else _clusterBuilding++;
        return null;
    }

    private void BeginClusterFrame()
    {
        _clusterMeshes = _clusterBuilding = _clusterFailed = _clusterSource = _clusterTriangles = 0;
        _loadedPages = _indirectDraws = 0;
        _refining = false;
        _uploadedBytes = 0;
        _clusterDraws.Clear();
        _candidateClusters.Clear();
        _clusterRanges.Clear();
        PollClusterQuery();
    }

    // A mesh shared by many instances or render passes shares the actual GPU pages.
    private sealed class ResidentPage : IDisposable
    {
        public readonly ClusterData.Page Source;
        public readonly ID3D11Buffer Vertices, Indices;
        public readonly ID3D11ShaderResourceView View;
        public int LastUsed;
        public long Bytes => (long)Source.VertexIds.Length * Unsafe.SizeOf<Vertex>() + Source.Indices.Length * 4L;

        public ResidentPage(ID3D11Device device, ClusterData.Page page, Vertex[] vertices)
        {
            Source = page;
            var packed = ArrayPool<Vertex>.Shared.Rent(page.VertexIds.Length);
            try
            {
                for (int i = 0; i < page.VertexIds.Length; i++) packed[i] = vertices[page.VertexIds[i]];
                Vertices = device.CreateBuffer<Vertex>(packed.AsSpan(0, page.VertexIds.Length),
                    BindFlags.VertexBuffer, ResourceUsage.Immutable);
                Indices = device.CreateBuffer(page.Indices, BindFlags.IndexBuffer | BindFlags.ShaderResource, ResourceUsage.Immutable);
                View = device.CreateShaderResourceView(Indices, new ShaderResourceViewDescription
                {
                    Format = Format.R32_UInt, ViewDimension = ShaderResourceViewDimension.Buffer,
                    Buffer = new BufferShaderResourceView { NumElements = (uint)page.Indices.Length }
                });
            }
            catch { Dispose(); throw; }
            finally { ArrayPool<Vertex>.Shared.Return(packed); }
        }
        public void Dispose()
        {
            View?.Dispose();
            Indices?.Dispose();
            Vertices?.Dispose();
        }
    }

    private ResidentPage UsePage(ClusterData.Page source, Mesh mesh)
    {
        if (!_pages.TryGetValue(source, out var node))
        {
            var page = new ResidentPage(_device, source, mesh.FrameVertices);
            node = _recentPages.AddLast(page);
            _pages.Add(source, node);
            _residentBytes += page.Bytes;
            _uploadedBytes += page.Bytes;
            _loadedPages++;
        }
        else if (node.Value.LastUsed != _frameNumber)
        {
            _recentPages.Remove(node);
            _recentPages.AddLast(node);
        }
        node.Value.LastUsed = _frameNumber;
        return node.Value;
    }

    // The soft limit applies to cold pages. Never evict the current frame's working set.
    private void RetireClusterPages()
    {
        const long budget = 128L << 20;
        while (_recentPages.First?.Value is { } page && page.LastUsed != _frameNumber &&
            (_residentBytes > budget || _frameNumber - page.LastUsed > ResourceEvictionFrames))
        {
            _recentPages.RemoveFirst();
            _pages.Remove(page.Source);
            _residentBytes -= page.Bytes;
            page.Dispose();
        }
    }

    private void DisposeClusters()
    {
        foreach (var page in _recentPages) page.Dispose();
        _pages.Clear();
        _recentPages.Clear();
        _clusterRanges.Clear();
        _clusterDraws.Clear();
        _clusterCompute?.Dispose();
    }

    // For row-vector clip coordinates, d(x/w) = (dx - ndc.x * dw) / w.
    // Bound both endpoints of [-1,1] and use the nearest w of the transformed
    // box. This also handles orthographic cameras, shear and negative scales.
    private readonly struct ClusterView
    {
        private readonly Frustum _frustum;
        private readonly Vector3 _w;
        private readonly float _offset, _scale;

        public ClusterView(Matrix4x4 clip, int width, int height, float pixelError)
        {
            _frustum = new(clip);
            _w = new(clip.M14, clip.M24, clip.M34);
            _offset = clip.M44;
            var x = new Vector3(clip.M11, clip.M21, clip.M31);
            var y = new Vector3(clip.M12, clip.M22, clip.M32);
            float dx = MathF.Max((x + _w).Length(), (x - _w).Length()) * width;
            float dy = MathF.Max((y + _w).Length(), (y - _w).Length()) * height;
            _scale = .5f * MathF.Max(dx, dy) / pixelError;
        }

        // If one child needs a page above the upload budget, roll back the
        // entire sibling set. Render its nearest resident ancestor exactly once.
        // Previously requested pages remain warm for the next frame.
        public bool Visit(Renderer renderer, ClusterData data, Mesh mesh, int index, bool canDefer)
        {
            ref readonly var node = ref data.Nodes[index];
            if (!_frustum.Intersects(node.Center, node.Extents, Matrix4x4.Identity)) return true;
            float w = Vector3.Dot(node.Center, _w) + _offset - Vector3.Dot(node.Extents, Vector3.Abs(_w));
            if (node.ChildCount > 0 && (node.IndexCount == 0 || w <= 0 || node.Error * _scale > w))
            {
                int checkpoint = renderer._cut.Count;
                int child = 0;
                for (; child < node.ChildCount; ++child)
                    if (!Visit(renderer, data, mesh, node.FirstChild + child, canDefer || node.IndexCount > 0)) break;
                if (child == node.ChildCount) return true;
                renderer._cut.RemoveRange(checkpoint, renderer._cut.Count - checkpoint);
                if (node.IndexCount == 0) return false;
            }
            var source = data.Pages[data.PageOf[index]];
            if (canDefer && renderer._uploadedBytes > 0 && renderer._uploadedBytes >= renderer.ClusterUploadBudgetBytes
                && !renderer._pages.ContainsKey(source))
            {
                renderer._refining = true;
                return false;
            }
            renderer.UsePage(source, mesh);
            renderer._cut.Add(index);
            return true;
        }
    }

    // The main view records cluster bounds for the compute pass. Auxiliary
    // views merge adjacent index ranges and use the existing instanced passes.
    private void SelectClusters(in Item item, in Matrix4x4 world, in Matrix4x4 vp, int width, int height,
        in DrawCommand material = default)
    {
        var data = item.Clusters!;
        bool main = material.Mesh != null;
        _cut.Clear();
        _clusterRanges.Clear();
        var mesh = item.Owner.Meshes[item.Index];
        new ClusterView(world * vp, width, height, item.PixelError).Visit(this, data, mesh, 0, false);
        _cut.Sort();
        int start = 0;
        while (start < _cut.Count)
        {
            int pageIndex = data.PageOf[_cut[start]];
            var page = _pages[data.Pages[pageIndex]].Value;
            int first = _candidateClusters.Count;
            int count = 0, offset = data.Nodes[_cut[start]].FirstIndex;
            bool contiguous = true;
            do
            {
                ref readonly var node = ref data.Nodes[_cut[start++]];
                if (main)
                {
                    _candidateClusters.Add(new(node.Center, (uint)node.FirstIndex, node.Extents, (uint)node.IndexCount));
                    contiguous &= offset + count == node.FirstIndex;
                }
                else if (offset + count != node.FirstIndex)
                {
                    _clusterRanges.Add(new(page.Indices, (uint)count, (uint)offset, page.Vertices));
                    offset = node.FirstIndex;
                    count = 0;
                }
                count += node.IndexCount;
            } while (start < _cut.Count && data.PageOf[_cut[start]] == pageIndex);

            var range = new IndexSet(page.Indices, (uint)count, (uint)offset, page.Vertices);
            if (main)
            {
                _clusterTriangles += count / 3;
                VisibleTriangleCount += count / 3;
                _clusterDraws.Add(new(material with { Geometry = range }, page.View, first,
                    _candidateClusters.Count - first, contiguous));
            }
            else _clusterRanges.Add(range);
        }
    }

    private void QueueClusters(in Item item, in Matrix4x4 world, in Matrix4x4 vp, float depth)
    {
        _clusterMeshes++;
        _clusterSource += (int)(item.Mesh.IndexCount / 3);
        var data = new ObjectData { World = world, NormalMatrix = item.Normal };
        if (item.Selected) data.ObjectFlags.X = 1;
        SelectClusters(item, world, vp, _width, _height, MakeDraw(item, default, data, depth));
    }

    private void ClusterShadow(in Item item, in Matrix4x4 world, in Matrix4x4 vp, ShadowCascade cascade)
    {
        SelectClusters(item, world, vp, (int)cascade.Size, (int)cascade.Size);
        var mask = CasterMask(item.Owner, item.Index, item.Mesh, cascade.Reflective);
        foreach (var range in _clusterRanges) cascade.Add(item.Mesh, range, world, (int)item.Model, mask);
    }
}
