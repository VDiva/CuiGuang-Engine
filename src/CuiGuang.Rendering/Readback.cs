using System.Numerics;
using CuiGuang.Core;
using Vortice.Direct3D11;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    // The editor presents the latest ready frame. Never queue an unbounded history
    // of camera input when the compositor or the GPU falls behind.
    public readonly record struct PresentedFrame(RenderFrame Frame, Vector3? Pivot, int VisibleTriangles);
    private const int Slots = 2;
    private readonly ID3D11Texture2D?[] _staging = new ID3D11Texture2D?[Slots];
    private readonly PresentedFrame[] _frames = new PresentedFrame[Slots];
    private int _head, _pending;
    private byte[] _pixels = [];

    public bool HasPendingFrame => _pending != 0;

    private void DiscardPending()
    {
        Array.Clear(_frames);
        _pending = _head = 0;
    }

    private ID3D11Texture2D Staging(int slot) => _staging[slot] ??= Own(
        _device.CreateTexture2D(new Texture2DDescription(ColorFormat, (uint)_outputWidth, (uint)_outputHeight,
            mipLevels: 1, bindFlags: BindFlags.None, usage: ResourceUsage.Staging,
            cpuAccessFlags: CpuAccessFlags.Read)), true);

    /// <summary>Submit only if the queue has room. Resizing supersedes all older frames.</summary>
    public bool TrySubmit(Scene scene, RenderFrame frame)
        => TrySubmit(scene, frame, null);

    public bool TrySubmit(Scene scene, RenderFrame frame, SceneParticles? particles)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_pending == Slots && frame.Width == _outputWidth && frame.Height == _outputHeight) return false;
        var source = DrawWithParticles(scene, frame, particles);
        int slot = (_head + _pending) % Slots;
        _context.CopyResource(Staging(slot), source);
        // Offscreen rendering has no swap-chain Present to dispatch buffered commands.
        _context.Flush();
        _frames[slot] = new PresentedFrame(frame, frame.Selected?.WorldPosition, VisibleTriangleCount);
        _pending++;
        return true;
    }

    /// <summary>Read the newest completed BGRA frame without waiting for pending GPU work.</summary>
    public bool TryReadLatest(Span<byte> destination, int stride, out PresentedFrame result)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        result = default;
        if (_pending == 0) return false;
        if (stride < _outputWidth * 4 || destination.Length < (long)stride * (_outputHeight - 1) + _outputWidth * 4)
            throw new ArgumentException("Buffer is too small for the submitted frame.", nameof(destination));
        for (int i = _pending - 1; i >= 0; i--)
        {
            int slot = (_head + i) % Slots;
            var texture = _staging[slot]!;
            var status = _context.Map(texture, 0, MapMode.Read, MapFlags.DoNotWait, out var mapped);
            if (status == Vortice.DXGI.ResultCode.WasStillDrawing) continue;
            status.CheckError();
            try { CopyRows(mapped, destination, stride); }
            finally { _context.Unmap(texture, 0); }

            result = _frames[slot];
            for (int j = 0; j <= i; j++) _frames[(_head + j) % Slots] = default;
            _head = (slot + 1) % Slots;
            _pending -= i + 1;
            return true;
        }
        return false;
    }

    /// <summary>Blocking path for thumbnails and tests. Pixels are borrowed until the next render.</summary>
    public byte[] Render(Scene scene, RenderFrame frame)
    {
        try { return ReadPixels(DrawScene(scene, frame)); }
        catch (SharpGen.Runtime.SharpGenException ex)
        {
            CheckDeviceLost(ex.ResultCode);
            throw;
        }
    }

    private byte[] ReadPixels(ID3D11Texture2D source)
    {
        DiscardPending();
        if (_pixels.Length == 0) _pixels = new byte[checked(_outputWidth * _outputHeight * 4)];
        var staging = Staging(0);
        _context.CopyResource(staging, source);
        var mapped = _context.Map(staging, 0, MapMode.Read);
        try { CopyRows(mapped, _pixels, _outputWidth * 4); }
        finally { _context.Unmap(staging, 0); }
        return _pixels;
    }

    private unsafe void CopyRows(MappedSubresource mapped, Span<byte> destination, int stride)
    {
        int bytes = _outputWidth * 4;
        byte* start = (byte*)mapped.DataPointer;
        if (bytes == mapped.RowPitch && bytes == stride)
            new ReadOnlySpan<byte>(start, bytes * _outputHeight).CopyTo(destination);
        else
            for (int y = 0; y < _outputHeight; y++)
                new ReadOnlySpan<byte>(start + y * mapped.RowPitch, bytes)
                    .CopyTo(destination.Slice(y * stride, bytes));
    }
}
