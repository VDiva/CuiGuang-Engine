using System.Security.Cryptography;
using System.Text;
using CuiGuang.Core;
using static CuiGuang.Updates.UpdateFormat;

namespace CuiGuang.Updates;

public sealed record UpdateProgress(string Message,long Completed,long Total);

/// <summary>One launch. Only promote a staged version after the host initializes the game successfully.</summary>
public sealed class UpdateSession : IDisposable
{
    sealed record State(long Active=0,long Previous=0,long Pending=0,long Highest=0);
    sealed record Installation(string Root,Release? Manifest,FileStream? Lease = null);
    readonly string original;
    string cache = "";
    Bootstrap bootstrap = null!;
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
        current = new(original,null);
    }

    public static bool IsConfigured(string gameRoot) => File.Exists(Path.Combine(gameRoot,BootstrapFile));

    public static Task<UpdateSession> PrepareAsync(string gameRoot,IProgress<UpdateProgress>? progress=null,
        CancellationToken token=default) => Task.Run(async () =>
    {
        var session = new UpdateSession(gameRoot);
        try
        {
            if (IsConfigured(session.original)) await session.Prepare(progress,token).ConfigureAwait(false);
            return session;
        }
        catch { session.Dispose(); throw; }
    });

    static bool Recoverable(Exception e) => e is not (OutOfMemoryException or StackOverflowException or AccessViolationException);

    async Task Prepare(IProgress<UpdateProgress>? progress,CancellationToken token)
    {
        progress?.Report(new("正在检查本地版本",0,0));
        bootstrap = Read<Bootstrap>(original,BootstrapFile,MaxManifest+8192);
        var installed = Verify(bootstrap.Installed,bootstrap.PublicKey);
        string url = UpdateSettings.BaseUri(bootstrap.Url).AbsoluteUri;
        var identity = Hex(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{original.ToUpperInvariant()}\n{bootstrap.PublicKey}\n{url}\n{installed.Revision}")));
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        try
        {
            if (!Path.IsPathFullyQualified(local)) throw new IOException("没有可用的本地更新缓存。");
            cache = Local(local,Path.Combine("CuiGuang","Updates",identity));
            Directory.CreateDirectory(cache);
            try { updateLock = new FileStream(Local(cache,"update.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None); }
            catch (IOException) { Notice = "另一个实例正在更新，使用已确认版本。"; }
            if (File.Exists(Local(cache,"state.json")))
            {
                state = Read<State>(cache,"state.json",4096);
                if (state.Active<0 || state.Previous<0 || state.Pending<0 || state.Highest<0 ||
                    state.Active>state.Highest || state.Previous>state.Highest || state.Pending>state.Highest)
                    throw new InvalidDataException("本地更新记录无效。");
            }
        }
        catch (Exception error) when (Recoverable(error))
        {
            Unlock();
            state = new();
            Notice = "无法使用更新缓存，使用随游戏分发的版本。"+error.Message;
        }

        long active = state.Active;
        try { current = Open(active,progress); }
        catch (Exception bad) when (active != 0 && Recoverable(bad))
        {
            Notice = "已安装版本校验失败，已回退。"+bad.Message;
            active = state.Previous;
            try { current = Open(active,progress); }
            catch (Exception e) when (active!=0 && Recoverable(e)) { active=0; current=Open(0,progress); }
            state = state with {Active=active,Previous=0};
        }
        if (updateLock == null) return;
        try
        {
            if (state.Pending!=0)
            {
                // A previous process exited before completing its first frame. Do not retry that build forever.
                Notice = "上次更新未能完成启动，已恢复上一版。";
                state = state with {Pending=0};
            }
            state = state with {Highest=Math.Max(state.Highest,installed.Revision)};
            SaveState(state);
            UpdateInstaller.Prune(cache,state.Active,state.Previous);
            token.ThrowIfCancellationRequested();
            progress?.Report(new("正在检查更新",0,0));
            using var transport = new UpdateTransport(url);
            var signed = Parse<SignedRelease>(await transport.FetchManifestAsync(token).ConfigureAwait(false));
            var release = Verify(signed,bootstrap.PublicKey);
            if (release.Revision<=state.Highest) return;

            await UpdateInstaller.StageAsync(cache,transport,signed,current.Root,current.Manifest!,progress,token)
                .ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var candidate = Open(release.Revision,progress);
            try
            {
                token.ThrowIfCancellationRequested();
                SaveState(state with {Pending=release.Revision,Highest=release.Revision});
                fallback=current;
                current=candidate;
            }
            catch { candidate.Lease?.Dispose(); throw; }
        }
        catch (Exception error) when (Recoverable(error))
        {
            Notice = token.IsCancellationRequested ? "更新已取消，使用已安装版本。" : "本次未更新，使用已安装版本。"+error.Message;
        }
        finally { if (!IsPending) Unlock(); }
    }

    Installation Open(long revision,IProgress<UpdateProgress>? progress)
    {
        string root = revision==0 ? original : Local(cache,"version-"+revision);
        FileStream? lease = null;
        try
        {
            var release = bootstrap.Installed.Release;
            if (revision!=0)
            {
                lease = new FileStream(Local(root,"version.lock"),FileMode.Open,FileAccess.Read,FileShare.Read);
                release = Verify(Read<SignedRelease>(root,ManifestFile),bootstrap.PublicKey);
                if (release.Revision!=revision || revision<=bootstrap.Installed.Release.Revision)
                    throw new InvalidDataException("缓存版本号与清单不匹配。");
            }
            var size = release.Files.Sum(f=>f.Length);
            VerifyTree(root,release,done=>progress?.Report(new("正在校验 "+release.Version,done,size)));
            return new(root,release,lease);
        }
        catch { lease?.Dispose(); throw; }
    }

    public byte[]? ReadScripts()
    {
        string path = Local(DataRoot,"Scripts.dll");
        if (current.Manifest==null) return File.Exists(path) ? File.ReadAllBytes(path) : null;
        var row = current.Manifest.Files.SingleOrDefault(f=>f.Path=="Scripts.dll");
        if (row==null) return null;
        using var stream = File.OpenRead(path);
        if (stream.Length!=row.Length) throw new InvalidDataException("业务程序集长度不符。");
        var bytes = new byte[(int)row.Length];
        stream.ReadExactly(bytes);
        if (Hex(SHA256.HashData(bytes))!=row.Hash) throw new InvalidDataException("业务程序集校验失败。");
        return bytes;
    }

    void SaveState(State next)
    {
        ProjectDatabase.Write(Local(cache,"state.json"),next);
        state=next;
    }

    public void Confirm()
    {
        if (fallback==null) return;
        SaveState(state with {Active=state.Pending,Previous=state.Active,Pending=0});
        fallback.Lease?.Dispose();
        fallback=null;
        Unlock();
    }

    public bool Rollback(string reason)
    {
        if (fallback==null) return false;
        current.Lease?.Dispose();
        current=fallback;
        fallback=null;
        Notice="新版本启动失败，已恢复上一版。"+reason;
        try { SaveState(state with {Pending=0}); }
        catch (IOException) { /* The pending marker also triggers recovery on next startup. */ }
        finally { Unlock(); }
        return true;
    }

    void Unlock() { updateLock?.Dispose(); updateLock=null; }
    public void Dispose()
    {
        current.Lease?.Dispose();
        fallback?.Lease?.Dispose();
        Unlock();
    }
}
