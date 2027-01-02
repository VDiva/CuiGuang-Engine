# 场景更新和构建性能核查

- [实例局部变换](instance-optimization.md)介绍固定相机下的可见性、排序和阴影复用条件。
- [导航](navigation-optimization.md)介绍开阔场景与道具混排的邻居查询。
- [图集](atlas-optimization.md)介绍项目首次按短名预读多张图片时的并发限制。

## GPU 后处理和读回

在支持硬件 D3D11 的 Windows 环境中，使用同一相机轨迹分别测试基础画面、屏幕空间反射、景深、两者叠加。默认基准不启用这组额外的查询。

```powershell
dotnet run --project tests/RenderBench -c Release -- --post-timings --dump work/post-stages
dotnet run --project tests/RenderBench -c Release -- --instance-timings --dump work/instance-stages
```

每场预热 32 帧，记录 120 帧。输出目录按场景保存末帧 BGRA 及计时 CSV。GPU 数据通过帧号匹配，尚未完成的时间戳留空。计算分位数前先过滤空值，避免当成零耗时。

- `postMs`、`shadowMs` 和 `geometryMs` 是各段 GPU 时间，`gpuMs` 包括其他绘制阶段。
- `submitMs` 包含 CPU 提交到刷新指令队列的耗时。`waitMs` 测到最后一次非阻塞读取失败后的轮询结束。`mapCopyMs` 包含最后一次映射、复制和少量计时开销。GPU 执行与 CPU 工作会重叠，不能将两者直接相加。
- 每次仅允许一帧在途，`totalMs` 为从开始提交到取得完整像素的墙钟耗时。编辑器可异步显示最新就绪帧，交互帧率要另测。

建模工作台的异步预览只在可写位图成功锁定后尝试取帧，直接向实际步长的 BGRA 后缓冲区写入，释放锁后再显示。缩放时保留旧画面，直到新尺寸的第一张完整图片到达。PNG 和 MCP 截图仍等待当前姿态的正确画面。运行 StudioBridge 的 `--check-model-studio` 可核对异步刷新、透明度与同步捕获。

## 两套发行库逐帧对照

Windows 上准备两份接口兼容的 Studio，在源码根目录运行以下示例。两个输入均为发行目录中的 `bridge` 文件夹。命令只向新结果目录写入报告，请为每次复测使用不同的名称。

```powershell
dotnet run --project tests/RenderBench -c Release -- --pair D:/before/bridge D:/after/bridge work/paired-a
dotnet run --project tests/RenderBench -c Release -- --pair D:/after/bridge D:/before/bridge work/paired-b SSR DoF SSR+DoF
dotnet run --project tests/RenderBench -c Release -- --pair D:/before/bridge D:/after/bridge work/paired-c --wait-gpu Instances StaticInstances
```

不指定场景时运行 Fly、Drag、SSR+DoF、Instances 和 StaticInstances。还可以单独指定 SSR 或 DoF。每个场景两版各预热 32 帧、测量 120 帧。输入目录必须包含 Core、Rendering 和原生 Rust 库，使用同一份 RenderBench、Demos、Gameplay 和图形依赖。每版在独立的程序集加载上下文创建硬件渲染器。按帧交替先后，同一帧的相机和物件由同一个场景生成器驱动。两套渲染器轮换有额外开销，结果适用于版本对照。

默认持续轮询，以便沿用原有计时基线。做画面核对时，在输出目录后、场景名前加 `--wait-gpu` 可减少忙等。两版渲染器都需要提供 `TryNotifyReadback`。首次读取未就绪时，等待一次 GPU 完成通知，再在原线程验证并读取。通知不可用或 50 毫秒内未唤醒时恢复轮询，仍受原有 10 秒超时限制。通知有分配和线程调度开销，对比耗时时应保持相同模式。

- `inputs.txt` 记录等待方式、六个库文件的路径和 SHA-256、显卡、MSAA 和分辨率。两版的图形设置须一致。
- `cost.csv` 按场景记录正式帧对照循环的墙钟时间、进程 CPU 时间（均为毫秒）、进程托管分配字节、两版各自读取未就绪的次数、通知唤醒数及降级数。进程用量包含两套渲染器、逐字节比对和后台线程，不含预热、设备创建和写报告。多核下 CPU 时间可能超过墙钟时间。
- `samples.csv` 包含正式帧明细。`first` 为 0 表示第一个目录先画，1 表示第二个目录先画。旧版和新版列分别对应第一个和第二个目录。手动交换输入时要相应交换列含义。
- `summary.csv` 按场景输出 CPU 提交、等待、成功读回、总耗时和 GPU 后处理时间，单位为毫秒。P50 与 P95 使用向上取整的样本排名。GPU 后处理只统计两版都已返回时间戳的帧，没有成对数据时不输出这一项。
- 单帧的 `total` 等于 `submit`、`wait` 和 `ready` 之和。等待包含提交结束后到最后一次读取尝试之间的轮询、线程自旋和调度时间。`ready` 包含最后一次读取的映射、像素复制和解映射。`samples.csv` 中的 `oldMisses` 和 `newMisses` 是未成功读取的次数，首次就绪时为零。轮询频率会影响次数。不要把各阶段的 P95 相加，也不要再把并行执行的 GPU 时间加到总耗时里。
- 此基准一次只等一帧，包含 CPU 读回。Studio 主视口和播放器通常直接呈现 GPU 画面。需要同步输出 BGRA 像素时可调用 `Renderer.RenderInto(scene, frame, destination, stride)`，按输出分辨率预留至少 `(height - 1) * stride + width * 4` 字节。每行间距以字节计，行尾填充保持原值。成功绘制会取代待显示帧，渲染器不会持有目标缓冲区。交互预览可继续使用 `TrySubmit` 和 `TryReadLatest`。
- 每一帧都逐字节比较，包括预热。首个不匹配会返回非零退出码，报告场景、帧号、像素坐标、BGRA 通道与新旧通道值。负帧号代表预热。只有所有场景都一致才写入 `passed.txt`。有意修改画面时，可用原有的 `--captures` 和 `--compare` 检查差异大小。

## 着色器撤销和重做

每个缓存键保留当前文件和至多一个 `.bin.previous`。首次编译或修改为全新内容仍需编译。仅在当前文件未命中时读取上一版，同样核对输入指纹、长度和字节码摘要。恢复上一版后通过文件替换将其置为当前版本。两种配置间切换可以复用，第三种内容会挤掉较旧的一版。若缓存文件不可读或历史版本损坏，则按需重新编译。目录中额外占用的空间取决于改过的变体及其大小。

```powershell
./tools/Test-ShaderCache.ps1 -CacheDirectory src/CuiGuang.Rendering/obj/shader-cache -CheckHistory
```

该命令先执行原有的并发修复测试，再在临时副本中改变缩放着色器，核对修改、撤销和重做的整库哈希，最后翻转历史记录中的一个字节，验证会重新编译该变体。可省略种子缓存路径进行空缓存测试。
