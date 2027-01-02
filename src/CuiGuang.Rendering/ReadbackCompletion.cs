using Vortice.DXGI;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    bool readbackSignalsUnavailable;
    Task? readbackSignal;

    // One native event per armed notification. The wait owns it until DXGI
    // signals, even if the renderer is resized, superseded or disposed first.
    sealed class ReadbackSignal : TaskCompletionSource
    {
        readonly AutoResetEvent ready = new(false);

        public ReadbackSignal(IDXGIDevice2 dxgi) : base(TaskCreationOptions.RunContinuationsAsynchronously)
        {
            // Register before giving the handle to DXGI. Protect it if a very
            // fast completion races EnqueueSetEvent returning to managed code.
            var handle = ready.SafeWaitHandle;
            bool held = false;
            try
            {
                handle.DangerousAddRef(ref held);
                ThreadPool.UnsafeRegisterWaitForSingleObject(ready, static (state, _) =>
                {
                    var signal = (ReadbackSignal)state!;
                    signal.ready.Dispose();
                    signal.TrySetResult();
                }, this, Timeout.Infinite, true);
                try { dxgi.EnqueueSetEvent(handle.DangerousGetHandle()); }
                catch
                {
                    ready.Set(); // No completion will arrive for a failed enqueue.
                    throw;
                }
            }
            finally { if (held) handle.DangerousRelease(); }
        }
    }

    /// <summary>Optional one-shot wake-up after previously submitted GPU work.
    /// Returns null if no notification can be armed. The caller must still
    /// check TryReadLatest on the rendering thread and keep a polling fallback.</summary>
    public Task? TryNotifyReadback()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_pending == 0 || readbackSignalsUnavailable || readbackSignal is { IsCompleted: false }) return null;
        try
        {
            using var dxgi = _device.QueryInterface<IDXGIDevice2>();
            return readbackSignal = new ReadbackSignal(dxgi).Task;
        }
        catch (SharpGen.Runtime.SharpGenException ex) when (!CheckDeviceLost(ex.ResultCode))
        {
            readbackSignalsUnavailable = true;
            return null;
        }
    }
}
