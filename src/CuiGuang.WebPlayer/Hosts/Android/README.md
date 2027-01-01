# 淬光 Android 游戏

这是可由 Android Studio 打开的 Gradle 应用工程。需要 JDK 17、Gradle 8.9、Android SDK Platform 35 和 Android SDK Build Tools 35。首次同步需访问 Google Maven 和 Maven Central。设备需 Android 8.0 或更新版本，使用支持 WebAssembly 和 WebGL 2 的新版 Android System WebView。

保留工程根目录的 game.json 和 wwwroot，与 app 目录平级。Gradle 从 game.json 读取应用 ID、版本号和构建号，将 wwwroot 中的 index.html、game-data.js、加密游戏包 game.cgdata 及整个 _framework 打入 APK。

1. 将 ANDROID_HOME 指向 Android SDK 或在 Android Studio 中指定 SDK 路径。确认 **gradle --version** 使用 JDK 17 和 Gradle 8.9。
2. 在包含 settings.gradle 的目录执行 **gradle :app:assembleDebug**。若需要项目自带的启动脚本，可先执行 **gradle wrapper --gradle-version 8.9**，后续改用 gradlew。
3. 连接已授权的调试设备，执行 **adb install -r app/build/outputs/apk/debug/app-debug.apk**。也可以用 Android Studio 打开目录并运行 app。
4. 发布前确认 game.json 中的 applicationId 为自己的唯一标识，每次发布都要递增 versionCode。检查 app/src/main/res/values/game.xml 中的名称和 mipmap 目录中的图标，再用自己的密钥签名。可在引擎的「项目设置」中统一修改后重新导出。

播放器通过 WebViewAssetLoader 在应用内提供本地 HTTPS 来源，不需要部署网站。模板未申请网络权限，默认只分发本地游戏。若出现启动错误，请检查 APK 的 assets/_framework 目录是否完整，并确认 WebView 版本与设备的图形支持。
