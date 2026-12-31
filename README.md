# CuiGuang-Engine

## 淬光引擎 · CuiGuang Engine 1.0 Preview

Windows x64 上的 Rust 与 C# 游戏引擎预览版。双击单文件版 `CuiGuang.exe`、源码根目录的 `启动.cmd` 或发行包中的 `cuiguang-studio.exe` 进入项目中心。选择 2D 或 3D 模板，填写项目名称和保存位置，点击「创建并打开」。也可以打开最近项目，或直接拖入项目文件夹。

![项目中心](docs/project-hub.png)

**创建项目**　2D 预设使用正交相机和 XY 网格，附方块和圆形预制体，碰撞使用现有的三维组件。3D 预设使用透视相机，带平行光和有静态碰撞体的地面。两个模板都会生成 `Assets/Scenes/Main.cgs`。在编辑器顶部点击「项目中心」可打开另一个项目并保留当前窗口。内置庭院示例在「文件 → 打开云霞渡」。

**Rust 场景编辑器**　双击 `启动.cmd` 启动淬光 Studio，或传入 `.cgproject`、`.cgs`、Unity 文本场景或预制体。按 Q、W、E、R 切换工具，F 聚焦，Ctrl+S 保存。打开可信项目后，在项目面板右键新建材质、场景、预制体和脚本等资源。双击脚本打开源码，拖到层级对象上挂载，在检视面板调整字段。Ctrl+P 运行与停止，Ctrl+Shift+P 暂停，Ctrl+Alt+P 单步。默认按需绘制，点「实时」可连续更新动态画面。

**创建场景对象**　在场景或层级空白处右键，选择「3D 对象 → 立方体」「2D 对象 → 精灵 → 圆形」或「UI → 按钮」。右键已有对象可创建子对象。顶部「游戏对象」和层级「＋」使用同一套分类。场景里按住右键拖动仍可转动视角。

**制作界面**　在「UI」中选择「画布」「摄像机画布」或「世界空间画布」。也可以在 Canvas 的「渲染模式」里切换。场景视图里按 F 聚焦画布，按 W、E、R 移动、旋转、缩放控件。游戏视图里，覆盖画布始终贴屏，摄像机画布跟随镜头，世界空间画布随物体移动。右键指定画布或面板创建控件，缺少 Canvas 或 EventSystem 时会自动补齐。[画布模式和坐标操作](docs/workflow.md#画布模式和坐标)

**制作文字**　在「UI → TMP 文字」创建标题，或直接选中画布里的文字和按钮。检视面板可以选字体、调整换行和自动字号、添加渐变、描边、阴影和发光。在文本里输入 `得分 <b><color=#FFBB66>{score}</color></b>` 可以单独加粗并高亮分数。[字体、富文本与排版](docs/workflow.md#字体和富文本) · [TMP 脚本与导入](docs/compatibility.md#画布文字与-textmeshpro)

**添加组件**　选中对象，点检视面板的「添加组件」或按 Ctrl+Shift+A。可逐级打开「物理 → 碰撞体 → 盒碰撞体」「UI → 控件 → 滑动条」，也能直接搜索组件、类名和脚本路径。

**脚本补全**　在项目面板双击 `.cs`，Studio 会同步 `CuiGuang.Game.csproj` 并在 IDE 中打开游戏项目和脚本。VS Code 用户需要 .NET 8 SDK 和 [Microsoft C# 扩展](https://marketplace.visualstudio.com/items?itemName=ms-dotnettools.csharp)。在可信工作区等待 C# 加载后，输入 `transform.` 查看引擎成员，按 F12 跳转到定义。

**材质和特效**　双击项目中的 `.cgmat` 或 `.cgfx` 打开[材质和特效编辑器](docs/asset-editors.md#材质和特效)。保存后回到 Studio，拖到层级对象或检视面板上。选中粒子系统时，场景视图会播放预览。

**从场景到游戏**　在项目面板点「＋ 新建」创建脚本、挂载组件或保存预制体。检视面板可以绑定场景对象。Ctrl+Alt+S 立即备份，Ctrl+Shift+B 打开构建设置，Ctrl+B 打开构建并运行窗口。

**游戏热更新**　首次在构建设置中勾选「游戏启动时检查热更新」，选择全量发布并点「构建」。后续只更新资源和 C# 业务脚本时，点「导出热更新增量包」，以上一版已上线的发布目录为基线。编辑器只生成 `Update-发布序号/`，无需查找播放器或重新生成游戏目录。先将 `files/` 合并到 HTTPS 站点，再替换 `latest.json`，玩家下次启动即可更新。[首包、增量发布与本机自测](docs/hot-update.md)

**运行时资源**　`ABMrg` 和 `UnityEngine.Resources.Load/LoadAll` 共用整个 `Assets/` 下的运行时资源索引。预制体可直接放在 `Assets/Characters/Hero.prefab` 等项目目录。重名时用含扩展名的完整项目路径。[查看加载和实例化示例](docs/framework.md#资源表格和预制体)

**发布前检查**　游戏导出和资源增量包都会收集支持的资源，即使场景未引用其中的 JSON、文本、音频或视频。请将凭据和敏感配置移出 `Assets`，将仅供编辑器使用的资源放入 `Editor` 子目录。

**项目设置与首选项**　两套编辑器共用「编辑 → 项目设置」和「编辑 → 首选项」。前者配置游戏名称、启动场景、窗口和画质，保存到项目内的 `ProjectSettings/Player.json`。后者调整自动备份、控制台、场景视角与吸附步长，保存在本机。按 Ctrl+F 搜索设置，点击「保存」生效。

选中对象按 **Ctrl+Shift+A** 搜索组件。试试[伴星示例](examples/Orbit/README.md)，用检视面板滑杆调节轨道，再用游戏中的按钮切换伴星显隐。[查看检视面板截图](docs/inspector-components.png)

**Excel 配置表**　新建或打开项目时，编辑器会自动创建 `Assets/Xlsx`。进入该目录，右键选择「表格 → Excel 工作簿」创建三行表头模板，也可以放入已有的 Unity 配置表。保存后自动生成 C# 查询类和游戏数据。[表头和查询示例](docs/framework.md#excel-自动转换)

**项目迁移**　在「完整编辑器」选择「项目 → 导入 Unity 工程副本」。转换器写入新目录，在目标中生成 `UnityImport.json`。在「项目 → 框架控制台」可查看资源、打开配置表、检查依赖、生成增量包和导出游戏。下文菜单与资源编辑说明适用于「完整编辑器」，可在源码根目录运行 `.\启动.cmd --classic` 打开。

[迁移实操](docs/unity-migration.md) · [C# 脚本适配](docs/compatibility.md) · [FrameWork 和背包示例](docs/framework.md)

[多场景、脚本配置与 UI 绑定](docs/workflow.md) · [Rust 帧分析实机截图](docs/studio-profiler.png)

[Rust 编辑器操作与构建](src/CuiGuang.StudioRust/README.md) · [原生模块与性能实测](docs/rust-performance.md)

![Rust 场景编辑器实机截图](docs/rust-studio.png)

![完整编辑器实机截图](docs/editor.png)

## 项目资源与标签页

双击源码仓库中的 `tools\AssetStudio.cmd` 或 Rust 发行包中的 `classic\AssetStudio.cmd` 启动资源示例，也可以选「项目 → 打开资源编辑示例」。在底部项目面板的空白处或文件夹上右键，选择「新建资源」，命名后双击打开。按 Ctrl+空格展开项目面板，Ctrl+S 保存当前标签。拖到对象上或使用右键菜单应用资源。

[28 种资源、场景关联和操作说明](docs/asset-editors.md) · [蓝图、动画与表格](docs/logic-assets.md)

![材质与蓝图分屏编辑](docs/asset-editors.png)

## 扩展工具与示例

在顶部「扩展」菜单打开 **松风谷** 或 **守灯人**，按 Ctrl+P 运行，Esc 返回编辑。新组件需要使用包含「扩展」菜单的版本打开。首次使用建议另存场景，保留旧版副本。

| 目标 | 入口和文档 |
| --- | --- |
| 编辑山谷、绘制森林和道路、搭建房间、调整天气 | [世界草图](docs/world-tools.md) |
| 制作关键帧和镜头、连接材质节点、拖放界面控件 | [创作工具](docs/creative.md) |
| 体验任务、对话、战斗、装备、存档和切换语言 | [守灯人和玩法框架](docs/gameplay.md) |
| 项目体检、资源反查、录制回放、GPU 直显、世界分区、资源包和 ECS | [运行与调试](docs/extensions.md) |
| 在两个游戏实例间同步角色位置和朝向 | [局域网示例](docs/multiplayer.md) |
| 用 TCP、KCP、WebSocket 或 Steam 联机，同步角色、技能与血量 | [联机训练场](docs/networking.md) · [Steam 好友房间](docs/steam.md) |
| 在浏览器加入房间、查看成员和切换准备状态 | [WebSocket 与网页大厅](docs/websocket.md) |

## 第一次运行

**单文件版**　可将 `CuiGuang.exe` 单独复制到 Windows x64 电脑运行。首次启动会把编辑器、渲染桥、播放器和 .NET 运行时解压到当前用户的临时目录，后续启动会复用缓存。请将自己的项目和需要保留的示例副本保存在常用工作目录中。

**运行包**　Rust 版双击 `cuiguang-studio.exe`，保留相邻的 `bridge` 和 `classic` 目录。传统版双击 `CuiGuang.Editor.exe`。两者均包含 .NET 运行时。完整编辑器支持用 `CuiGuang.Editor.exe --warp` 强制启用软件渲染，软件模式会限制分辨率和帧率。

**源码**　使用 Windows 10/11 x64、.NET 8 SDK 和 Rust stable。初次构建需要还原 Cargo 与 NuGet 依赖。工具链要求见上方 Rust 编辑器说明。

双击根目录的 `启动.cmd` 会优先打开 `build/CuiGuang-Rust-Studio-win-x64` 中的发行版。若本地没有发行版，脚本会从源码构建并启动 Rust 编辑器。若也找不到 Cargo，则打开完整编辑器。

在源码根目录运行 `.\启动.cmd --rust` 可直接从源码构建并启动 Rust 编辑器，运行 `.\启动.cmd --classic` 可打开完整编辑器。可用 `dotnet run -c Release --project src/CuiGuang.Editor -p:BuildRust=false` 单独启动纯 C# 兼容版本。

```powershell
dotnet build CuiGuangEngine.sln -c Release
dotnet run --project src/CuiGuang.Editor -c Release
```

## 从项目到游戏

1. 打开「开发 → 打开拾光试炼示例」，按 Ctrl+P 游玩。用 WASD 或方向键移动，空格跳跃，收集六枚星芒。P 暂停或继续，R 重新开始。Esc 返回编辑器。
2. 要看带脚本和音效的版本，从「项目 → 打开项目」选中发布包里的 `Samples/LumenTrial/LumenTrial.cgproject`。项目建议放在可写位置。第一次编译前检查 `Assets/Scripts/Spark.cs`，确认可信再运行。
3. 从「项目 → 创建项目」选择新目录。在 Assets 中放置场景、模型、材质、脚本和预制体。移动资源时同时保留同名的 `.meta` 文件。项目库支持目录监听、最近项目、缩略图缓存、回收站和手动刷新。
4. 在平面上添加「碰撞体」，在球体上添加「角色控制器」，后者会自动挂载刚体和碰撞体。把球体放在地面上方，按 Ctrl+P 试跑。添加「跟随摄像机」后把目标设为球体名称。目标查找使用第一个同名对象。
5. 右键对象保存预制体，拖回场景生成实例。重载会保留根节点变换。场景可用 Ctrl+S 保存，项目内有修改的场景默认每 90 秒备份一次，保留最近 10 份，从「项目」菜单恢复。请将 Assets、ProjectSettings 和项目文件纳入版本控制。
6. 在「文件 → 构建设置与导出」选择启动场景和输出位置。选「当前场景」包含未保存的修改，选项目中的 .cgs 则读取磁盘文件。点击「构建」生成 Windows x64 游戏，或用「构建并运行」在成功后启动。导出器会新建目录，请分发整个文件夹。运行时用 F11 切换全屏，用 Esc 退出。源码启动时首次导出需要 .NET 8 SDK 和运行时包。

## 行为与调试

「开发 → 新建 C# 脚本」会在 Assets 中创建与类同名的 .cs 文件。双击会在外部 IDE 中打开脚本，右键可选「在内置编辑器打开」。拖到层级中的对象上即可挂载。要在创建时直接挂载，可在对象的「添加组件」中选「新建并挂载 C# 脚本」。下面是可直接使用的示例，建议挂在空对象上。

```csharp
using CuiGuang;
using System.Numerics;

public sealed class Mover : Behaviour
{
    public float Speed = 4;
    void Start() => Debug.Log("开始运行");
    void Update()
    {
        var input = new Vector3(Input.GetAxis("Horizontal"), 0, -Input.GetAxis("Vertical"));
        transform.Translate(input * Speed * Time.deltaTime);
    }
}
```

- F6 编译，控制台双击错误定位源码。支持 VS Code、Rider、Visual Studio，可从「开发 → 打开 C# 工程」打开自动生成的工程。编译期间只读取项目 Assets 中的 C# 源文件。脚本和插件与编辑器拥有相同权限，打开外来项目时请先检查代码。
- 公开实例字段支持 float、int、bool、string 和 Vector3。支持 Awake、OnEnable、Start、FixedUpdate、Update、LateUpdate、OnCollisionEnter(GameObject)、OnTriggerEnter(GameObject)、OnDisable、OnDestroy。协程可以 yield return new WaitForSeconds(1)。项目插件实现 IGamePlugin 的 OnLoad、OnFrame、OnUnload。
- 保存脚本会触发重编译。编译错误保留上次可运行版本。重载会重建脚本实例、协程和插件，场景与序列化字段继续保留。构建时如有编译错误将停止导出。
- 选择对象，在「开发 → 事件逻辑图」中添加事件和动作，连接端口并应用。可连接按键、定时、碰撞和触发事件。图中只有已连接节点会保存。
- 「界面元素」提供标签、按钮和进度条，坐标为屏幕百分比，文本支持 `{score}`、`{goal}`、`{time}` 和 `{state}`。音频由 Windows 媒体组件播放，支持 WAV、MP3、WMA 和 M4A，实际解码依赖系统。粒子按三维位置投影到画面。
- F8 查看最近 144 帧的帧间隔曲线、P95、内存、绘制次数和可见三角形。该工具测量编辑器帧回调间隔，GPU 执行时长需单独分析。

## 自定义工作区

- 按住面板标签拖动，橙色区域预览停靠位置。靠近某个面板的四边可拆分，拖到中间可合并为标签，拖到标签栏可以调整标签顺序。主窗口最外侧可以跨面板停靠。拖动分隔线可调整大小。
- 将标签拖出主窗口即可浮动，拖回主窗口的停靠区域或关闭浮窗即可重新停靠。主窗口至少保留一个面板。双击标签临时最大化，再双击还原。右键标签可查看选项。
- 顶部「布局」可以定位六个面板或恢复默认布局。工作区保存在 `%LOCALAPPDATA%\CuiGuang\Editor\workspace.json`，与场景文件独立。
- 「场景」和「游戏」可以并排显示。双视口同时可见时，游戏预览限制在约 30 FPS，优先保证场景编辑的响应速度。

## 层级与资源拖放

- 拖到对象行中部可改为子级，拖到行的上沿或下沿可排序，拖到空白或场景根可解除父级。层级编辑会尽量保持世界变换。无法逆变换、需要剪切变换或形成循环的操作会被拒绝。唯一的主摄像机和方向光保留在根级。
- 属性检查器显示子对象的局部变换。移动、旋转、缩放或禁用父级会影响后代。复制和删除会包含整棵子树。按 F2 重命名，Alt 单击展开箭头可同时操作后代。搜索保留匹配项的上级路径。
- 右键层级空白处可创建对象，右键对象可创建子级、聚焦、复制或删除。项目面板的空白、目录、模型、材质和场景各有自己的右键菜单。
- 从项目或文件管理器将单个模型拖到场景，预览跟随指针，优先贴合命中的表面。没有命中时尝试地平面或镜头前方。坐标标签显示模型原点。材质拖到对象上可预览效果，移出或按 Esc 取消，松开后可以用 Ctrl+Z 撤销。拖到层级行可直接添加子模型或应用材质。

## 试做一个场景

1. 在底部「项目」选择「模型」，将立方体拖入场景，或双击后选「添加到场景」。
2. 切换到「材质」，把「鎏金」拖到立方体上。在右侧属性检查器中调整金属度和粗糙度。
3. 点击「添加组件」，选「自动旋转」或「上下浮动」。如果看不到对象，按 F 聚焦后按 Ctrl+Shift+F，让主摄像机匹配视角。
4. 按 Ctrl+P 开始预览。顶部可以暂停和单帧步进。停止时还原进入预览前的场景。
5. 用 Ctrl+S 保存为 `.cgs`，之后可以重新打开或拖入编辑器。这个文件会内嵌网格、底色贴图和组件数据。

## 操作速查

| 操作 | 快捷方式 |
| --- | --- |
| 选择、聚焦 | 单击视口或层级中的对象，按 F 聚焦 |
| 自由相机 | 右键转向，按住右键配合 WASD 移动、Q/E 升降、Shift 加速 |
| 查看物体 | Alt + 左键环绕，中键平移，滚轮推拉，Home 回到主摄像机 |
| 选择、平移、移动、旋转、缩放 | V、Q、W、E、R。拖动彩色坐标轴操作所选对象 |
| 多选、范围、框选 | Ctrl 单击、Shift 单击、在视口空白处拖动 |
| 复制与跨场景粘贴 | Ctrl+C、Ctrl+V。Ctrl+A 全选 |
| 局部或世界、轴心或中心、正交或透视 | X、Z、O，点击方向轴切换视图 |
| 临时吸附、顶点吸附 | Ctrl 拖动、移动工具中按 V 拖动顶点。右键「吸附」设步长 |
| 脚本编译、性能分析、构建设置、构建并运行 | F6、F8、Ctrl+Shift+B、Ctrl+B |
| 切换网格、放大视口 | G、Shift + 空格 |
| 新建、打开、保存、另存为 | Ctrl+N、Ctrl+O、Ctrl+S、Ctrl+Shift+S |
| 导入模型、导出视口图片 | Ctrl+I、F12 |
| 撤销、重做、复制、删除 | Ctrl+Z、Ctrl+Y、Ctrl+D、Delete |
| 预览、停止、查看帮助 | Ctrl+P、Esc、F1 |

「场景」使用自由相机，「游戏」使用主摄像机。选择「平行光」后修改 X、Y 旋转角可改变太阳高度和方位。窗口之间的分隔条可拖动。

## 代码结构

- `src/CuiGuang.Native` 是 Rust 动态库，处理批量视锥剔除、LOD、网格拾取、碰撞初筛和动画蒙皮，通过 C ABI 与 C# 交换数据。
- `src/CuiGuang.StudioRust` 使用 Rust 和 GPUI。`src/CuiGuang.StudioBridge` 读写现有场景，通过 DXGI 向本机子窗口呈现。进程之间只交换命令、元数据和统计信息。
- `src/CuiGuang.Core` 包含场景、对象、组件、相机、三角形拾取、网格生成、模型加载和 CGS1 序列化。
- `src/CuiGuang.Rendering` 通过 Vortice.Windows 调用 Direct3D 11。HLSL 实现 GGX 材质、方向光与阴影贴图、灯笼局部光、环境遮蔽、泛光及程序化大气和水面。显卡支持时使用 4× MSAA。
- `src/CuiGuang.Editor` 使用 WPF 组织工具栏、层级、场景、游戏、属性检查器、项目和控制台。视口交替使用两张 WPF 位图，直接把最新完成的 BGRA 帧写入可用的后备缓冲。
- `src/CuiGuang.Player` 提供 Windows 独立运行窗口。游戏和预览共用 PlaySession、GameSurface 及相同的 D3D11 渲染器。
- `tests/CuiGuang.Tests` 是独立的控制台测试程序。用临时文件生成测试模型，无需外部美术资源。

## 默认兼容显示的渲染流程

- 限制排队的帧数，保留最新完成的图像。CPU 向 Direct3D 11 提交绘制命令，等待 GPU 的工作跨帧完成。当前实现仍由 UI 线程提交命令，队列容量为两帧。设计参考 [UE5 并行渲染](https://dev.epicgames.com/documentation/unreal-engine/parallel-rendering-overview-for-unreal-engine)。
- 视口读取前用 `MapFlags.DoNotWait` 检查 GPU 是否就绪，忙时继续处理输入。缩略图继续使用同步读取。设计参考 [Godot 异步纹理读取](https://docs.godotengine.org/en/stable/classes/class_renderingdevice.html#class-renderingdevice-method-texture-get-data-async) 和 [Direct3D 11 Map 标志](https://learn.microsoft.com/en-us/windows/win32/api/d3d11/ne-d3d11-d3d11_map_flag)。
- 相机和方向光分别剔除各自视锥外的网格，避免漏掉画外物体投到画内的阴影。先绘制实体，再绘制湖面。视口的三角形数统计主视图实际提交的网格。设计参考 [Cocos Creator 的场景与阴影剔除](https://github.com/cocos/cocos-engine/blob/v3.8.6/cocos/rendering/scene-culling.ts)。
- 坐标轴复用绘图对象，并与已显示帧的相机矩阵和物体位置对齐。高频鼠标拖动时，属性面板每帧只更新有变化的数字。

## 验证和发布

```powershell
dotnet run --project tests/CuiGuang.Tests -c Release
dotnet run --project src/CuiGuang.Editor -c Release -- --check
dotnet run --project src/CuiGuang.Editor -c Release -- --check --motion
.\publish.ps1
```

第二条命令验证撤销重做、组件运行、层级和存档、模型和材质预览、面板拆分与合并、浮动、布局往返、线框以及窗口缩放。截图和帧率记录位于 `work/check`。

第三条命令会在示例场景中自动移动相机并模拟连续拖动，每项预热 0.8 秒、测量约 4 秒，分别测试默认视口和放大视口。结果写在 `work/check/motion.txt`。帧间隔按应用更新视口的时间计算。P95 表示 95% 的采样不超过该值。这项测试不包括物理鼠标、桌面合成和显示器实际呈现的延迟。

**一键打包**　关闭正在运行的 `CuiGuang.exe`，双击源码根目录的 `打包.cmd`。看到「打包成功」后，同目录的 `CuiGuang.exe` 就是新版本。修改源码后再次双击即可更新。命令行也可运行 `.\publish.ps1 -SingleFile`。

使用 `.\publish.ps1 -Rust` 将 Rust 编辑器、渲染桥和完整编辑器一起发布到 `build/CuiGuang-Rust-Studio-win-x64`。不带参数时生成完整编辑器到 `build/CuiGuang-v1.0-preview-win-x64`。第三方库信息见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。

发布版可在独立的可写目录执行 `CuiGuang.Editor.exe --check --package` 生成测试项目和游戏，输出路径见 `work/check/demo.txt`。对导出的 `Game.exe` 使用 `--check`，会在工作目录写出 player.png 和 player-check.txt。请只运行自己信任的项目和游戏。

## 预览版范围

- 渲染支持 HDR 经纬全景、近似环境光照、法线与 ORM 贴图、独立材质槽、双级联阴影、屏幕空间反射、雾、泛光、景深、曝光、调色、实例化和自动 LOD。场景使用一个主摄像机和一个平行光。最多 16 个局部灯，动态阴影仅由平行光生成。反射只能利用屏幕内的信息。LOD 默认关闭。
- GLB 和 glTF 支持骨骼与节点动画。每个顶点使用首组四个权重，CPU 蒙皮。默认、移动、腾空动画用片段序号切换，负数关闭可选状态。OBJ 以几何导入为主。完整透明混合、压缩网格和复杂多 UV 材质需另行处理。
- 物理采用 60 Hz 固定步进，支持球体及世界坐标轴对齐的盒体、重力、阻力、反弹和触发器。导航采用 XZ 平面 A*。尚无关节、旋转刚体求解或多层导航网格。
- 预制体支持实例化和手动更新，尚无层层继承及覆盖合并。场景网格和底色纹理缓冲区有 512 MiB 预算，额外动画和材质贴图也会占用内存。剪切变换不能完整保存在平移、旋转、缩放三个属性中。
- 当前导出面向 Windows x64，支持项目内多场景加载和切换。请在目标硬件上实测存档兼容性、资源规模和长时间运行稳定性。
