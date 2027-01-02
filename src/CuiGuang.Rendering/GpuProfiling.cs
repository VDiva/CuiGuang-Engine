using System.Runtime.CompilerServices;
using CuiGuang.Core;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    /// <summary>GPU timestamps in milliseconds for one completed frame. Presentation waits are CPU time.</summary>
    public readonly record struct GpuTiming(int Frame, double Shadows, double Opaque, double Transparent,
        double Post, double Overlay)
    {
        // Air and 2D fluids precede mark 0. Other details subdivide existing regions.
        public double LegacyTotal => Captures + Shadows + Opaque + Transparent + Post + Overlay;
        public double Total => LegacyTotal + Air + Fluid;
        public double Air { get; init; }
        public double Fluid { get; init; }
        public double AirReadCpu { get; init; }
        public double FogAndSmoke { get; init; }
        public double Smoke { get; init; }
        public double Scale { get; init; }
        public double Temporal { get; init; }
        public double Meter { get; init; }
        public double FinalCopy { get; init; }
        public double Interface { get; init; }
        public double Resolve { get; init; }
        public double PostEffects { get; init; }
        public double? ParticleDraw { get; init; }
        public double Captures { get; init; }
        // Breakdown of Opaque. Preserve the original totals and deconstruction.
        public double SceneSetupAndReflections { get; init; }
        public double Geometry { get; init; }
        public double DeferredLighting { get; init; }
        public double SkyAndOpaquePasses { get; init; }
    }

    public readonly record struct ResourceStats(int Meshes, int Textures, long GeometryBytes,
        long TextureBytes, long TargetBytes, ulong? LocalUsage, ulong? LocalBudget)
    {
        public long EstimatedBytes => GeometryBytes + TextureBytes + TargetBytes;
    }

    public bool EnableGpuProfiling { get; set; }
    public GpuTiming? LastGpuTiming { get; private set; }
    public double? LastParticleGpuMs { get; private set; }
    void BeginParticleTiming()
    {
        if(_recording is {} q)_context.End(q.ParticleStart);
    }
    void EndParticleTiming()
    {
        if(_recording is not {} q)return;
        _context.End(q.ParticleEnd);
        q.Particles=true;
    }
    public int FrameNumber => _frameNumber;
    private readonly GpuTiming[] _completedTimings = new GpuTiming[256];
    public GpuTiming? TimingFor(int frame)
    {
        var value=_completedTimings[frame & 255];
        return frame>0 && value.Frame==frame ? value : null;
    }

    enum GpuSection { Air, Fluid, Fog, Scale, Temporal, Meter, Copy, Interface, Resolve, Effects, Smoke0, Count=Smoke0+8 }
    // Optional boundaries. A fresh mask prevents disabled passes from inheriting
    // timings from the last use of this query slot. Never wait for the GPU.
    void BeginDetail(GpuSection section)
    {
        if (_recording is not {} q || (!EnableGpuProfiling && section is not (GpuSection.Air or GpuSection.Fluid))) return;
        int i=(int)section;
        var pair=q.Detail[i]??=new QueryPair(
            Own(_device.CreateQuery(QueryType.Timestamp,QueryFlags.None)),
            Own(_device.CreateQuery(QueryType.Timestamp,QueryFlags.None)));
        _context.End(pair.Start);
        q.Begun|=1<<i;
    }
    void EndDetail(GpuSection section)
    {
        int i=(int)section;
        if (_recording is not {} q || (q.Begun&(1<<i))==0) return;
        _context.End(q.Detail[i]!.End);
        q.Finished|=1<<i;
    }
    sealed record QueryPair(ID3D11Query Start,ID3D11Query End);
    private sealed class TimestampSet
    {
        public readonly ID3D11Query Frequency;
        public readonly ID3D11Query ParticleStart,ParticleEnd;
        public readonly ID3D11Query CaptureStart, CaptureEnd;
        public bool Captured;
        public readonly QueryPair?[] Detail=new QueryPair?[(int)GpuSection.Count];
        public int Begun,Finished;
        public double AirReadCpu;
        public bool Particles;
        public readonly ID3D11Query[] Marks = new ID3D11Query[9];
        public int Frame;
        public TimestampSet(Renderer owner)
        {
            Frequency = owner.Own(owner._device.CreateQuery(QueryType.TimestampDisjoint, QueryFlags.None));
            CaptureStart = owner.Own(owner._device.CreateQuery(QueryType.Timestamp, QueryFlags.None));
            CaptureEnd = owner.Own(owner._device.CreateQuery(QueryType.Timestamp, QueryFlags.None));
            ParticleStart=owner.Own(owner._device.CreateQuery(QueryType.Timestamp, QueryFlags.None));
            ParticleEnd=owner.Own(owner._device.CreateQuery(QueryType.Timestamp, QueryFlags.None));
            for (int i = 0; i < Marks.Length; i++)
                Marks[i] = owner.Own(owner._device.CreateQuery(QueryType.Timestamp, QueryFlags.None));
        }
    }

    private readonly TimestampSet?[] _querySlots = new TimestampSet?[5];
    private TimestampSet? _recording;
    private int _queryHead, _queryCount;
    private bool _gpuUnavailable;

    // S_FALSE means the result is not ready. Never spin, flush or wait on the submission thread.
    private unsafe bool TryReadQuery<T>(ID3D11Query query, out T value) where T : unmanaged
    {
        T data = default;
        var result = _context.GetData(query, (nint)(&data), (uint)sizeof(T), AsyncGetDataFlags.DoNotFlush);
        value = data;
        return result.Code == 0;
    }

    private void PollGpuTimings()
    {
        Span<ulong> ticks = stackalloc ulong[9];
        Span<double> detail=stackalloc double[(int)GpuSection.Count];
        while (_queryCount > 0)
        {
            var q = _querySlots[_queryHead]!;
            if (!TryReadQuery(q.Frequency, out QueryDataTimestampDisjoint clock)) return;
            if (!clock.Disjoint && clock.Frequency != 0)
            {
                bool ordered = true;
                for (int i = 0; i < ticks.Length; i++)
                {
                    if (!TryReadQuery(q.Marks[i], out ticks[i])) return;
                    if (i > 0 && ticks[i] < ticks[i - 1]) ordered = false;
                }
                double scale = 1000d / clock.Frequency;
                detail.Clear();
                double smoke=0;
                for(int i=0;i<detail.Length;i++)
                {
                    if((q.Finished&(1<<i))==0)continue;
                    var pair=q.Detail[i]!;
                    if(!TryReadQuery(pair.Start,out ulong a)||!TryReadQuery(pair.End,out ulong b))return;
                    if(b<a) { ordered=false;break; }
                    detail[i]=(b-a)*scale;
                    if (i>=(int)GpuSection.Smoke0) smoke+=detail[i];
                }
                double captures = 0;
                if (q.Captured)
                {
                    if (!TryReadQuery(q.CaptureStart, out ulong first) || !TryReadQuery(q.CaptureEnd, out ulong last)) return;
                    if (first > last || last > ticks[0]) ordered = false;
                    else captures = (last - first) * scale;
                }
                LastParticleGpuMs=q.Particles && TryReadQuery(q.ParticleStart,out ulong start) &&
                    TryReadQuery(q.ParticleEnd,out ulong end) && end>=start ? (end-start)*scale : null;
                if (ordered && q.Frame > 0)
                {
                    LastGpuTiming = new GpuTiming(q.Frame, (ticks[1] - ticks[0]) * scale,
                        (ticks[5] - ticks[1]) * scale, (ticks[6] - ticks[5]) * scale,
                        (ticks[7] - ticks[6]) * scale, (ticks[8] - ticks[7]) * scale)
                    {
                        Captures = captures,
                        Air=detail[(int)GpuSection.Air], AirReadCpu=q.AirReadCpu,
                        Fluid=detail[(int)GpuSection.Fluid],
                        FogAndSmoke=detail[(int)GpuSection.Fog], Smoke=smoke,
                        Scale=detail[(int)GpuSection.Scale], Temporal=detail[(int)GpuSection.Temporal],
                        Meter=detail[(int)GpuSection.Meter], FinalCopy=detail[(int)GpuSection.Copy],
                        Interface=detail[(int)GpuSection.Interface], Resolve=detail[(int)GpuSection.Resolve],
                        PostEffects=detail[(int)GpuSection.Effects],
                        ParticleDraw=LastParticleGpuMs,
                        SceneSetupAndReflections = (ticks[2] - ticks[1]) * scale,
                        Geometry = (ticks[3] - ticks[2]) * scale,
                        DeferredLighting = (ticks[4] - ticks[3]) * scale,
                        SkyAndOpaquePasses = (ticks[5] - ticks[4]) * scale
                    };
                    _completedTimings[q.Frame & 255]=LastGpuTiming.Value;
                }
            }
            _queryHead = (_queryHead + 1) % _querySlots.Length;
            _queryCount--;
        }
    }

    private void BeginGpuFrame()
    {
        // A failed draw may have skipped the final timestamp. Close that interval and drop it.
        if (_recording != null)
        {
            _context.End(_recording.Frequency);
            _recording = null;
        }
        if (!(EnableGpuProfiling || _dynamicTiming) || _gpuUnavailable)
        {
            LastGpuTiming = null;
            LastParticleGpuMs = null;
            _queryCount = 0;
            return;
        }
        PollGpuTimings();
        if (_queryCount == _querySlots.Length) return;
        int slot = (_queryHead + _queryCount) % _querySlots.Length;
        try { _recording = _querySlots[slot] ??= new TimestampSet(this); }
        catch (SharpGen.Runtime.SharpGenException e) when (!CheckDeviceLost(e.ResultCode))
        {
            // Some adapters do not expose timestamp queries. Preserve CPU timing and resource stats.
            _gpuUnavailable = true;
            return;
        }
        // Secondary views are drawn before the main PrepareDraws increments the ID.
        _recording.Frame = _frameNumber + 1;
        _recording.Captured = false;
        _recording.Begun=_recording.Finished=0;
        _recording.AirReadCpu=0;
        _recording.Particles=false;
        _context.Begin(_recording.Frequency);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void MarkGpu(int index)
    {
        if (_recording is { } q) _context.End(q.Marks[index]);
    }

    private void EndGpuFrame()
    {
        if (_recording == null) return;
        MarkGpu(8);
        _context.End(_recording.Frequency);
        _recording = null;
        _queryCount++;
    }

    private static long MipBytes(int width, int height, int texelSize)
    {
        long bytes = 0;
        while (true)
        {
            bytes += (long)width * height * texelSize;
            if (width == 1 && height == 1) return bytes;
            width = Math.Max(1, width / 2);
            height = Math.Max(1, height / 2);
        }
    }

    private static long LodBytes(ID3D11Buffer source, IndexSet? set) =>
        set is { } lod && lod.Buffer != source ? lod.Count * 4L : 0;

    private sealed partial class GpuMesh
    {
        public long BufferBytes => HeadWeightBytes + (Skin is { } skin
            ? (skin.Binding.Key.Bones + 1L) * 64
            : Indices == null ? 0 : Vertices.Description.ByteWidth + (long)Indices.Description.ByteWidth +
                LodBytes(Indices, _medium) + LodBytes(Indices, _distant));
    }

    /// <summary>Call on the render thread. DXGI reports process-local usage and budget where
    /// available. The estimate covers this renderer's geometry, material maps and scene targets,
    /// excluding driver overhead, swap chains and external UI/video resources.</summary>
    public ResourceStats GetResourceStats()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ulong? usage = null, budget = null;
        if (!IsSoftware)
        {
            try
            {
                using var device = _device.QueryInterface<IDXGIDevice>();
                using var adapter = device.GetAdapter();
                using var adapter3 = adapter.QueryInterfaceOrNull<IDXGIAdapter3>();
                if (adapter3?.QueryVideoMemoryInfo(0, MemorySegmentGroup.Local) is { Budget: > 0 } info)
                    (usage, budget) = (info.CurrentUsage, info.Budget);
            }
            catch (SharpGen.Runtime.SharpGenException e) when (!CheckDeviceLost(e.ResultCode)) { }
        }
        long geometry = (long)BatchSize * Unsafe.SizeOf<Pose>();
        geometry += _opaquePage.Bytes + _nearPage.Bytes + _farPage.Bytes;
        geometry += _residentBytes + (_clusterCompute?.Bytes ?? 0);
        foreach (var gpu in _uploaded.Values) geometry += gpu.BufferBytes;
        foreach (var gpu in _streams.Values) geometry += gpu.BufferBytes;
        foreach (var shared in _bindings.Values)
            geometry += shared.Key.Source.VertexCount * (Unsafe.SizeOf<Vertex>() + 32L) +
                shared.Key.Source.Indices.Length * 4L + LodBytes(shared.Indices, shared.Medium) +
                LodBytes(shared.Indices, shared.Distant);
        long textures = 0;
        if (_cloudNoise != null)
            for (int side = CloudSize; side > 0; side >>= 1) textures += side * side * side * CloudTexelBytes;
        foreach (var map in _allBaseColors) textures += MipBytes(map.Width, map.Height, 4);
        foreach (var map in _maps.Values) textures+=map.Bytes;
        return new(_uploaded.Count + _streams.Count, _allBaseColors.Count + _maps.Count,
            geometry, textures, EstimatedTargetBytes, usage, budget);
    }

    /// <summary>Current view target estimate without walking meshes or querying adapter memory.</summary>
    public long EstimatedTargetBytes => EstimateTargets();
    long EstimateTargets()
    {
        // HDR + selection/SSR + depth, their optional resolves, BGRA output, and shadow arrays.
        long sceneBytes = _maskFormat == ToonMaskFormat ? 16 : 14;
        long targets = (long)_width * _height * (sceneBytes * (Samples + (Samples > 1 ? 1 : 0)) + 4);
        targets += _clusterDepthBytes + DeferredTargetBytes + PostTargetBytes + _mistGridBytes;
        if (_scaledColor != null) targets += (long)_outputWidth * _outputHeight * 4;
        targets += _near.TargetBytes + _farDepth.TargetBytes + (_farReflective?.TargetBytes ?? 0);
        if (_localShadowView != null) targets += 4L * MaxLocalShadowFaces * LocalShadowSize * LocalShadowSize;
        if (_mirrorTarget != null) targets += 12L * ((_width + 1) / 2) * ((_height + 1) / 2);
        if (_cloudTarget != null) targets += 8L * ((_width + 1) / 2) * ((_height + 1) / 2);
        if (_cloudSunTarget != null) targets += MipBytes(CloudSunSize, CloudSunSize, 1);
        if (_waterCopy != null) targets += 8L * _width * _height;
        return targets;
    }
}
