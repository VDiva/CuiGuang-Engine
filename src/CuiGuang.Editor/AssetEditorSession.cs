using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using CuiGuang.Core;
using Microsoft.Win32.SafeHandles;

namespace CuiGuang.Editor;

partial class Studio
{
    const PipeOptions MaterialPipeOptions = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
    static NamedPipeServerStream? startupMaterialPipe;
    CancellationTokenSource? materialSession;

    [DllImport("kernel32.dll")]
    static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint id);
    [DllImport("user32.dll")]
    static extern bool AllowSetForegroundWindow(uint id);

    // Reserve the endpoint before starting WPF so a second double-click during startup
    // can connect. Checks, software rendering and other command-line modes stay isolated.
    static bool TryForwardMaterial(string[] args)
    {
        if (args is not [var manifest, "--edit-asset", var path] ||
            !manifest.EndsWith(".cgproject", StringComparison.OrdinalIgnoreCase) ||
            !Path.IsPathFullyQualified(path) || Path.GetExtension(path).ToLowerInvariant() is not (".cgmat" or ".cgmi"))
            return false;
        try
        {
            using var process = Process.GetCurrentProcess();
            var key = SHA256.HashData(Encoding.Unicode.GetBytes(Path.GetFullPath(manifest).ToUpperInvariant()));
            string name = $"CuiGuang.Material.{process.SessionId}.{typeof(Studio).Module.ModuleVersionId:N}.{Convert.ToHexString(key)}";
            try
            {
                startupMaterialPipe = new(name, PipeDirection.InOut, 1, PipeTransmissionMode.Message,
                    MaterialPipeOptions | PipeOptions.FirstPipeInstance);
                return false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

            using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, MaterialPipeOptions,
                TokenImpersonationLevel.Identification);
            client.Connect(100);
            if (GetNamedPipeServerProcessId(client.SafePipeHandle, out uint id)) AllowSetForegroundWindow(id);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            client.WriteAsync(Encoding.Unicode.GetBytes(path), timeout.Token).AsTask().GetAwaiter().GetResult();
            var reply = new byte[1];
            return client.ReadAsync(reply, timeout.Token).AsTask().GetAwaiter().GetResult() == 1 && reply[0] == 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException or OperationCanceledException)
        {
            // A busy or closing editor must never prevent opening a material.
            return false;
        }
    }

    void StartMaterialSession(StartupAsset requested)
    {
        if (startupMaterialPipe is not { } pipe) return;
        startupMaterialPipe = null;
        materialSession = new();
        var stop = materialSession.Token;
        Closed += (_, _) => StopMaterialSession();
        _ = Task.Run(async () =>
        {
            using (pipe)
            try
            {
                // One bounded UTF-16 path per connection, followed by a one-byte acknowledgement.
                var buffer = new byte[65536];
                while (!stop.IsCancellationRequested)
                {
                    await pipe.WaitForConnectionAsync(stop);
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    timeout.CancelAfter(TimeSpan.FromSeconds(2));
                    try
                    {
                        int n = await pipe.ReadAsync(buffer, timeout.Token);
                        if (n == 0 || n % 2 != 0 || !pipe.IsMessageComplete) continue;
                        string path = Encoding.Unicode.GetString(buffer, 0, n);
                        var accepted = await Dispatcher.InvokeAsync(() => ReceiveMaterial(requested.Project, path),
                            DispatcherPriority.Normal, timeout.Token);
                        buffer[0] = accepted ? (byte)1 : (byte)0;
                        await pipe.WriteAsync(buffer.AsMemory(0, 1), timeout.Token);
                        // Disconnect discards unread replies. Wait until the launcher closes its end.
                        _ = await pipe.ReadAsync(buffer.AsMemory(0, 1), timeout.Token);
                    }
                    catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
                    finally { pipe.Disconnect(); }
                }
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
        });
    }

    void StopMaterialSession()
    {
        startupMaterialPipe?.Dispose();
        startupMaterialPipe = null;
        materialSession?.Cancel();
        materialSession?.Dispose();
        materialSession = null;
    }

    bool ReceiveMaterial(ProjectDatabase db, string path)
    {
        if (closingWorkspace || project != db || playing || ComponentDispatcher.IsThreadModal || !Path.IsPathFullyQualified(path) ||
            Path.GetExtension(path).ToLowerInvariant() is not (".cgmat" or ".cgmi")) return false;
        try
        {
            var file = new FileInfo(ProjectDatabase.Inside(db.AssetRoot, path));
            if (!file.Exists) return false;
            // New or changed files can arrive before the debounced project watcher runs.
            if (db.At(path) is not { } indexed || file.LastWriteTimeUtc.Ticks != indexed.Modified || file.Length != indexed.Size)
                SyncProject(false);
            if (db.At(path) is not { IsFolder: false, Extension: ".cgmat" or ".cgmi" } item) return false;
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            if (!args.Contains("--check")) Activate();
            UseResource(item); // Reactivate an existing document without replacing its edits.
            return true;
        }
        catch (Exception ex) { Log("无法在此窗口打开材质  ·  " + ex.Message); return false; }
    }
}
