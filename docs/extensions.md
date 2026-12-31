# 淬光引擎扩展工具

双击运行包中的 `CuiGuang.Editor.exe`，或在源码根目录运行 `.\启动.cmd --classic` 打开完整编辑器。用「扩展 → 打开松风谷示例」编辑山谷，或「扩展 → 打开守灯人示例」玩一局有对话、战斗、任务和存档的冒险。按 Ctrl+P 运行，Esc 退出预览。

## 检查项目

「扩展 → 项目体检与资源引用」异步读取当前场景的快照、项目索引中的其他场景、预制体和材质。当前场景使用尚未保存的编辑内容。检查过程不运行项目脚本，不修复或删除文件。

- 在「资源与对象引用」搜索资源路径或对象名。选中一条结果后点「反查目标」查看使用位置。双击当前场景的记录可聚焦对象，其他文档中的文件引用可打开资源目录。
- 模型、材质或预制体失联时，已有场景通常保留内嵌数据。缺失的音频和脚本可能阻止构建。按类名绑定的脚本还需通过 F6 验证。引用到动态对象时可能出现预期内的警告。
- 「重复文件」先按文件大小分组，再按内容摘要寻找相同文件。删除前先核实两者的引用，项目可能需要不同的 GUID。检查只覆盖已登记资源和内置引用字段，无法分析脚本运行时拼接的路径。

## 录制和回放

1. 先保存场景，停止游戏。在「扩展」选「从头录制游戏输入」。点击游戏视口后正常游玩。
2. 按 Esc 结束，选择「保存上次录制」。编辑器内存只保留上一次录制，退出前请保存。
3. 重新打开同一场景，选择「打开输入回放」。场景内容不一致时会拒绝播放。结束后自动返回编辑状态。

`.cgr` 保存每步时长、按键、鼠标按钮和坐标、HUD 按钮操作。上限为 216000 帧、64 MiB。回放沿用当前脚本，独立临时目录隔离守灯人的回放存档。若依赖既有存档、随机数、联网、热重载或外部数据，结果可能与录制不同。仅播放可信输入。回放不包含视频、项目代码或历史存档。

## GPU 直显

完整编辑器的「扩展 → 启用游戏视口 GPU 直显」在单独的 D3D11 线程绘制游戏画面，通过两张共享纹理交给 WPF 合成。只有游戏视口使用此路径。场景编辑、摄像机小窗和缩略图沿用兼容显示。F8 查看呈现计数。软件渲染、设备不支持共享或连续合成超时时使用兼容路径。此功能处于试验阶段，收益受驱动、场景复杂度和窗口遮挡影响。

[独立播放器](player.md)使用原生窗口，默认由 DXGI 交换链直接呈现，无需 `--direct` 参数。

## 世界分区与资源包

从松风谷选择「生成世界分区包」保存 `.cgw`，再通过「浏览世界分区」打开。点击方向按钮移动中心，查看当前及相邻八个分区。编辑器使用 16 米网格。运行时可自定义尺寸和加载半径。

- 普通对象按最顶层父对象的位置分区，整棵子树共同进出。主摄像机、平行光及其子树常驻。
- 世界草图按三角形中心切分静态地表、建筑和植被。高度数据、碰撞体、天气、移动路径和原有挂点常驻。适合静态环境。大型跨区物体在边缘可能提前消失。
- 「打包项目资源」将磁盘上的项目资源按相对路径写进 `.cgpack`，排除目录、脚本源文件、EXE、DLL 和已有的同类包。单个条目上限 512 MiB。数据包由游戏显式加载，「文件 → 构建设置与导出」不会自动收集自定义包。
- 用 `AssetPack.OpenStream(key)` 可独立定位并按需读取单个条目。新包直接存储视频，其他资源继续压缩。旧压缩条目向后定位会重新解压，示例见[音频与视频](player.md#音频与视频)。

在游戏主线程调用以下代码。需要在宿主同步上下文上等待，用一套场景实例接收加载结果，并自行管理运行时脚本、物理和 UI 的绑定。分区切换在加载成功后统一应用，取消或读取失败会保留原区域。

```csharp
using CuiGuang.Runtime;
using System.Numerics;

var archive = new WorldArchive("PineValley.cgw");
var stream = await archive.OpenAsync();
await stream.MoveAsync(Vector3.Zero, radius: 1);
var visibleWorld = stream.Scene;
await stream.MoveAsync(new Vector3(32, 0, 0), radius: 1);

var assets = new AssetPack("Assets.cgpack");
var stage = await assets.LoadSceneAsync("Assets/Scenes/Start.cgs");
```

## ECS 与任务调度

普通场景中的 `Behaviour` 已由内置 ECS 按阶段调度。引擎能自动转换简单运动，也能为符合条件的追击、输入和冷却逻辑生成批处理代码。直接挂脚本即可，详见[脚本示例和 F8 统计](compatibility.md#保留-behaviour-写法使用-ecs-调度)。

Windows 桌面版会从相同的场景物体同步渲染变换。普通不透明网格即使颜色不同也能共享一次实例化绘制。详见[渲染 ECS 与自动合批](rendering.md#渲染-ecs-与自动合批)。

要自己创建独立的数值模拟，可以将 [EntityWorld.cs](../examples/Entities/EntityWorld.cs) 复制到项目的 `Assets/Scripts/`，再按下例将计算结果写回场景对象。这个示例有自己的实体编号和存储。查询期间禁止增删实体和组件。并行回调只修改自己负责的数据，请在查询结束后回到游戏线程操作场景或界面。

```csharp
using CuiGuang.Runtime;
using System.Numerics;

var entities = new EntityWorld();
var actor = entities.Create();
entities.Set(actor, Vector3.Zero);
entities.Set(actor, 3f);
entities.Each<Vector3, float>((Entity id, ref Vector3 p, ref float speed) =>
    p.X += speed / 60f, workers: 4);
if (entities.TryGet<Vector3>(actor, out var position))
    gameObject.Position = position;
entities.Destroy(actor);
```

引擎内置的 `CuiGuang.Runtime.JobGraph` 可独立使用。`JobGraph.Add(name, work, params after)` 接收可取消的异步工作和已经登记的前置任务名。调用 `await graph.RunAsync(4, token)` 最多并行四项。前置任务失败后，依赖它的任务不会执行。世界分区使用该调度器载入新区块。

## 构建与验证

在源码根目录使用 .NET 10 SDK。测试会生成临时场景。编辑器检查输出在当前目录的 `work/check`。

```powershell
dotnet build CuiGuangEngine.sln -c Release
foreach ($name in "CuiGuang.Tests","RuntimeChecks","WorldToolsChecks","CreativeChecks","GameplayChecks","MultiplayerChecks") {
    dotnet run --project "tests/$name" -c Release --no-build
    if ($LASTEXITCODE) { throw $name }
}
dotnet run --project src/CuiGuang.Editor -c Release --no-build -- --check --extensions
.\publish.ps1 -Extensions
```

发布目录为 `build/CuiGuang-Extensions-win-x64`。在独立可写目录运行 `CuiGuang.Editor.exe --check --extensions --package`，可同时生成守灯人游戏、松风谷分区包和输入回放。运行包附带 [世界草图](world-tools.md)、[创作工具](creative.md)、[玩法框架](gameplay.md) 和 [多人同步](multiplayer.md) 说明。
