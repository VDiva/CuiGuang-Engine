using System.Security.Cryptography;
using System.Text;
using CuiGuang.Core;
using CuiGuang.Runtime;
using static CuiGuang.Updates.UpdateFormat;

namespace CuiGuang.Updates;

public sealed record UpdateProgress(string Message, long Completed, long Total);

/// <summary>One launch. Only promote a staged version after the host initializes the game successfully.</summary>
public sealed class UpdateSession : IDisposable
{
    const int MaxFailedAttempts = 3;
    sealed record State(
        long Active = 0,
        long Previous = 0,
        long Pending = 0,
        long Highest = 0,
        long FailedRevision = 0,
        int FailedAttempts = 0);
    sealed record Installation(string Root, Release? Manifest, FileStream? Lease = null,
        FileStream? ProtectedData = null, IDisposable? Mount = null) : IDisposable
    {
        public void Dispose() { Mount?.Dispose(); ProtectedData?.Dispose(); Lease?.Dispose(); }
    }
    readonly string original;
    string cache = "";
    Bootstrap bootstrap = null!;
    string[] trustedKeys = [];
    State state = new();
    FileStream? updateLock;
    Installation current;
    Installation? fallback;
    public string DataRoot => current.Root;
    public string Version => current.Manifest?.Version ?? "";
    public bool IsPending => fallback != null;
    public string? Notice { get; private set; }

    UpdateSession(string root)
    {
        original = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        current = new(original, null);
    }

    public static bool IsConfigured(string gameRoot) => File.Exists(Path.Combine(gameRoot, BootstrapFile));

    public static Task<UpdateSession> PrepareAsync(string gameRoot, IProgress<UpdateProgress>? progress = null,
        CancellationToken token = default) => Task.Run(async () =>
    {
        var session = new UpdateSession(gameRoot);
        try
        {
            if (IsConfigured(session.original)) await session.Prepare(progress, token).ConfigureAwait(false);
            else session.current = new(session.original,null,Mount:GameFiles.Mount(session.original));
            return session;
        }
        catch { session.Dispose(); throw; }
    });

    static bool Recoverable(Exception e) => e is not (OutOfMemoryException or StackOverflowException or AccessViolationException);

    async Task Prepare(IProgress<UpdateProgress>? progress, CancellationToken token)
    {
        progress?.Report(new("正在检查本地版本", 0, 0));
        bootstrap = ReadBootstrap(original, BootstrapFile, MaxManifest + 8192);
        trustedKeys = bootstrap.TrustedKeys().ToArray();
        var installed = Verify(bootstrap.Installed, trustedKeys);
        string url = UpdateSettings.BaseUri(bootstrap.Url).AbsoluteUri;
        string keyIdentity = !string.IsNullOrEmpty(bootstrap.PublicKey)
            ? bootstrap.PublicKey : string.Join(",", trustedKeys);
        var identity = Hex(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{original.ToUpperInvariant()}\n{keyIdentity}\n{url}\n{installed.Revision}")));
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        try
        {
            if (!Path.IsPathFullyQualified(local)) throw new IOException("没有可用的本地更新缓存。");
            cache = Local(local, Path.Combine("CuiGuang", "Updates", identity));
            Directory.CreateDirectory(cache);
            try { updateLock = new FileStream(Local(cache, "update.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) { Notice = "另一个实例正在更新，使用已确认版本。"; }
            if (File.Exists(Local(cache, "state.json")))
            {
                state = Read<State>(cache, "state.json", 4096);
                if (state.Active < 0 || state.Previous < 0 || state.Pending < 0 || state.Highest < 0 ||
                    state.FailedRevision < 0 || state.FailedAttempts < 0 ||
                    state.Active > state.Highest || state.Previous > state.Highest)
                    throw new InvalidDataException("本地更新记录无效。");
            }
        }
        catch (Exception error) when (Recoverable(error))
        {
            Unlock();
            state = new();
            Notice = "无法使用更新缓存，使用随游戏分发的版本。" + error.Message;
        }

        long active = state.Active;
        try { current = Open(active, progress); }
        catch (Exception bad) when (active != 0 && Recoverable(bad))
        {
            Notice = "已安装版本校验失败，已回退。" + bad.Message;
            active = state.Previous;
            try { current = Open(active, progress); }
            catch (Exception e) when (active != 0 && Recoverable(e)) { active = 0; current = Open(0, progress); }
            state = state with { Active = active, Previous = 0 };
        }
        if (updateLock == null) return;
        try
        {
            bool recoveredFromPending = false;
            if (state.Pending != 0)
            {
                // A previous process exited before confirming its first frame. Recover to the last good version
                // and track retries instead of advancing Highest (which would permanently blacklist the revision).
                long failed = state.Pending;
                int attempts = state.FailedRevision == failed ? state.FailedAttempts + 1 : 1;
                Notice = "上次更新未能完成启动，已恢复上一版。";
                state = state with { Pending = 0, FailedRevision = failed, FailedAttempts = attempts };
                recoveredFromPending = true;
            }
            state = state with { Highest = Math.Max(state.Highest, installed.Revision) };
            SaveState(state);
            UpdateInstaller.Prune(cache, state.Active, state.Previous);
            if (recoveredFromPending) return;

            token.ThrowIfCancellationRequested();
            progress?.Report(new("正在检查更新", 0, 0));
            using var transport = new UpdateTransport(url);
            var signed = ParseSigned(await transport.FetchManifestAsync(token).ConfigureAwait(false));
            var release = Verify(signed, trustedKeys);
            if (release.Revision <= state.Highest) return;
            if (release.Revision == state.FailedRevision && state.FailedAttempts >= MaxFailedAttempts)
            {
                Notice = $"版本 {release.Version} 多次启动失败，已暂停应用该版本。";
                return;
            }

            await UpdateInstaller.StageAsync(cache, transport, signed, current.Root, current.Manifest!, progress, token)
                .ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var candidate = Open(release.Revision, progress);
            try
            {
                token.ThrowIfCancellationRequested();
                // Do NOT advance Highest here; Highest is only updated inside Confirm() once the first frame renders.
                SaveState(state with { Pending = release.Revision });
                fallback = current;
                current = candidate;
            }
            catch { candidate.Dispose(); throw; }
        }
        catch (Exception error) when (Recoverable(error))
        {
            Notice = token.IsCancellationRequested ? "更新已取消，使用已安装版本。" : "本次未更新，使用已安装版本。" + error.Message;
        }
        finally { if (!IsPending) Unlock(); }
    }

    Installation Open(long revision, IProgress<UpdateProgress>? progress)
    {
        string root = revision == 0 ? original : Local(cache, "version-" + revision);
        FileStream? lease = null;
        FileStream? data = null;
        try
        {
            var release = bootstrap.Installed.Release;
            if (revision != 0)
            {
                lease = new FileStream(Local(root, "version.lock"), FileMode.Open, FileAccess.Read, FileShare.Read);
                release = Verify(ReadSigned(root, ManifestFile), trustedKeys);
                if (release.Revision != revision || revision <= bootstrap.Installed.Release.Revision)
                    throw new InvalidDataException("缓存版本号与清单不匹配。");
            }
            var size = release.Files.Sum(f => f.Length);
            // Keep the verified bytes locked against replacement until the game releases this version.
            if (release.Format == 2) data = File.OpenRead(GameArchive.Location(root));
            VerifyTree(root, release, done => progress?.Report(new("正在校验 " + release.Version, done, size)));
            return new(root, release, lease,data,data == null ? null : GameFiles.Mount(root));
        }
        catch { data?.Dispose(); lease?.Dispose(); throw; }
    }

    public byte[]? ReadScripts()
    {
        string path = Local(DataRoot, "Scripts.dll");
        if (current.Mount != null) return GameFiles.Exists(path) ? GameFiles.ReadAllBytes(path) : null;
        if (current.Manifest == null) return File.Exists(path) ? File.ReadAllBytes(path) : null;
        var row = current.Manifest.Files.SingleOrDefault(f => f.Path == "Scripts.dll");
        if (row == null) return null;
        using var stream = File.OpenRead(path);
        if (stream.Length != row.Length) throw new InvalidDataException("业务程序集长度不符。");
        var bytes = new byte[(int)row.Length];
        stream.ReadExactly(bytes);
        if (Hex(SHA256.HashData(bytes)) != row.Hash) throw new InvalidDataException("业务程序集校验失败。");
        return bytes;
    }

    void SaveState(State next)
    {
        ProjectDatabase.Write(Local(cache, "state.json"), next);
        state = next;
    }

    public void Confirm()
    {
        if (fallback == null) return;
        long confirmed = state.Pending;
        SaveState(state with
        {
            Active = confirmed,
            Previous = state.Active,
            Pending = 0,
            Highest = Math.Max(state.Highest, confirmed),
            FailedRevision = 0,
            FailedAttempts = 0
        });
        fallback.Dispose();
        fallback = null;
        Unlock();
    }

    public bool Rollback(string reason)
    {
        if (fallback == null) return false;
        current.Dispose();
        current = fallback;
        fallback = null;
        Notice = "新版本启动失败，已恢复上一版。" + reason;
        long failed = state.Pending;
        int attempts = failed != 0
            ? (state.FailedRevision == failed ? state.FailedAttempts + 1 : 1)
            : state.FailedAttempts;
        try
        {
            SaveState(state with
            {
                Pending = 0,
                FailedRevision = failed != 0 ? failed : state.FailedRevision,
                FailedAttempts = attempts
            });
        }
        catch (IOException) { /* The pending marker also triggers recovery on next startup. */ }
        finally { Unlock(); }
        return true;
    }

    void Unlock() { updateLock?.Dispose(); updateLock = null; }
    public void Dispose()
    {
        current.Dispose();
        fallback?.Dispose();
        Unlock();
    }
}
