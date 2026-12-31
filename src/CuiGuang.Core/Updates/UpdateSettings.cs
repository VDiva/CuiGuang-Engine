using System.Security.Cryptography;
using System.Text;
using CuiGuang.Core;

namespace CuiGuang.Updates;

/// <summary>Editor-only project preferences. Signing keys support portable PEM/PKCS#8 files, CI environment variables, and legacy Windows CNG fallback.</summary>
public sealed record UpdateSettings
{
    public const string SigningKeyEnvVar = "CUIGUANG_UPDATE_SIGNING_KEY";
    public const string SigningKeyFileEnvVar = "CUIGUANG_UPDATE_SIGNING_KEY_FILE";
    const int MaxKeyFileBytes = 64 * 1024;

    public bool Enabled { get; init; }
    public string Url { get; init; } = "";
    public string Version { get; init; } = "1.0.0";
    public string KeyId { get; init; } = "";
    /// <summary>Optional path to a PKCS#8/PEM ECDSA P-256 private key file (for backup or CI/CD).</summary>
    public string SigningKeyPath { get; init; } = "";
    /// <summary>Optional additional trusted public keys (SPKI Base64 or PEM) included in Bootstrap for seamless key rotation.</summary>
    public string[]? TrustedPublicKeys { get; init; }

    static string FilePath(string root) => ProjectDatabase.Inside(root, Path.Combine(root, "ProjectSettings", "Updates.json"));

    public static Uri BaseUri(string url)
    {
        if (string.IsNullOrWhiteSpace(url) || url.Length > 2048 || url.Any(char.IsControl) ||
            !Uri.TryCreate(url, UriKind.Absolute, out var address) || address.Host.Length == 0 ||
            address.UserInfo.Length != 0 || address.Query.Length != 0 || address.Fragment.Length != 0 ||
            (address.Scheme != Uri.UriSchemeHttps &&
             !(address.Scheme == Uri.UriSchemeHttp && address.IsLoopback)))
            throw new InvalidDataException("请填写 HTTPS 发布目录地址，不能包含账号、查询参数或片段。本机测试可用 http://127.0.0.1:端口/。");
        return address.AbsoluteUri.EndsWith('/') ? address : new Uri(address.AbsoluteUri + "/");
    }

    public static UpdateSettings Load(string projectRoot)
    {
        var path = FilePath(projectRoot);
        return File.Exists(path) ? ProjectDatabase.Read<UpdateSettings>(path)
            : new() { Version = ProjectSettings.Load(projectRoot).Version };
    }

    static string ValidateKeyId(string id) => Guid.TryParseExact(id, "N", out var value) && value != Guid.Empty
        ? value.ToString("N") : throw new InvalidDataException("无效的项目签名标识。");

    static string CngKeyName(string id) => "CuiGuang.Update." + ValidateKeyId(id);

    /// <summary>User-local PEM key path outside the project directory (never shipped in game assets).</summary>
    public static string LocalKeyPath(string keyId)
    {
        string normalized = ValidateKeyId(keyId);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!Path.IsPathFullyQualified(local))
            local = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!Path.IsPathFullyQualified(local))
            throw new IOException("无法确定本地签名密钥目录。");
        return ProjectDatabase.Inside(local, Path.Combine(local, "CuiGuang", "SigningKeys", normalized + ".pem"));
    }

    /// <summary>Generate a new exportable cross-platform ECDSA P-256 private key in PKCS#8 PEM format.</summary>
    public static string GeneratePrivateKeyPem()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return ecdsa.ExportPkcs8PrivateKeyPem();
    }

    /// <summary>Parse a PKCS#8/EC PEM or Base64 PKCS#8 ECDSA P-256 private key.</summary>
    public static ECDsa ImportPrivateKey(string pemOrBase64)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pemOrBase64);
        string trimmed = pemOrBase64.Trim();
        var ecdsa = ECDsa.Create();
        try
        {
            if (trimmed.Contains("-----BEGIN", StringComparison.Ordinal))
                ecdsa.ImportFromPem(trimmed);
            else
            {
                byte[] bytes = Convert.FromBase64String(trimmed);
                ecdsa.ImportPkcs8PrivateKey(bytes, out int used);
                if (used != bytes.Length) throw new InvalidDataException("无效的 PKCS#8 私钥格式。");
            }
            var curve = ecdsa.ExportParameters(false).Curve;
            if (ecdsa.KeySize != 256 ||
                (curve.Oid?.Value != "1.2.840.10045.3.1.7" && curve.Oid?.FriendlyName is not ("nistP256" or "ECDSA_P256")))
                throw new InvalidDataException("热更新签名密钥必须使用 ECDSA P-256 (secp256r1) 曲线。");
            return ecdsa;
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException or ArgumentException)
        {
            ecdsa.Dispose();
            throw new InvalidDataException("无法解析 ECDSA P-256 私钥。", ex);
        }
        catch
        {
            ecdsa.Dispose();
            throw;
        }
    }

    /// <summary>Validate and store a PEM/PKCS#8 private key in the local key store, returning its key ID.</summary>
    public static string ImportPrivateKeyToStore(string pemOrBase64, string? keyId = null)
    {
        using var ecdsa = ImportPrivateKey(pemOrBase64);
        string id = string.IsNullOrEmpty(keyId) ? Guid.NewGuid().ToString("N") : ValidateKeyId(keyId);
        WritePemFile(LocalKeyPath(id), ecdsa.ExportPkcs8PrivateKeyPem());
        return id;
    }

    static ECDsa ReadKeyFile(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists) throw new FileNotFoundException("未找到指定的签名私钥文件。", path);
        if (info.Length is <= 0 or > MaxKeyFileBytes) throw new InvalidDataException("签名私钥文件大小无效。");
        return ImportPrivateKey(File.ReadAllText(path, Encoding.UTF8));
    }

    static void WritePemFile(string path, string pem)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, pem, new UTF8Encoding(false));
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    bool HasExternalKeyConfigured() =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SigningKeyEnvVar)) ||
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SigningKeyFileEnvVar)) ||
        !string.IsNullOrWhiteSpace(SigningKeyPath);

    internal ECDsa OpenSigner()
    {
        // 1. CI/CD environment variable (inline PEM/Base64 or file path).
        if (Environment.GetEnvironmentVariable(SigningKeyEnvVar) is { Length: > 0 } envKey && !string.IsNullOrWhiteSpace(envKey))
            return ImportPrivateKey(envKey);
        if (Environment.GetEnvironmentVariable(SigningKeyFileEnvVar) is { Length: > 0 } envPath && !string.IsNullOrWhiteSpace(envPath))
            return ReadKeyFile(envPath.Trim());

        // 2. Explicit configured PEM file path.
        if (!string.IsNullOrWhiteSpace(SigningKeyPath))
            return ReadKeyFile(SigningKeyPath.Trim());

        // 3. Portable local PEM key store.
        string pemPath = LocalKeyPath(KeyId);
        if (File.Exists(pemPath))
            return ReadKeyFile(pemPath);

        // 4. Legacy Windows CNG fallback for keys generated by earlier versions.
        if (OperatingSystem.IsWindows())
        {
            var name = CngKeyName(KeyId);
            if (CngKey.Exists(name))
            {
                using var key = CngKey.Open(name);
                return new ECDsaCng(key);
            }
        }

        throw new InvalidOperationException("本机没有该项目的签名密钥。请导入 PEM 私钥、配置 CUIGUANG_UPDATE_SIGNING_KEY 环境变量，或在首次发布环境导出备份。");
    }

    /// <summary>Export the active signing private key in standard PKCS#8 PEM format for backup or CI/CD.</summary>
    public string ExportPrivateKeyPem()
    {
        using var signer = OpenSigner();
        try { return signer.ExportPkcs8PrivateKeyPem(); }
        catch (CryptographicException ex)
        {
            throw new InvalidOperationException("当前密钥为旧版不可导出 Windows CNG 密钥；请生成新 PEM 密钥并通过 TrustedPublicKeys 完成密钥轮换。", ex);
        }
    }

    /// <summary>Export the active signing public key as Base64 SubjectPublicKeyInfo (Bootstrap format).</summary>
    public string ExportPublicKey()
    {
        using var signer = OpenSigner();
        return Convert.ToBase64String(signer.ExportSubjectPublicKeyInfo());
    }

    /// <summary>Export the active signing public key in PEM format.</summary>
    public string ExportPublicKeyPem()
    {
        using var signer = OpenSigner();
        return signer.ExportSubjectPublicKeyInfoPem();
    }

    public void Save(string projectRoot)
    {
        var path = FilePath(projectRoot);
        var previous = File.Exists(path) ? ProjectDatabase.Read<UpdateSettings>(path).KeyId : "";
        if (!string.IsNullOrEmpty(KeyId) && KeyId != previous)
            throw new InvalidDataException("签名标识与已保存项目不一致，请重新打开构建设置。");
        if (TrustedPublicKeys != null)
        {
            if (TrustedPublicKeys.Length > UpdateFormat.MaxTrustedKeys)
                throw new InvalidDataException("受信任公钥数量超过上限。");
            foreach (var key in TrustedPublicKeys)
                if (!string.IsNullOrWhiteSpace(key)) UpdateFormat.NormalizePublicKey(key);
        }
        string id = previous;
        if (Enabled)
        {
            _ = BaseUri(Url);
            UpdateFormat.CheckVersion(Version);
            if (string.IsNullOrEmpty(id))
            {
                id = Guid.NewGuid().ToString("N");
                if (HasExternalKeyConfigured())
                {
                    using var check = (this with { KeyId = id }).OpenSigner();
                }
                else
                {
                    using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                    WritePemFile(LocalKeyPath(id), ecdsa.ExportPkcs8PrivateKeyPem());
                }
            }
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        ProjectDatabase.Write(path, this with { KeyId = id });
    }
}
