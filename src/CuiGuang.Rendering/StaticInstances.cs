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
        public long Bytes => (long)_poses.Length * Unsafe.SizeOf<Pose>();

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
            _used = _end = 0;
            // Interrupted packing or an unsuccessful GPU update must force a full write.
            _previous = _valid;
            _valid = 0;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Add(in Pose pose)
        {
            int i = _used++;
            ref var old = ref _poses[i];
            if (i < _previous && old.World == pose.World && old.Normal == pose.Normal && old.Tint == pose.Tint)
                return;
            _first = Math.Min(_first, i);
            _end = i + 1;
            old = pose;
        }

        public unsafe void Flush(Renderer owner)
        {
            int changed = Math.Max(0, _end - _first);
            if (changed > 0)
            {
                int stride = Unsafe.SizeOf<Pose>();
                var box = new Box(_first * stride, 0, 0, _end * stride, 1, 1);
                fixed (Pose* data = _poses)
                    owner._context.UpdateSubresource(_buffer!, 0, box, (nint)(data + _first), 0, 0);
                owner._instanceUploads++;
                owner.instanceUploadBytes += changed * stride;
            }
            owner.staticInstanceReuses += _used - changed;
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

    private unsafe void UploadShared(ReadOnlySpan<DrawCommand> commands, ReadOnlySpan<OpaqueEntry> order, bool retain)
    {
        long clock = StartMeasure();
        if (retain)
        {
            _opaquePage.Begin(this, order.Length);
            foreach (ref readonly var entry in order) _opaquePage.Add(SharedPose(commands[entry.Command], entry));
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
