# 淬光 Linux 游戏

在 Linux 桌面安装 Python 3.9 或更新版本，并使用支持 WebAssembly 和 WebGL 2 的浏览器。分发整个目录，保留 Game.py、run.sh 和同级的 wwwroot。播放器使用 .NET WebAssembly，无需单独安装 .NET。

1. 在导出目录打开终端，执行 **python3 Game.py --check**。检查会启动临时服务，确认网页、脚本、WASM 和游戏包可用后退出。
2. 执行 **python3 Game.py** 或 **sh run.sh** 开始游戏。启动器仅监听本机回环地址，自动选择端口并打开默认浏览器。也可使用 **python3 Game.py --no-browser** 自行打开终端打印的网址。
3. 保持终端运行，游戏结束后在终端按 Ctrl+C 停止服务。直接双击 index.html 可能因浏览器的本地文件访问限制而加载失败。

可选执行 **python3 Game.py --install-shortcut**，在当前用户的应用菜单中添加游戏。启动器从 game.json 读取名称和应用标识。设置了游戏图标时，快捷方式使用 wwwroot/icon.png。移动游戏后请重新执行命令以更新绝对路径。若要移除，请删除命令打印的 .desktop 文件。快捷方式会开启终端，关闭终端即可停止本次服务。

启动器按应用标识选择固定的本机端口，未设置标识时使用游戏标题。存档和个人改键写入浏览器 IndexedDB。用同一个浏览器配置和端口启动可保留数据。端口冲突时请关闭另一个实例，或用 `python3 Game.py --port 24567` 指定固定端口。改用其他端口会切换到另一组存档。
