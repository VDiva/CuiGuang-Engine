using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using CuiGuang.Core;
using CuiGuang.Runtime;
using FrameWork;

namespace CuiGuang.Updates;

// The game distribution pins the public key. Network responses never select the signing key or the URL.
internal sealed record UpdateFile(string Path, string Hash, long Length, string Guid);
internal sealed record Release(int Format, long Revision, string Version, UpdateFile[] Files);
internal sealed record SignedRelease(Release Release, string Signature);
internal sealed record Bootstrap(string Url,string PublicKey,SignedRelease Installed);

internal static class UpdateFormat
{
    internal const int MaxManifest = 16*1024*1024;
    internal const string BootstrapFile = "GameUpdate.json";
    internal const string ManifestFile = "latest.json";
    static readonly string[] FixedFiles = ["Game.cgs","Game.scene","ProjectSettings/Player.json","Scripts.dll"];
    static readonly JsonSerializerOptions Strict = new() {MaxDepth=10,UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow};

    internal static string Local(string root,string relative) => ProjectDatabase.Inside(root,Path.Combine(root,relative));
    internal static string Hex(byte[] bytes) => Convert.ToHexString(bytes).ToLowerInvariant();
    internal static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Hex(SHA256.HashData(stream));
    }

    internal static T Parse<T>(byte[] bytes) where T:class =>
        JsonSerializer.Deserialize<T>(bytes,Strict) ?? throw new InvalidDataException("更新清单为空。");

    internal static T Read<T>(string root,string name,int limit = MaxManifest) where T:class
    {
        var path = Local(root,name);
        using var input = File.OpenRead(path);
        if (input.Length > limit) throw new InvalidDataException("本地更新清单过大。");
        var bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        return Parse<T>(bytes);
    }

    internal static void CheckVersion(string version)
    {
        if (string.IsNullOrWhiteSpace(version) || version.Length > 64 || version.Any(char.IsControl))
            throw new InvalidDataException("请填写 1 到 64 个字符的单行版本号。");
    }

    internal static SignedRelease Sign(Release release,ECDsa signer)
    {
        Validate(release);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(release);
        return new(release,Convert.ToBase64String(signer.SignData(bytes,HashAlgorithmName.SHA256)));
    }

    internal static Release Verify(SignedRelease signed,string publicKey)
    {
        if (signed?.Release == null || string.IsNullOrEmpty(signed.Signature) || signed.Signature.Length > 512 ||
            string.IsNullOrEmpty(publicKey) || publicKey.Length > 1024)
            throw new InvalidDataException("缺少更新签名或公钥。");
        using var verifier = ECDsa.Create();
        byte[] key = Convert.FromBase64String(publicKey);
        verifier.ImportSubjectPublicKeyInfo(key,out int used);
        if (used != key.Length || verifier.KeySize != 256 || !verifier.VerifyData(
                JsonSerializer.SerializeToUtf8Bytes(signed.Release),Convert.FromBase64String(signed.Signature),HashAlgorithmName.SHA256))
            throw new InvalidDataException("更新清单签名不匹配。");
        Validate(signed.Release);
        return signed.Release;
    }

    static void Validate(Release release)
    {
        if (release.Format != 1 || release.Revision <= 0 || release.Files is not { Length: >0 and <=100000 })
            throw new InvalidDataException("更新格式或版本序号无效。");
        CheckVersion(release.Version);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var row in release.Files)
        {
            if (row == null || string.IsNullOrEmpty(row.Path) || row.Path.Length>512 || !paths.Add(row.Path) ||
                row.Hash is not {Length:64} || !row.Hash.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f') ||
                row.Length is <0 or >512L*1024*1024 || (total+=row.Length)>8L*1024*1024*1024 ||
                row.Path == "Scripts.dll" && row.Length > 128L*1024*1024)
                throw new InvalidDataException("更新清单含重复路径、无效文件或超出容量限制。");
            if (FixedFiles.Contains(row.Path) && row.Guid == "") continue;
            if (!RuntimeAssets.IsRuntimePath(row.Path) || AssetIndex.KindOf(Path.GetExtension(row.Path)) == null ||
                row.Guid != "" && (!Guid.TryParseExact(row.Guid,"N",out var id) || id == Guid.Empty || id.ToString("N")!=row.Guid))
                throw new InvalidDataException("更新清单含非运行时资源。");
        }
        if (!paths.Contains("Game.cgs")) throw new InvalidDataException("更新缺少启动场景。");
    }

    // The GUID is signed with the file and regenerated on install. No arbitrary metadata is distributed.
    internal readonly record struct Source(string Root,string AssetsRoot)
    {
        public string Resolve(string name) => Local(name.StartsWith(AssetIndex.Prefix,StringComparison.Ordinal) ? AssetsRoot : Root,name);

        public IEnumerable<(string Path,string Guid)> Files(IEnumerable<AssetIndex.Entry>? assets=null)
        {
            foreach (var name in FixedFiles)
                if (File.Exists(Local(Root,name))) yield return (name,"");
            foreach (var file in assets ?? RuntimeAssets.Enumerate(AssetsRoot)) yield return (file.Relative,file.Id);
        }

        public Release Capture(long revision,string version,IEnumerable<AssetIndex.Entry>? assets)
        {
            var files = new List<UpdateFile>();
            foreach (var (name,id) in Files(assets).OrderBy(x=>x.Path,StringComparer.Ordinal))
            {
                string path = Resolve(name);
                files.Add(new(name,Hash(path),new FileInfo(path).Length,id));
            }
            return new(1,revision,version,files.ToArray());
        }
    }

    internal static void VerifyTree(string root,Release release,Action<long>? progress = null) =>
        VerifyTree(new Source(root,root),release,progress);

    internal static void VerifyTree(Source source,Release release,Action<long>? progress = null)
    {
        var actual = source.Files().ToDictionary(x=>x.Path,x=>x.Guid,StringComparer.Ordinal);
        if (actual.Count != release.Files.Length) throw new InvalidDataException("本地版本的资源数量不符。");
        long done = 0;
        foreach (var row in release.Files)
        {
            var path = source.Resolve(row.Path);
            if (!actual.TryGetValue(row.Path,out var id) || row.Guid != id ||
                new FileInfo(path).Length != row.Length || Hash(path)!=row.Hash)
                throw new InvalidDataException("本地文件与更新清单不符 · "+row.Path);
            progress?.Invoke(done+=row.Length);
        }
    }
}
