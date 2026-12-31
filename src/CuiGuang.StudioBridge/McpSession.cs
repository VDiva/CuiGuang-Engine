using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;

namespace CuiGuang.StudioBridge;

// One UTF-8 line per connection. Only typed tool requests enter the viewport's
// queue. The Rust command parser and the MCP response channel stay separate.
internal sealed class McpSession(Func<McpSession.Request, bool> enqueue, bool model = false) : IDisposable
{
    internal const string PipePrefix = "CuiGuang.Studio.Mcp.";
    internal const string ModelPipePrefix = "CuiGuang.ModelStudio.Mcp.";
    const int Connections = 8;
    internal const int MaxRequestBytes = 256 * 1024;
    internal static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(60);
    internal static TimeSpan TimeoutFor(string tool) => tool is "model_create" or "model_open" or "model_save" or "model_export"
        ? TimeSpan.FromSeconds(210) : CommandTimeout;
    static readonly TimeSpan IoTimeout = TimeSpan.FromSeconds(5);
    CancellationTokenSource? shutdown;
    internal bool Active => shutdown!=null;
    readonly List<NamedPipeServerStream> pipes = [];
    long nextId;

    internal sealed class Request(ulong id, string tool, JsonElement arguments, CancellationToken stop)
    {
        readonly TaskCompletionSource<byte[]> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task<byte[]> Response => completion.Task;
        internal TimeSpan Timeout => TimeoutFor(tool);
        internal void Cancel() => completion.TrySetCanceled();

        // Executed on the viewport thread. Serialize the result before another
        // edit can change the scene, but never wait on a client from this thread.
        internal void Execute(Func<string, JsonElement, double, object> run, double received)
            => _ = ExecuteAsync(run, received);

        async Task ExecuteAsync(Func<string, JsonElement, double, object> run, double received)
        {
            if (stop.IsCancellationRequested || Response.IsCompleted) return;
            try
            {
                if (!Editor.EditorPreferences.McpAllowed)
                    throw new InvalidOperationException("已在编辑器首选项或环境变量中禁用 MCP。");
                var result = run(tool, arguments, received);
                if (result is Task<object> pending) result = await pending;
                completion.TrySetResult(JsonSerializer.SerializeToUtf8Bytes(
                    new { kind = "mcpResult", reqId = id, ok = true, result }));
            }
            catch (Exception e) { completion.TrySetResult(Error(id, e.GetBaseException().Message)); }
        }
    }

    static byte[] Error(ulong id, string message) =>
        JsonSerializer.SerializeToUtf8Bytes(new { kind = "mcpResult", reqId = id, ok = false, message });

    internal void Refresh()
    {
        if (!Editor.EditorPreferences.McpAllowed)
        {
            Stop();
            return;
        }
        if (shutdown != null) return;
        shutdown = new();
        try
        {
            // A per-user allow rule alone could still admit the same account over SMB.
            using var identity = WindowsIdentity.GetCurrent();
            var user = identity.User ?? throw new UnauthorizedAccessException();
            var acl = new PipeSecurity();
            acl.SetOwner(user);
            acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
                PipeAccessRights.FullControl, AccessControlType.Deny));
            acl.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.FullControl, AccessControlType.Allow));
            string name = $"{(model ? ModelPipePrefix : PipePrefix)}{Environment.ProcessId}";
            for (int i = 0; i < Connections; i++)
            {
                var flags = PipeOptions.Asynchronous | (i == 0 ? PipeOptions.FirstPipeInstance : PipeOptions.None);
                pipes.Add(NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, Connections,
                    PipeTransmissionMode.Byte, flags, 0, 0, acl));
            }
            var stop = shutdown.Token;
            foreach (var pipe in pipes) _ = Task.Run(()=>Listen(pipe, stop));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
        {
            Stop();
            Console.Error.WriteLine($"无法启动淬光 MCP 会话，{e.Message}");
        }
    }

    async Task Listen(NamedPipeServerStream pipe, CancellationToken stop)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                await pipe.WaitForConnectionAsync(stop);
                try { await Serve(pipe, stop); }
                catch (Exception e) when (e is IOException or OperationCanceledException or InvalidOperationException) { }
                finally { if (!stop.IsCancellationRequested) pipe.Disconnect(); }
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or InvalidOperationException) { }
    }

    static async Task<Request> ReadRequest(NamedPipeServerStream pipe, ulong id, CancellationToken token)
    {
        byte[] buffer = new byte[4096];
        int count = 0;
        while (true)
        {
            int read = await pipe.ReadAsync(buffer.AsMemory(count), token);
            if (read == 0) throw new EndOfStreamException();
            int end = Array.IndexOf(buffer, (byte)'\n', count, read);
            count += read;
            if (end >= 0)
            {
                if (end != count - 1) throw new InvalidDataException("每次连接仅接受一条 MCP 请求。");
                using var data = JsonDocument.Parse(buffer.AsMemory(0, end), new() { AllowDuplicateProperties = false });
                var root = data.RootElement;
                if (root.ValueKind != JsonValueKind.Object ||
                    !root.TryGetProperty("op", out var op) || op.ValueKind != JsonValueKind.String || !op.ValueEquals("mcp") ||
                    !root.TryGetProperty("tool", out var tool) || tool.ValueKind != JsonValueKind.String ||
                    tool.GetString() is not { Length: > 0 and <= 128 } name ||
                    !root.TryGetProperty("arguments", out var args) || args.ValueKind != JsonValueKind.Object)
                    throw new InvalidDataException("MCP 请求格式无效。");
                return new(id, name, args.Clone(), token);
            }
            if (count == MaxRequestBytes) throw new InvalidDataException("MCP 请求超过 256 KiB。");
            if (count == buffer.Length) Array.Resize(ref buffer, count * 2);
        }
    }

    async Task Serve(NamedPipeServerStream pipe, CancellationToken stop)
    {
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timer.CancelAfter(IoTimeout);
        ulong id = (1UL << 63) | (ulong)Interlocked.Increment(ref nextId);
        Request? request = null;
        byte[]? response = null;
        try { request = await ReadRequest(pipe, id, timer.Token); }
        catch (Exception e) when (e is JsonException or InvalidDataException or InvalidOperationException)
        { response = Error(id, e.Message); }

        // A disconnect before execution cancels the pending edit. Once the reply
        // is written, wait for EOF so Disconnect cannot discard unread bytes.
        timer.CancelAfter(Timeout.Infinite);
        var closed = pipe.ReadAsync(new byte[1], timer.Token).AsTask();
        try
        {
            if (request != null)
            {
                if (!enqueue(request)) response = Error(id, "编辑器忙，请稍后重试。");
                else
                {
                    try
                    {
                        var first = await Task.WhenAny(closed, request.Response).WaitAsync(request.Timeout, stop);
                        if (first == closed) return;
                        response = await request.Response;
                    }
                    catch (TimeoutException)
                    {
                        request.Cancel();
                        response = Error(id, "编辑器操作超时，请核实当前场景后再重试。");
                    }
                }
            }
            timer.CancelAfter(IoTimeout);
            await pipe.WriteAsync(response!, timer.Token);
            await pipe.WriteAsync("\n"u8.ToArray(), timer.Token);
            await closed;
        }
        finally
        {
            request?.Cancel();
            timer.Cancel();
            try { await closed; }
            catch (Exception e) when (e is IOException or OperationCanceledException) { }
        }
    }

    void Stop()
    {
        if (shutdown == null) return;
        shutdown.Cancel();
        foreach (var pipe in pipes) pipe.Dispose();
        pipes.Clear();
        shutdown.Dispose();
        shutdown = null;
    }

    public void Dispose() => Stop();
}
