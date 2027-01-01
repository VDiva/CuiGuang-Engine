using CuiGuang.Core;
using CuiGuang.Runtime;
using static CuiGuang.Updates.UpdateFormat;

namespace CuiGuang.Updates;

internal static class UpdateInstaller
{
    internal static async Task StageAsync(string cache,UpdateTransport transport,SignedRelease signed,
        string installed,Release current,IProgress<UpdateProgress>? progress,CancellationToken token)
    {
        var release=signed.Release;
        if (current.Format != release.Format) throw new InvalidDataException("更新需要重新安装新版播放器。");
        var sources = new Dictionary<string,(string Path,long Offset)>();
        if (current.Format == 2)
        {
            var archive = new GameArchive(installed);
            foreach (var (row,record) in current.Files.Zip(archive.Records))
                sources[row.Hash] = (archive.PathOnDisk,record.Start);
        }
        else foreach (var row in current.Files) sources[row.Hash] = (Local(installed,row.Path),0);
        var downloads = release.Files.Where(f=>!sources.ContainsKey(f.Hash)).DistinctBy(f=>f.Hash).ToArray();
        var partials = Local(cache,"downloads");
        Directory.CreateDirectory(partials);
        var needed = downloads.Select(f=>f.Hash+".part").ToHashSet();
        foreach (string path in Directory.EnumerateFiles(partials,"*.part"))
        {
            var name = Path.GetFileName(path);
            if (name.Length==69 && name[..64].All(char.IsAsciiHexDigit) && !needed.Contains(name))
                File.Delete(Local(partials,name));
        }

        long total = downloads.Sum(f=>f.Length), done = 0;
        foreach (var file in downloads)
        {
            string partial = Local(partials,file.Hash+".part");
            if (File.Exists(partial) && new FileInfo(partial).Length > file.Length) File.Delete(partial);
            for (int attempt=0; ;attempt++)
            {
                await transport.DownloadAsync(file.Hash,file.Length,partial,
                    bytes=>progress?.Report(new("正在下载 "+release.Version,done+bytes,total)),token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (new FileInfo(partial).Length==file.Length && Hash(partial)==file.Hash) break;
                File.Delete(partial);
                if (attempt!=0) throw new InvalidDataException("下载文件校验失败 · "+file.Path);
            }
            sources.Add(file.Hash,(partial,0));
            done+=file.Length;
        }

        // Build a complete new tree. Old directories remain usable during installation and on failure.
        var destination=Local(cache,"version-"+release.Revision);
        var stage=Local(cache,"stage-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            File.WriteAllBytes(Local(stage,"version.lock"),[]);
            int count = 0;
            using (var pack = release.Format == 2 ? new GameArchive.Writer(stage) : null)
            {
                foreach (var file in release.Files)
                {
                    token.ThrowIfCancellationRequested();
                    var (path,offset) = sources[file.Hash];
                    if (pack != null)
                    {
                        using var input = File.OpenRead(path);
                        input.Position = offset;
                        pack.Copy(input,file.Length);
                    }
                    else
                    {
                        string target=Local(stage,file.Path);
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        File.Copy(path,target,false);
                        if (file.Guid!="") ProjectDatabase.Write(target+".meta",new {Guid=file.Guid},false);
                    }
                    progress?.Report(new("正在安装 "+release.Version,++count,release.Files.Length));
                }
                pack?.Finish();
            }
            File.WriteAllBytes(Local(stage, ManifestFile), SerializeSigned(signed));
            token.ThrowIfCancellationRequested();
            if (Directory.Exists(destination))
            {
                var existingLock = Local(destination, "version.lock");
                if (File.Exists(existingLock))
                    using (File.Open(existingLock, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
                Directory.Delete(destination, true);
            }
            Directory.Move(stage, destination);
        }
        finally { if (Directory.Exists(stage)) Directory.Delete(stage,true); }
        foreach (var file in downloads)
        {
            try { File.Delete(Local(partials,file.Hash+".part")); }
            catch (IOException) { /* Pruned when the next version is downloaded. */ }
        }
    }

    static readonly TimeSpan DefaultStageOrphanGrace = TimeSpan.FromMinutes(10);

    // Never remove an installation still held by another running game.
    internal static void Prune(string cache, long active, long previous, TimeSpan? stageOrphanGrace = null)
    {
        var grace = stageOrphanGrace ?? DefaultStageOrphanGrace;
        foreach (string dir in Directory.EnumerateDirectories(cache))
        {
            string name = Path.GetFileName(dir);
            bool isVersion = name.StartsWith("version-", StringComparison.Ordinal) &&
                long.TryParse(name[8..], out long id) && name == "version-" + id &&
                id > 0 && id != active && id != previous;
            bool isStage = !isVersion && name.StartsWith("stage-", StringComparison.Ordinal) &&
                Guid.TryParseExact(name[6..], "N", out _);
            if (!isVersion && !isStage) continue;
            try
            {
                var root = Local(cache, name);
                var marker = Local(root, "version.lock");
                if (File.Exists(marker))
                {
                    using (File.Open(marker, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
                    Directory.Delete(root, true);
                }
                else if (isStage)
                {
                    // Clean up orphaned stage-* directories left behind before version.lock was created.
                    var info = new DirectoryInfo(root);
                    var now = DateTime.UtcNow;
                    if (now - info.LastWriteTimeUtc >= grace && now - info.CreationTimeUtc >= grace)
                        Directory.Delete(root, true);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
