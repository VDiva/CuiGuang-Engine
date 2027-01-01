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
    public int AnimatedMeshCount { get; private set; }
    public int GpuSkinnedMeshCount { get; private set; }
    public int CachedAnimatedMeshCount => _streams.Count;

    private readonly Dictionary<(GameObject Owner, int Index), GpuMesh> _streams = new();
    private readonly List<(GameObject Owner, int Index)> _expired = new();

    // GPU streams reuse bind vertices and joint weights. The CPU fallback streams
    // deformed vertices in place, retaining topology, UVs and base texture.
    private GpuMesh StreamMesh(GameObject owner, int index, Mesh mesh)
    {
        var key = (owner, index);
        if (_streams.TryGetValue(key, out var stream))
        {
            if (stream.Source == mesh) return stream;
            var old = stream.Source;
            if (ReferenceEquals(old.Skin?.Attributes, mesh.Skin?.Attributes) && old.Skin?.Source == mesh.Skin?.Source &&
                old.Skin?.Bones.Length == mesh.Skin?.Bones.Length &&
                old.Indices == mesh.Indices && old.VertexCount == mesh.VertexCount && old.ToonHeadWeights == mesh.ToonHeadWeights &&
                old.BaseColorBgra == mesh.BaseColorBgra && old.TextureWidth == mesh.TextureWidth &&
                old.TextureHeight == mesh.TextureHeight && old.Material == mesh.Material)
            {
                stream.StreamPose(_context, mesh);
                return stream;
            }
            stream.Dispose();
            _streams.Remove(key);
        }
        return _streams[key] = new GpuMesh(this, mesh, true);
    }

    private void EvictStreams()
    {
        foreach (var (key, stream) in _streams)
        {
            if (_frameNumber - stream.LastUsed <= ResourceEvictionFrames) continue;
            stream.Dispose();
            _expired.Add(key);
        }
        foreach (var key in _expired) _streams.Remove(key);
        _expired.Clear();
    }

    private const int BatchSize = 4096;
    private bool _instancing;
    private readonly ID3D11Buffer _instanceBuffer;
    private readonly ID3D11ShaderResourceView _instanceView;
    private readonly record struct IndexSet(ID3D11Buffer Buffer, uint Count, uint Start = 0,
        ID3D11Buffer? PageVertices = null);
    [StructLayout(LayoutKind.Sequential)]
    private struct Pose
    {
        public Matrix4x4 World, Normal;
        public Vector4 Tint;
    }

    private readonly record struct BatchKey(GpuMesh Mesh, IndexSet Geometry, Vector4 Material, Vector4 Tint,
        Vector4 Flags, Vector4 Uv, Vector4 RenderFlags, Vector4 Grain, Vector4 Transmission, Vector4 Swell,
        bool DoubleSided, ID3D11ShaderResourceView? Albedo,
        ID3D11ShaderResourceView? Normal, ID3D11ShaderResourceView? Orm, ID3D11ShaderResourceView? Disturbance,
        ID3D11ShaderResourceView? NearShore, ID3D11ShaderResourceView? Lightmap,
        Vector4 BakeOrigin, Vector4 BakeScale, Vector4 ProbeAmbient,
        Vector4 Toon, Vector4 Shade, Vector4 DeepShade, Vector4 Motion, Vector4 Glow,
        ID3D11ShaderResourceView? EmissionMap, LayerData Layer, Vector4 UvFlags, Vector2[]? SecondaryUV,
        ID3D11ShaderResourceView? HeightMap, ID3D11ShaderResourceView? DetailMap, SurfaceShaderProgram? Graph);

    private readonly Dictionary<BatchKey, int> _heads = new();
    private readonly Dictionary<(GpuMesh, IndexSet, float, ShadowMask), int> _shadowHeads = new();
    private (int Next, int Count)[] _links = [];

    // A run shares one dictionary lookup. Update its head on every link so
    // earlier runs of the same key can still fill a partial instance buffer.
    private void LinkInstance(int index, ref int head, bool found)
    {
        if (found && _links[head].Count < BatchSize)
        {
            _links[index] = (head, _links[head].Count + 1);
            _links[head].Count = 0;
        }
        else _links[index] = (-1, 1);
        head = index;
    }

    private static (GpuMesh Mesh, IndexSet Geometry, float Kind, ShadowMask Mask) ShadowKeyFor(in DrawCommand draw) =>
        (draw.Mesh, draw.Geometry, draw.Data.Material.W,
            new ShadowMask(draw.Data.RenderFlags.Y, draw.Data.Tint, draw.Data.Uv,
                draw.Albedo, draw.Data.Material.Y, draw.Orm, draw.Data.Motion));

    // Only reflective shadow maps need the full tint of opaque casters.
    private void DrawShadowBatches(List<DrawCommand> draws, ID3D11VertexShader single, ID3D11VertexShader instanced, bool reflective)
    {
        bool cutout = false;
        ID3D11ShaderResourceView? texture = null, orm = null;
        void Submit(in DrawCommand command, int count)
        {
            if (!reflective && cutout != (command.Data.RenderFlags.Y > 0 || command.Data.Motion.W > 0))
            {
                cutout = !cutout;
                _context.PSSetShader(cutout ? _shadowMaskPS : null);
            }
            if (texture != command.Albedo) _context.PSSetShaderResource(1, (texture = command.Albedo)!);
            if (orm != command.Orm) _context.PSSetShaderResource(5, (orm = command.Orm)!);
            Draw(command, count, single);
        }
        var commands = CollectionsMarshal.AsSpan(draws);
        if (!_instancing || commands.Length < 2)
        {
            foreach (ref readonly var draw in commands) Submit(draw, 1);
            ShadowDrawCalls += commands.Length;
            return;
        }
        if (_links.Length < commands.Length) Array.Resize(ref _links, Math.Max(_links.Length * 2, commands.Length));
        _shadowHeads.Clear();
        for (int i = commands.Length - 1; i >= 0;)
        {
            var key = ShadowKeyFor(commands[i]);
            ref int head = ref CollectionsMarshal.GetValueRefOrAddDefault(_shadowHeads, key, out bool found);
            do
            {
                LinkInstance(i, ref head, found);
                found = true;
                i--;
            }
            while (i >= 0 && commands[i].Mesh == key.Mesh && ShadowKeyFor(commands[i]).Equals(key));
        }
        bool batch = false;
        for (int i = 0; i < commands.Length; i++)
        {
            int count = _links[i].Count;
            if (count == 0) continue;
            if (batch != (count > 1))
            {
                batch = count > 1;
                _context.VSSetShader(batch ? instanced : single);
            }
            if (batch) UploadInstances(commands, i, count);
            Submit(commands[i], count);
            ShadowDrawCalls++;
        }
    }

    // Ordinary opaque surfaces (including alpha masks) consume RGBA in the
    // vertex shader. Keep the original grouping for blended, 2D and water passes.
    private static BatchKey KeyFor(in DrawCommand draw) => new(
        draw.Mesh, draw.Geometry, draw.Data.Material,
        draw.Data.RenderFlags.X == 0 && draw.Data.RenderFlags.Z == 0 &&
            draw.Data.Material.W != (float)SurfaceModel.Water ? default : draw.Data.Tint,
        draw.Data.ObjectFlags, draw.Data.Uv, draw.Data.RenderFlags, draw.Data.Grain, draw.Data.Transmission, draw.Data.Swell, draw.DoubleSided,
        draw.Albedo, draw.Normal, draw.Orm, draw.Disturbance, draw.NearShore, draw.Lightmap,
        draw.Data.BakeOrigin, draw.Data.BakeScale, draw.Data.ProbeAmbient,
        draw.Data.Toon, draw.Data.Shade, draw.Data.DeepShade, draw.Data.Motion, draw.Data.Glow, draw.EmissionMap, draw.Data.Layer,
        draw.Data.UvFlags,draw.SecondaryUV,draw.HeightMap,draw.DetailMap,draw.Graph);

    // Mirror and shadow passes use their original command order. The main pass
    // addresses links by sorted position, including repeated command indices.
    private static int CommandAt(ReadOnlySpan<OpaqueEntry> order, int i) => order.IsEmpty ? i : order[i].Command;

    private void DrawOpaqueBatches(List<DrawCommand> draws, bool wireframe, ID3D11RasterizerState solid,
        ReadOnlySpan<OpaqueEntry> order = default)
    {
        var commands = CollectionsMarshal.AsSpan(draws);
        if (commands.IsEmpty) return;
        int length = order.IsEmpty ? commands.Length : order.Length;
        if (_instancing)
        {
            if (_links.Length < length) Array.Resize(ref _links, Math.Max(_links.Length * 2, length));
            for (int i = length - 1; i >= 0;)
            {
                int command = CommandAt(order, i);
                var key = KeyFor(commands[command]);
                ref int head = ref CollectionsMarshal.GetValueRefOrAddDefault(_heads, key, out bool found);
                while (true)
                {
                    LinkInstance(i, ref head, found);
                    found = true;
                    if (--i < 0) break;
                    int next = CommandAt(order, i);
                    if (next == command) continue;
                    if (commands[next].Mesh != key.Mesh || !KeyFor(commands[next]).Equals(key)) break;
                    command = next;
                }
            }
        }
        bool batch = false;
        bool? doubleSided = wireframe ? null : false;
        ID3D11ShaderResourceView? albedo = null, normal = null, orm = null;
        for (int i = 0; i < length; i++)
        {
            int count = _instancing ? _links[i].Count : 1;
            if (count == 0) continue;
            ref readonly var draw = ref commands[CommandAt(order, i)];
            if (!wireframe && doubleSided != draw.DoubleSided)
            {
                doubleSided = draw.DoubleSided;
                _context.RSSetState(draw.DoubleSided ? _doubleSided : solid);
            }
            if (batch != (count > 1))
            {
                batch = count > 1;
                _context.VSSetShader(batch ? _batchVS : _mainVS);
            }
            if (batch)
            {
                UploadInstances(commands, i, count, order);
                InstancedObjects += count;
            }
            if (albedo != (draw.Albedo ?? _white)) _context.PSSetShaderResource(1, albedo = draw.Albedo ?? _white);
            if (normal != (draw.Normal ?? _white)) _context.PSSetShaderResource(4, normal = draw.Normal ?? _white);
            if (orm != (draw.Orm ?? _white)) _context.PSSetShaderResource(5, orm = draw.Orm ?? _white);
            // A split at BatchSize can leave one shared instance on its own.
            // The non-instanced shader takes its pose from the object constants.
            if (!batch && !order.IsEmpty && order[i].Item >= 0) DrawSharedSingle(draw, order[i]);
            else Draw(draw, count);
            DrawCalls++;
        }
    }

    private void DrawSharedSingle(in DrawCommand draw, in OpaqueEntry entry)
    {
        var data = draw.Data;
        data.World = _bounds[entry.Item].World;
        data.NormalMatrix = _items[entry.Item].Normal;
        data.Tint = entry.Tint;
        Draw(draw with { Data = data, Depth = entry.Depth });
    }

    // Preserve strict back-to-front order for transparent draws; batch only consecutive identical keys.
    private void DrawTransparentBatches(bool wireframe, ID3D11DepthStencilView? waves = null, bool depthOnly = false)
    {
        bool batch = false, testingWaves = false;
        bool? doubleSided = null;
        ID3D11ShaderResourceView? albedo = null, normal = null, orm = null;
        var commands = CollectionsMarshal.AsSpan(_transparent);
        int i = 0;
        while (i < commands.Length)
        {
            ref readonly var draw = ref commands[i];
            if (depthOnly && !DisplacedWater(draw))
            {
                i++;
                continue;
            }
            if (waves != null && testingWaves != DisplacedWater(draw))
            {
                testingWaves = !testingWaves;
                _context.OMSetRenderTargets(_sceneTargets, testingWaves ? waves : _waterDepth);
                // The same VS and instance batches produced the depth prepass.
                // Its nearest samples must pass again without writing depth.
                _context.OMSetDepthStencilState(testingWaves ? _skyDepth : _transparentDepth);
            }
            int count = 1;
            if (_instancing)
            {
                var key = KeyFor(draw);
                while (i + count < commands.Length && count < BatchSize && KeyFor(commands[i + count]) == key)
                    count++;
            }
            if (!wireframe && doubleSided != draw.DoubleSided)
            {
                doubleSided = draw.DoubleSided;
                _context.RSSetState(draw.DoubleSided ? _doubleSided : _solid);
            }
            if (batch != (count > 1))
            {
                batch = count > 1;
                _context.VSSetShader(batch ? _batchVS : _mainVS);
            }
            if (batch)
            {
                UploadConsecutiveInstances(commands, i, count);
                if (!depthOnly) InstancedObjects += count;
            }
            if (!depthOnly)
            {
                if (albedo != (draw.Albedo ?? _white)) _context.PSSetShaderResource(1, albedo = draw.Albedo ?? _white);
                if (normal != (draw.Normal ?? _white)) _context.PSSetShaderResource(4, normal = draw.Normal ?? _white);
                if (orm != (draw.Orm ?? _white)) _context.PSSetShaderResource(5, orm = draw.Orm ?? _white);
            }
            Draw(draw, count);
            DrawCalls++;
            i += count;
        }
    }

    private unsafe void UploadConsecutiveInstances(ReadOnlySpan<DrawCommand> draws, int start, int count)
    {
        var mapped = _context.Map(_instanceBuffer, 0, MapMode.WriteDiscard);
        try
        {
            var poses = new Span<Pose>(mapped.DataPointer.ToPointer(), count);
            for (int i = 0; i < count; i++)
            {
                ref readonly var draw = ref draws[start + i];
                poses[i] = new Pose { World = draw.Data.World, Normal = draw.Data.NormalMatrix, Tint = draw.Data.Tint };
            }
        }
        finally { _context.Unmap(_instanceBuffer, 0); }
    }

    private unsafe void UploadInstances(ReadOnlySpan<DrawCommand> draws, int index, int count,
        ReadOnlySpan<OpaqueEntry> order = default)
    {
        var mapped = _context.Map(_instanceBuffer, 0, MapMode.WriteDiscard);
        try
        {
            var poses = new Span<Pose>(mapped.DataPointer.ToPointer(), count);
            for (int i = 0; i < count; i++)
            {
                if (!order.IsEmpty && order[index].Item >= 0)
                {
                    int item = order[index].Item;
                    poses[i] = new Pose { World = _bounds[item].World, Normal = _items[item].Normal, Tint = order[index].Tint };
                }
                else
                {
                    ref readonly var draw = ref draws[CommandAt(order, index)];
                    poses[i] = new Pose { World = draw.Data.World, Normal = draw.Data.NormalMatrix, Tint = draw.Data.Tint };
                }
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
        public readonly SkinStream? Skin;
        public Mesh Source { get; private set; }
        public int Revision { get; private set; }

        public unsafe void StreamPose(ID3D11DeviceContext context, Mesh mesh)
        {
            if (Skin != null)
            {
                Skin.Update(context, mesh.Skin!, out Center, out Extents);
                Source = mesh;
                Revision++;
                return;
            }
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

        public IndexSet Geometry(int level)
        {
            // Use the prepared source: a procedural ocean grid can replace the
            // owner's authored quad before culling, including on the first frame.
            var mesh = Source;
            var device = _owner._device;
            LastConventionalUse = _owner._frameNumber;
            if (Indices == null) UploadStatic(device, mesh);
            if (level == 0 || IndexCount < 300) return new(Indices, IndexCount);
            var binding = Skin?.Binding;
            var cached = level == 1 ? binding?.Medium ?? _medium : binding?.Distant ?? _distant;
            if (cached.HasValue) return cached.Value;

            var reduced = MeshDetail.Indices(mesh, level);
            var result = reduced != mesh.Indices
                ? new IndexSet(device.CreateBuffer(reduced, BindFlags.IndexBuffer, ResourceUsage.Immutable), (uint)reduced.Length)
                : new IndexSet(Indices, IndexCount);
            if (binding != null)
            {
                if (level == 1) binding.Medium = result; else binding.Distant = result;
            }
            else if (level == 1) _medium = result; else _distant = result;
            return result;
        }

        private void ReleaseReduced()
        {
            if (_medium is { } middle && !ReferenceEquals(middle.Buffer, Indices)) middle.Buffer.Dispose();
            if (_distant is { } far && !ReferenceEquals(far.Buffer, Indices)) far.Buffer.Dispose();
            _medium = _distant = null;
        }
    }
}
