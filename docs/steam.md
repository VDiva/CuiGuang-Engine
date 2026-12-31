# Steam 好友联机

适用于 Windows x64。房主创建 Steam 好友房间并运行游戏服务端，其他玩家通过邀请或房间 ID 加入。Steam 管理房间成员、建立对等连接并选择网络路径。玩家对象、指令和状态同步沿用[淬光联机模块](networking.md)。联机时无需填写主机 IP 或自行转发 TCP 端口。

## 准备游戏

1. 准备两个能运行同一 Steam App ID 的账号，分别在两台电脑上登录 Steam。两端使用相同的游戏版本和 `GameKey`。好友房间建议先加 Steam 好友。
2. 将自己游戏使用的 Steamworks SDK 文件放到游戏项目根目录下的 `Steamworks/redistributable_bin/win64/steam_api64.dll`，与 `Assets` 目录分开。导出游戏会优先复制该 DLL，也可使用 Player 模板同目录的 DLL。检查导出目录里的 `Game.exe` 和 `steam_api64.dll`。引擎通过 [Steamworks.NET 2024.8.0](https://github.com/rlabrecque/Steamworks.NET/tree/2024.8.0) 调用 Steamworks SDK 1.60，NuGet 包仅含托管绑定。
3. 开发时若直接运行 `Game.exe`，在旁边新建 `steam_appid.txt`，内容只写十进制游戏 App ID，并从该目录启动。编辑器内调试时将 DLL 放在实际运行游戏的编辑器或 StudioBridge 程序旁，将 App ID 文件放在该进程的工作目录。通过 Steam 发布前移除 `steam_appid.txt`，由 Steam 提供 App ID。导出器不会主动复制此文件。[Valve 初始化说明](https://partner.steamgames.com/doc/sdk/api)

## 同一份游戏测试两人联机

1. 打开 [NetworkArena 示例工程](../examples/Multiplayer/NetworkArena.cgproject)。在自己的项目中复用时，按[联机示例](networking.md)将 [NetworkAvatar.cs](../examples/Multiplayer/Assets/Scripts/NetworkAvatar.cs) 挂在停用的角色根对象上。在另一个启用的对象上添加「联机 → 联机房间」，`PlayerTemplate` 填角色根对象的唯一名称。
2. `Mode` 选 `Menu`，`SteamAppId` 填上一步的 App ID，`LobbyId` 留空，`Capacity` 至少为 2，包含房主，上限 32。若需要在游戏内显示房间 ID 和人数，启用 `ShowStatus` 并在房间对象上放置 HUD 文本标签。
3. 两端运行同一导出包。房主按 **O** 建房，客人按 **P** 等待邀请。房间创建后，房主按 **I** 打开 Steam 好友选择界面，手动选择好友并发送邀请。客人接受后，检查两端人数、角色移动与离开时的对象清理。菜单模式按 **B** 离开，可再次开房或加入。
4. 也可以将主机的 `Mode` 固定为 `SteamHost`，客户端固定为 `SteamClient`。客户端可将房主显示的完整十进制房间 ID 填进 `LobbyId`，或留空等待邀请。房间 ID 每次建房都会改变，加入仍须满足 Steam 房间权限。

已运行的客户端在等待状态接收 Steam 的邀请确认回调。若游戏由邀请启动，组件会读取 `+connect_lobby` 启动参数。Steamworks 若启用了 `Use launch command line`，邀请可只出现在 Steam API 的启动参数中，此时在菜单按 **P**，或使用 `SteamClient` 模式并留空 `LobbyId`。已加入房间时收到其他邀请不会自动换房。[Valve 房间邀请说明](https://partner.steamgames.com/doc/features/multiplayer/matchmaking) · [Steam 启动参数](https://partner.steamgames.com/doc/api/ISteamApps#GetLaunchCommandLine)

## 从脚本启动

自行编写大厅菜单时，场景中联机房间组件保持 `Offline`。先在两端用相同的键注册玩家预制体，再将传输实例交给 `PlaySession.Network`。以下方法放入原生行为脚本中，按钮分别调用。脚本需引入 `System`、`CuiGuang.Core` 和 `CuiGuang.Networking`。

```csharp
void Host(uint appId)
{
    var network = PlaySession.Current!.Network;
    network.StartHost(SteamTransport.Host(appId, 4), "player", 4);
}

void Join(uint appId, ulong lobbyId)
{
    ulong fromSteam = SteamTransport.ParseLaunchLobby(Environment.GetCommandLineArgs());
    if (fromSteam != 0) lobbyId = fromSteam;
    PlaySession.Current!.Network.StartClient(lobbyId == 0
        ? SteamTransport.WaitForInvite(appId)
        : SteamTransport.Join(appId, lobbyId));
}

void Invite()
{
    if (PlaySession.Current!.Network.Transport is SteamTransport { IsServer: true, LobbyId: > 0 } room)
        room.InviteFriends();
}

void Leave() => PlaySession.Current!.Network.Stop();
```

创建与加入异步完成。`LobbyId` 非零表示已获得房间信息，客户端 `LocalPlayerId` 非零才表示游戏握手成功。初始化错误会直接抛异常，后续失败可从 `Network.LastError` 或 `Disconnected` 事件读取。每个进程只启动一个 Steam 会话，运行时负责在游戏线程处理回调和退出清理。

## 连接和排查

- Steam 接口使用 [ISteamNetworkingMessages](https://partner.steamgames.com/doc/api/ISteamNetworkingMessages) 的可靠有序消息，固定通道 17。房主只接收当前房间成员，客户端只接收原房主。房主退出时结束游戏，未实现房主迁移或 Steam 独立服务器。游戏层玩家 ID 与 Steam ID 分开。
- 没有显示好友界面时，检查 Steam 游戏内界面已启用，`InviteShortcut` 已勾选，且游戏已创建房间。导出玩家在菜单或 Steam 模式、已填写 App ID 时，会在创建图形设备前尝试初始化 Steam。软件渲染不支持 Steam 浮层，编辑器预览也可能无法显示，可通过房间 ID 测试。[Valve 游戏内界面说明](https://partner.steamgames.com/doc/features/overlay)
- 启动时报 App ID 不符时，检查实际工作目录下的 App ID 文件及当前账号的游戏权限。导出后可用 `.\Game.exe --net-mode SteamHost --net-appid 游戏ID` 或 `.\Game.exe --net-mode SteamClient --net-appid 游戏ID --net-lobby 房间ID` 覆盖场景配置。把命令中的 ID 换成十进制数字。参数用于核对 Steam 返回的游戏 ID，直接启动开发包仍需要 `steam_appid.txt`。
- 建房、加入和网络握手共用 30 秒超时。等待邀请期间不计时。断线后可重新加入。Steam 模式不会自动回退到局域网。
- 在引擎源码根目录运行 `dotnet run --project tests/SteamChecks -c Release`。测试只替换 Steam SDK 边界，离线验证邀请、成员校验、双向传输、房间状态、玩家生成和离开清理。真实邀请、Steam 中继路径和双账号互通需要按上文进行跨设备实测。
