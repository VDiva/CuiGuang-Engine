# Windows 独立播放器

在完整编辑器中打开可信项目，按 **Ctrl+Shift+B** 进入「构建设置与导出」。选择启动场景，在项目的 `Assets` 之外选择输出目录，再点击「构建」。源码启动的编辑器会按需使用 .NET 10 SDK 发布播放器，发行包则使用随附的 `Player` 目录。

把新生成的 `Game-场景名/` **整个目录**交给玩家。入口是 `Game.exe`，请保留 `Game_Data/`、`cuiguang_native.dll`、`libvlc/` 和许可文件等实际生成的内容。启用[启动热更新](hot-update.md)时还需保留 `GameUpdate.json`。

## 游戏资源包

Windows 构建自动把启动快照、场景、资源路径和 GUID、脚本程序集及运行设置写入 `Game_Data/resources.cgdata`。每条记录使用独立的随机盐派生密钥，文件名和内容均用 AES-256-GCM 加密。播放器验证目录后按需解密 256 KiB 数据块，支持异步加载、视频定位和场景切换，无需在游戏目录或临时目录还原资源树。

项目脚本请用 `Resources.Load<T>`、`Resources.LoadAsync<T>` 或 `Resources.OpenStream` 访问资源。原有资源路径、短名和 GUID 继续有效。直接用 `System.IO.File` 打开游戏目录里的 `Assets/...` 将找不到文件。自行保存的存档、额外分发的自定义包和原生插件由项目管理。

构建会保留之前的输出目录。发布时请只使用新目录，旧目录中的散文件仍可读取。游戏名称、图标和平台运行库仍公开可见。离线播放器内置解密所需的材料，加密可以防止直接浏览和解压，无法阻止有意提取。服务端密钥、口令和私密配置应始终留在客户端之外。

## 项目设置

打开「编辑 → 项目设置」，也可以从构建窗口左侧进入。设置保存在 `ProjectSettings/Player.json`，请将它和所选图标一起提交到版本库。旧项目沿用原来的窗口、后台运行和日志行为。

| 页面 | 选项 | 使用方法 |
| --- | --- | --- |
| 玩家设置 | 游戏图标 | 选择或拖入 PNG、JPG 或 ICO。建议使用 1024 × 1024 的正方形 PNG，单边最多 4096 像素，文件不超过 16 MB。非方形图标等比居中。 |
| 玩家设置 | 产品名称、公司名称、版本号 | 生成 Windows 可执行文件的详细信息，产品名称留空时窗口标题跟随场景。 |
| 发布与运行 | 后台运行 | 默认开启。关闭后，单机游戏在窗口失焦时暂停，重新获得焦点后恢复。联机时继续处理游戏和网络消息。 |
| 发布与运行 | 单实例 | 默认关闭。开启时，同一 Windows 登录会话中按应用标识判重，留空则按安装目录判重。联机启动参数、服务器和自动检查可多开。 |
| 发布与运行 | 玩家日志 | 默认写入临时目录。关闭后仍保留服务器日志和自动检查的失败报告。 |
| 分辨率与显示 | 切换全屏 | 默认允许 F11 切换。关闭快捷键仍可设置全屏启动。 |
| 输入映射 | 动作名、键位、触屏文字 | 支持组合键、长按、双击和玩家改键。详见[输入和存档](player-options.md)。 |
| 音频混音 | 主音量、音乐、音效、语音 | 音频源可选择混音分组。详见[音量控制](player-options.md#音频混音)。 |

项目外的图标会在保存时复制到 `Assets/Icons/`，同名文件自动加编号。清除图标只解除引用。若图片已移动，请重新选择。完整构建会将 16、24、32、48、64、128 和 256 像素的图标写入 `Game.exe`。更改图标、可执行文件属性或单实例策略时需要重新分发完整包。热更新可以更换游戏数据和脚本，不能改写已安装的可执行文件。

## 脚本编译

Windows 使用 .NET 10 JIT，其他四个导出目标使用 .NET WebAssembly。引擎将 C# 编译为 `Scripts.dll` 并动态加载。后端随目标平台确定，当前没有 Unity IL2CPP 转译链或 Native AOT 发布管线。

- 「脚本宏定义」使用英文分号分隔，例如 `DEMO;LOCAL_SAVE`。项目脚本可以用 `#if DEMO` 选择分支。预览、生成的 IDE 工程、完整构建和增量包共用这些设置。
- 「开发构建」默认关闭。开启后定义 `DEBUG` 和 `DEVELOPMENT_BUILD`，关闭导出脚本优化并内嵌调试符号。调试信息可能包含源码路径，请在正式发布前确认已关闭。编辑器预览原有的调试能力不受影响。
- 只有需要指针等操作时才开启「不安全代码」。修改编译设置后重新编译脚本或重新进入运行模式。

### 代码混淆与 JSON

「项目设置 → 脚本编译 → 代码混淆」默认开启。Windows、Web、Linux、Android、iOS 正式构建及 Windows 增量包都会重命名项目 C# 脚本中符合条件的私有字段和方法。编辑器预览和开发构建保留原名。项目源码、第三方 DLL 和引擎运行库保持原样。此功能不加密字符串，也无法保证代码逻辑保密。

类型名、公开接口、属性、枚举值名、构造函数参数、带特性的字段和方法都会保留。场景脚本、动画回调和网络绑定仍能按原名查找。已有 JSON 和存档无需因混淆修改键名。比如 `[JsonPropertyName("player_name")]` 会继续读取和写入 `player_name`，用 `[JsonInclude]` 或引擎 `[Serialize]` 标记的私有字段也会保留原名。

如果项目通过外部配置、运行时拼接字符串或自定义序列化器按名字查找未标记的私有成员，请在对应字段、方法或整类上加 `[System.Reflection.Obfuscation(Exclude = true)]`。发布前用旧存档和场景做一次正式构建测试。

有成员改名时，项目的 `Library/BuildReports/ScriptSymbols/` 会按脚本 DLL 的 SHA-256 保存 JSON 符号表。在其中搜索报错里的 `_cg…` 即可查回声明。符号表不会随游戏或增量包发布。清理 Library 前，请单独备份线上版本的符号表。

## 运行与排查

播放器使用 Win32 窗口，默认通过 D3D11 和 DXGI 交换链直接显示场景、视频及 HUD。默认按 F11 切换全屏，Alt+F4 关闭，Esc 交给游戏脚本。项目设置中的渲染高度限制内部画面高度，窗口尺寸变化时保留宽高比。最小化时暂停音频和视频，联网游戏仍会处理网络消息。

| 启动参数 | 用途 |
| --- | --- |
| `--warp` | 使用软件渲染，内部画面最高 450 像素，用来排查显卡或驱动差异。 |
| `--check` | 隐藏窗口，加载实际场景及脚本，通常绘制 12 帧后退出。此模式不创建音效输出设备。 |
| `--check --net-local 1` | 在[联网示例](networking.md)中额外启动一个本机客户端，等待双人入房后截图。 |
| `--server --server-seconds 30` | 启动无窗口服务器，30 秒后结束。省略 `--server-seconds 30` 可持续运行。 |

在游戏目录内打开 PowerShell，运行一次自检。测试会执行项目代码，若项目启用了热更新也会检查更新。当前工作目录需可写。

```powershell
$process = Start-Process -FilePath ".\Game.exe" -WorkingDirectory $PWD.Path -ArgumentList "--check" -WindowStyle Hidden -Wait -PassThru
if ($process.ExitCode -ne 0) { throw "播放器检查失败，退出码 $($process.ExitCode)" }
Get-Content -LiteralPath ".\player-check.txt" -Encoding UTF8
```

`player.png` 是交换链截图，`player-check.txt` 记录设备名、三角形数、绘制次数、脚本数和实际渲染分辨率。失败时查看 `player-error.log` 及 `%TEMP%\CuiGuangPlayer-进程号.log`。服务器日志为 `%TEMP%\CuiGuangServer-进程号.log`。

## 使用托管插件

1. 将自编译的 .NET 10 兼容纯托管 DLL 及其托管依赖放在 `Assets/Plugins/`，允许子目录。在 `Assets/Scripts` 的脚本中引用插件公开的类型。
2. 按 F6 编译。插件按程序集名解析，文件名可以不同。相同程序集名对应不同内容时构建会报错，请只保留一个版本。隐藏目录、`Editor` 目录、文件链接和原生 DLL 不参与脚本引用。
3. 构建并运行游戏。插件随编译后的脚本一起嵌入 `Scripts.dll`，无需手动复制到游戏目录。变更插件后重新编译，热更新会将整个 `Scripts.dll` 作为一个文件校验、分发。

插件与游戏脚本在同一进程运行，请仅使用可信代码。自定义原生依赖需要单独分发。Steamworks 使用[专门的导出路径](steam.md)。

## 音频与视频

给对象添加 `AudioSourceComponent`，将 `File` 指向项目内的文件，例如 `Assets/Audio/Step.wav`。`PlayOnStart` 控制是否自动播放，`Loop` 控制循环，`Volume` 取 0 到 1。WAV、MP3、M4A、WMA 支持单声道或双声道，压缩格式的可用编码取决于本机解码器。请使用本地项目文件，避免目录链接或远程 URL。

默认按双声道播放。环境声可启用 `Spatial`，相机会作为监听点，声源位置跟随所属对象。默认从距离 1.5 开始衰减，距离 45 处静音，可用 `MinDistance` 和 `MaxDistance` 调整。移除组件或所属对象后，相应的空间声和循环声停止。编辑器预览和播放器使用相同的 44.1 kHz 混音器，最多同时播放 64 个声音。短 WAV 在会话内缓存，长音频按需读取。

`VideoPlayerComponent` 可以播放 `Assets` 下的视频、内存数据或可读取且可定位的流。下例在脚本中读取自定义资源包，需手动分发该资源包。`Play` 接管流并在停止、失败或更换视频时关闭它。

```csharp
var pack = new CuiGuang.Runtime.AssetPack("Assets.cgpack");
var video = GetComponent<VideoPlayerComponent>();
if (video != null)
    video.Play(pack.OpenStream("Assets/Movies/Intro.mp4"));
```

### 将视频显示在 UI 或模型上

在「视频播放器 → 目标渲染纹理」填入一个名称，例如 `LobbyTV`。播放器会把当前帧输出到这个通道，并停止直接覆盖游戏画面。纹理尺寸跟随视频帧，无需预先创建资源文件。

| 显示位置 | 设置 |
| --- | --- |
| UI 窗口或画布 | 创建「原始图像（RawImage）」，在「渲染纹理」中填入 `LobbyTV`。用 RectTransform 控制位置和大小，勾选「保持比例」可避免拉伸。 |
| 3D 场景中的屏幕 | 给带 UV 的模型添加「渲染 → 渲染纹理显示」，把「纹理通道名称」设为 `LobbyTV`，将「材质槽索引」设为屏幕所在的槽位（从 0 开始），按需调整亮度。 |
| 原有屏幕覆盖 | 清空「目标渲染纹理」，用播放器的 X、Y、宽度和高度百分比摆放画面。 |

同名的多个接收端共享视频帧。通道名区分大小写，首尾空白会被忽略。切换通道无需重播，暂停时保留当前帧。视频尚未出帧、被禁用或停止时，RawImage 显示原先设置的图像，无图时透明。模型恢复同名场景捕获或原材质。同时有多个视频输出到同名通道时，使用场景顺序中第一个启用且有画面的播放器。

脚本也可以在运行时切换显示位置。下例假设 `panel` 是原始图像对象，`monitor` 是已经添加渲染纹理显示组件的模型。

```csharp
video.TargetTexture = "LobbyTV";
panel.Get<HudComponent>()!.Widget!.RenderTexture = video.TargetTexture;
monitor.Get<CaptureDisplayComponent>()!.Channel = video.TargetTexture;
```

### 降低视频纹理开销

在 Windows 的 Studio 游戏视口和导出的 Player 中，建议用 H.264 编码的 MP4，并通过 `video.Play("Assets/Video/intro.mp4")` 播放。引擎会优先让 Windows Media Foundation 将新帧写入 D3D11 纹理，跳过引擎侧的 RV32 帧缓冲和逐帧 CPU 上传。音频和画面使用同一个播放时钟。是否启用硬件解码取决于系统、显卡驱动和片源。

这个路径支持项目内的 MP4、M4V、加密游戏包中的同类资源和带 `ftyp` 文件头的 MP4 字节数组。包内文件按需读取，无需解包到磁盘。引擎会先检查 `avc1` 视频轨道，优先处理 H.264 Baseline、Main 和 High（最高 Level 5.1）。其他编码配置和不兼容的设备会自动使用 LibVLC。直接传入 `Stream`、使用 WARP、经典编辑器或资源预览时仍使用 LibVLC。排查兼容性问题时，可在启动进程前设置环境变量 `CUIGUANG_VIDEO_BACKEND=vlc`。已有的 `CUIGUANG_VLC_HW=none` 会强制使用 LibVLC 软件解码。

如果 1080p 视频只在一个宽约 900 像素的窗口里播放，可以在「视频播放器 → 纹理最长边（像素）」填写 `960`，或在调用 `Play()` 前设置 `video.MaxTextureSize = 960`。默认值 `0` 保留原分辨率。设置非零值后，下次播放时按原比例缩小输出，不会放大小视频。多个接收端使用同一分辨率，按其中最大的显示区域选择上限。

| 16∶9 输出尺寸 | 每帧像素数据 | LibVLC 回退时每秒上传量（30 帧） |
| --- | ---: | ---: |
| 1920 × 1080 | 7.91 MiB | 237.3 MiB/s |
| 1280 × 720 | 3.52 MiB | 105.5 MiB/s |
| 960 × 540 | 1.98 MiB | 59.3 MiB/s |

上表按每像素 4 字节估算，不含内存对齐和驱动开销。Media Foundation 在写入目标纹理时缩放。LibVLC 在输出 RV32 帧时缩放。片源解码仍按原视频进行，缩放本身也消耗算力。`VideoWidth` 和 `VideoHeight` 仍报告片源尺寸。

在源码根目录运行 `dotnet run --project tests/VideoChecks -c Release -- --bench-video` 可测量纹理上传、8 个原始图像共享一帧和 2 万对象场景的耗时。该测试用合成帧隔离显示开销，不包含媒体解码。

运行 `dotnet run --project tests/VideoChecks -c Release -- --bench-mp4 "D:\clips\test.mp4"` 可测试实际解码和显示。测试将文件读入内存，静音播放最多 30 秒，报告首帧时间、帧数、进程 CPU 时间和引擎上传量。可用 `CUIGUANG_VIDEO_BACKEND=vlc` 对同一片源做对照。运行 `dotnet run --project tests/VideoChecks -c Release -- --gpu-video-only --require-gpu-video` 可验证暂停定位、循环和加密包播放，发生回退时测试会失败。

## 从源码验证导出

在源码根目录运行下列命令。第二条命令会创建临时项目，编译示例，嵌入插件，删除插件源文件，再运行导出的游戏并验证脚本执行结果及截图。第三条命令在内存中验证混音、空间声及暂停行为。

```powershell
dotnet publish src/CuiGuang.Player -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -o work/player-check
dotnet run --project tests/NetworkCompilerChecks -c Release -- --player work/player-check/CuiGuang.Player.exe
dotnet run --project tests/HudChecks -c Release
```
