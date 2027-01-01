# 淬光 Studio 与 Rust 原生模块

Windows x64 发行包的入口是 `cuiguang-studio.exe`。场景编辑、层级和属性检查器使用 Rust 与 GPUI。默认在操作或场景变化时重绘，点「实时」后持续渲染。场景视口使用原生子窗口与 DXGI 翻转交换链，画面留在 GPU 上。窗口与渲染进程之间传递命令、场景信息和计数。

Rust Studio 可以浏览项目、挂载脚本、编辑字段、运行、暂停、单步和停止。选择「完整编辑器」进行工程转换、专用资源编辑和游戏导出。两个窗口独立工作。项目读写、C# 脚本、场景对象、D3D11 命令提交、完整编辑器与独立游戏窗口由 .NET 负责，发行包包含 Windows x64 所需的运行时。

下方基准对应渲染优化阶段，早于项目浏览器、检视面板和游戏预览改版。当前的材质与测试方法见[渲染说明](rendering.md)。

## 本机四轮对照

Ryzen 7 7840HS、Radeon 780M、驱动 32.0.21025.10016、.NET 8.0.28，Release、D3D11、4× MSAA。基线使用本次修改前工作区直接编译的程序集，包含当时尚未提交的功能。两版使用同一个 RenderBench 可执行文件，按旧新新旧的顺序重复两次。每项预热 32 帧再测 120 帧，表格取四轮均值或四轮 P95 的中位数。原始数据见 [render-benchmark.csv](render-benchmark.csv)。

下表单位为毫秒，越小越好。从提交开始计时，直到 GPU 完成并把 BGRA 图像复制到 CPU。每次只允许一帧在途，不受窗口刷新率限制。数值包含 CPU 提交和读回开销，不代表实际屏幕帧率或输入延迟。两个版本在相同相机轨迹、分辨率、光照、阴影和画质下运行。

| 场景 | 旧版均值 | 新版均值 | 耗时下降 | 旧版 P95 | 新版 P95 |
| --- | ---: | ---: | ---: | ---: | ---: |
| 云霞渡飞行，1080p | 7.04 | 6.35 | 9.8% | 7.82 | 7.09 |
| 移动山门，1080p | 7.51 | 6.84 | 8.9% | 8.23 | 7.54 |
| 屏幕空间反射与景深，1080p | 9.76 | 7.64 | 21.7% | 10.42 | 8.28 |
| 4096 个实例，移动一个物体，720p | 8.60 | 6.00 | 30.2% | 8.97 | 6.32 |
| 4096 个静态实例，720p | 5.95 | 4.72 | 20.6% | 6.48 | 5.00 |

动态实例场景的 CPU 提交中位时间从 3.62 降至 1.70 毫秒。小场景中的提交时间没有同等提升，山门拖动的 CPU 提交中位时间从 0.236 变为 0.242 毫秒。不同显卡、场景规模、电源模式及窗口遮挡会影响结果。

单独运行画面对比，每项抽取 9 帧，共 72,576,000 个像素。21 帧逐字节一致，合计 43 个像素的单通道绝对差为 1，透明度完全一致。再用新版的 Rust 和 C# 兼容后端分别截帧，45 帧均逐字节一致。截帧写盘与计时分开运行。比较限于这些测试场景和本机驱动。

## 真实窗口的连续操作

在 1920 × 1080 视口打开「云霞渡」「拾光试炼」「云霞渡」，源码构建和发行包各跑一遍这个序列。每次从 Rust 界面依次模拟右键转向和拖动物体，每项预热 30 帧、测量 180 帧。每收到一次渲染进程的 DXGI Present 成功回执才发送下一次操作。实测覆盖界面、通信、提交与呈现等待，未测量物理鼠标和显示器扫描延迟。当前窗口同步到 60 Hz。

| 操作 | 六轮帧率范围 | 六轮 P95 范围 | 超过 25 ms 的间隔数 |
| --- | ---: | ---: | ---: |
| 旋转相机 | 59.96～59.98 FPS | 17.15～17.94 ms | 0 / 1080 |
| 拖动物体 | 59.92～59.98 FPS | 17.53～17.90 ms | 0 / 1080 |

全部 2160 个间隔的平均值为 16.68 ms，最大值为 19.17 ms。[逐帧数据](viewport-benchmark.csv) 中的 Garden 与 LumenTrial 对应上述两个场景。此测试与上方不限制帧率的渲染对照使用不同路径，不能据此推算其他刷新率下的帧率。

完整编辑器沿用 WPF 位图回读，测试中仍会偶发卡顿。调试时一次 1080p 拖动降至 50.7 FPS，隐藏检查器时暂停数值刷新后，两次复测均为 60 FPS。另有一次 1080p 飞行降至 57.8 FPS，记录到 4 次 GPU 未就绪和刷新次数减少，增加一次非阻塞补读未挽回丢帧，已撤回。现在 `--check --motion` 分开记录刷新次数、位图锁竞争、GPU 未完成和队列占满次数。不能仅凭两轮结果认定已消除卡顿。

## 渲染与计算优化

- Rust 一次处理相机、近阴影、远阴影和距离 LOD。相机和光照视锥不变时，检查每个网格的变换、包围盒、距离和标志，复用未变化的结果。画外物体仍可投射阴影。采用单独的相机与光源剔除，参考 [Cocos Creator 场景剔除](https://github.com/cocos/cocos-engine/blob/v3.8.6/cocos/rendering/scene-culling.ts)。
- 阴影绘制按网格和 LOD 分组，每批最多 128 个实例。复用深度绘制命令，减少重复的缓冲区和纹理绑定。测试中的 260 个相同网格在两级阴影里从 520 次绘制减至 6 次，缓存命中为 0 次。思路参考 [Unity GPU 实例化](https://docs.unity3d.com/6000.0/Documentation/Manual/GPUInstancing.html) 和 [UE5 网格绘制管线](https://dev.epicgames.com/documentation/en-us/unreal-engine/mesh-drawing-pipeline-in-unreal-engine)。
- 多重采样时把原来每次读取的第一个深度样本提取到单独的 R32 纹理，供环境光遮蔽、反射和景深复用。每个 1080p 多重采样视口增加约 7.9 MiB 显存。天空着色器跳过对当前像素没有贡献的云层或山脊。
- Rust 还处理大网格射线拾取、动画蒙皮和碰撞初筛。48 个三角形以内的网格及少于 32 个碰撞体的场景保留本地 C# 短路径。静止动画可复用顶点和网格。活动动画为了兼容并发快照仍分配新顶点缓冲，下面的 6 万顶点测试约为每步 2.89 MB。
- Rust 层级面板只在加载和折叠时重建列表，提取当前可见行。「拾光试炼」含 246 个对象，测试窗口中一次最多请求 23 行。
- 完整编辑器的场景视口保留异步双缓冲。实测把共享表面接到 WPF 场景视口后，1080p 飞行出现 18～27 FPS 的回退，已撤回该实验。游戏视口原有的独立线程直显仍可手动开启。

## 分开测量 CPU 模拟

同一版代码中切换 Rust 与 C# 后端，三轮交叉，每轮预热 100 次、计时 240 次。下表列出各轮中位耗时的中位数，不含渲染。物理测试中 Rust 三轮中位耗时为 0.73～1.68 毫秒，波动大于动画测试。

| 工作量 | C# 兼容路径 | Rust 路径 |
| --- | ---: | ---: |
| 4096 个静态碰撞体与 256 个移动刚体 | 2.879 ms | 0.968 ms |
| 3 万个蒙皮顶点与 3 万个刚性顶点 | 1.091 ms | 0.677 ms |

## 当前版本的模拟与渲染检查

- 场景更新时，32 个及以上的活跃导航代理共享水平空间网格。代理按当前位置查找可能影响避障的邻居，仍按场景顺序计算转向。父级变换也会更新网格。过大的查询范围、高密度人群或频繁改变成员的场景可以回退到顺序扫描。运行 `SimulationBench --crowd` 可比较稀疏与拥挤队列，计时不含初次规划和周期性重规划。
- 单个静态基础碰撞体可复用形状检查结果，保留与物理后端的姿态同步。复合体、触发器与网格走完整检查。二维地形在每个模拟步内共用同一张瓦片地图的缩放和方向，每段仍保留独立的碰撞范围。运行默认的 `SimulationBench` 测量游戏模拟步，附加 `--frame` 可测量层级、二维物理和粒子。
- 普通不透明网格按紧凑索引排序，同一帧中满足条件的重复实例共用材质准备结果，保留各自的变换和颜色。运行 `RenderBench --instances` 比较合批与独立绘制的像素输出。游戏窗口的可选 GPU 时间预算见[动态分辨率](render-quality.md#按-gpu-负载自动调节)。

## 构建与复测

原生库位于 `src/CuiGuang.Native`，大型网格蒙皮与可见性分类复用 Rayon 工作线程。Windows x64 下，由 .NET 构建脚本使用 rustup 的 Cargo 编译并复制 `cuiguang_native.dll`。C# 通过 C ABI 同步借用数组。DLL 缺失或 ABI 版本不符时回退，状态栏和 F8 性能面板可查看当前后端。导出游戏时需保留同目录的 DLL。完整 Rust 发行包可用 `.\publish.ps1 -Rust` 生成。

Rust 场景编辑器另需 GPUI 构建工具，详见仓库 `src/CuiGuang.StudioRust/README.md`。本机选用 stable-x86_64-pc-windows-gnu 工具链，已有 MSVC 工具链和 Windows SDK 的环境也可使用相应 Cargo。非标准 Cargo 路径可通过 MSBuild 的 NativeCargo 和 BuildRust 参数指定。

```powershell
dotnet build CuiGuangEngine.sln -c Release
dotnet run -c Release --project tests/CuiGuang.Tests -- --require-rust
dotnet run -c Release --project tests/RenderBench -- --profiles --require-rust
dotnet run -c Release --project tests/RenderBench -- --require-rust
dotnet run -c Release --project tests/SimulationBench -- --require-native
dotnet run -c Release --project tests/SimulationBench -- --require-native --crowd
dotnet run -c Release --project tests/SimulationBench -- --require-native --frame
dotnet run -c Release --project src/CuiGuang.Editor -- --check --motion
.\启动.cmd --rust --check-motion work\motion-garden-01
.\启动.cmd --rust --check-motion work\motion-sample-01 "Samples\LumenTrial\Assets\Scenes\拾光试炼.cgs"
```

若要单独评估 Rust 计算模块，将环境变量 `CUIGUANG_MANAGED` 设为 `1` 并去掉要求原生库的参数。此方式保留新版的阴影实例化和着色器优化，不能用于还原整套旧版。

逐像素复测时，在两个版本上使用相同的 RenderBench 驱动，各运行一次 `--captures --dump <目录>`，分别保存到独立的空目录。然后执行下列命令。驱动会报告不同像素数、最大通道差、均方根误差和透明度差。

```powershell
dotnet run -c Release --project tests/RenderBench -- --compare work/before-frames work/after-frames
```
