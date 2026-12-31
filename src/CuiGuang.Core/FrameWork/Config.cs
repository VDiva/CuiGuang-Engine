using System.Text.Json;

namespace FrameWork;

/// <summary>Local business configuration. Parsing an endpoint never opens a network connection.</summary>
public sealed record ConfigData
{
    public string versions { get; init; } = "";
    public string serverVersion { get; init; } = "";
    public string serverIp { get; init; } = "";
    public string debugServerIp { get; init; } = "";
    public int tcpPort { get; init; } = 5101;
    public int kcpPort { get; init; } = 5102;
    public string tcpServerIp { get; init; } = "";
    public string debugTcpServerIp { get; init; } = "";
    public string kcpServerIp { get; init; } = "";
    public string debugKcpServerIp { get; init; } = "";
    public string steamTargetAddress { get; init; } = "";
}

public static class Config
{
    public const string AssetPath = "Assets/FrameWork/Asset/Base/ConfigData.json";
    static ConfigData? loaded;
    public static ConfigData Data => loaded ?? throw new InvalidOperationException("请先等待 Config.InitializeAsync()。");
    public static async Task InitializeAsync()
    {
        if (loaded != null) return;
        var scene = FrameworkLauncher.Scene;
        var address = ABMrg.HasAsset<string>(AssetPath) ? AssetPath : "ConfigData.json";
        var json = await ABMrg.LoadAsync<string>(address);
        try
        {
            if (!FrameworkLauncher.IsRunning || FrameworkLauncher.Scene != scene)
                throw new OperationCanceledException("场景已更换。");
            loaded = JsonSerializer.Deserialize<ConfigData>(json) ?? throw new InvalidDataException("业务配置为空。");
        }
        finally
        {
            if (FrameworkLauncher.IsRunning && FrameworkLauncher.Scene == scene) ABMrg.ReleaseAsset<string>(address);
        }
    }
    internal static void Reset() => loaded = null;
    public static string ServerIp => Data.serverIp;
    public static string DebugIp => Data.debugServerIp;
    public static int TcpPort => Data.tcpPort is > 0 and <= 65535 ? Data.tcpPort : 5101;
    public static int KcpPort => Data.kcpPort is > 0 and <= 65535 ? Data.kcpPort : 5102;
    public static string TcpServerIp => ResolveTransportAddress(Data.tcpServerIp,ServerIp,"tcp",TcpPort);
    public static string DebugTcpIp => ResolveTransportAddress(Data.debugTcpServerIp,DebugIp,"tcp",TcpPort);
    public static string KcpServerIp => ResolveTransportAddress(Data.kcpServerIp,ServerIp,"kcp",KcpPort);
    public static string DebugKcpIp => ResolveTransportAddress(Data.debugKcpServerIp,DebugIp,"kcp",KcpPort);
    public static string ClientVersion => Data.versions;
    public static string ServerVersion => Data.serverVersion;
    public static string SteamServerAddress => Data.steamTargetAddress;
    public static long ConvertDateTimep(DateTime time) => new DateTimeOffset(time.ToUniversalTime()).ToUnixTimeSeconds();

    public static string ResolveTransportAddress(string explicitAddress, string fallbackWebSocketUrl, string scheme, int port)
    {
        if (!string.IsNullOrWhiteSpace(explicitAddress))
        {
            var address = explicitAddress.Trim();
            return address.Contains("://") ? address : $"{scheme}://{address}";
        }
        var source = fallbackWebSocketUrl?.Trim() ?? "";
        if (!source.Contains("://")) source = "ws://" + source;
        string host = Uri.TryCreate(source,UriKind.Absolute,out var uri) && uri.Host.Length != 0 ? uri.Host : "127.0.0.1";
        return $"{scheme}://{host}:{port}";
    }
}
