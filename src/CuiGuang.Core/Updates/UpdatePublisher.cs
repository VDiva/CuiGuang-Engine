using CuiGuang.Core;
using CuiGuang.Runtime;
using static CuiGuang.Updates.UpdateFormat;

namespace CuiGuang.Updates;

public sealed record PublishedUpdate(string Directory,long Revision,int Files,int Changed,long Bytes);

/// <summary>Build a static HTTP feed from a new game or directly from an editor snapshot.</summary>
public static class UpdatePublisher
{
    public static PublishedUpdate Publish(string projectRoot,string gameFolder,string? baselineDirectory = null)
    {
        projectRoot = Path.GetFullPath(projectRoot);
        gameFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameFolder));
        if (!File.Exists(Local(gameFolder,"Game.cgs")) || !File.Exists(Local(gameFolder,"Game.exe")))
            throw new InvalidDataException("请先导出完整的游戏目录。");
        string bootstrapPath = Local(gameFolder,BootstrapFile);
        if (File.Exists(bootstrapPath)) throw new IOException("该游戏目录已经发布，请使用新构建的游戏。");
        return PublishFeed(projectRoot,Directory.GetParent(gameFolder)!.FullName,baselineDirectory,
            new Source(gameFolder,gameFolder),null,bootstrapPath);
    }

    public static PublishedUpdate PublishDelta(string projectRoot,string outputFolder,string baselineDirectory,
        Scene snapshot,byte[]? scripts)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baselineDirectory);
        projectRoot = Path.GetFullPath(projectRoot);
        outputFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputFolder));
        var assets = Path.Combine(projectRoot,"Assets")+Path.DirectorySeparatorChar;
        if ((outputFolder+Path.DirectorySeparatorChar).StartsWith(assets,StringComparison.OrdinalIgnoreCase))
            throw new IOException("请选择项目 Assets 以外的目录。");

        // Generate only the scene, settings and managed code. Read assets in place, copying only new blobs.
        var scratch = Directory.CreateTempSubdirectory("CuiGuang-Delta-");
        try
        {
            var entries = RuntimeAssets.StageSnapshot(snapshot,projectRoot,scratch.FullName,scripts);
            return PublishFeed(projectRoot,outputFolder,baselineDirectory,
                new Source(scratch.FullName,projectRoot),entries,null);
        }
        finally { scratch.Delete(true); }
    }

    static PublishedUpdate PublishFeed(string projectRoot,string parent,string? baselineDirectory,
        Source source,IEnumerable<AssetIndex.Entry>? assets,string? bootstrapPath)
    {
        var config = UpdateSettings.Load(projectRoot);
        if (!config.Enabled) throw new InvalidOperationException("请先在构建设置中启用热更新。");
        var url = UpdateSettings.BaseUri(config.Url).AbsoluteUri;
        using var signer = config.OpenSigner();
        var key = Convert.ToBase64String(signer.ExportSubjectPublicKeyInfo());
        var trustedKeys = new List<string> { key };
        if (config.TrustedPublicKeys != null)
            foreach (var extra in config.TrustedPublicKeys)
            {
                if (string.IsNullOrWhiteSpace(extra)) continue;
                var normalized = NormalizePublicKey(extra);
                if (!trustedKeys.Contains(normalized, StringComparer.Ordinal)) trustedKeys.Add(normalized);
                if (trustedKeys.Count > MaxTrustedKeys)
                    throw new InvalidDataException($"含当前签名密钥在内，受信任公钥不能超过 {MaxTrustedKeys} 个。");
            }
        Release? previous = null;
        if (baselineDirectory != null)
            previous = Verify(ReadSigned(Path.GetFullPath(baselineDirectory), ManifestFile), trustedKeys);

        // Serialize publishers for this project. Display labels are never used to order updates.
        var library = Local(projectRoot, "Library");
        Directory.CreateDirectory(library);
        var clockPath = Local(library, "UpdateRevision");
        using var clock = new FileStream(clockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        long last = 0;
        if (clock.Length == sizeof(long))
        {
            using var reader = new BinaryReader(clock, System.Text.Encoding.UTF8, leaveOpen: true);
            last = reader.ReadInt64();
        }
        long revision = Math.Max(DateTime.UtcNow.Ticks, checked(Math.Max(last, previous?.Revision ?? 0) + 1));
        var signed = Sign(source.Capture(revision, config.Version, assets), signer);
        var manifest = SerializeSigned(signed);
        string[]? publicKeys = trustedKeys.Count > 1 ? trustedKeys.ToArray() : null;
        var bootstrap = bootstrapPath == null ? null : SerializeBootstrap(new Bootstrap(url, key, signed, publicKeys));
        if (manifest.Length > MaxManifest || bootstrap?.Length > MaxManifest+8192)
            throw new InvalidDataException("更新清单超过 16 MiB。");
        var existing = previous?.Files.Select(f=>f.Hash).ToHashSet() ?? [];
        var changed = signed.Release.Files.Where(f=>!existing.Contains(f.Hash)).DistinctBy(f=>f.Hash).ToArray();
        string destination = Local(parent,"Update-"+revision);
        string staging = Local(parent,".cg-update-"+Guid.NewGuid().ToString("N"));
        string? temp = bootstrapPath == null ? null : Local(source.Root,".bootstrap-"+Guid.NewGuid().ToString("N")+".tmp");
        try
        {
            string blobs = Path.Combine(staging,"files");
            Directory.CreateDirectory(blobs);
            foreach (var row in changed)
            {
                string target = Path.Combine(blobs,row.Hash+".bin");
                File.Copy(source.Resolve(row.Path),target,false);
                if (Hash(target)!=row.Hash) throw new IOException("构建期间游戏文件已变化，请重新生成。");
            }
            VerifyTree(source,signed.Release);
            File.WriteAllBytes(Path.Combine(staging,ManifestFile),manifest);
            if (temp!=null) File.WriteAllBytes(temp,bootstrap!);
            clock.Position = 0;
            using (var writer = new BinaryWriter(clock,System.Text.Encoding.UTF8,leaveOpen:true)) writer.Write(revision);
            clock.SetLength(sizeof(long));
            clock.Flush(true);
            Directory.Move(staging,destination);
            if (temp!=null)
            {
                try { File.Move(temp,bootstrapPath!,false); }
                catch { Directory.Move(destination,staging); throw; }
            }
            return new(destination,revision,signed.Release.Files.Length,changed.Length,changed.Sum(x=>x.Length));
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
            if (Directory.Exists(staging)) Directory.Delete(staging,true);
        }
    }
}
