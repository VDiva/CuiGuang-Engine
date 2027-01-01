# 淬光 iPhone 与 iPad 游戏

使用 macOS、Xcode 15 或更高版本和 iOS 模拟器。工程面向 iOS 15 及以上系统，使用 UIKit、WebKit 和 Network 框架，无第三方依赖。建议在近期系统和真机上确认 WebAssembly、WebGL 2 的兼容性及内存占用。

1. 保留导出目录中的 CuiGuangGame.xcodeproj、Game 与 wwwroot。wwwroot 是整体复制到应用包的文件夹引用，须包含 index.html、game-data.js、加密游戏包 game.cgdata、_framework/dotnet.js 及 _framework/dotnet.native*.wasm。
2. 打开 CuiGuangGame.xcodeproj，选择 CuiGuangGame 方案及一个 iPhone 或 iPad 模拟器，按 Command+R 启动。
3. 连接真机时，在 Signing & Capabilities 选中自己的开发团队，检查 Bundle Identifier 是否唯一。归档前检查 Game/Info.plist 的显示名称、Game/Assets.xcassets 中的图标、签名和版本。导出时版本号取开头的三段数字，不足三段补零，没有数字前缀时使用 1.0.0。

也可以在工程根目录用以下命令构建模拟器版本。

```sh
xcodebuild -project CuiGuangGame.xcodeproj -scheme CuiGuangGame \
  -configuration Debug -destination 'generic/platform=iOS Simulator' \
  -derivedDataPath .derivedData CODE_SIGNING_ALLOWED=NO build
```

应用使用 WKWebView 加载随包附带的网页。内置服务仅绑定 127.0.0.1 的临时端口，允许读取 wwwroot 中的普通文件，提供 JavaScript 模块和 WebAssembly 的 MIME 类型。WebView 的顶层导航限定为该地址。无需部署外部网站。SaveSlots 存档和玩家改键经主文档消息桥写入应用的 Application Support 目录，总计上限为 64 MiB，重新启动后不受端口变更影响。
