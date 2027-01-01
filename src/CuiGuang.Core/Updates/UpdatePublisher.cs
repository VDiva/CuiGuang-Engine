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
        if (!File.Exists(GameArchive.Location(gameFolder)) || !File.Exists(Local(gameFolder,"Game.exe")))
            throw new InvalidDataException("请先用当前播放器导出含加密资源包的游戏目录。");
        string bootstrapPath = Local(gameFolder,BootstrapFile);
        if (File.Exists(bootstrapPath)) throw new IOException("该游戏目录已经发布，请使用新构建的游戏。");
        return PublishFeed(projectRoot,Directory.GetParent(gameFolder)!.FullName,baselineDirectory,
            gameFolder,null,bootstrapPath);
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
                scratch.FullName,entries,null);
        }
        finally { scratch.Delete(true); }
    }

    static PublishedUpdate PublishFeed(string projectRoot,string parent,string? baselineDirectory,
        string source,IEnumerable<AssetIndex.Entry>? assets,string? bootstrapPath)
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
        if (previous is { Format: not 2 })
            throw new InvalidDataException("旧版散文件基线不支持加密增量，请先全量发布新版游戏。");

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
        var existing = previous?.Files.ToDictionary(f=>f.Path) ?? [];
        string destination = Local(parent,"Update-"+revision);
        string staging = Local(parent,".cg-update-"+Guid.NewGuid().ToString("N"));
        string? temp = bootstrapPath == null ? null : Local(source,".bootstrap-"+Guid.NewGuid().ToString("N")+".tmp");
        try
        {
            string blobs = Path.Combine(staging,"files");
            Directory.CreateDirectory(blobs);
            var published = new List<UpdateFile>();
            var installed = new List<UpdateFile>();
            void Add(GameArchive.Metadata file,Stream input,Stream? raw=null,long size=0)
            {
                if (file.Length > 512L*1024*1024 || file.Path=="Scripts.dll" && file.Length>128L*1024*1024)
                    throw new InvalidDataException("资源超过更新容量限制 · "+file.Path);
                string id = GameArchive.Identity(file,input);
                // Fresh builds randomize ciphertext. Pin their actual bytes in the bootstrap,
                // but keep the CDN's original record for content that hasn't changed.
                if (raw != null) installed.Add(new(id,RecordHash(raw,size),size,""));
                if (existing.TryGetValue(id,out var old)) { published.Add(old); return; }
                var partial = Path.Combine(blobs,"record.tmp");
                using (var output = File.Create(partial))
                {
                    if (raw == null)
                    {
                        input.Position = 0;
                        GameArchive.Encode(file,input,output);
                    }
                    else
                    {
                        raw.Position -= size;
                        GameArchive.CopyExactly(raw,output,size);
                    }
                }
                var row = new UpdateFile(id,Hash(partial),new FileInfo(partial).Length,"");
                if (raw != null && row != installed[^1]) throw new IOException("资源包在发布期间已变更。");
                File.Move(partial,Path.Combine(blobs,row.Hash+".bin"));
                published.Add(row);
            }

            if (assets != null)
            {
                foreach (var (file,path) in GameArchive.Sources(source,assets))
                {
                    using var input = File.OpenRead(path);
                    Add(file,input);
                }
            }
            else
            {
                var archive = new GameArchive(source);
                using var raw = File.OpenRead(archive.PathOnDisk);
                foreach (var record in archive.Records)
                {
                    using var input = archive.Open(record);
                    raw.Position = record.Start;
                    Add(record.File,input,raw,record.End-record.Start);
                }
            }
            var signed = Sign(new Release(2,revision,config.Version,published.ToArray()),signer);
            var manifest = SerializeSigned(signed);
            byte[]? bootstrap = null;
            if (temp != null)
            {
                var local = Sign(signed.Release with {Files=installed.ToArray()},signer);
                VerifyTree(source,local.Release);
                string[]? publicKeys = trustedKeys.Count > 1 ? trustedKeys.ToArray() : null;
                bootstrap = SerializeBootstrap(new Bootstrap(url,key,local,publicKeys));
            }
            if (manifest.Length > MaxManifest || bootstrap?.Length > MaxManifest+8192)
                throw new InvalidDataException("更新清单超过 16 MiB。");
            var changed = published.Where(f=>!existing.ContainsKey(f.Path)).ToArray();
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
