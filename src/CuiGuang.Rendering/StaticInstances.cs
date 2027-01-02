using System.Numerics;
using System.Runtime.CompilerServices;
using Vortice.Direct3D11;
using Vortice.Mathematics;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    // At most one persistent page for the main pass and each sun cascade.
    // Local lights, mirrors, motion and transparency share the dynamic buffer.
    private readonly InstancePage _opaquePage = new(), _nearPage = new(), _farPage = new();

    private sealed class InstancePage : IDisposable
    {
        private ID3D11Buffer? _buffer;
        public ID3D11ShaderResourceView? Input { get; private set; }
        private Pose[] _poses = [];
        private int _valid, _previous, _used, _first, _end, _lastFrame;
        // Keep at most four transfers per page. Avoid an extra driver call
        // for short gaps, even when most of the poses are unchanged.
        private const int MinGap = 128;
        private readonly (int Start, int End)[] _gaps = new (int, int)[3];
        private int _gapCount;
        private int _packedFrame, _start, _next;
        public long Bytes => (long)_poses.Length * Unsafe.SizeOf<Pose>();

        // A replay keeps the main draw commands and their sorted entries intact.
        // The trim timestamp can advance without packing, so track this separately.
        // Start -1 denotes the last page of a single shared command.
        public bool TryReplay(Renderer owner, int start, int count, out int next)
        {
            next = _next;
            if (!owner.staticViewReused || this != owner._opaquePage || _valid == 0 ||
                _packedFrame != owner._frameNumber - 1 || _start != start || _valid != count) return false;
            _packedFrame = _lastFrame = owner._frameNumber;
            owner.staticInstanceReuses += count;
            return true;
        }

        public void Begin(Renderer owner, int count)
        {
            if (count > _poses.Length)
            {
                Dispose();
                uint capacity = BitOperations.RoundUpToPowerOf2((uint)count);
                uint stride = (uint)Unsafe.SizeOf<Pose>();
                _buffer = owner._device.CreateBuffer(new BufferDescription(stride * capacity,
                    BindFlags.ShaderResource, ResourceUsage.Default, CpuAccessFlags.None,
                    ResourceOptionFlags.BufferStructured, stride));
                Input = owner._device.CreateShaderResourceView(_buffer, View((int)capacity));
                _poses = new Pose[capacity];
            }
            _lastFrame = owner._frameNumber;
            _first = count;
            _used = _end = _gapCount = 0;
            // Interrupted packing or an unsuccessful GPU update must force a full write.
            _previous = _valid;
            _valid = 0;
        }

        // The two sun pages never store a main-view pose. Their unused normal
        // matrices stay zero from allocation, including inside merged gaps.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void AddShadow(in Matrix4x4 world, Vector4 tint)
        {
            int i = _used++;
            ref var old = ref _poses[i];
            if (i < _previous && old.World == world && old.Tint == tint) return;
            MarkChanged(i);
            old.World = world;
            old.Tint = tint;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Add(in Matrix4x4 world, in Matrix4x4 normal, Vector4 tint)
        {
            int i = _used++;
            ref var old = ref _poses[i];
            if (i < _previous && old.World == world && old.Normal == normal && old.Tint == tint)
                return;
            MarkChanged(i);
            old.World = world;
            old.Normal = normal;
            old.Tint = tint;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void MarkChanged(int i)
        {
            // Added in slot order. A dense run never needs to revisit its start.
            if (_end == 0) _first = i;
            else if (i - _end >= MinGap) KeepGap(_end, i);
            _end = i + 1;
        }

        private void KeepGap(int start, int end)
        {
            // Add visits slots in order, so a replacement is always last.
            if (_gapCount == _gaps.Length)
            {
                int smallest = -1, size = end - start;
                for (int i = 0; i < _gapCount; i++)
                {
                    int length = _gaps[i].End - _gaps[i].Start;
                    if (length < size) (smallest, size) = (i, length);
                }
                if (smallest < 0) return;
                for (int i = smallest; i + 1 < _gapCount; i++) _gaps[i] = _gaps[i+1];
                _gapCount--;
            }
            _gaps[_gapCount++] = (start, end);
        }

        public unsafe void Flush(Renderer owner, int start = -1, int next = 0)
        {
            int changed = Math.Max(0, _end - _first);
            if (changed > 0)
            {
                int stride = Unsafe.SizeOf<Pose>();
                int from = _first;
                fixed (Pose* data = _poses)
                {
                    for (int i = 0; i < _gapCount; i++)
                    {
                        var gap = _gaps[i];
                        var region = new Box(from * stride, 0, 0, gap.Start * stride, 1, 1);
                        owner._context.UpdateSubresource(_buffer!, 0, region, (nint)(data + from), 0, 0);
                        changed -= gap.End - gap.Start;
                        from = gap.End;
                    }
                    var tail = new Box(from * stride, 0, 0, _end * stride, 1, 1);
                    owner._context.UpdateSubresource(_buffer!, 0, tail, (nint)(data + from), 0, 0);
                }
                owner._instanceUploads += _gapCount + 1;
                owner.instanceUploadBytes += changed * stride;
            }
            owner.staticInstanceReuses += _used - changed;
            _packedFrame = owner._frameNumber;
            _start = start;
            _next = next;
            _valid = _used;
        }

        public void Trim(int frame, bool active)
        {
            if (active) _lastFrame = frame;
            else if (_buffer != null && frame - _lastFrame > ResourceEvictionFrames) Dispose();
        }

        public void Dispose()
        {
            Input?.Dispose();
            _buffer?.Dispose();
            Input = null;
            _buffer = null;
            _poses = [];
            _valid = 0;
        }
    }

    // Follow UploadPage's packing rule exactly. Singletons do not occupy
    // slots. Never split a draw to make it fit in an existing page.
    private (int Start, int Count) LargestPage(int length)
    {
        int best = -1, largest = 0, start = -1, used = 0;
        for (int head = 0; head < length; head++)
        {
            int count = _links[head].Count;
            if (count < 2) continue;
            if (used + count > BatchSize) used = 0;
            if (used == 0) start = head;
            used += count;
            if (used < 128 || used <= largest) continue;
            best = start;
            largest = used;
            if (used == BatchSize) break;
        }
        return (best, largest);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private Pose SharedPose(in DrawCommand draw, in OpaqueEntry entry) => entry.Item < 0
        ? new Pose { World = draw.Data.World, Normal = draw.Data.NormalMatrix, Tint = draw.Data.Tint }
        : new Pose { World = _bounds[entry.Item].World, Normal = _items[entry.Item].Normal, Tint = entry.Tint };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void AddOpaquePose(InstancePage page, ReadOnlySpan<DrawCommand> commands, in OpaqueEntry entry)
    {
        if (entry.Item >= 0)
            page.Add(_bounds[entry.Item].World, _items[entry.Item].Normal, entry.Tint);
        else
        {
            ref readonly var draw = ref commands[entry.Command];
            page.Add(draw.Data.World, draw.Data.NormalMatrix, draw.Data.Tint);
        }
    }

    private unsafe void UploadShared(ReadOnlySpan<DrawCommand> commands, ReadOnlySpan<OpaqueEntry> order, bool retain)
    {
        if (retain && _opaquePage.TryReplay(this, -1, order.Length, out _)) return;
        long clock = StartMeasure();
        if (retain)
        {
            _opaquePage.Begin(this, order.Length);
            // Compare straight from the visible items instead of returning a
            // temporary 144-byte pose for every slot of a shared command.
            foreach (ref readonly var entry in order) AddOpaquePose(_opaquePage, commands, entry);
            _opaquePage.Flush(this);
        }
        else
        {
            var mapped = _context.Map(_instanceBuffer, 0, MapMode.WriteDiscard);
            try
            {
                var poses = new Span<Pose>(mapped.DataPointer.ToPointer(), order.Length);
                for (int i = 0; i < order.Length; i++) poses[i] = SharedPose(commands[order[i].Command], order[i]);
            }
            finally { _context.Unmap(_instanceBuffer, 0); }
            _instanceUploads++;
            instanceUploadBytes += order.Length * Unsafe.SizeOf<Pose>();
        }
        instanceTicks += Elapsed(clock);
    }
}
