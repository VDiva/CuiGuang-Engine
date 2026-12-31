# 局域网角色同步

需要网络预制体、服务端指令、RPC、自动同步字段或 Steam 好友房间时，请使用[新版联机模块](networking.md)。下方的 `CGM1` 演示仍可独立运行。

[Standalone](../examples/Multiplayer/Standalone) 目录包含此示例的 TCP 房间、客户端和场景对象同步代码。示例场景不会自动启动网络服务。服务器默认只监听本机 `127.0.0.1`。适用于可信局域网内的小型原型，传输没有加密或账号认证，服务端接受客户端提交的位置和旋转。战斗、碰撞、任务、聊天和存档仍由游戏自行处理。

## 在编辑器中试用

1. 把 [LanAvatar.cs](../examples/Multiplayer/LanAvatar.cs) 和整个 [Standalone 目录](../examples/Multiplayer/Standalone) 一起复制到游戏项目的 `Assets/Scripts`。按 F6 编译，将 `LanAvatar` 挂到一个根级角色，例如放在平面上方的立方体。每个游戏实例挂一个。脚本自带 WASD 移动，试用时避免同一对象上再挂其他移动控制器。
2. 准备两份场景或两份运行实例，分别按下表设置脚本公开字段。先启动主机，再启动客户端。仅本机试用时可将客户端场景导出为独立游戏，在编辑器中运行主机场景。

| 字段 | 主机 | 客户端 |
| --- | --- | --- |
| Host | 勾选 | 不勾选 |
| Address | 本机试用填 `127.0.0.1`，局域网试用填主机自己的局域网 IPv4 地址 | 与主机相同 |
| Port | 默认 `31241`，可换成 1 至 65535 中空闲的 TCP 端口 | 与主机相同 |
| Speed | 默认每秒 3 个单位 | 可单独调整 |

3. 按 WASD 移动。对方显示为橙色球体，头一次连接时两个角色可能重叠。控制台会显示服务端分配的玩家 ID。关闭客户端或禁用脚本后，其他端会移除对应角色。主机停止时整个房间关闭。重新加入可停用脚本再开启，或重新运行游戏。

## 在 C# 中使用

下面的代码可放进引用 Core 的 .NET 10 异步控制台程序，在一个进程内建立真实的本机 TCP 连接。指定 `port: 0` 时，操作系统会分配空闲端口。

```csharp
using CuiGuang.Core;
using CuiGuang.Runtime;
using System.Numerics;

await using var server = new MultiplayerServer(port: 0, capacity: 4);
await using var first = await MultiplayerClient.ConnectAsync(server.Port);
await using var second = await MultiplayerClient.ConnectAsync(server.Port);
var scene = World.Create(false);
using var avatars = new MultiplayerReplicas(scene, first, id => new GameObject($"玩家 {id}"));
second.TryPublish(new Vector3(2, 0, 4), new Vector3(0, 90, 0));
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
while (!first.TryGetPlayer(second.Id, out var state) || state.Position.X != 2)
    await Task.Delay(10, deadline.Token);
avatars.Sync();
Console.WriteLine(avatars.Find(second.Id)?.Position);
```

- 在游戏主线程调用 `client.TryPublish(localActor)` 提交位置、旋转，并调用 `replicas.Sync()` 创建、更新或删除远端角色。示例放在 `Behaviour.Update`，在组件遍历场景之前执行。避免在 `Scene.Objects` 的遍历期间增删对象。
- `TryPublish(GameObject)` 和 `PlayerState.TryApply` 只接受根级对象，角度使用引擎的度数约定。若角色有父级，需自行换算后调用向量重载。远端工厂要返回尚未加入场景的新根对象，离开房间时其子树一同移除。
- `client.Players` 返回最新完整名单的副本，含自己。`TryGetPlayer` 按服务端 ID 查询。重连会分配新的 ID。`client.Completion` 在连接终止后完成。释放时先在游戏线程释放远端对象，再异步释放客户端和服务器。

## 协议范围与验证

客户端以约 20 Hz 发送最新姿态，服务器以约 20 Hz 向每个连接发送全量名单。默认容量 16，可设 1 至 32。握手最长 5 秒，读写超时 15 秒。慢速连接不会在应用层累积待发姿态队列。传输采用 4 字节大端长度前缀，`CGM1` 协议握手。单份姿态 24 字节，名单每人含 4 字节 ID 和 24 字节姿态，最大载荷 896 字节。服务器拒绝错误长度、非有限坐标及绝对值超过一百万的分量。

```powershell
dotnet run --project tests/MultiplayerChecks -c Release
```

测试只占用随机本机端口。覆盖双端同步、迟加入、容量限制、退出重连、过长消息、分段握手、断开清理，以及加载上方脚本后用真实 `PlaySession` 移动角色。跨设备访问还取决于局域网连通性和主机的防火墙设置。
