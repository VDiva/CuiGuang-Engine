using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    private readonly record struct ClusterBatch(DrawCommand Draw, ID3D11ShaderResourceView Source,
        int First, int Count, bool Contiguous);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Candidate(Vector3 Center, uint First, Vector3 Extents, uint Count);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct CullParameters(Matrix4x4 LocalToClip, Vector2 Screen, Vector2 Padding);

    private readonly List<ClusterBatch> _clusterDraws = new();
    private readonly List<Candidate> _candidateClusters = new();
    private ClusterCompute? _clusterCompute;
    private ID3D11ComputeShader? _compactCS;
    private ID3D11Query? _clusterQuery;
    private int _clusterQueryFrame;

    /// <summary>Most recent non-blocking pipeline sample with GPU profiling enabled.</summary>
    public (int Frame, ulong Triangles)? LastClusterSample { get; private set; }

    private void PollClusterQuery()
    {
        if (_clusterQueryFrame != 0 && TryReadQuery(_clusterQuery!, out QueryDataPipelineStatistics sample))
        {
            LastClusterSample = (_clusterQueryFrame, sample.IAPrimitives);
            _clusterQueryFrame = 0;
        }
    }

    // A single page of scratch space is reused across all meshes on the immediate context.
    private sealed class ClusterCompute : IDisposable
    {
        public readonly ID3D11Buffer Params, Candidates, Compact, Args;
        public readonly ID3D11ShaderResourceView Inputs;
        public readonly ID3D11UnorderedAccessView Output, Arguments;
        public readonly uint Entries;
        public readonly long Bytes;

        public ClusterCompute(ID3D11Device device, uint entries)
        {
            Entries = entries;
            uint stride = (uint)Unsafe.SizeOf<Candidate>();
            const uint capacity = Core.VirtualGeometry.PageIndices;
            try
            {
                Params = device.CreateBuffer((uint)Unsafe.SizeOf<CullParameters>(), BindFlags.ConstantBuffer);
                Candidates = device.CreateBuffer(new BufferDescription(entries * stride,
                    BindFlags.ShaderResource, ResourceUsage.Dynamic, CpuAccessFlags.Write, ResourceOptionFlags.BufferStructured, stride));
                Inputs = device.CreateShaderResourceView(Candidates, new ShaderResourceViewDescription
                {
                    Format = Format.Unknown, ViewDimension = ShaderResourceViewDimension.Buffer,
                    Buffer = new BufferShaderResourceView { NumElements = entries }
                });
                Compact = device.CreateBuffer(capacity * 4, BindFlags.IndexBuffer | BindFlags.UnorderedAccess);
                Output = device.CreateUnorderedAccessView(Compact,
                    new UnorderedAccessViewDescription(Compact, Format.R32_UInt, 0, capacity));
                Args = device.CreateBuffer(new BufferDescription(20, BindFlags.UnorderedAccess,
                    ResourceUsage.Default, CpuAccessFlags.None, ResourceOptionFlags.DrawIndirectArguments));
                Arguments = device.CreateUnorderedAccessView(Args, new UnorderedAccessViewDescription(Args, Format.R32_UInt, 0, 5));
                Bytes = entries * stride + capacity * 4L + 20 + Unsafe.SizeOf<CullParameters>();
            }
            catch { Dispose(); throw; }
        }

        public void Dispose()
        {
            Arguments?.Dispose();
            Output?.Dispose();
            Inputs?.Dispose();
            Args?.Dispose();
            Compact?.Dispose();
            Candidates?.Dispose();
            Params?.Dispose();
        }
    }

    private unsafe void CompactClusters(in ClusterBatch batch, in Matrix4x4 vp, ID3D11ShaderResourceView depth)
    {
        _compactCS ??= Own(_device.CreateComputeShader(ShaderLibrary.Get("ClusterCull", "CSCompact").Span));
        // The same buffer cannot be an IA input and a compute UAV simultaneously.
        if (_boundIndices != null && _boundIndices == _clusterCompute?.Compact)
        {
            _context.IASetIndexBuffer(null!, Format.R32_UInt, 0);
            _boundIndices = null;
        }
        if (_clusterCompute == null || batch.Count > _clusterCompute.Entries)
        {
            var replacement = new ClusterCompute(_device, BitOperations.RoundUpToPowerOf2(
                Math.Max(256u, (uint)batch.Count)));
            _clusterCompute?.Dispose();
            _clusterCompute = replacement;
        }
        var cs = _clusterCompute;
        var mapped = _context.Map(cs.Candidates, 0, MapMode.WriteDiscard);
        try
        {
            CollectionsMarshal.AsSpan(_candidateClusters).Slice(batch.First, batch.Count)
                .CopyTo(new Span<Candidate>(mapped.DataPointer.ToPointer(), batch.Count));
        }
        finally { _context.Unmap(cs.Candidates, 0); }
        var args = new DrawIndexedInstancedIndirectArguments { InstanceCount = 1 };
        _context.UpdateSubresource(args, cs.Args);
        var parameters = new CullParameters(batch.Draw.Data.World * vp, new(_width, _height), default);
        _context.UpdateSubresource(parameters, cs.Params);
        _context.CSSetShader(_compactCS);
        _context.CSSetConstantBuffer(0, cs.Params);
        _context.CSSetShaderResource(0, cs.Inputs);
        _context.CSSetShaderResource(1, batch.Source);
        _context.CSSetShaderResource(2, depth);
        _context.CSSetUnorderedAccessView(0, cs.Output, uint.MaxValue);
        _context.CSSetUnorderedAccessView(1, cs.Arguments, uint.MaxValue);
        _context.Dispatch((uint)batch.Count, 1, 1);
        _context.CSSetUnorderedAccessView(0, null!, uint.MaxValue);
        _context.CSSetUnorderedAccessView(1, null!, uint.MaxValue);
        var range = batch.Draw.Geometry with { Buffer = cs.Compact, Start = 0 };
        Draw(batch.Draw with { Geometry = range }, indirect: cs.Args);
        _indirectDraws++;
    }

    private void DrawClusters(in Matrix4x4 vp, bool wireframe)
    {
        if (_clusterDraws.Count == 0) return;
        if (_clusterDraws.Count > 1)
            _clusterDraws.Sort(static (a, b) => a.Draw.Depth.CompareTo(b.Draw.Depth));
        _context.VSSetShader(_mainVS);
        bool measure = EnableGpuProfiling && _clusterQueryFrame == 0;
        if (measure)
        {
            _clusterQuery ??= Own(_device.CreateQuery(QueryType.PipelineStatistics, QueryFlags.None));
            _context.Begin(_clusterQuery);
        }
        ID3D11ShaderResourceView? depth = null;
        // Pages of the same surface rarely occlude each other. Build a pyramid
        // only after a separate opaque surface can actually hide geometry.
        float firstDepth = _clusterDraws[0].Draw.Depth;
        for (int i = 0; i < _clusterDraws.Count; i++)
        {
            if (!wireframe && depth == null && (_draws.Count != 0 || _clusterDraws[i].Draw.Depth > firstDepth))
            {
                _context.OMSetRenderTargets(Array.Empty<ID3D11RenderTargetView>());
                depth = BuildClusterDepth();
                _context.OMSetRenderTargets(_gBuffer?.Targets ?? _sceneTargets, _depth);
            }
            var batch = _clusterDraws[i];
            var draw = batch.Draw;
            _context.RSSetState(wireframe ? _wireframe : draw.DoubleSided ? _doubleSided : _solid);
            _context.PSSetShaderResource(1, draw.Albedo ?? _white);
            _context.PSSetShaderResource(4, draw.Normal ?? _white);
            _context.PSSetShaderResource(5, draw.Orm ?? _white);
            if (depth == null) DrawClusterRanges(batch);
            else CompactClusters(batch, vp, depth);
            DrawCalls++;
        }
        if (_indirectDraws != 0)
        {
            _context.IASetIndexBuffer(null!, Format.R32_UInt, 0);
            _boundIndices = null;
            _context.CSSetShaderResource(0, null!);
            _context.CSSetShaderResource(1, null!);
            _context.CSSetShaderResource(2, null!);
            _context.CSSetConstantBuffer(0, null!);
            _context.CSSetShader(null!);
        }
        if (measure)
        {
            _context.End(_clusterQuery!);
            _clusterQueryFrame = _frameNumber;
        }
    }

    // No occluder. Bind the page and material once, merge adjacent ranges and
    // skip all compute dispatches, UAV transitions and index copies.
    private void DrawClusterRanges(in ClusterBatch batch)
    {
        if (batch.Contiguous) { Draw(batch.Draw); return; }
        var nodes = CollectionsMarshal.AsSpan(_candidateClusters).Slice(batch.First, batch.Count);
        uint first = nodes[0].First, count = nodes[0].Count;
        bool bound = false;
        for (int i = 1; i <= nodes.Length; ++i)
        {
            if (i < nodes.Length && first + count == nodes[i].First)
            {
                count += nodes[i].Count;
                continue;
            }
            if (!bound)
            {
                Draw(batch.Draw with { Geometry = batch.Draw.Geometry with { Count = count } });
                bound = true;
            }
            else
            {
                _context.DrawIndexed(count, first, 0);
                DrawCalls++;
            }
            if (i == nodes.Length) break;
            first = nodes[i].First;
            count = nodes[i].Count;
        }
    }
}
