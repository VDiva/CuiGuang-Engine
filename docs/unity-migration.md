# 从 Unity 2022.3 迁入淬光 Studio

## 打开与运行

- 解压 Windows x64 包，运行根目录的 `cuiguang-studio.exe`。如果要体验完整游戏，打开 `classic/Samples/LumenTrial/LumenTrial.cgproject`，按 Ctrl+P。WASD 移动，空格跳跃，Esc 停止。
- 要读一个场景，在 Rust 界面按 Ctrl+O 选择 Unity 文本格式的 `.unity` 或 `.prefab`。视口显示转换结果，控制台显示提示，按 Ctrl+S 另存为 `.cgs`。要保留整个项目的资源关联，请选择「完整编辑器 → 项目 → 导入 Unity 工程副本」。
- 选中含 Assets 和 ProjectSettings 的 Unity 工程根目录，在原目录之外创建副本。转换过程只读取源工程，在目标目录生成项目、资源、适配脚本和 `UnityImport.json`。报告按源文件列出转换对象数、目标路径和需要复查的属性。
- 在 Studio 打开副本的 `.cgproject`。双击项目面板中的场景切换，双击脚本打开源码。把脚本拖到层级对象上，或选中目标对象后右键脚本选「挂载到选中对象」。明确打开项目后，运行和导出会编译项目脚本。请仅对可信项目使用这些功能。
- 完整编辑器中的「项目 → 框架控制台」可搜索资源地址和 GUID，双击定位文件，右键复制地址。可在这里打开配置表、检查资源成本、生成资源基线和增量包、导出游戏。完整编辑器和 Rust Studio 各自持有场景副本，切换前先保存。

## 常用动作

布局沿用层级、场景与游戏、检视面板、项目和控制台的分工。操作对照了 Unity 2022.3 的[场景导航](https://docs.unity3d.com/2022.3/Documentation/Manual/SceneViewNavigation.html)和[项目窗口](https://docs.unity3d.com/2022.3/Documentation/Manual/ProjectView.html)。[完整快捷键](../src/CuiGuang.StudioRust/README.md)另列面板和组件操作。

| 目的 | Rust Studio |
| --- | --- |
| 观察与定位 | F 聚焦，Alt + 左键环绕，中键平移，右键 + WASDQE 飞行 |
| 修改变换 | Q 平移视图，W 移动，E 旋转，R 缩放，Ctrl 拖动吸附 |
| 调整层级 | 拖动到父对象，F2 改名，Ctrl+D 复制，Ctrl+Z 撤销 |
| 运行与调试 | Ctrl+P 启停，Ctrl+Shift+P 暂停或继续，Ctrl+Alt+P 单步 |
| 调整脚本 | 在检视面板修改公开字段或带 `[SerializeField]` 的字段，Ctrl+S 保存 |

## 工程转换

命令行可在解压目录中执行以下命令，第二个路径必须尚未存在。退出码 0 表示转换流程完成，1 表示工程或输出路径等初始化错误，2 表示部分资源失败。格式差异会另记在报告的 Notes 中。

```powershell
.\classic\CuiGuang.Editor.exe --convert-unity "D:\UnityProjects\Game" "D:\Converted\Game"
```

场景读取器以 Unity 的[文本序列化格式](https://docs.unity3d.com/2022.3/Documentation/Manual/FormatDescription.html)和[类型编号](https://docs.unity3d.com/2022.3/Documentation/Manual/ClassIDReference.html)为依据。保留能唯一定位的 GUID，使用 fileID 关联组件、父节点和预制体实例。坐标转换会翻转 Z，旋转按四元数转换。预制体展开为可编辑对象，应用名称、启用状态、标签、层、局部位置、旋转与缩放覆盖。复杂布局、渲染效果与自定义组件应以转换报告和运行结果为准。

脚本使用淬光的 [C# 兼容层](compatibility.md)，执行顺序对照了 Unity 的[生命周期说明](https://docs.unity3d.com/2022.3/Documentation/Manual/ExecutionOrder.html)。转换器不会编译原 Unity 项目、复制 DLL 或安装第三方插件。脚本绑定和简单字段尽量保留，通用业务脚本仍需以兼容源码加入副本。

## UnityFrameWork

转换器会把原工程 `Assets/FrameWork/Xlsx` 或 `Assets/Xlsx` 下的工作簿复制到新项目的 `Assets/Xlsx`。后续修改副本即可[自动生成代码和运行时数据](framework.md#excel-自动转换)。

原工程的 Boot 用于初始化，本身没有可游玩的三维场景。生成的入口加载本地配置和表格，实例化 UiRoot，验证 UI 摄像机并设置启动标志。Test 演示用 `nameof(Xlsx_Test_Key.Test)` 查询 Test 表。框架的接口、资源生命周期和示例见 [FrameWork](framework.md)。

TestVideo 中的自定义播放器转换为视频组件。可在 File 字段设置项目内的 `Assets/StreamingAssets/intro.mp4`，用完整编辑器或独立播放器预览。实际播放能力取决于 Windows 解码器。工程外的绝对路径和远程视频不会作为播放源导入。

配置副本中的服务器设置不会触发连接。游戏导出和资源包覆盖整个 `Assets/` 下的[运行时资源](framework.md#资源表格和预制体)，包括未引用的 JSON、文本和音视频。分发前请将敏感配置移出 `Assets`，仅供编辑器使用的资源放入 `Editor` 子目录。增量包按基线在新目录重建并校验资源，不会连接原来的发布系统。

## 验证

Windows x64 发行版在 Radeon 780M 上使用 1920 × 1080 视口和 60 Hz 刷新。每个操作预热 30 帧，记录 180 次相邻呈现回执的间隔，包含界面处理、进程通信、渲染和呈现等待。详见[逐帧数据](studio-workflow.csv)。这些数据只代表此次窗口测试，不是显卡无帧率上限的吞吐量。

| 轮次 | 旋转视角 FPS | 旋转 P95 | 拖动物体 FPS | 拖动 P95 | 超过 25 ms |
| --- | ---: | ---: | ---: | ---: | ---: |
| 云霞渡 1 | 59.96 | 17.58 ms | 59.98 | 18.26 ms | 0 / 360 |
| 拾光试炼 | 59.97 | 18.10 ms | 59.98 | 17.80 ms | 0 / 360 |
| 云霞渡 2 | 59.97 | 17.13 ms | 59.95 | 18.04 ms | 0 / 360 |

源码根目录可运行以下检查。第二个命令在 work 中创建临时副本，覆盖表格查询、UI 摄像机、导出资源和增量包重建。第三个命令在指定的新目录内执行视口、脚本检视、运行与撤销操作。

```powershell
dotnet build CuiGuangEngine.sln -c Release
dotnet run -c Release --project tests/MigrationChecks -- "D:\UnityProjects\UnityFrameWork"
.\启动.cmd --rust --check-editor work\studio-regression-01
```
