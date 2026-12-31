using System.Globalization;
using CuiGuang.Core;

namespace CuiGuang.Networking;

public enum NetworkMode
{
    Offline, Menu, TcpHost, TcpClient, TcpServer, SteamHost, SteamClient, KcpHost, KcpClient, KcpServer,
    WebSocketHost, WebSocketClient, WebSocketServer
}

/// <summary>Optional scene bootstrap. Leave Offline for code-controlled games.</summary>
public sealed class NetworkRoomComponent : GameComponent
{
    public NetworkMode Mode { get; set; } = NetworkMode.Offline;
    public string GameKey { get; set; } = "CuiGuang";
    public string PlayerTemplate { get; set; } = "";
    public string Address { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 31242;
    public string WebSocketPath { get; set; } = "/game";
    public string WebSocketOrigin { get; set; } = "";
    public int Capacity { get; set; } = 16;
    public bool AllowLateJoin { get; set; } = true;
    public bool KeepAliveOnSceneLoad { get; set; }
    public bool SyncPlatformParents { get; set; }
    public string SteamAppId { get; set; } = "";
    public string LobbyId { get; set; } = "";
    public bool InviteShortcut { get; set; } = true;
    public bool ShowStatus { get; set; } = true;

    // An explicit client URI supplies its own path and port, including default ports for ws and wss.
    internal Uri? WebSocketUri() => Uri.TryCreate(Address, UriKind.Absolute, out var uri) && uri.Scheme is "ws" or "wss"
        ? uri : null;

    internal bool PlainHost() => !string.IsNullOrWhiteSpace(Address) && Address.IndexOfAny(['?', '#', '@', '/', '\\']) < 0;

    internal string DisplayAddress()
    {
        if (PlainHost()) return $"{Address}  ·  {Port}";
        if (WebSocketUri() is { } uri) return $"{uri.Scheme}://{uri.Host}:{uri.Port}";
        return $"端口 {Port}";
    }
}

public sealed partial class NetworkManager
{
    NetworkRoomComponent? config;
    GameObject? roomOwner;
    NetworkMode selected;
    ulong shownLobby;

    internal void Configure()
    {
        var rooms = session.Scene.Objects.Where(o => o.ActiveInHierarchy)
            .SelectMany(o => o.Components.OfType<NetworkRoomComponent>().Where(c => c.Enabled && c.Mode != NetworkMode.Offline)
                .Select(c => (o, c))).Take(2).ToArray();
        if (rooms.Length == 0) return;
        if (Active)
        {
            // A new chapter can supply its own HUD without reopening the transport.
            if (KeepAliveOnSceneLoad && config == null && rooms.Length == 1) (roomOwner, config) = rooms[0];
            return;
        }
        if (rooms.Length > 1) { Fail("一个场景只能启用一个联机房间。"); return; }
        (roomOwner, config) = rooms[0];
        if (config.KeepAliveOnSceneLoad) KeepAliveOnSceneLoad = true;
        if (config.SyncPlatformParents) SyncPlatformParents = true;
        var mode = config.Mode;
        if (mode is NetworkMode.Menu or NetworkMode.SteamHost or NetworkMode.SteamClient &&
            !string.IsNullOrWhiteSpace(config.SteamAppId) && Environment.GetCommandLineArgs().Contains("+connect_lobby"))
            mode = NetworkMode.SteamClient;
        if (mode != NetworkMode.Menu) Open(mode);
        Status();
    }

    internal HashSet<GameObject> RetainedSceneRoots(Func<GameObject, bool> unloading)
    {
        var keep = templates.Values.ToHashSet();
        foreach (var id in objects.Values)
            if (id.Spawned) keep.Add(id.Actor);
        foreach (var actor in keep)
        {
            // Unload an old scene's platform, but preserve an entire network platform/rider hierarchy.
            var parent = actor.Parent;
            if (parent == null || !unloading(actor)) continue;
            while (parent != null && !keep.Contains(parent) && !(parent.Parent == null && parent.Persistent))
                parent = parent.Parent;
            if (parent == null) DetachActor(actor);
        }
        return keep;
    }

    internal void ForgetSceneRoom(HashSet<GameObject> removed)
    {
        if (roomOwner == null || !removed.Contains(roomOwner)) return;
        roomOwner = null;
        config = null;
    }

    void Open(NetworkMode mode)
    {
        var c = config!;
        try
        {
            bool fullUri = mode == NetworkMode.WebSocketClient && c.WebSocketUri() != null;
            if (c.Capacity is < 1 or > NetworkLimits.MaxPlayers || (!fullUri && c.Port is < 1 or > 65535))
                throw new ArgumentException("端口范围为 1 至 65535，房间容量为 1 至 32。");
            // A menu may carry a full URL. Never feed it to DNS or echo it in another transport's diagnostics.
            if (mode is not (NetworkMode.SteamHost or NetworkMode.SteamClient) && !fullUri && !c.PlainHost())
                throw new ArgumentException("请填写主机地址，只有 WebSocket 客户端可使用 ws:// 或 wss:// 完整地址。");
            GameKey = c.GameKey;
            Room.AllowLateJoin = c.AllowLateJoin;
            string? player = null;
            if (!string.IsNullOrWhiteSpace(c.PlayerTemplate))
            {
                var matches = session.Scene.Objects.Where(obj => obj.Name == c.PlayerTemplate).Take(2).ToArray();
                if (matches.Length != 1) throw new ArgumentException("未找到唯一的玩家模板 · " + c.PlayerTemplate);
                RegisterTemplate(player = "player", matches[0]);
            }
            selected = mode;
            shownLobby = 0;
            switch (mode)
            {
                case NetworkMode.TcpHost: StartHost(TcpTransport.Listen(c.Port, c.Capacity, c.Address), player, c.Capacity); break;
                case NetworkMode.TcpServer: StartServer(TcpTransport.Listen(c.Port, c.Capacity, c.Address), player, c.Capacity); break;
                case NetworkMode.TcpClient: StartClient(TcpTransport.Connect(c.Address, c.Port)); break;
                case NetworkMode.KcpHost: StartHost(KcpTransport.Listen(c.Port, c.Capacity, c.Address), player, c.Capacity); break;
                case NetworkMode.KcpServer: StartServer(KcpTransport.Listen(c.Port, c.Capacity, c.Address), player, c.Capacity); break;
                case NetworkMode.KcpClient: StartClient(KcpTransport.Connect(c.Address, c.Port)); break;
                case NetworkMode.WebSocketHost:
                    StartHost(WebSocketTransport.Listen(c.Port, c.Capacity, c.Address, c.WebSocketPath, c.WebSocketOrigin), player, c.Capacity);
                    break;
                case NetworkMode.WebSocketServer:
                    StartServer(WebSocketTransport.Listen(c.Port, c.Capacity, c.Address, c.WebSocketPath, c.WebSocketOrigin), player, c.Capacity);
                    break;
                case NetworkMode.WebSocketClient:
                    StartClient(WebSocketTransport.Connect(c.Address, c.Port, c.WebSocketPath));
                    break;
                case NetworkMode.SteamHost:
                case NetworkMode.SteamClient:
                    if (!uint.TryParse(c.SteamAppId, NumberStyles.None, CultureInfo.InvariantCulture, out var appId) || appId == 0)
                        throw new ArgumentException("请在联机房间组件填写 SteamAppId。");
                    if (mode == NetworkMode.SteamHost) StartHost(SteamTransport.Host(appId, c.Capacity), player, c.Capacity);
                    else
                    {
                        ulong lobby = SteamTransport.ParseLaunchLobby(Environment.GetCommandLineArgs());
                        if (lobby == 0 && !string.IsNullOrWhiteSpace(c.LobbyId) &&
                            (!ulong.TryParse(c.LobbyId, NumberStyles.None, CultureInfo.InvariantCulture, out lobby) || lobby == 0))
                            throw new ArgumentException("请检查 Steam 房间 ID。");
                        StartClient(lobby == 0 ? SteamTransport.WaitForInvite(appId) : SteamTransport.Join(appId, lobby));
                    }
                    break;
                default: throw new ArgumentException("未知联机模式。");
            }
            Debug.Log($"联机 · {mode}");
        }
        catch (Exception ex)
        {
            string reason = ex.GetBaseException().Message;
            if (mode is NetworkMode.WebSocketHost or NetworkMode.WebSocketServer or NetworkMode.WebSocketClient &&
                reason.IndexOfAny(['?', '@']) >= 0)
                reason = "无法启动 WebSocket，请检查地址、路径和允许的来源。";
            Fail(reason);
        }
    }

    void Controls()
    {
        if (config == null) return;
        if (!config.Enabled || !roomOwner!.ActiveInHierarchy || !session.Scene.Objects.Contains(roomOwner) ||
            !roomOwner.Components.Contains(config)) { Reset(); return; }
        if (config.Mode == NetworkMode.Menu)
        {
            if (Active)
            {
                if (Input.GetKeyDown("B")) Stop();
            }
            else if (Input.GetKeyDown("H")) Open(NetworkMode.TcpHost);
            else if (Input.GetKeyDown("J")) Open(NetworkMode.TcpClient);
            else if (Input.GetKeyDown("K")) Open(NetworkMode.KcpHost);
            else if (Input.GetKeyDown("L")) Open(NetworkMode.KcpClient);
            else if (Input.GetKeyDown("U")) Open(NetworkMode.WebSocketHost);
            else if (Input.GetKeyDown("Y")) Open(NetworkMode.WebSocketClient);
            else if (Input.GetKeyDown("O")) Open(NetworkMode.SteamHost);
            else if (Input.GetKeyDown("P")) Open(NetworkMode.SteamClient);
        }
        if (Transport is SteamTransport steam && steam.LobbyId != 0)
        {
            if (shownLobby != steam.LobbyId) Debug.Log("Steam 房间 ID · " + (shownLobby = steam.LobbyId));
            if (IsServer && config.InviteShortcut && Input.GetKeyDown("I"))
                try { steam.InviteFriends(); } catch (Exception ex) { Debug.Log(ex.Message); }
        }
    }

    void Status()
    {
        if (config?.ShowStatus != true || roomOwner?.Get<HudComponent>() is not { Kind: HudKind.Label } label) return;
        string help = config.Mode == NetworkMode.Menu ? "建房/加入    H/J TCP    K/L KCP    U/Y WS    O/P Steam" : "";
        if (!Active) label.Text = LastError == null ? help : LastError + "   " + help;
        else
        {
            string address = Transport is SteamTransport steam
                ? steam.LobbyId == 0 ? (IsServer ? "正在创建 Steam 房间" : "等待邀请或加入房间") :
                    $"房间 {steam.LobbyId}" + (IsServer && config.InviteShortcut ? "   I 邀请好友" : "")
                : config.DisplayAddress();
            string state = IsClient && LocalPlayerId == 0 ? "连接中" : $"在线 {players.Count} 人";
            label.Text = $"{selected}    {address}    {state}" + (config.Mode == NetworkMode.Menu ? "    B 离开" : "");
        }
    }
}
