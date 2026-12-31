using System.Security.Cryptography;
using CuiGuang.Core;

namespace CuiGuang.Updates;

/// <summary>Editor-only project preferences. The signing key stays in the publisher's Windows key store.</summary>
public sealed record UpdateSettings
{
    public bool Enabled { get; init; }
    public string Url { get; init; } = "";
    public string Version { get; init; } = "1.0.0";
    public string KeyId { get; init; } = "";

    static string FilePath(string root) => ProjectDatabase.Inside(root,Path.Combine(root,"ProjectSettings","Updates.json"));

    public static Uri BaseUri(string url)
    {
        if (string.IsNullOrWhiteSpace(url) || url.Length>2048 || url.Any(char.IsControl) ||
            !Uri.TryCreate(url,UriKind.Absolute,out var address) || address.Host.Length == 0 ||
            address.UserInfo.Length != 0 || address.Query.Length != 0 || address.Fragment.Length != 0 ||
            (address.Scheme != Uri.UriSchemeHttps &&
             !(address.Scheme == Uri.UriSchemeHttp && address.IsLoopback)))
            throw new InvalidDataException("请填写 HTTPS 发布目录地址，不能包含账号、查询参数或片段。本机测试可用 http://127.0.0.1:端口/。");
        return address.AbsoluteUri.EndsWith('/') ? address : new Uri(address.AbsoluteUri+"/");
    }

    public static UpdateSettings Load(string projectRoot)
    {
        var path = FilePath(projectRoot);
        return File.Exists(path) ? ProjectDatabase.Read<UpdateSettings>(path)
            : new() {Version = ProjectSettings.Load(projectRoot).Version};
    }

    static string KeyName(string id) => Guid.TryParseExact(id,"N",out var value) && value != Guid.Empty
        ? "CuiGuang.Update." + value.ToString("N") : throw new InvalidDataException("无效的项目签名标识。");

    internal ECDsa OpenSigner()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("请在 Windows 下生成更新包。");
        var name = KeyName(KeyId);
        if (!CngKey.Exists(name)) throw new InvalidOperationException("本机当前用户没有该项目的签名密钥。请在首次发布的 Windows 账户和电脑上生成更新。");
        using var key = CngKey.Open(name);
        return new ECDsaCng(key);
    }

    public void Save(string projectRoot)
    {
        var path = FilePath(projectRoot);
        var previous = File.Exists(path) ? ProjectDatabase.Read<UpdateSettings>(path).KeyId : "";
        if (!string.IsNullOrEmpty(KeyId) && KeyId != previous)
            throw new InvalidDataException("签名标识与已保存项目不一致，请重新打开构建设置。");
        string id = previous;
        if (Enabled)
        {
            _ = BaseUri(Url);
            UpdateFormat.CheckVersion(Version);
            if (string.IsNullOrEmpty(id))
            {
                if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("请在 Windows 下配置热更新。");
                id = Guid.NewGuid().ToString("N");
                using var key = CngKey.Create(CngAlgorithm.ECDsaP256, KeyName(id),
                    new CngKeyCreationParameters { KeyUsage=CngKeyUsages.Signing, ExportPolicy=CngExportPolicies.None });
            }
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        ProjectDatabase.Write(path,this with {KeyId = id});
    }
}
