# 跨平台导出与验证

在 Studio 或经典编辑器中打开可信的 `.cgproject`，按 Ctrl+Shift+B，选择启动场景、输出目录和目标平台。选择「当前场景」会打包当前快照。其他选项读取磁盘中保存的场景。重复构建会生成另一个目录。

| 目标 | 产物 | 启动或后续构建 |
| --- | --- | --- |
| Windows | x64 独立播放器和项目数据 | 运行 Game.exe。支持独立更新包和「构建并运行」。 |
| Web | index.html、player.js、_framework 和 game.zip | 用 HTTP 服务托管整个目录，确保 .wasm 使用 application/wasm，.js 使用 text/javascript。开发时可以在导出目录运行 `python -m http.server 8000 --bind 127.0.0.1`，浏览器打开 [本机预览](http://127.0.0.1:8000/)。 |
| Linux | Game.py、run.sh 和 wwwroot | 桌面需要 Python 3.9+ 和带 WebGL 2 的浏览器。运行 `python3 Game.py --check` 自检，运行 `sh run.sh` 启动。 |
| Android | 内置游戏的 Gradle 工程 | 用 Android Studio 打开导出目录，使用 JDK 17、Gradle 8.9 和 Android SDK 35 构建。确认应用 ID，发布版需签名。 |
| iOS | CuiGuangGame.xcodeproj、Swift 源码和 wwwroot | 在 Mac 上用 Xcode 打开工程，设置团队，确认 Bundle ID，选择模拟器或已连接的设备进行构建。 |

Linux、Android 和 iOS 的输出目录内含各自的 README。保留整个 wwwroot 和 _framework。Android 和 iOS 交付的是可编译工程，应用商店签名由发布者负责。

## 图标和应用信息

从「编辑 → 项目设置 → 玩家设置」选择图标，填写产品名称和版本号。在「发布与运行」填写应用标识和构建号。应用标识建议使用 `com.studio.game` 这样的反向域名，每段以英文字母开头，只使用英文字母和数字。留空时移动端仍使用模板标识 `com.cuiguang.game`。发行前换成自己的标识，并在后续发布时递增构建号。

- Web 使用产品名作为页面标题，留空时采用场景名。选定的图标生成 256 像素的 `icon.png`。
- Linux 的 `python3 Game.py --install-shortcut` 从 `game.json` 读取名称和标识，使用 `wwwroot/icon.png` 添加应用菜单快捷方式。
- Android 的 Gradle 工程从根目录 `game.json` 读取应用 ID、版本名和构建号。显示名在 `app/src/main/res/values/game.xml`，图标按 mdpi 至 xxxhdpi 五档生成。
- iOS 导出的 Xcode 工程包含应用标识、构建号和显示名。营销版本取版本号开头的至多三段数字，不足补零，无法识别时使用 1.0.0。AppIcon 使用 1024 像素 RGB 图片，透明区域填黑，建议用不透明的方形源图。

四个目标共用[脚本编译设置](player.md#脚本编译)。窗口、F11、单实例、后台运行和玩家日志开关仅控制 Windows 播放器。

## 命令行

Rust 发行包的 bridge 目录提供以下命令。传入项目时遵循项目设置中的启动场景，编译游戏脚本，并检查启用脚本能否在所有待导出的场景和预制体中解析。根目录和嵌套目录下名为 Editor 的文件夹不包含在游戏中。独立场景不编译项目脚本。

```powershell
.\bridge\CuiGuang.StudioBridge.exe --export-game .\classic\Samples\LumenTrial\LumenTrial.cgproject Web .\Games
```

可将 Web 替换为 Windows、Linux、Android 或 iOS。成功时返回 JSON 字段 ok 和 path。若在源码树中运行，桥接程序会调用本机 .NET 10 SDK 发布 WebPlayer，首次运行需要还原 browser-wasm 运行时包。发行包随附已发布的播放器模板。

## 运行范围

- 四个便携目标运行同一套 .NET WebAssembly 游戏逻辑。播放器解包 game.zip，读取场景、项目设置、资源和 Scripts.dll，运行 PlaySession。支持键鼠、滚轮、标准浏览器手柄、触屏摇杆和自定义动作按钮。请随播放器分发 controls.js 和 saves.js。
- [输入、混音和存档](player-options.md)共用项目设置。SaveSlots 存档和个人改键在 Web、Linux、Android 使用 IndexedDB，iOS 使用应用的本地目录。
- WebGL 2 绘制网格、顶点色、底色贴图、图集精灵和瓦片。Canvas 绘制 2D 工程、粒子和基础文本、按钮。浏览器可能要求第一次点击后才允许播放声音。
- 此版本使用简化的光照、材质和 UI。Windows 的 D3D11 阴影、后处理、GPU 分析、LibVLC、原生插件及 Steam 客户端功能没有移植到 Web 播放器。浏览器有网络、线程和文件系统限制，依赖系统 DLL、原始套接字或持久本地文件的脚本需要适配。直接写入 Web 虚拟文件系统的普通文件会在刷新时清空。
- 浏览器启动时会把压缩包和解压数据读入内存。移动端应在目标设备验证首屏耗时、纹理格式、内存上限、横竖屏、后台恢复及触控操作。
