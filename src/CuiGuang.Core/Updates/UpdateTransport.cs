using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace CuiGuang.Updates;

internal sealed class UpdateTransport : IDisposable
{
    const int MaxRedirects = 5;
    static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(30);
    readonly Uri baseAddress;
    readonly HttpClient client;

    public UpdateTransport(string url)
    {
        baseAddress = UpdateSettings.BaseUri(url);
        client = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false, UseProxy = true,
            Credentials = null, AutomaticDecompression = DecompressionMethods.None,
            ConnectTimeout = TimeSpan.FromSeconds(15), MaxResponseDrainSize = 0
        }) { BaseAddress = baseAddress, Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.AcceptEncoding.Add(new StringWithQualityHeaderValue("identity"));
    }

    public void Dispose() => client.Dispose();

    public async Task<byte[]> FetchManifestAsync(CancellationToken token)
    {
        using var output = new MemoryStream();
        await TransferAsync(UpdateFormat.ManifestFile, noCache: true, rangeFrom: null, output,
            UpdateFormat.MaxManifest, manifest: true, progress: null, token).ConfigureAwait(false);
        return output.ToArray();
    }

    public async Task DownloadAsync(string hash, long length, string partialFile, Action<long>? progress, CancellationToken token)
    {
        if (hash is not { Length: 64 } || !hash.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'))
            throw new ArgumentException("资源摘要必须是 64 位小写 SHA256。", nameof(hash));
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        token.ThrowIfCancellationRequested();
        await using var output = OpenPartial(partialFile);
        if (output.Length > length) throw new InvalidDataException("下载缓存大于资源清单中的文件长度。");
        if (output.Length == length)
        {
            // The caller verifies even complete cache entries before installation.
            progress?.Invoke(length);
            return;
        }
        output.Position = output.Length;
        long? rangeFrom = output.Position > 0 ? output.Position : null;
        await TransferAsync($"files/{hash}.bin", noCache: false, rangeFrom, output,
            length, manifest: false, progress, token).ConfigureAwait(false);
    }

    static bool IsRedirect(HttpStatusCode code) => code is HttpStatusCode.MovedPermanently
        or HttpStatusCode.Found or HttpStatusCode.SeeOther
        or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;

    Uri ResolveRedirect(Uri currentUri, Uri? location)
    {
        if (location == null) throw new InvalidDataException("更新服务器返回了无效的重定向地址。");
        Uri next = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
        if (next.AbsoluteUri.Length > 2048 || next.AbsoluteUri.Any(char.IsControl) ||
            next.Host.Length == 0 || next.UserInfo.Length != 0 || next.Fragment.Length != 0)
            throw new InvalidDataException("更新重定向地址格式无效。");
        bool allowedScheme = next.Scheme == Uri.UriSchemeHttps ||
            (next.Scheme == Uri.UriSchemeHttp && next.IsLoopback && baseAddress.IsLoopback);
        if (!allowedScheme)
            throw new InvalidDataException("更新重定向仅允许 HTTPS 或本机回环测试地址。");
        return next;
    }

    async Task TransferAsync(string relativePath, bool noCache, long? rangeFrom, Stream output, long limit,
        bool manifest, Action<long>? progress, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        try
        {
            Uri currentUri = new(baseAddress, relativePath);
            for (int redirects = 0; ; redirects++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, currentUri);
                if (noCache) request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
                if (rangeFrom is > 0) request.Headers.Range = new RangeHeaderValue(rangeFrom.Value, null);
                deadline.CancelAfter(IdleTimeout);

                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
                    deadline.Token).ConfigureAwait(false);
                if (IsRedirect(response.StatusCode))
                {
                    if (redirects >= MaxRedirects) throw new HttpRequestException("更新服务器重定向次数过多。");
                    currentUri = ResolveRedirect(currentUri, response.Headers.Location);
                    continue;
                }

                response.EnsureSuccessStatusCode();
                var headers = response.Content.Headers;
                if (headers.ContentEncoding.Any(x => !x.Equals("identity", StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("更新服务器返回了未请求的内容编码。");

                bool resume = response.StatusCode == HttpStatusCode.PartialContent;
                if (resume)
                {
                    var range = headers.ContentRange;
                    if (request.Headers.Range == null || range == null ||
                        !range.Unit.Equals("bytes", StringComparison.OrdinalIgnoreCase) ||
                        range.From != output.Position || range.To != limit - 1 || range.Length != limit)
                        throw new InvalidDataException("更新服务器返回的断点范围与请求不符。");
                }
                else if (response.StatusCode != HttpStatusCode.OK || headers.Contains("Content-Range"))
                    throw new InvalidDataException("更新服务器未返回完整的文件。");

                long offset = resume ? output.Position : 0;
                if (headers.ContentLength is long size && (manifest ? size > limit : size != limit - offset))
                    throw new InvalidDataException(manifest ? "更新清单超过 16 MiB。" : "更新服务器返回的文件长度不符。");

                await using var input = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
                // A server that ignores Range sends the entire object. Validate its
                // headers before discarding any previously downloaded prefix.
                token.ThrowIfCancellationRequested();
                if (!resume && output.Position > 0) output.SetLength(0);
                progress?.Invoke(offset);
                byte[] buffer = new byte[64 * 1024];
                while (true)
                {
                    // ResponseHeadersRead leaves body timeouts to us. Reset on each
                    // read so a large file can take longer than a single idle period.
                    deadline.CancelAfter(IdleTimeout);
                    int count = await input.ReadAsync(buffer, deadline.Token).ConfigureAwait(false);
                    if (count == 0) break;
                    if (count > limit - offset)
                        throw new InvalidDataException(manifest ? "更新清单超过 16 MiB。" : "下载数据超出了清单中的文件长度。");
                    await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                    offset += count;
                    progress?.Invoke(offset);
                }
                long? expected = manifest ? headers.ContentLength : limit;
                if (expected.HasValue && offset != expected.Value)
                    throw new EndOfStreamException("资源下载提前结束。");
                return;
            }
        }
        catch (OperationCanceledException e) when (!token.IsCancellationRequested &&
            (deadline.IsCancellationRequested || e.InnerException is TimeoutException))
        {
            throw new HttpRequestException("连接更新服务器或读取更新数据超时。", e);
        }
    }

    // The updater supplies an absolute path under its own cache directory.
    // Check each parent before accessing a child through it, including junctions.
    static FileStream OpenPartial(string file)
    {
        if (!Path.IsPathFullyQualified(file) || file.StartsWith("//", StringComparison.Ordinal))
            throw new IOException("下载缓存必须位于本地目录。");
        string root = Path.GetPathRoot(file)!;
        if ((OperatingSystem.IsWindows() && (root.Length != 3 || root[1] != ':')) ||
            new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram))
            throw new IOException("下载缓存必须位于本地目录。");
        var parts = file[root.Length..].Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (parts.Any(p => p is "" or "." or ".." || p.EndsWith(' ') || p.EndsWith('.') ||
            p.Contains(':') || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new IOException("下载缓存路径无效。");
        var folder = new DirectoryInfo(root);
        foreach (var part in parts[..^1])
        {
            folder = new DirectoryInfo(Path.Combine(folder.FullName, part));
            if (!folder.Exists) folder.Create();
            if ((folder.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("下载缓存目录不能是链接。");
        }
        var target = new FileInfo(Path.Combine(folder.FullName, parts[^1]));
        if (target.Exists && (target.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("下载缓存文件不能是链接。");
        var stream = new FileStream(target.FullName, target.Exists ? FileMode.Open : FileMode.CreateNew,
            FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        // Hard links do not have the reparse-point attribute. Inspect the open
        // handle before resuming or truncating a pre-existing Windows file.
        if (OperatingSystem.IsWindows() && (!GetFileInformationByHandleEx(stream.SafeFileHandle,
            1 /* FileStandardInfo */, out var info, (uint)Marshal.SizeOf<StandardInfo>()) || info.Links != 1))
        {
            stream.Dispose();
            throw new IOException("下载缓存必须是没有硬链接的普通文件。");
        }
        return stream;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct StandardInfo
    {
        public long AllocationSize, EndOfFile;
        public uint Links;
        public byte DeletePending, Directory;
    }

    [DllImport("kernel32.dll")]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, out StandardInfo info, uint size);
}
