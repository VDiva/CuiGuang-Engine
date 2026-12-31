# 用 KCP 联机

KCP 适合两端可以直接发送 UDP 数据报的可信网络。它和 TCP 共用淬光的联机房间、玩家预制体、所有权和脚本同步接口。两端需要选同一种传输并使用相同的 GameKey。Steam 好友邀请和中继请使用 [Steam 联机](steam.md)。

## 在场景中试用

1. 启用一个联机房间组件。主机选择 `KcpHost`，客户端选择 `KcpClient`。只运行服务端逻辑时选 `KcpServer`。也可以两端都选 `Menu`，主机按 K，客户端按 L，按 B 离开。
2. 本机测试保留 `Address = 127.0.0.1` 和 `Port = 31242`。跨电脑时，主机和客户端都填主机网卡的局域网 IP，确保双方能通过对应的 **UDP** 端口通信。主机绑定本地 IP，客户端支持 IPv4、IPv6 地址和主机名。域名解析优先 IPv4，`localhost` 指向 IPv4 回环。
3. 需要自动创建角色时，在两端场景中准备同名的停用根对象，将名称填入 `PlayerTemplate`。为角色添加 `NetworkTransform` 后，由服务端控制角色移动，客户端显示同步结果。

## 从 C# 启动

场景使用 `Offline` 模式时，可以在脚本中通过当前 `PlaySession` 启动。每个实例只调用对应角色的启动方法。

```csharp
using CuiGuang.Core;
using CuiGuang.Networking;

var net = PlaySession.Current!.Network;
net.RegisterPrefab("player", () =>
{
    var actor = World.Primitive("球体");
    actor.Add(new NetworkTransform());
    return actor;
});

// 主机
net.StartHost(KcpTransport.Listen(port: 31242, capacity: 4), "player", capacity: 4);

// 在另一实例中，用下面这行替换主机启动调用
// net.StartClient(KcpTransport.Connect("127.0.0.1", 31242));
```

`PlaySession.Step` 负责收发和心跳。调用 `net.Stop()` 或停止游戏时释放 UDP 端口。传输层的 `capacity` 限制远程连接数，房间的 `capacity` 包含作为玩家加入的主机。端口传 0 时由系统选择空闲端口，监听成功后通过传输对象的 `Port` 读取。

## 传输范围

- [Kcp 2.7.1](https://www.nuget.org/packages/Kcp/2.7.1) 在 UDP 上提供可靠有序消息，单条长度为 1 至 65,536 字节。传输层使用 1,200 字节 MTU、128 段收发窗口和快速重传模式。默认启用拥塞控制，确定处于受控局域网时可通过 `Listen` 或 `Connect` 的 `lanProfile: true` 参数关闭。每个连接最多积压 1,024 个待确认或待发送分段，超限会断开该连接。
- `DeliveryMode.Unreliable` 使用单独的 UDP 数据报，最多携带 1,192 字节有效载荷，超出后改走可靠通道。网络变换可使用此通道发送连续姿态更新。
- 连接时先确认 UDP 返回路径，再创建 KCP 会话。握手每 250 毫秒重试一次，10 秒超时。已连接后 30 秒收不到完整消息会断开，退出通知丢失时也靠此超时清理。
- 没有账号认证、加密、自动端口映射或 NAT 穿透。游戏键用于区分项目和版本，不能作为密码。协议包含淬光自己的握手，不能直接与 Mirror 的 KCP 客户端互通。

## 验证

在源码根目录执行 `dotnet run --project tests/TransportChecks -c Release`。测试用随机回环端口启动 TCP 和 KCP 双进程房间，覆盖角色生成、准备开局、位置同步和离开。UDP 测试还通过本地转发器模拟丢包、重排和重复投递。附加 `-- --timeout` 可验证 TCP 半包超时。
