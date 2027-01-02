using System.Numerics;
using System.Runtime.CompilerServices;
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
    private int _poseUploads, _instanceUploads;
    private long _poseUploadBytes;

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
                stream.StagePose(mesh);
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
            if (_frameNumber - stream.LastUsed <= ResourceEvictionFrames)
            {
                stream.RetireInactive();
                continue;
            }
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
        ID3D11ShaderResourceView? HeightMap, ID3D11ShaderResourceView? DetailMap, SurfaceShaderProgram? Graph,
        ID3D11ShaderResourceView? CoatNormal, ID3D11ShaderResourceView? CoatMask);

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

    private static (GpuMesh Mesh, IndexSet Geometry, float Kind, ShadowMask Mask) ShadowKeyFor(
        ShadowCascade cascade, in ShadowCaster caster) =>
        (caster.Mesh, caster.Geometry, caster.Kind, cascade.Mask(caster));

    // Only reflective shadow maps need the full tint of opaque casters.
    private void DrawShadowBatches(ShadowCascade cascade, ID3D11VertexShader single, ID3D11VertexShader instanced)
    {
        bool reflective = cascade.Reflective;
        bool cutout = false;
        ID3D11ShaderResourceView? texture = null, orm = null;
        void Submit(in ShadowCaster caster, int count, uint first = 0)
        {
            // Preserve batch order. An instanced batch may straddle the
            // repair rectangle even when its first instance lies outside.
            if (count == 1 && cascade.Region.Valid && !cascade.Intersects(caster)) return;
            var command = cascade.Command(caster);
            if (!reflective && cutout != (command.Data.RenderFlags.Y > 0 || command.Data.Motion.W > 0))
            {
                cutout = !cutout;
                _context.PSSetShader(cutout ? _shadowMaskPS : null);
            }
            if (texture != command.Albedo) _context.PSSetShaderResource(1, (texture = command.Albedo)!);
            if (orm != command.Orm) _context.PSSetShaderResource(5, (orm = command.Orm)!);
            Draw(command, count, single, firstInstance: first);
            ShadowDrawCalls++;
        }
        var commands = CollectionsMarshal.AsSpan(cascade.Draws);
        if (!_instancing || commands.Length < 2)
        {
            foreach (ref readonly var draw in commands) Submit(draw, 1);
            return;
        }
        if (_links.Length < commands.Length) Array.Resize(ref _links, Math.Max(_links.Length * 2, commands.Length));
        bool sun = cascade == _near || cascade == _far;
        bool cache = sun && commands.Length is >= 128 and <= BatchSize * 2;
        if (cache && cascade.LinksValid)
            cascade.Links.AsSpan(0, commands.Length).CopyTo(_links);
        else
        {
            _shadowHeads.Clear();
            for (int i = commands.Length - 1; i >= 0;)
            {
                var key = ShadowKeyFor(cascade, commands[i]);
                ref int head = ref CollectionsMarshal.GetValueRefOrAddDefault(_shadowHeads, key, out bool found);
                do
                {
                    LinkInstance(i, ref head, found);
                    found = true;
                    i--;
                }
                while (i >= 0 && commands[i].Mesh == key.Mesh && ShadowKeyFor(cascade, commands[i]).Equals(key));
            }
            if (cache)
            {
                if (cascade.Links.Length < commands.Length)
                    cascade.Links = new (int, int)[Math.Min(BatchSize * 2, Math.Max(commands.Length, cascade.Links.Length * 2))];
                _links.AsSpan(0, commands.Length).CopyTo(cascade.Links);
                cascade.LinksValid = true;
            }
        }
        var retained = sun && commands.Length >= 128 ? LargestPage(commands.Length) : (Start: -1, Count: 0);
        InstancePage? page = null;
        bool batch = false;
        int pageEnd = 0;
        uint offset = 0;
        for (int i = 0; i < commands.Length; i++)
        {
            int count = _links[i].Count;
            if (count == 0) continue;
            if (batch != (count > 1))
            {
                batch = count > 1;
                _context.VSSetShader(batch ? instanced : single);
            }
            if (batch && i >= pageEnd)
            {
                page = i != retained.Start ? null : cascade == _near ? _nearPage : _farPage;
                pageEnd = UploadPage(default, i, default, page, retained.Count, cascade);
                offset = 0;
            }
            if (batch && page != null)
            {
                _context.VSSetShaderResource(11, page.Input);
                try { Submit(commands[i], count, offset); }
                finally { _context.VSSetShaderResource(11, _instanceView); }
            }
            else Submit(commands[i], count, batch ? offset : 0);
            if (batch) offset += (uint)count;
        }
    }

    // Ordinary opaque surfaces (including alpha masks) consume RGBA in the
    // vertex shader. Keep the original grouping for other non-sprite passes.
    private static BatchKey KeyFor(in DrawCommand draw) => KeyFor(draw,
        draw.Data.RenderFlags.X == 0 && draw.Data.RenderFlags.Z == 0 &&
            draw.Data.Material.W != (float)SurfaceModel.Water ? default : draw.Data.Tint,
        draw.Data.Uv, draw.Data.Swell);

    // Build the large key just once, including when sprites have per-instance data.
    private static BatchKey KeyFor(in DrawCommand draw, Vector4 tint, Vector4 uv, Vector4 swell) => new(
        draw.Mesh, draw.Geometry, draw.Data.Material, tint,
        draw.Data.ObjectFlags, uv, draw.Data.RenderFlags, draw.Data.Grain, draw.Data.Transmission, swell, draw.DoubleSided,
        draw.Albedo, draw.Normal, draw.Orm, draw.Disturbance, draw.NearShore, draw.Lightmap,
        draw.Data.BakeOrigin, draw.Data.BakeScale, draw.Data.ProbeAmbient,
        draw.Data.Toon, draw.Data.Shade, draw.Data.DeepShade, draw.Data.Motion, draw.Data.Glow, draw.EmissionMap, draw.Data.Layer,
        draw.Data.UvFlags,draw.SecondaryUV,draw.HeightMap,draw.DetailMap,draw.Graph,draw.CoatNormal,draw.CoatMask);

    // Mirror and shadow passes use their original command order. The main pass
    // addresses links by sorted position, including repeated command indices.
    private static int CommandAt(ReadOnlySpan<OpaqueEntry> order, int i) => order.IsEmpty ? i : order[i].Command;

    private void DrawOpaqueBatches(List<DrawCommand> draws, bool wireframe, ID3D11RasterizerState solid,
        ReadOnlySpan<OpaqueEntry> order = default)
    {
        var commands = CollectionsMarshal.AsSpan(draws);
        if (commands.IsEmpty) return;
        int length = order.IsEmpty ? commands.Length : order.Length;
        // The main view can share one command for many identical meshes. Its
        // sorted span already provides the exact batch order, without links.
        bool shared = _instancing && commands.Length == 1 && order.Length >= 128;
        if (_instancing && !shared)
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
        var retained = _instancing && !shared && order.Length >= 128
            ? LargestPage(order.Length) : (Start: -1, Count: 0);
        bool cachedPage = false;
        bool batch = false;
        int pageEnd = 0;
        uint offset = 0;
        bool? doubleSided = wireframe ? null : false;
        ID3D11ShaderResourceView? albedo = null, normal = null, orm = null;
        for (int i = 0; i < length; i++)
        {
            int count = shared ? (i == 0 ? (length - 1) % BatchSize + 1 : BatchSize)
                : _instancing ? _links[i].Count : 1;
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
                if (shared)
                {
                    UploadShared(commands, order.Slice(i, count), i + count == length);
                    offset = 0;
                }
                else if (i >= pageEnd)
                {
                    cachedPage = i == retained.Start;
                    pageEnd = UploadPage(commands, i, order, cachedPage ? _opaquePage : null, retained.Count);
                    offset = 0;
                }
                InstancedObjects += count;
            }
            if (albedo != (draw.Albedo ?? _white)) _context.PSSetShaderResource(1, albedo = draw.Albedo ?? _white);
            if (normal != (draw.Normal ?? _white)) _context.PSSetShaderResource(4, normal = draw.Normal ?? _white);
            if (orm != (draw.Orm ?? _white)) _context.PSSetShaderResource(5, orm = draw.Orm ?? _white);
            // A split at BatchSize can leave one shared instance on its own.
            // The non-instanced shader takes its pose from the object constants.
            if (!batch && !order.IsEmpty && order[i].Item >= 0) DrawSharedSingle(draw, order[i]);
            else if (batch && (cachedPage || shared && i + count == length))
            {
                _context.VSSetShaderResource(11, _opaquePage.Input);
                try { Draw(draw, count, firstInstance: offset); }
                finally { _context.VSSetShaderResource(11, _instanceView); }
            }
            else Draw(draw, count, firstInstance: batch ? offset : 0);
            if (batch) offset += (uint)count;
            if (shared) i += count - 1;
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

    ID3D11PixelShader? _rainGlassPS;

    // Preserve strict back-to-front order for transparent draws; batch only consecutive identical keys.
    private void DrawTransparentBatches(bool wireframe, ID3D11DepthStencilView? waves = null, bool depthOnly = false,
        bool mirror = false, bool plainGlass = false)
    {
        var activeShader = _mainVS;
        bool testingWaves = false;
        bool? doubleSided = null;
        ID3D11ShaderResourceView? albedo = null, normal = null, orm = null;
        var commands = CollectionsMarshal.AsSpan(mirror ? _mirrorOverlays : _transparent);
        int i = 0, spriteEnd = 0, spriteRun = 0;
        uint spriteOffset = 0;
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
            bool sprite = _instancing && IsAtlasSprite(draw);
            uint first = 0;
            if (sprite)
            {
                if (i >= spriteEnd)
                {
                    spriteEnd = i + PrepareSpritePage(commands[i..]);
                    spriteRun = 0;
                    spriteOffset = 0;
                }
                count = _spriteRuns[spriteRun++];
                if (count > 1)
                {
                    first = spriteOffset;
                    spriteOffset += (uint)count;
                }
            }
            else if (_instancing)
            {
                var key = KeyFor(draw);
                while (i + count < commands.Length && count < BatchSize)
                {
                    ref readonly var next = ref commands[i + count];
                    if (IsAtlasSprite(next) || next.Sea != draw.Sea || KeyFor(next) != key) break;
                    count++;
                }
            }
            if (!wireframe && doubleSided != draw.DoubleSided)
            {
                doubleSided = draw.DoubleSided;
                _context.RSSetState(draw.DoubleSided ? _doubleSided : mirror ? _mirrorSolid! : _solid);
            }
            var shader = count == 1 ? _mainVS : sprite ? SpriteBatchShader() : _batchVS;
            if (activeShader != shader)
            {
                activeShader = shader;
                _context.VSSetShader(shader);
            }
            if (count > 1)
            {
                if (!sprite) UploadConsecutiveInstances(commands[i..], count);
                if (!depthOnly) InstancedObjects += count;
            }
            if (!depthOnly)
            {
                if (albedo != (draw.Albedo ?? _white)) _context.PSSetShaderResource(1, albedo = draw.Albedo ?? _white);
                if (normal != (draw.Normal ?? _white)) _context.PSSetShaderResource(4, normal = draw.Normal ?? _white);
                if (orm != (draw.Orm ?? _white)) _context.PSSetShaderResource(5, orm = draw.Orm ?? _white);
            }
            // Single layer of bare, wet glass. Keep graphs, mapped panes,
            // water, special finishes and auxiliary views on the full shader.
            bool rain = plainGlass && draw.Data.Layer.Maps.W > 0 && draw.Data.Layer.Glass.W > 0 &&
                draw.CoatNormal == null && draw.CoatMask == null &&
                draw.Graph == null && draw.Albedo == null && draw.Normal == null && draw.Orm == null &&
                draw.Data.Material.W != (float)SurfaceModel.Water && draw.Data.Material.Y == 0 &&
                draw.Data.Material.Z <= 0 && draw.Data.Layer.Display.X == 0 && draw.Data.Layer.Coat.Z == 0 &&
                draw.Data.Layer.Highlight.W == 0 && draw.Data.Layer.Scatter.W == 0 &&
                draw.Data.Layer.Detail.Y == 0 && draw.Data.Layer.Detail.Z == 0 && draw.Data.Layer.Detail.W == 0 &&
                draw.Data.Layer.Coat.W == 0 && draw.Data.Layer.Maps.Z == 0 && draw.Data.Layer.Display.W == 0 &&
                draw.Data.Layer.Display.Z == 0 && draw.Data.Glow.X == 0 && draw.Data.Glow.W == 0 &&
                draw.Data.RenderFlags.Z == 0 && draw.Data.Motion.W == 0 && draw.Data.Toon.X == 0 &&
                draw.Data.Transmission.X == 0 && draw.Data.Transmission.Y == 0 && draw.Data.Transmission.Z == 0;
            if (rain) _context.PSSetShader(_rainGlassPS ??=
                Own(_device.CreatePixelShader(ShaderLibrary.Get("RainGlass","PSRainGlass").Span)));
            bool sea = !depthOnly && !mirror && draw.Sea.Clarity > 0;
            if (sea) BeginSea(draw.Sea, draw.Data.Grain.Z > 0);
            Draw(draw, count, firstInstance: first);
            if (sea) EndSea();
            if (rain) _context.PSSetShader(_mainPS);
            DrawCalls++;
            i += count;
        }
    }

    private unsafe void UploadConsecutiveInstances(ReadOnlySpan<DrawCommand> draws, int count,
        ReadOnlySpan<ushort> spriteRuns = default)
    {
        var clock = StartMeasure();
        _instanceUploads++;
        var mapped = _context.Map(_instanceBuffer, 0, MapMode.WriteDiscard);
        try
        {
            var poses = new Span<Pose>(mapped.DataPointer.ToPointer(), count);
            int source = 0, target = 0, run = 0;
            while (target < count)
            {
                int length = spriteRuns.IsEmpty ? count : spriteRuns[run++];
                if (length == 1) { ++source; continue; }
                for (int i = 0; i < length; ++i)
                {
                    ref readonly var draw = ref draws[source++];
                    var normal = draw.Data.NormalMatrix;
                    if (!spriteRuns.IsEmpty) PackSpriteData(ref normal, draw.Data.Uv, draw.Data.Swell.Y);
                    poses[target++] = new Pose { World = draw.Data.World, Normal = normal, Tint = draw.Data.Tint };
                }
            }
        }
        finally { _context.Unmap(_instanceBuffer, 0); }
        instanceUploadBytes += count * Unsafe.SizeOf<Pose>();
        instanceTicks += Elapsed(clock);
    }

    // Pack complete batches in submission order. For a retained page, the
    // exact pose sequence determines the update range independently of cached
    // group membership, light projection, material or scene identity.
    private unsafe int UploadPage(ReadOnlySpan<DrawCommand> draws, int start, ReadOnlySpan<OpaqueEntry> order,
        InstancePage? page, int capacity, ShadowCascade? shadow = null)
    {
        if (page != null && !order.IsEmpty && page.TryReplay(this, start, capacity, out int next)) return next;
        var clock = StartMeasure();
        int used = 0;
        var casters = shadow == null ? default : CollectionsMarshal.AsSpan(shadow.Draws);
        int end = shadow != null ? casters.Length : order.IsEmpty ? draws.Length : order.Length;
        int head = start;
        Span<Pose> poses = default;
        if (page != null) page.Begin(this, capacity);
        else
        {
            var mapped = _context.Map(_instanceBuffer, 0, MapMode.WriteDiscard);
            poses = new Span<Pose>(mapped.DataPointer.ToPointer(), BatchSize);
        }
        try
        {
            for (; head < end; head++)
            {
                int count = _links[head].Count;
                if (count < 2) continue;
                if (used + count > BatchSize) break;
                if (page != null)
                {
                    // Retained pages compare their source fields directly. Avoid
                    // building and copying a 144-byte Pose for each linked slot.
                    if (shadow != null)
                    {
                        for (int index = head; index >= 0; index = _links[index].Next)
                        {
                            ref readonly var caster = ref casters[index];
                            page.AddShadow(caster.World, caster.MaskIndex < 0 ? default : shadow.Mask(caster).Tint);
                        }
                    }
                    else
                    {
                        for (int index = head; index >= 0; index = _links[index].Next)
                            AddOpaquePose(page, draws, order[index]);
                    }
                    used += count;
                }
                else for (int index = head; index >= 0; index = _links[index].Next)
                {
                    Pose pose;
                    if (shadow != null)
                    {
                        ref readonly var caster = ref casters[index];
                        pose = new Pose { World = caster.World, Tint = shadow.Mask(caster).Tint };
                    }
                    else if (!order.IsEmpty)
                        pose = SharedPose(draws[order[index].Command], order[index]);
                    else
                    {
                        ref readonly var draw = ref draws[index];
                        pose = new Pose { World = draw.Data.World, Normal = draw.Data.NormalMatrix, Tint = draw.Data.Tint };
                    }
                    poses[used++] = pose;
                }
                if (used == BatchSize) { head++; break; }
            }
        }
        finally { if (page == null) _context.Unmap(_instanceBuffer, 0); }
        if (page != null) page.Flush(this, start, head);
        else
        {
            _instanceUploads++;
            instanceUploadBytes += used * Unsafe.SizeOf<Pose>();
        }
        instanceTicks += Elapsed(clock);
        return head;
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
        public SkinStream? Skin { get; private set; }
        private bool _pendingPose;
        public Mesh Source { get; private set; }
        public int Revision { get; private set; }

        // CPU bounds participate in every view. Only materialize the latest pose when
        // geometry is requested, including shadow-only and reflected draws or Prewarm.
        public void StagePose(Mesh mesh)
        {
            Source = mesh;
            Revision++;
            _pendingPose = true;
            if (mesh.Skin is { } pose) SkinStream.Bounds(pose, out Center, out Extents);
            else UpdateBounds(mesh);
        }

        private unsafe void UploadPose(ID3D11Device device, ID3D11DeviceContext context, Mesh mesh)
        {
            if (mesh.Skin is { } pose)
            {
                if (Skin == null)
                {
                    var binding = _owner.AcquireBinding(pose);
                    try { Skin = new SkinStream(device, binding); }
                    catch { _owner.ReleaseBinding(binding); throw; }
                    Vertices = binding.Vertices;
                    Indices = binding.Indices;
                    HasVertexAlpha = binding.HasVertexAlpha;
                }
                Skin.Update(context, pose);
                _owner._poseUploadBytes += (pose.Bones.Length + 1L) * Unsafe.SizeOf<Matrix4x4>();
            }
            else
            {
                int bytes = checked(mesh.VertexCount * Unsafe.SizeOf<Vertex>());
                if (Indices == null)
                {
                    var vertices = device.CreateBuffer((uint)bytes, BindFlags.VertexBuffer, ResourceUsage.Dynamic, CpuAccessFlags.Write);
                    try { Indices = device.CreateBuffer(mesh.Indices, BindFlags.IndexBuffer, ResourceUsage.Immutable); }
                    catch { vertices.Dispose(); throw; }
                    Vertices = vertices;
                    HasVertexAlpha = Array.Exists(mesh.FrameVertices, v => v.Color.W < 1f);
                }
                var mapped = context.Map(Vertices, 0, MapMode.WriteDiscard);
                try { mesh.FrameVertices.AsSpan().CopyTo(new Span<Vertex>(mapped.DataPointer.ToPointer(), mesh.VertexCount)); }
                finally { context.Unmap(Vertices, 0); }
                _owner._poseUploadBytes += bytes;
            }
            _owner._poseUploads++;
            _pendingPose = false;
        }

        public IndexSet Geometry(int level)
        {
            // Use the prepared source: a procedural ocean grid can replace the
            // owner's authored quad before culling, including on the first frame.
            var mesh = Source;
            var device = _owner._device;
            LastConventionalUse = _owner._frameNumber;
            if (_pendingPose) UploadPose(device, _owner._context, mesh);
            else if (Indices == null) UploadStatic(device, mesh);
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
