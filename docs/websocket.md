# 用 WebSocket 联机

游戏客户端可通过 WebSocket 玩[联机训练场](networking.md)，同步角色移动、攻击和血量。随附的[网页大厅](../examples/Multiplayer/Web/index.html)支持加入、离开、查看玩家名单、准备和取消准备。每个加入的网页占一个玩家名额，移动和战斗需使用游戏客户端。

![两个浏览器客户端已加入同一场联机训练，其中一人已准备](websocket-lobby.png)

## 在本机试用

1. 打开 [NetworkArena.cgproject](../examples/Multiplayer/NetworkArena.cgproject)，加载 `Assets/Scenes/Main.cgs`，按 Ctrl+Shift+B 打开构建设置，导出 Windows 游戏。示例文件在源码的 `examples/Multiplayer` 或发行包的 `classic/examples/Multiplayer`。
2. 把示例里的 [WebSocketPair.cmd](../examples/Multiplayer/WebSocketPair.cmd)、[WebLobby.cmd](../examples/Multiplayer/WebLobby.cmd) 和整个 `Web` 目录复制到导出目录，确认 `Game.exe` 旁有 `Web/index.html`。下面两种方式共用默认端口 31242，切换前先关闭上一组游戏。
3. **双开游戏**　双击 `WebSocketPair.cmd`，或运行 `.\Game.exe --net-mode WebSocketHost --net-local 1`。两个窗口都显示两人在线后，按 WASD 移动，靠近后按空格攻击。
4. **游戏和网页**　双击 `WebLobby.cmd`，或运行 `.\Game.exe --net-web-lobby`。主机启动后会打开浏览器。确认游戏标识为 `NetworkArena-1`，点「加入房间」，再点「准备」。在其他项目中使用时，把游戏标识改成房间的 `GameKey`。

网页大厅仅监听本机 `127.0.0.1`，固定使用 `/game` 和同端口的 HTTP 页面来源。运行 `.\Game.exe --server --net-web-lobby` 时没有游戏窗口，也不会自动打开浏览器。

要手动打开大厅，请在浏览器访问 `http://127.0.0.1:31242/?same-origin`。页面会按当前地址填写 WebSocket 地址，仍需点击加入。若端口已占用，在启动命令后加 `--net-port 31243` 并将访问地址中的端口一并改为 31243。

## 接入自己的场景

启用一个「联机房间」组件。选 `Menu` 时主机按 U 建房，另一实例按 Y 加入，按 B 离开。普通 WebSocket 模式只提供游戏连接。需要托管本机示例网页时使用上面的 `--net-web-lobby`。

| 房间设置 | 用法 |
| --- | --- |
| `Mode` | `WebSocketHost` 同时运行主机和本地玩家，`WebSocketServer` 仅运行服务端逻辑，`WebSocketClient` 加入房间 |
| `Address` | 监听时填本机 IP，默认 `127.0.0.1`。客户端可填主机 IP、主机名或完整的 `ws://`、`wss://` 地址 |
| `Port`、`WebSocketPath` | 默认 `31242` 和 `/game`。客户端使用完整地址时，端口和路径取自该地址 |
| `WebSocketOrigin` | 允许的一个网页来源，例如 `http://127.0.0.1:8080`。填写页面的协议、主机和端口，不含路径。留空时只接受不带 `Origin` 的连接 |

在导出目录运行下列命令。主机和独立服务端任选一个，另开一个终端启动客户端。跨电脑调试时，将两端的 `127.0.0.1` 换成主机的局域网 IP。

```powershell
.\Game.exe --net-mode WebSocketHost --net-address 127.0.0.1 --net-port 31242 --net-path /game
.\Game.exe --server --net-mode WebSocketServer --net-address 127.0.0.1 --net-port 31242 --net-path /game
.\Game.exe --net-mode WebSocketClient --net-address ws://127.0.0.1:31242/game
```

自定义菜单可将房间设为 `Offline`，在两端[注册相同的预制体](networking.md#自定义房间和预制体)后，用 `net.StartHost(WebSocketTransport.Listen(), "player")` 建房，另一实例调用 `net.StartClient(WebSocketTransport.Connect("ws://127.0.0.1:31242/game"))` 加入。服务端基于 .NET 10 的 `TcpListener`、HTTP/1.1 升级握手和 `WebSocket`。独立游戏和服务端都无需另装 ASP.NET Core 运行时。

## 部署网页和加密连接

- 独立托管网页时，通过 HTTP 或 HTTPS 提供 `Web/index.html`。例如网页位于 `http://127.0.0.1:8080`，则在普通主机或独立服务端命令后加 `--net-origin http://127.0.0.1:8080`。若握手返回 403，核对网页来源，尤其注意 `localhost` 和 `127.0.0.1` 是不同主机。
- `Origin` 用于限制网页来源，客户端可以伪造或省略它。对外开放前请另行实现玩家身份验证和授权。`GameKey` 仅区分游戏及版本。[微软的 WebSocket 来源限制说明](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/websockets#websocket-origin-restriction)
- 房间组件默认监听 `ws://`。自定义 C# 宿主可给 `WebSocketTransport.Listen(certificate: certificate)` 传入含私钥的 `X509Certificate2`，通过 `SslStream` 直接监听 `wss://`。客户端使用系统证书验证。对外提供 `wss://` 时，可让反向代理使用有效证书处理 TLS，保留 `Origin`，将 `/game` 通过 HTTP/1.1 转发到本机的 `127.0.0.1:31242`，并转发 `Upgrade` 与 `Connection` 请求头。HTTPS 页面填入对应的 `wss://` 地址。[NGINX 的 HTTPS 配置](https://nginx.org/en/docs/http/configuring_https_servers.html) · [WebSocket 代理说明](https://nginx.org/en/docs/http/websocket.html)

## 协议与验证

两端使用相同的 `GameKey` 和淬光 `CGN2` 协议。每条 WebSocket 二进制消息承载一个完整游戏包，长度 1 至 65,536 字节，不额外添加 TCP 长度前缀。允许消息分片，空消息、文本消息和超长消息会断开该连接。已有的 JSON 或其他协议服务器需要适配游戏握手和消息格式。

在源码根目录运行 `dotnet run --project tests/TransportChecks -c Release`，可检查双进程房间、路径、网页来源、分片、消息长度和重连。运行 `dotnet run --project tests/NetworkingChecks -c Release` 还会验证实际脚本同步与[大房间晚加入](networking.md#同步范围与晚加入)。
