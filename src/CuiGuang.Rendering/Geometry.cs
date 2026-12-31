using System.Numerics;
using System.Runtime.InteropServices;
using CuiGuang.Core;
using Vortice.Direct3D11;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    public int DrawCalls { get; private set; }
    public int ShadowDrawCalls { get; private set; }
    public int InstancedObjects { get; private set; }
    public int AnimatedMeshCount => _streams.Count;

    private readonly Dictionary<(GameObject Owner, int Index), GpuMesh> _streams = new();
    private readonly List<(GameObject Owner, int Index)> _expired = new();

    // CPU skinning replaces Mesh but preserves topology, UVs and base texture. Stream positions
    // and normals in place instead of allocating an index buffer and mip chain on every update.
    private GpuMesh StreamMesh(GameObject owner, int index, Mesh mesh)
    {
        var key = (owner, index);
        if (_streams.TryGetValue(key, out var stream))
        {
            if (stream.Source == mesh) return stream;
            var old = stream.Source!;
            if (old.Indices == mesh.Indices && old.VertexCount == mesh.VertexCount &&
                old.BaseColorBgra == mesh.BaseColorBgra && old.TextureWidth == mesh.TextureWidth &&
                old.TextureHeight == mesh.TextureHeight && old.Material == mesh.Material)
            {
                stream.StreamPose(_context, mesh);
                return stream;
            }
            stream.Dispose();
            _streams.Remove(key);
        }
        return _streams[key] = new GpuMesh(_device, _context, mesh, true);
    }

    private void EvictStreams()
    {
        foreach (var (key, stream) in _streams)
        {
            if (stream.LastUsed == _frameNumber) continue;
            stream.Dispose();
            _expired.Add(key);
        }
        foreach (var key in _expired) _streams.Remove(key);
        _expired.Clear();
    }

    private const int BatchSize = 128;
    private bool _instancing;
    private readonly ID3D11Buffer _instanceBuffer;
    private readonly record struct IndexSet(ID3D11Buffer Buffer, uint Count);
    [StructLayout(LayoutKind.Sequential)]
    private struct Pose
    {
        public Matrix4x4 World, Normal;
    }

    private readonly record struct BatchKey(GpuMesh Mesh, IndexSet Geometry, Vector4 Material, Vector4 Tint,
        Vector4 Flags, Vector4 Uv, ID3D11ShaderResourceView? Albedo, ID3D11ShaderResourceView? Normal,
        ID3D11ShaderResourceView? Orm);

    private readonly Dictionary<BatchKey, int> _heads = new();
    private readonly Dictionary<(GpuMesh, IndexSet), int> _shadowHeads = new();
    private (int Next, int Count)[] _links = [];

    // Only positions affect the depth passes. Selection and material overrides must not
    // break a shadow batch. Geometry includes the LOD; animated poses have unique meshes.
    private void DrawShadowBatches(List<DrawCommand> draws, ID3D11VertexShader single, ID3D11VertexShader instanced)
    {
        if (!_instancing || draws.Count < 2)
        {
            foreach (var draw in draws) Draw(draw);
            ShadowDrawCalls += draws.Count;
            return;
        }
        if (_links.Length < draws.Count) Array.Resize(ref _links, Math.Max(_links.Length * 2, draws.Count));
        _shadowHeads.Clear();
        for (int i = draws.Count - 1; i >= 0; --i)
        {
            var draw = draws[i];
            var key = (draw.Mesh, draw.Geometry);
            ref int head = ref CollectionsMarshal.GetValueRefOrAddDefault(_shadowHeads, key, out bool found);
            if (found && _links[head].Count < BatchSize)
            {
                _links[i] = (head, _links[head].Count + 1);
                _links[head].Count = 0;
            }
            else _links[i] = (-1, 1);
            head = i;
        }
        bool batch = false;
        for (int i = 0; i < draws.Count; i++)
        {
            int count = _links[i].Count;
            if (count == 0) continue;
            if (batch != (count > 1))
            {
                batch = count > 1;
                _context.VSSetShader(batch ? instanced : single);
            }
            if (batch) UploadInstances(draws, i, count);
            Draw(draws[i], count);
            ShadowDrawCalls++;
        }
    }

    // Build index chains backwards so the earliest occurrence determines draw order.
    // Shaders read the same material and textures for every pose in a batch.
    private void DrawBatches()
    {
        DrawCalls = InstancedObjects = 0;
        if (_links.Length < _draws.Count) Array.Resize(ref _links, Math.Max(_links.Length * 2, _draws.Count));
        _heads.Clear();
        for (int i = _draws.Count - 1; i >= 0; i--)
        {
            _links[i] = (-1, 1);
            if (!_instancing) continue;
            var draw = _draws[i];
            var key = new BatchKey(draw.Mesh, draw.Geometry, draw.Data.Material, draw.Data.Tint,
                draw.Data.ObjectFlags, draw.Data.Uv, draw.Albedo, draw.Normal, draw.Orm);
            ref int next = ref CollectionsMarshal.GetValueRefOrAddDefault(_heads, key, out bool found);
            if (found && _links[next].Count < BatchSize)
            {
                _links[i] = (next, _links[next].Count + 1);
                _links[next].Count = 0;
            }
            next = i;
        }
        bool batch = false;
        ID3D11ShaderResourceView? albedo = null, normal = null, orm = null;
        for (int i = 0; i < _draws.Count; i++)
        {
            int count = _links[i].Count;
            if (count == 0) continue;
            var draw = _draws[i];
            if (batch != (count > 1))
            {
                batch = count > 1;
                _context.VSSetShader(batch ? _batchVS : _mainVS);
            }
            if (batch)
            {
                UploadInstances(_draws, i, count);
                InstancedObjects += count;
            }
            if (albedo != (draw.Albedo ?? _white)) _context.PSSetShaderResource(1, albedo = draw.Albedo ?? _white);
            if (normal != (draw.Normal ?? _white)) _context.PSSetShaderResource(4, normal = draw.Normal ?? _white);
            if (orm != (draw.Orm ?? _white)) _context.PSSetShaderResource(5, orm = draw.Orm ?? _white);
            Draw(draw, count);
            DrawCalls++;
        }
    }

    private unsafe void UploadInstances(List<DrawCommand> draws, int index, int count)
    {
        var mapped = _context.Map(_instanceBuffer, 0, MapMode.WriteDiscard);
        try
        {
            var poses = new Span<Pose>(mapped.DataPointer.ToPointer(), count);
            for (int i = 0; i < count; i++)
            {
                var data = draws[index].Data;
                poses[i] = new Pose { World = data.World, Normal = data.NormalMatrix };
                index = _links[index].Next;
            }
        }
        finally { _context.Unmap(_instanceBuffer, 0); }
    }

    private static int DetailLevel(Vector3 distances, float distance)
    {
        if (distances.Z > 0 && distance >= distances.Z) return -1;
        if (distance >= Math.Max(distances.X, distances.Y)) return 2;
        return distance >= distances.X ? 1 : 0;
    }

    private sealed partial class GpuMesh
    {
        private IndexSet? _medium, _distant;
        public Mesh? Source { get; private set; }
        public int Revision { get; private set; }

        public unsafe void StreamPose(ID3D11DeviceContext context, Mesh mesh)
        {
            var mapped = context.Map(Vertices, 0, MapMode.WriteDiscard);
            try
            {
                mesh.FrameVertices.AsSpan().CopyTo(new Span<Vertex>(mapped.DataPointer.ToPointer(), mesh.VertexCount));
            }
            finally { context.Unmap(Vertices, 0); }
            Source = mesh;
            Revision++;
            UpdateBounds(mesh);
        }

        public IndexSet Geometry(ID3D11Device device, Mesh mesh, int level)
        {
            if (level == 0 || IndexCount < 300) return new(Indices, IndexCount);
            var cached = level == 1 ? _medium : _distant;
            if (cached.HasValue) return cached.Value;

            // Collapse nearby vertices onto one original vertex. Keep the original vertex buffer
            // (and UVs) intact, so moving the camera back restores full geometry immediately.
            int cells = level == 1 ? 21 : 9;
            float step = MathF.Max(.00001f, MathF.Max(Extents.X, MathF.Max(Extents.Y, Extents.Z)) * 2 / cells);
            var representatives = new Dictionary<(int, int, int), int>();
            var remap = new int[mesh.VertexCount];
            for (int i = 0; i < remap.Length; i++)
            {
                var p = (mesh.FrameVertices[i].Position - Center + Extents) / step;
                var key = ((int)p.X, (int)p.Y, (int)p.Z);
                if (!representatives.TryGetValue(key, out int value)) representatives.Add(key, value = i);
                remap[i] = value;
            }
            var indices = mesh.Indices;
            var reduced = new List<int>();
            for (int i = 0; i + 2 < indices.Length; i += 3)
            {
                int a = remap[indices[i]], b = remap[indices[i + 1]], c = remap[indices[i + 2]];
                if (a == b || b == c || c == a) continue;
                reduced.Add(a); reduced.Add(b); reduced.Add(c);
            }
            // Sparse geometry may collapse completely. Cache the fallback to avoid retrying every frame.
            var result = reduced.Count > 0 && reduced.Count < indices.Length
                ? new IndexSet(device.CreateBuffer(reduced.ToArray(), BindFlags.IndexBuffer, ResourceUsage.Immutable), (uint)reduced.Count)
                : new IndexSet(Indices, IndexCount);
            if (level == 1) _medium = result; else _distant = result;
            return result;
        }

        private void ReleaseReduced()
        {
            if (_medium is { } middle && !ReferenceEquals(middle.Buffer, Indices)) middle.Buffer.Dispose();
            if (_distant is { } far && !ReferenceEquals(far.Buffer, Indices)) far.Buffer.Dispose();
        }
    }
}
