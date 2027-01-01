using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using CuiGuang.Core;
using CuiGuang.Runtime;

namespace CuiGuang.Updates;

// The game distribution pins trusted public keys. Network responses never select the signing key or the URL.
internal sealed record UpdateFile(string Path, string Hash, long Length, string Guid);
internal sealed record Release(int Format, long Revision, string Version, UpdateFile[] Files);

internal sealed record SignedRelease(
    Release Release,
    string Signature,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RawPayload = null)
{
    [JsonIgnore] internal byte[]? RawReleaseBytes { get; init; }
}

internal sealed record Bootstrap(
    string Url,
    string PublicKey,
    SignedRelease Installed,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? PublicKeys = null)
{
    internal IEnumerable<string> TrustedKeys()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (!string.IsNullOrEmpty(PublicKey) && seen.Add(PublicKey)) yield return PublicKey;
        if (PublicKeys == null) yield break;
        foreach (var key in PublicKeys)
            if (!string.IsNullOrEmpty(key) && seen.Add(key)) yield return key;
    }
}

internal static class UpdateFormat
{
    internal const int MaxManifest = 16 * 1024 * 1024;
    internal const int MaxTrustedKeys = 16;
    internal const string BootstrapFile = "GameUpdate.json";
    internal const string ManifestFile = "latest.json";
    static readonly string[] FixedFiles = ["Game.cgs", "Game.scene", "ProjectSettings/Player.json", "Scripts.dll"];
    static readonly JsonSerializerOptions Strict = new() { MaxDepth = 10, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };

    internal static string Local(string root, string relative) => ProjectDatabase.Inside(root, Path.Combine(root, relative));
    internal static string Hex(byte[] bytes) => Convert.ToHexString(bytes).ToLowerInvariant();
    internal static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Hex(SHA256.HashData(stream));
    }

    internal static T Parse<T>(byte[] bytes) where T : class =>
        JsonSerializer.Deserialize<T>(bytes, Strict) ?? throw new InvalidDataException("更新清单为空。");

    internal static byte[] ReadBytes(string root, string name, int limit = MaxManifest)
    {
        var path = Local(root, name);
        using var input = File.OpenRead(path);
        if (input.Length > limit) throw new InvalidDataException("本地更新清单过大。");
        var bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        return bytes;
    }

    internal static T Read<T>(string root, string name, int limit = MaxManifest) where T : class =>
        Parse<T>(ReadBytes(root, name, limit));

    internal static SignedRelease ParseSigned(byte[] bytes)
    {
        var parsed = Parse<SignedRelease>(bytes);
        var rawRelease = ExtractPropertyBytes(bytes, "Release");
        return parsed with { RawReleaseBytes = rawRelease };
    }

    internal static SignedRelease ReadSigned(string root, string name, int limit = MaxManifest) =>
        ParseSigned(ReadBytes(root, name, limit));

    internal static Bootstrap ReadBootstrap(string root, string name, int limit = MaxManifest + 8192)
    {
        var bytes = ReadBytes(root, name, limit);
        var parsed = Parse<Bootstrap>(bytes);
        var installedBytes = ExtractPropertyBytes(bytes, "Installed");
        var rawRelease = installedBytes != null ? ExtractPropertyBytes(installedBytes, "Release") : null;
        return parsed with { Installed = parsed.Installed with { RawReleaseBytes = rawRelease } };
    }

    internal static byte[] SerializeSigned(SignedRelease signed)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer)) WriteSigned(writer, signed);
        return buffer.ToArray();
    }

    internal static byte[] SerializeBootstrap(Bootstrap bootstrap)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("Url", bootstrap.Url);
            writer.WriteString("PublicKey", bootstrap.PublicKey);
            writer.WritePropertyName("Installed");
            WriteSigned(writer, bootstrap.Installed);
            if (bootstrap.PublicKeys is { Length: > 0 } keys)
            {
                writer.WriteStartArray("PublicKeys");
                foreach (var k in keys) writer.WriteStringValue(k);
                writer.WriteEndArray();
            }
            writer.WriteEndObject();
        }
        return buffer.ToArray();
    }

    static void WriteSigned(Utf8JsonWriter writer, SignedRelease signed)
    {
        writer.WriteStartObject();
        writer.WritePropertyName("Release");
        var raw = signed.RawReleaseBytes ?? JsonSerializer.SerializeToUtf8Bytes(signed.Release);
        writer.WriteRawValue(raw, skipInputValidation: false);
        writer.WriteString("Signature", signed.Signature);
        if (signed.RawPayload != null) writer.WriteString("RawPayload", signed.RawPayload);
        writer.WriteEndObject();
    }

    static byte[]? ExtractPropertyBytes(ReadOnlySpan<byte> json, string propertyName)
    {
        if (json.Length >= 3 && json[0] == 0xEF && json[1] == 0xBB && json[2] == 0xBF) json = json[3..];
        try
        {
            var reader = new Utf8JsonReader(json, new JsonReaderOptions { MaxDepth = 10 });
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return null;
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndObject) return null;
                if (reader.TokenType != JsonTokenType.PropertyName) return null;
                bool match = reader.ValueTextEquals(propertyName);
                if (!reader.Read()) return null;
                if (match)
                {
                    int start = (int)reader.TokenStartIndex;
                    if (!reader.TrySkip()) return null;
                    int end = (int)reader.BytesConsumed;
                    return json[start..end].ToArray();
                }
                if (!reader.TrySkip()) return null;
            }
        }
        catch (JsonException) { }
        return null;
    }

    internal static void CheckVersion(string version)
    {
        if (string.IsNullOrWhiteSpace(version) || version.Length > 64 || version.Any(char.IsControl))
            throw new InvalidDataException("请填写 1 到 64 个字符的单行版本号。");
    }

    internal static string NormalizePublicKey(string publicKey)
    {
        using var verifier = LoadPublicKey(publicKey);
        return Convert.ToBase64String(verifier.ExportSubjectPublicKeyInfo());
    }

    static ECDsa LoadPublicKey(string publicKey)
    {
        if (string.IsNullOrWhiteSpace(publicKey) || publicKey.Length > 2048)
            throw new InvalidDataException("缺少或无效的更新公钥。");
        var verifier = ECDsa.Create();
        try
        {
            // ImportFromPem also accepts private keys. Only SPKI public keys may
            // be written into a bootstrap that is distributed to every player.
            publicKey = publicKey.Trim();
            if (PemEncoding.TryFind(publicKey, out var pem))
            {
                if (publicKey[pem.Label] != "PUBLIC KEY" || publicKey[pem.Location] != publicKey)
                    throw new InvalidDataException("请只填写受信任的更新公钥，不要包含私钥或其他内容。");
                publicKey = publicKey[pem.Base64Data];
            }
            byte[] key = Convert.FromBase64String(publicKey);
            verifier.ImportSubjectPublicKeyInfo(key, out int used);
            if (used != key.Length) throw new InvalidDataException("无效的更新公钥。");
            var curve = verifier.ExportParameters(false).Curve;
            if (verifier.KeySize != 256 ||
                (curve.Oid?.Value != "1.2.840.10045.3.1.7" && curve.Oid?.FriendlyName is not ("nistP256" or "ECDSA_P256")))
                throw new InvalidDataException("更新公钥须为 ECDSA P-256。");
            return verifier;
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException or ArgumentException)
        {
            verifier.Dispose();
            throw new InvalidDataException("无效的更新公钥。", ex);
        }
        catch
        {
            verifier.Dispose();
            throw;
        }
    }

    internal static SignedRelease Sign(Release release, ECDsa signer)
    {
        Validate(release);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(release);
        return new(release, Convert.ToBase64String(signer.SignData(bytes, HashAlgorithmName.SHA256)))
        {
            RawReleaseBytes = bytes
        };
    }

    internal static Release Verify(SignedRelease signed, string publicKey) =>
        Verify(signed, [publicKey]);

    internal static Release Verify(SignedRelease signed, IEnumerable<string> publicKeys)
    {
        if (signed?.Release == null || string.IsNullOrEmpty(signed.Signature) || signed.Signature.Length > 512)
            throw new InvalidDataException("缺少更新签名或公钥。");
        byte[] signature;
        try { signature = Convert.FromBase64String(signed.Signature); }
        catch (FormatException ex) { throw new InvalidDataException("更新签名格式无效。", ex); }

        var keys = new List<string>();
        foreach (var k in publicKeys)
        {
            if (string.IsNullOrWhiteSpace(k)) continue;
            if (keys.Count >= MaxTrustedKeys) throw new InvalidDataException("受信任公钥数量超过上限。");
            keys.Add(k);
        }
        if (keys.Count == 0) throw new InvalidDataException("缺少更新签名或公钥。");

        // Prefer exact canonical UTF-8 payload bytes (explicit RawPayload or wire JSON slice); fall back to normalized JSON for legacy manifests.
        if (signed.RawPayload != null)
        {
            if (signed.RawPayload.Length > MaxManifest * 2) throw new InvalidDataException("更新清单过大。");
            byte[] payloadBytes;
            try { payloadBytes = Convert.FromBase64String(signed.RawPayload); }
            catch (FormatException ex) { throw new InvalidDataException("更新原始载荷编码无效。", ex); }
            if (payloadBytes.Length > MaxManifest) throw new InvalidDataException("更新清单过大。");
            if (!VerifyAnyKey(payloadBytes, signature, keys))
                throw new InvalidDataException("更新清单签名不匹配。");
            var canonical = Parse<Release>(payloadBytes);
            if (!ReleasesEqual(canonical, signed.Release))
                throw new InvalidDataException("更新清单内容与签名载荷不一致。");
            Validate(canonical);
            return canonical;
        }

        bool verified = signed.RawReleaseBytes is { Length: > 0 } raw && VerifyAnyKey(raw, signature, keys);
        if (!verified)
        {
            var normalized = JsonSerializer.SerializeToUtf8Bytes(signed.Release);
            verified = VerifyAnyKey(normalized, signature, keys);
        }
        if (!verified) throw new InvalidDataException("更新清单签名不匹配。");
        Validate(signed.Release);
        return signed.Release;
    }

    static bool VerifyAnyKey(byte[] payload, byte[] signature, List<string> keys)
    {
        foreach (var publicKey in keys)
        {
            using var verifier = LoadPublicKey(publicKey);
            if (verifier.VerifyData(payload, signature, HashAlgorithmName.SHA256)) return true;
        }
        return false;
    }

    static bool ReleasesEqual(Release a, Release b)
    {
        if (a.Format != b.Format || a.Revision != b.Revision || !string.Equals(a.Version, b.Version, StringComparison.Ordinal))
            return false;
        if (a.Files == null || b.Files == null || a.Files.Length != b.Files.Length) return false;
        for (int i = 0; i < a.Files.Length; i++)
            if (a.Files[i] != b.Files[i]) return false;
        return true;
    }

    static void Validate(Release release)
    {
        if (release.Format is not (1 or 2) || release.Revision <= 0 || release.Files is not { Length: > 0 and <= 100000 })
            throw new InvalidDataException("更新格式或版本序号无效。");
        CheckVersion(release.Version);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var row in release.Files)
        {
            if (row == null || string.IsNullOrEmpty(row.Path) || row.Path.Length > 512 || !paths.Add(row.Path) ||
                row.Hash is not { Length: 64 } || !row.Hash.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f') ||
                row.Length < 0 || row.Length > (release.Format == 2 ? 513L : 512L) * 1024 * 1024 ||
                (total += row.Length) > 8L * 1024 * 1024 * 1024 ||
                row.Path == "Scripts.dll" && row.Length > 128L * 1024 * 1024)
                throw new InvalidDataException("更新清单含重复路径、无效文件或超出容量限制。");
            if (release.Format == 2)
            {
                if (row.Guid != "" || row.Path.Length != 64 || !row.Path.All(char.IsAsciiHexDigitLower) || row.Length <= 36)
                    throw new InvalidDataException("无效的加密资源记录。");
                continue;
            }
            if (FixedFiles.Contains(row.Path) && row.Guid == "") continue;
            if (!RuntimeAssets.IsRuntimePath(row.Path) || AssetIndex.KindOf(Path.GetExtension(row.Path)) == null ||
                row.Guid != "" && (!Guid.TryParseExact(row.Guid, "N", out var id) || id == Guid.Empty || id.ToString("N") != row.Guid))
                throw new InvalidDataException("更新清单含非运行时资源。");
        }
        if (release.Format == 1 && !paths.Contains("Game.cgs")) throw new InvalidDataException("更新缺少启动场景。");
    }

    static IEnumerable<(string Path,string Guid)> LooseFiles(string root)
    {
        foreach (var name in FixedFiles)
            if (File.Exists(Local(root, name))) yield return (name, "");
        foreach (var file in RuntimeAssets.Enumerate(root)) yield return (file.Relative, file.Id);
    }

    internal static string RecordHash(Stream input,long size)
    {
        using var hash = SHA256.Create();
        using var sink = new CryptoStream(Stream.Null,hash,CryptoStreamMode.Write);
        GameArchive.CopyExactly(input,sink,size);
        sink.FlushFinalBlock();
        return Hex(hash.Hash!);
    }

    internal static void VerifyTree(string root, Release release, Action<long>? progress = null)
    {
        long done = 0;
        if (release.Format == 2)
        {
            var archive = new GameArchive(root);
            using var input = File.OpenRead(archive.PathOnDisk);
            int index = 0;
            foreach (var record in archive.Records)
            {
                input.Position = record.Start;
                if (index >= release.Files.Length || release.Files[index++] is not { } row ||
                    record.End - record.Start != row.Length || RecordHash(input,row.Length) != row.Hash ||
                    record.File.Length > 512L*1024*1024 || record.File.Path == "Scripts.dll" && record.File.Length > 128L*1024*1024)
                    throw new InvalidDataException("本地资源包与签名清单不符。");
                progress?.Invoke(done += row.Length);
            }
            if (index != release.Files.Length) throw new InvalidDataException("加密资源数量不符。");
            return;
        }
        if (File.Exists(GameArchive.Location(root))) throw new InvalidDataException("旧版更新不能加载加密资源包。");
        var actual = LooseFiles(root).ToDictionary(x => x.Path, x => x.Guid, StringComparer.Ordinal);
        if (actual.Count != release.Files.Length) throw new InvalidDataException("本地版本的资源数量不符。");
        foreach (var row in release.Files)
        {
            var path = Local(root,row.Path);
            if (!actual.TryGetValue(row.Path, out var id) || row.Guid != id ||
                new FileInfo(path).Length != row.Length || Hash(path) != row.Hash)
                throw new InvalidDataException("本地文件与更新清单不符 · " + row.Path);
            progress?.Invoke(done += row.Length);
        }
    }
}
