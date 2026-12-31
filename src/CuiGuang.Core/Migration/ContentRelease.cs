using System.Security.Cryptography;
using System.IO.Compression;
using System.Text.Json;

namespace FrameWork;

/// <summary>Local content-only updates. Every installed version is created in a fresh folder.
/// No scripts or native libraries can be supplied by a delta.</summary>
public static class ContentRelease
{
    public sealed record FileInfoRow(string Path, string Guid, long Bytes, string Digest);
    public sealed record Snapshot(int Format, FileInfoRow[] Files);
    public sealed record Delta(Snapshot Before, Snapshot After, string[] Changed, string[] Removed);

    static string Hash(Stream open) => Convert.ToHexString(SHA256.HashData(open));
    static string Local(string root,string key) => Path.GetFullPath(key,Path.GetFullPath(root));

    public static Snapshot Capture(string root)
    {
        var rows = new List<FileInfoRow>();
        foreach (var address in FrameworkLauncher.InspectAssets(root).OrderBy(a => a.Path,StringComparer.Ordinal))
        {
            using var input=File.OpenRead(Local(root,address.Path));
            rows.Add(new(address.Path,address.Id,input.Length,Hash(input)));
        }
        return new(1,rows.ToArray());
    }

    static Delta Compare(Snapshot before,Snapshot after)
    {
        if (before.Format != 1 || after.Format != 1) throw new InvalidDataException("资源清单版本不支持。");
        var prior=before.Files.ToDictionary(x=>x.Path,StringComparer.OrdinalIgnoreCase);
        var next=after.Files.ToDictionary(x=>x.Path,StringComparer.OrdinalIgnoreCase);
        return new(before,after,after.Files.Where(x=>prior.GetValueOrDefault(x.Path)!=x).Select(x=>x.Path).ToArray(),
            before.Files.Where(x=>!next.ContainsKey(x.Path)).Select(x=>x.Path).ToArray());
    }

    static void CheckPath(string key)
    {
        if (!key.StartsWith(AssetIndex.Prefix,StringComparison.Ordinal) || key.Length>512 ||
            key.Contains('\\') || key.Split('/').Any(p=>p.Length==0 || p.StartsWith('.') || p.EndsWith(' ') || p.EndsWith('.') ||
                p.IndexOfAny(Path.GetInvalidFileNameChars())>=0) || AssetIndex.KindOf(Path.GetExtension(key)) == null)
            throw new InvalidDataException("更新包包含无效资源路径。");
    }

    public static Delta Build(string sourceRoot, string? baselineRoot, string package)
    {
        if (File.Exists(package)) throw new IOException("请选择新的包名称。");
        var delta=Compare(baselineRoot==null ? new(1,[]) : Capture(baselineRoot),Capture(sourceRoot));
        var temp=package+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var zip=ZipFile.Open(temp,ZipArchiveMode.Create))
            {
                using (var output=zip.CreateEntry("release.json").Open()) JsonSerializer.Serialize(output,delta);
                foreach (var name in delta.Changed)
                {
                    CheckPath(name);
                    zip.CreateEntryFromFile(Local(sourceRoot,name), name, CompressionLevel.Fastest);
                }
            }
            using(var zip=ZipFile.OpenRead(temp))
            {
                var hashes=delta.After.Files.ToDictionary(f=>f.Path);
                foreach (var name in delta.Changed)
                {
                    using var input=zip.GetEntry(name)!.Open();
                    if (hashes[name].Digest!=Hash(input)) throw new IOException("打包期间资源已变更，请重新生成。");
                }
            }
            File.Move(temp,package,false);
            return delta;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public static Snapshot Rebuild(string? baselineRoot, string package, string newRoot)
    {
        newRoot = Path.GetFullPath(newRoot);
        if (Path.Exists(newRoot)) throw new IOException("目标已存在，合并需要一个新目录。");
        using var zip=ZipFile.OpenRead(package);
        var index=zip.GetEntry("release.json") ?? throw new InvalidDataException("资源包缺少清单。");
        if (index.Length > 32L*1024*1024) throw new InvalidDataException("清单过大。");
        using var metadata=index.Open();
        var delta=JsonSerializer.Deserialize<Delta>(metadata) ?? throw new InvalidDataException("无效清单。");
        var before=baselineRoot==null ? new Snapshot(1,[]) : Capture(baselineRoot);
        if (!before.Files.SequenceEqual(delta.Before.Files)) throw new InvalidDataException("所选资源与基线不匹配。");
        var expected=Compare(before,delta.After);
        if (!expected.Changed.SequenceEqual(delta.Changed) || !expected.Removed.SequenceEqual(delta.Removed))
            throw new InvalidDataException("增量表与清单不符。");
        var changed=delta.Changed.ToHashSet();
        var staging = newRoot+"."+Guid.NewGuid().ToString("N")+".tmp";
        Directory.CreateDirectory(staging);
        try
        {
            long total=0;
            foreach (var row in delta.After.Files)
            {
                CheckPath(row.Path);
                if (row.Bytes<0 || row.Bytes>512L*1024*1024 || (total+=row.Bytes)>8L*1024*1024*1024)
                    throw new InvalidDataException("更新包超出容量限制。");
                string path=Local(staging,row.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var input=changed.Contains(row.Path)
                    ? zip.GetEntry(row.Path)?.Open() ?? throw new InvalidDataException("增量包文件不全。")
                    : File.OpenRead(Local(baselineRoot!,row.Path));
                using(var output=new FileStream(path,FileMode.CreateNew))
                {
                    var buffer = new byte[65536];
                    long remaining=row.Bytes;
                    while(remaining>0)
                    {
                        int read=input.Read(buffer,0,(int)Math.Min(remaining,buffer.Length));
                        if (read==0) throw new InvalidDataException("资源内容不完整。");
                        output.Write(buffer,0,read); remaining-=read;
                    }
                    if (input.ReadByte()!=-1) throw new InvalidDataException("资源长度不匹配。");
                }
                if (row.Guid.Length>0) File.WriteAllText(path+".meta",JsonSerializer.Serialize(new {Guid=row.Guid}));
            }
            var result=Capture(staging);
            if (!result.Files.SequenceEqual(delta.After.Files)) throw new InvalidDataException("合并后的资源未通过内容校验。");
            Directory.Move(staging,newRoot);
            return result;
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging,true); }
    }
}
