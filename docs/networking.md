# 淬光联机训练场

`CuiGuang.Networking` 为淬光的 C# 脚本提供房间、网络对象、服务端指令、客户端 RPC 和状态同步。请在两端使用同一版本的淬光网络模块。独立的 [CGM1 示例](multiplayer.md) 使用另一套协议。一个 `PlaySession` 对应一套 `NetworkManager`。

## 先试两人游戏

![联机训练场双进程实测，房间显示两人在线](network-arena.png)

1. 在 Studio 中打开 [NetworkArena.cgproject](../examples/Multiplayer/NetworkArena.cgproject)，加载 `Assets/Scenes/Main.cgs`，按 Ctrl+P 进入游戏。联机房间默认使用菜单模式，进入场景后等待操作。
2. 在同一台电脑上用导出的游戏双开。可在导出目录运行 `.\Game.exe --net-local 1`，或者把 [LocalPair.cmd](../examples/Multiplayer/LocalPair.cmd) 放到 `Game.exe` 旁后双击。两个窗口分别运行主机和客户端。也可以在编辑器中按 H，另开导出的游戏，按 J 加入。
3. 选中要操作的窗口，按 WASD 移动。青色是自己，橙色是其他玩家。相距 2.3 个单位以内时，按空格攻击。受击者会闪红，生命值减 20。服务端限制每人每半秒攻击一次，生命耗尽后恢复并移到场边。
4. 两台电脑联机时，在「联机房间」对象的 `Address` 填主机的局域网 IPv4 地址，端口和游戏版本标识保持一致。两端各运行一次导出的游戏。TCP 和 KCP 使用可信局域网，默认只监听本机，不提供登录、加密或 NAT 穿透。跨网好友请按 [Steam 接入说明](steam.md) 配置。

想用浏览器查看房间成员和切换准备状态，可按[网页大厅说明](websocket.md)复制 `Web` 目录和 `WebLobby.cmd` 到 `Game.exe` 旁。双击脚本，浏览器打开后点「加入房间」。网页占用一个玩家名额，操控角色仍需游戏客户端。

| 菜单模式按键 | 操作 |
| --- | --- |
| H / J | TCP 建房 / 加入 |
| K / L | KCP 建房 / 加入，使用 UDP，详见 [KCP](kcp.md) |
| U / Y | WebSocket 建房 / 加入，默认路径为 `/game`，详见 [WebSocket](websocket.md) |
| O / P | Steam 好友建房 / 加入指定房间或等待接受邀请 |
| I | Steam 房主打开好友邀请界面，由玩家选择并发送 |
| B | 离开当前会话，返回选房菜单 |

## 接入自己的场景

- 添加一个空物体，选择「添加组件 → 联机 → 联机房间」。`Mode` 默认 `Offline`，选 `Menu` 启用上表快捷键。同一场景只启用一个房间。勾选 `ShowStatus` 时，在同一对象上添加一个 HUD 文本标签，用于显示人数、房间 ID 或错误。
- 要在加载时自动联机，可将 `Mode` 固定为 `TcpHost`、`TcpClient`、`TcpServer`、`KcpHost`、`KcpClient`、`KcpServer`、`WebSocketHost`、`WebSocketClient`、`WebSocketServer`、`SteamHost` 或 `SteamClient`。
- 把玩家模型或预制体拖进场景，放在根层级，添加「联机 → 网络变换」和自己的网络脚本，取消勾选该对象使整棵树停用。将其唯一名称填入房间的 `PlayerTemplate`。每位玩家进入时复制整棵树，根节点自动绑定 `NetworkIdentity`。子物体可以含普通脚本，所有网络脚本挂在根节点上。
- `GameKey` 是双方约定的游戏版本标识，例如 `Arena-1`。修改协议、脚本参数或预制体时两端一起更新。该字段不作为密码。默认端口 31242，容量 1 至 32，包含主机玩家。取消 `AllowLateJoin` 可在游戏开始后拒绝新玩家。
- `NetworkTransform` 同步位置、欧拉角、缩放。客户端根据服务端时间戳在最多 32 份姿态快照之间插值。插值默认 0.075 秒，设为 0 则直接更新。位置变化达到 `TeleportDistance`（默认 5 个单位）时立即跳转。没有该组件的对象只在生成时同步姿态。给带动画控制器的根节点添加「网络动画」可同步当前片段、速度和循环开关，不同步逐骨骼姿态或播放时间。
- 切换到新的单场景、停止运行或重新编译脚本时会清理当前连接。固定模式会在加载时按配置启动。主机离开后房间关闭，重新加入会分配新玩家 ID。

## 写网络脚本

[NetworkAvatar.cs](../examples/Multiplayer/Assets/Scripts/NetworkAvatar.cs) 是训练场的完整脚本。下例展示客户端请求与服务端判定的分工。

```csharp
using CuiGuang;
using CuiGuang.Networking;

public sealed class Beacon : NetworkBehaviour
{
    [SyncVar] public int Energy = 3;
    public readonly SyncList<uint> History = new();

    public void Update()
    {
        if (isLocalPlayer && Input.GetKeyDown("Space")) CmdLight();
    }

    [Command]
    void CmdLight()
    {
        if (Energy <= 0) return;
        Energy--;
        History.Add(netIdentity.OwnerId);
        RpcFlash(Energy);
    }

    [ClientRpc]
    void RpcFlash(int remaining) => Debug.Log($"信标亮起，剩余 {remaining} 点能量");
}
```

- 引擎的脚本编译器将标记的方法拆成发送入口和接收函数。直接调用 `CmdLight()` 会发送给服务端，只有对象拥有者可以请求。服务端按连接验证所有权，并负责检查数值、距离和冷却。调用 `RpcFlash` 后，已收到该对象的客户端各执行一次，包含有本地玩家的主机。普通外部 .NET 编译不包含这一步，预编译脚本可在网络行为中显式调用 `SendCommand(nameof(CmdLight))` 或 `SendClientRpc(nameof(RpcFlash), Energy)`。
- `isServer`、`isClient`、`isOwned`、`isLocalPlayer` 区分运行角色。可重写 `OnStartServer`、`OnStartClient`、`OnStartLocalPlayer`、`OnStopClient`、`OnStopServer`。客户端收到首份状态后调用 `OnStartClient`。每个对象有本场唯一的 `netId`，同一玩家可以拥有多个对象。
- 同步字段只由服务端写入。支持布尔值、8 到 64 位有符号及无符号整数、有限的 float 和 double、字符串、枚举、System.Numerics 的 Vector2/3/4 和 Quaternion。字符串最多 1024 个 UTF-8 字节，初始化好的 `SyncList<T>` 最多 256 项。RPC 方法使用普通非虚同步 void 实例方法，不重载，最多 8 个按值参数。
- 单包上限 64 KiB，每个对象最多 64 个网络脚本，每个脚本各限 128 个同步字段和 128 个网络方法。一个房间同时最多登记 1,024 个网络对象。请按实际人数和脚本负载测试。

## 同步范围与晚加入

游戏线程在脚本更新前收包，在帧末以约 20 Hz 检查服务端状态。已生成对象只发送有变化的姿态、动画和脚本字段。`SyncList<T>` 优先发送增删改操作，必要时替换整个列表。仅姿态变化时优先使用可丢包的通道，运动停下后再可靠确认一次。

服务端可设置 `net.InterestRadius`（世界单位），按玩家与对象的距离筛选可见对象。距离筛选需要房间为玩家生成角色。已可见对象的移出半径比进入半径大 10%，以减少在边界反复进出。还可设置 `net.InterestFilter = (playerId, identity) => ...` 自定义规则。玩家始终能看到自己的对象。将半径设为 0、回调设为 `null` 可恢复全部对象。

新玩家优先收到自己的角色，其余可见对象分批发送当前完整快照。每个远端连接每个同步周期最多生成 64 个对象，生成消息合计最多 256 KiB，另可移除 64 个对象。排队期间删除的对象会跳过。脚本应在对象的 `OnStartClient` 中初始化表现，避免假定刚进房时已收到所有对象。

## 自定义房间和预制体

场景里的房间组件设为 `Offline`，在自己的菜单脚本里取得 `var net = PlaySession.Current!.Network;`。联机前两端使用相同的注册键。下例中 `playerPrefab` 是已载入的 `PrefabAsset`。

```csharp
net.RegisterPrefab("hero", playerPrefab);
net.RegisterPrefab("pickup", () => World.Primitive("球体"));
if (host) net.StartHost(TcpTransport.Listen(31242, 4, address), "hero", 4);
else net.StartClient(TcpTransport.Connect(address, 31242));
```

服务端调用 `net.Spawn("pickup", ownerId: 0, position: new Vector3(1, 1, 0))` 生成对象，保存返回的身份组件，之后用 `net.Destroy(identity)` 移除。身份为 0 的所有者代表服务端。传入玩家 ID 则在该玩家离开时连同子树一起回收。客户端只实例化本地已注册的预制体。

`net.Room.Players` 列出玩家和准备状态。参与者调用 `net.Room.SetReady(true)`，服务端在全员准备后调用 `net.Room.StartGame()`。游戏逻辑按需读取 `net.Room.Started`。训练场允许直接开打。可订阅 `PlayerJoined`、`PlayerLeft`、`Disconnected`，主动离开调用 `net.Stop()`。

## 导出后的启动参数

命令行只改本次运行的房间配置，不改源场景。示例从游戏目录执行。

```powershell
.\Game.exe --net-local 1
.\Game.exe --net-mode WebSocketHost --net-local 1
.\Game.exe --net-mode TcpClient --net-address 192.168.1.20 --net-port 31242
.\Game.exe --server --net-mode KcpServer --net-address 127.0.0.1 --net-port 31242
```

- `--net-local` 在本机创建主机和 1 至 7 个客户端，数量受房间容量限制。训练场默认使用 TCP，加 `--net-mode WebSocketHost` 则通过 WebSocket 双开。双开时左右排布窗口。
- `--server` 不创建图形设备，可运行 TCP、KCP 或 WebSocket 独立服务端。加 `--server-seconds 60` 可限时运行，否则持续运行到关闭进程或脚本调用 Stop。日志位于 `%TEMP%\CuiGuangServer-进程号.log`。
- Steam 好友模式使用玩家主机，启动参数另支持 `--net-appid`、`--net-lobby` 和 Steam 邀请提供的 `+connect_lobby`。

## 验证

在引擎源码根目录执行下面的命令。NetworkingChecks 用回环 WebSocket 测试 642 个对象的晚加入、分批移除和重新进入可见范围。SteamChecks 使用 SDK 边界替身，不需要登录或发邀请。

```powershell
foreach ($name in "MultiplayerChecks","TransportChecks","NetworkCompilerChecks","NetworkingChecks","SteamChecks") {
    dotnet run --project "tests/$name" -c Release
    if ($LASTEXITCODE -ne 0) { throw "$name failed" }
}
```
