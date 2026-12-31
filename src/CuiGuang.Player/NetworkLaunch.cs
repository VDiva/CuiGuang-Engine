using System.IO;
using CuiGuang.Core;
using CuiGuang.Networking;
using CuiGuang.Updates;

namespace CuiGuang.Player;

internal static class NetworkLaunch
{
    internal static IDisposable? PrepareOverlay(Scene scene)
    {
        var room = scene.Objects.Where(o => o.ActiveInHierarchy).Select(o => o.Get<NetworkRoomComponent>())
            .FirstOrDefault(r => r?.Mode is NetworkMode.Menu or NetworkMode.SteamHost or NetworkMode.SteamClient);
        if (!uint.TryParse(room?.SteamAppId, out uint id) || id == 0) return null;
        try { return SteamTransport.PrepareOverlay(id); }
        catch (Exception ex)
        {
            // A failed preflight must not prevent the same build from playing via LAN.
            // Selecting Steam retries initialization and displays the actual error in the room.
            System.Diagnostics.Trace.WriteLine(ex.Message);
            return null;
        }
    }

    static string? Value(string[] args, string key)
    {
        int i = Array.IndexOf(args, key);
        if (i < 0) return null;
        if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
            throw new ArgumentException("启动参数缺少值 · " + key);
        return args[i + 1];
    }

    // Override the loaded copy only. Editing a build's launch options must not modify Game.cgs.
    public static NetworkRoomComponent? Apply(Scene scene, string[] args, bool server = false)
    {
        var rooms = scene.Objects.Where(o => o.ActiveInHierarchy).Select(o => o.Get<NetworkRoomComponent>())
            .OfType<NetworkRoomComponent>().ToArray();
        if (!server && !args.Any(a => a.StartsWith("--net-", StringComparison.Ordinal))) return null;
        if (rooms.Length != 1) throw new InvalidOperationException("启动场景需要一个联机房间组件。");
        var room = rooms[0];
        if (Value(args, "--net-mode") is { } mode)
        {
            if (!Enum.TryParse<NetworkMode>(mode, true, out var selected) || !Enum.IsDefined(selected))
                throw new ArgumentException("联机模式无效。");
            room.Mode = selected;
        }
        if (Value(args, "--net-local") is { } count)
        {
            if (server || !int.TryParse(count, out var clients) || clients is < 1 or > 7 || clients >= room.Capacity)
                throw new ArgumentException("本机调试需要 1 至 7 个客户端，房间还须为主机留一个空位。");
            room.Mode = room.Mode is NetworkMode.WebSocketHost or NetworkMode.WebSocketClient or NetworkMode.WebSocketServer
                ? NetworkMode.WebSocketHost : NetworkMode.TcpHost;
            // Do not inherit a remote WebSocket URI, even if it was passed on the command line.
            room.Address = "127.0.0.1";
        }
        else room.Address = Value(args, "--net-address") ?? room.Address;
        bool webLobby = args.Contains("--net-web-lobby");
        if (webLobby)
        {
            room.Mode = server ? NetworkMode.WebSocketServer : NetworkMode.WebSocketHost;
            room.Address = "127.0.0.1";
        }
        else if (server)
        {
            room.Mode = room.Mode switch
            {
                NetworkMode.SteamClient or NetworkMode.SteamHost => throw new ArgumentException(
                    "Steam 好友房间需要图形客户端，独立服务器请指定 TcpServer、KcpServer 或 WebSocketServer。"),
                NetworkMode.KcpHost or NetworkMode.KcpClient or NetworkMode.KcpServer => NetworkMode.KcpServer,
                NetworkMode.WebSocketHost or NetworkMode.WebSocketClient or NetworkMode.WebSocketServer => NetworkMode.WebSocketServer,
                _ => NetworkMode.TcpServer
            };
        }
        bool fullUri = room.Mode == NetworkMode.WebSocketClient && Uri.TryCreate(room.Address, UriKind.Absolute, out var uri)
            && uri.Scheme is "ws" or "wss";
        if (!fullUri)
        {
            if (Value(args, "--net-port") is { } port)
                room.Port = int.TryParse(port, out int number) ? number : throw new ArgumentException("联机端口无效。");
            room.WebSocketPath = webLobby ? "/game" : Value(args, "--net-path") ?? room.WebSocketPath;
        }
        room.WebSocketOrigin = webLobby ? $"http://127.0.0.1:{room.Port}" : Value(args, "--net-origin") ?? room.WebSocketOrigin;
        room.SteamAppId = Value(args, "--net-appid") ?? room.SteamAppId;
        room.LobbyId = Value(args, "--net-lobby") ?? room.LobbyId;
        return room;
    }

    internal static string? LoadLobby(string[] args) => args.Contains("--net-web-lobby")
        ? File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Web", "index.html")) : null;

    internal static void ServeLobby(PlaySession game, string? html, bool openBrowser = false)
    {
        if (html == null || game.Network.Transport is not WebSocketTransport { IsServer: true } ws) return;
        ws.ServeLocalLobby(html);
        string url = $"http://127.0.0.1:{ws.Port}/?same-origin";
        Debug.Log("WebSocket · " + url);
        if (!openBrowser) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { System.Windows.MessageBox.Show("请用浏览器打开 " + url); }
    }

    // Called once after the host has successfully bound the port. Child instances are clients only.
    public static void LaunchClients(PlaySession game, string[] args)
    {
        if (Value(args, "--net-local") is not { } count || game.Network.Transport is not { IsServer: true } transport) return;
        string mode;
        int port;
        switch (transport)
        {
            case TcpTransport tcp: mode = nameof(NetworkMode.TcpClient); port = tcp.Port; break;
            case WebSocketTransport ws: mode = nameof(NetworkMode.WebSocketClient); port = ws.Port; break;
            default: return;
        }
        for (int i = 0; i < int.Parse(count); i++)
        {
            var info = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = false,
                WorkingDirectory = AppContext.BaseDirectory
            };
            if (Path.GetFileNameWithoutExtension(info.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                info.ArgumentList.Add(Environment.GetCommandLineArgs()[0]);
            foreach (var arg in new[] { "--net-mode", mode, "--net-address", "127.0.0.1", "--net-port", port.ToString() })
                info.ArgumentList.Add(arg);
            if (transport is WebSocketTransport { ListeningPath: { } path })
            {
                info.ArgumentList.Add("--net-path");
                info.ArgumentList.Add(path);
            }
            if (count == "1") info.ArgumentList.Add("--split-right");
            if (args.Contains("--check"))
            {
                info.ArgumentList.Add("--check");
                info.ArgumentList.Add("--probe-client");
                info.CreateNoWindow = true;
            }
            System.Diagnostics.Process.Start(info)?.Dispose();
        }
    }

    public static int Serve(UpdateSession update, string[] args)
    {
        var path = Path.Combine(Path.GetTempPath(), $"CuiGuangServer-{Environment.ProcessId}.log");
        using var log = new StreamWriter(path, false) { AutoFlush = true };
        Debug.Sink = message => log.WriteLine(message);
        try
        {
            if (update.Notice is { Length: > 0 } notice) Debug.Log(notice);
            var root = update.DataRoot;
            var scene = SceneFile.Load(Path.Combine(root, "Game.cgs"));
            var room = Apply(scene, args, server: true)!;
            int seconds = Value(args, "--server-seconds") is { } limit ? int.Parse(limit) : 0;
            if (seconds < 0) throw new ArgumentOutOfRangeException(nameof(seconds));
            using var scripts = Player.OpenScripts(update);
            using var game = new PlaySession(scene);
            game.Network.PlayerJoined += player => Debug.Log("Joined " + player);
            game.Network.PlayerLeft += player => Debug.Log("Left " + player);
            game.Start(scripts, root);
            if (!game.Network.IsServer) throw new InvalidOperationException(game.Network.LastError ?? "无法启动独立服务器。");
            ServeLobby(game, LoadLobby(args));
            update.Confirm();
            if (!string.IsNullOrEmpty(update.Version)) Debug.Log("游戏版本 " + update.Version);
            Debug.Log(game.Network.Transport is WebSocketTransport ws
                ? $"Listening {room.Mode} port {ws.Port}" : $"Listening {room.Mode} {room.Address} {room.Port}");
            var timer = System.Diagnostics.Stopwatch.StartNew();
            double last = 0;
            while (game.Network.Active && !game.RestartRequested && (seconds == 0 || timer.Elapsed.TotalSeconds < seconds))
            {
                double now = timer.Elapsed.TotalSeconds;
                if (now - last < Time.fixedDeltaTime) { Thread.Sleep(1); continue; }
                Input.Sample([], default, []);
                game.Step((float)Math.Min(now - last, .1));
                last = now;
            }
            return game.Network.LastError == null ? 0 : 1;
        }
        catch (Exception ex)
        {
            Debug.Log(ex.ToString());
            if (update.IsPending) throw;
            return 1;
        }
        finally { Debug.Sink = null; }
    }
}
