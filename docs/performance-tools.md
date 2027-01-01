# 场景性能体检与回归测试

想找到场景里最值得改的对象，先打开「窗口 → 场景性能体检」。想知道刚才为什么卡，按 F8 抓取连续帧。想知道代码改动后变快还是变慢，用同一台机器跑两次性能脚本。

## 定位场景里的开销

停止游戏后，从「窗口」菜单或 F8 的「场景体检」进入。按类别列出当前激活对象中开销靠前的十项，点击「定位」选择对象。在场景视口中还会对焦。修改后点「重新检查」更新结果。

- **几何和材质** 显示源三角形、子网格数量和 LOD。对于未添加 LOD、没有动画器和水流组件且单个网格至少有 300 个三角形的候选对象，可点「添加 LOD」。默认距离为 20 和 55 米。检查远处轮廓和阴影后再保存，Ctrl+Z 可撤销。对象或场景版本已变化时需重新检查。
- **贴图和合批** 按数据引用去重估算贴图存储，标出重复使用同一网格但部分材质、贴图或采样设置不同的情况。多个对象共用一张图时，各行大小相加会重复计数。最终绘制、上传和显存占用请看 F8。
- **动画、粒子和阴影** 检查姿态是否允许降频、基础发射器的稳态粒子数量和局部灯申请的阴影面数。点光需要六面，聚光灯需要一面。实际可见面和更新时间取决于镜头、物体移动和灯光筛选。

在源码目录用 PowerShell 离线读取一个已保存的场景，不打开工程或运行其中的脚本。将下方示例路径换成待查文件。

~~~powershell
dotnet run --project src/CuiGuang.StudioBridge -c Release -- --scene-performance .\Assets\Level.cgs
.\CuiGuang.exe --scene-performance .\Assets\Level.cgs | ConvertFrom-Json
~~~

## 抓一次卡顿

1. 打开 F8，点击「预算」选目标帧间隔。默认 25 ms，可切到 60、90、120 或 30 FPS。先等场景稳定，再点「自动抓慢帧」并重复操作。采集窗口每半秒更新，最多 120 帧。捕获到超预算帧和至少四个后续样本时会锁定一次，游戏继续运行。手动选帧会取消等待。
2. 选中红色柱，先读最长 CPU 阶段，再看分项。编辑命令包括 Bridge 处理与回复序列化，未归类时间可包含管道等待和调度。GC 是相邻呈现间的进程级回收次数。辅助视口使用 CPU 计时，副相机捕获使用 GPU 时间戳。时间戳可能在后续帧才能取得。
3. 寻路项显示次数、时间和展开节点数。布局项统计实际重排。蓝图项统计节点执行和最慢的一次执行。悬停被截断的行可查看完整内容。这些细项属于已有模拟阶段。GPU 和 CPU 可以并行，避免把所有时间相加。
4. 保存一份 `.cgprofile`，修改后点「对比快照」选择它。数值为当前窗口减去基准。正的耗时差表示当前更慢。场景名称、设备、视图、分辨率、管线或档位不同会提示，旧记录可能缺少配置。请尽量保持镜头、垂直同步和负载一致。
5. 「导出 CSV」保留 16 列。「详细 CSV」提供 47 列，含模拟分配、命令、GC、回调积压、寻路、布局、蓝图、姿态与实例上传、阴影、图集和 GPU 细项。无模拟步或 GPU 时间戳未就绪时，相应可选字段留空。旧快照中缺少的新增计数按零读取。

内存概况采自窗口末端。托管内存、资源缓存、WAV、解码图集、GPU 网格、贴图和渲染目标的统计范围可能重叠，不能直接相加。它们也不覆盖整个进程或驱动的所有内存。

## 控制资源更新开销

若资源异步完成后积压回调，可在游戏会话启动后按需调用 `CuiGuang.Runtime.Resources.SetCallbackBudget(maxCallbacks: 8, maxMilliseconds: 1.5)`。每步达到任一上限后推迟其余回调，已开始的回调会执行完。此设置也会影响延迟初始化，可能推迟资源可用的时间。默认两项均为零，调用 `SetCallbackBudget()` 可恢复默认。同步加载和 GPU 首次上传不受此设置约束。

构建前的发布检查会列出静态引用体积和内容相同的文件组。只对同大小的候选文件读取内容计算摘要。多余副本按原始文件体积估算。合并前请核对导入设置、脚本路径和资源标识。检查不会删除文件。

## 性能回归

在 Windows 源码根目录运行，需要 .NET 10 SDK 和 Rust。加上 `-IncludeGpu` 可在两次运行中都加入 D3D11 绘制、提交和读回。先关掉高负载后台任务，固定电源模式与设备。

~~~powershell
.\tools\Measure-Performance.ps1 -Rounds 3 -OutputDirectory work\before
.\tools\Measure-Performance.ps1 -Rounds 3 -Baseline work\before\summary.json -FailOnRegression
~~~

每轮覆盖四组人群、三组千行界面、五组层级与物理粒子、四种撤销规模。每个输出目录包含各轮日志和汇总 `summary.json`。脚本对各轮指标取中位数，保留每轮值。人群的 `replan_ms` 取发生重规划的完整模拟步中位耗时。撤销测量止于 Bridge 生成回复。渲染的 `readback_p95_ms` 包含读回，`submit_p95_ms` 仅计提交。

默认阈值为基准值乘 1.2 再加 0.25 毫秒或 256 字节。可改 `-RegressionPercent` 和 `-SlackMs`。只有指定 `-FailOnRegression` 才因超阈值返回失败。脚本会拒绝设备、后端或测试项目不一致的基准。不同工作树可用 `-ArtifactsPath` 各自隔离构建。已有 Release 输出时用 `-NoBuild` 跳过构建。性能测试与 `tools/Test-Engine.ps1 -Rust` 功能检查分开。

## 着色器迭代

构建先检查整库输入。需要重建时，按展开后的源码、入口、目标、编译参数和编译器内容复用中间目录 `shader-cache` 中的变体。损坏的记录只重编相关变体。首次构建仍须预编译，发布包继续携带完整着色器库。

~~~powershell
.\tools\Test-ShaderCache.ps1 -SeedCache .\src\CuiGuang.Rendering\obj\shader-cache -ExpectedLibrary .\src\CuiGuang.Rendering\obj\Release\net10.0\shaders.bin
~~~

另见[编辑器实测](editor-optimization.md)、[寻路和界面](runtime-optimization.md)、[渲染与缓存](render-optimization.md)及[帧快照工作流](debug-workflow.md)。
