# CuiGuang-Engine

## 淬光引擎 · CuiGuang Engine 1.0 Preview

**制作与发布工具**　在「编辑 → 项目设置」可烘焙静态光照与探针、管理插件、设置按键与触屏布局、调整混音。按 Ctrl+Shift+B 查看各平台的发布检查、资源清单和上版体积变化。[新版功能与操作](docs/production.md) · [预制体与模型同步](docs/level-tools.md) · [主视口瓦片绘制](docs/2d-components.md) · [守卫调试、蓝图函数与角色约束](docs/logic-assets.md)

Windows x64 上的 Rust 与 C# 游戏引擎预览版。双击单文件版 `CuiGuang.exe`、源码根目录的 `启动.cmd` 或发行包中的 `cuiguang-studio.exe` 进入项目中心。选择 2D 或 3D 模板，填写项目名称和保存位置，点击「创建并打开」。也可以打开最近项目，或直接拖入项目文件夹。

![项目中心](docs/project-hub.png)

**模型工作台**　在内容浏览器点「＋ → 新建 FBX 模型…」，输入名称按 Enter 即可开始建模。双击 FBX、OBJ、GLB 或 glTF 可打开工作台进行雕刻、绑骨、绘制权重和制作关键帧动画。写入 FBX 和导入外部 FBX 需要本机 Blender。另存 GLB 可拖入场景。[操作与格式限制](docs/modeling-plan.md)

**用外部 AI 操作 Studio**　打开场景，在「编辑 → 首选项 → 外部 AI 与 MCP」复制配置。也可以让 MCP 客户端以 `--mcp` 参数启动同一份 `CuiGuang.exe`。AI 可编辑场景对象和组件、应用资源、运行游戏、截取视口并撤销操作，也能在模型工作台建模、雕刻、绑骨、绘制权重、制作关键帧动画并将 GLB 放进场景。[接入说明与工具清单](docs/mcp.md)

**第三人称动作示例**　打开 [摆荡工坊](Samples/SwingLab/SwingLab.cgproject)，按 Ctrl+P 运行。在白色箭头处跳上移动平台，再跳到挂绳台。E 挂绳，Q 松手，F 弹射，R 重置。[试玩路线](Samples/SwingLab/README.md) · [角色、镜头、绳索和多人同步](docs/action-adventure.md)

**创建项目**　2D 预设使用正交相机和 XY 网格，附方块和圆形预制体，默认使用独立的 2D 碰撞体。层叠地图、图集帧和碰撞回调见 [2D 组件](docs/2d-components.md)。3D 预设使用透视相机，带平行光和有静态碰撞体的地面。两个模板都会生成 `Assets/Scenes/Main.cgs`。在 Rust 编辑器左上角点击「淬光引擎」图标可打开另一个项目并保留当前窗口。内置庭院示例在「文件 → 打开云霞渡」。

**Rust 场景编辑器**　双击 `启动.cmd` 启动淬光 Studio，或传入 `.cgproject`、`.cgs` 或淬光原生预制体 `.prefab`。按 Q、W、E、R 切换工具，F 聚焦，Ctrl+S 保存。打开可信项目后，在项目面板右键新建材质、场景、预制体和脚本等资源。双击脚本打开源码，拖到层级对象上挂载，在检视面板调整字段。Ctrl+P 运行与停止，Ctrl+Shift+P 暂停，Ctrl+Alt+P 单步。默认按需绘制，点「实时」可连续更新动态画面。

**工作区与动画控制器**　拖动「世界大纲」或「细节」标签调整停靠位置，用「布局 → 保存为启动布局」记住设置。按 Ctrl+空格开合内容抽屉。在「动画控制器」里可边看角色动作边改状态图，拖动时间轴查看姿态和事件。[角色预览与四状态示例](docs/logic-assets.md#动画控制器与状态机)

**关卡模式与多轨时间轴**　在 Studio 主视口按 Shift+2 至 Shift+5 切换地形、植被、样条和白盒工具，Shift+1 返回选择模式。每一笔可单独撤销。「模式」菜单中还可打开独立草图、属性矩阵与多轨时间轴。按 H 临时隐藏，I 隔离，Shift+H 显示全部。[关卡与调试操作指南](docs/level-tools.md)

**调试运行中的场景**　在事件蓝图里按 F9 设置断点，点「附加场景」并选择对象，再回到 Studio 按 Ctrl+P 运行。命中后按 F10 单步、F5 继续。动画控制器也可按名称查找并观察场景角色。[动画和蓝图操作指南](docs/logic-assets.md)

**角色、镜头与协作**　在 AssetStudio 打开「动画与演出 → 动作轨道.cgstate」试用骨骼预览、接触同步和蒙太奇。蓝图编辑器提供带条件分支的开门示例。主视口选中摄像机后可按 Alt+P 固定画中画，在「模式」中可打开分区地图、场景差异与合并。按 F8 点选慢帧，导出逐帧数据。[动作工具](docs/logic-assets.md) · [关卡与帧分析](docs/level-tools.md)

**节点编辑器**　[事件蓝图](docs/event-graph.png)与[材质图](docs/material-graph.png)支持从引脚拖到空白处搜索、创建并连接节点。用右键拖动画布，滚轮缩放，按 F 显示全部。[粒子图](docs/particle-graph.png)保留四列结构，可单独恢复本行输入。

**创建场景对象**　在场景或层级空白处右键，选择「3D 对象 → 立方体」「2D 对象 → 精灵 → 圆形」或「UI → 按钮」。右键已有对象可创建子对象。顶部「游戏对象」和层级「＋」使用同一套分类。场景里按住右键拖动仍可转动视角。

**水流和漂浮**　选择「3D 对象 → 水流」，绕 Y 轴调整流向，在检视面板设置流速、水深、水阻和浮力。放一个带静态实体碰撞体的桥墩穿过水面，再从上游放下带刚体和碰撞体的小球，按 Ctrl+P 观察落水波纹、绕流和尾迹。「场景交互」默认值为 1，改为 0 可对比原始流场。弯曲河道可在世界草图里绘制。[海湾与帆船示例](examples/WaterFlow/README.md)

**制作界面**　在「UI」中选择「画布」「摄像机画布」或「世界空间画布」。也可以在 Canvas 的「渲染模式」里切换。场景视图里按 F 聚焦画布，按 W、E、R 移动、旋转、缩放控件。游戏视图里，覆盖画布始终贴屏，摄像机画布跟随镜头，世界空间画布随物体移动。右键指定画布或面板创建控件，缺少 Canvas 或 EventSystem 时会自动补齐。[画布模式和坐标操作](docs/workflow.md#画布模式和坐标)

**制作文字**　在「UI → TMP 文字」创建标题，或直接选中画布里的文字和按钮。检视面板可以选字体、调整换行和自动字号、添加渐变、描边、阴影和发光。在文本里输入 `得分 <b><color=#FFBB66>{score}</color></b>` 可以单独加粗并高亮分数。[字体、富文本与排版](docs/workflow.md#字体和富文本) · [脚本与界面](docs/compatibility.md#输入与界面)

**自动布局**　右键画布打开「UI → 布局」，创建水平、垂直或网格布局组。用「内容尺寸适配器」让容器跟随内容伸缩，用「布局元素」控制子项的尺寸和弹性。[布局与尺寸示例](docs/workflow.md#自动布局与尺寸适配)

**制作滚动列表**　右键画布选择「UI → 滑动框」，在它下面添加子控件。可手动设置内容尺寸，或用垂直布局组和内容尺寸适配器自动计算列表高度。运行后可用滚轮或按住左键拖动。[滑动框与布局组](docs/workflow.md#滑动框)

**天空盒**　在 Studio 选「窗口 → 天空与环境」，可导入一张 2∶1 全景图，或一次选择六张方形贴图。调整水平旋转、天空亮度和环境光，按 Ctrl+S 保存。点「恢复默认」可切回程序天空。[贴图命名与显示设置](docs/rendering.md#天空盒)

**添加组件**　选中对象，点检视面板的「添加组件」或按 Ctrl+Shift+A。可逐级打开「物理 → 碰撞体 → 盒碰撞体」「UI → 控件 → 滑动条」，也能直接搜索组件、类名和脚本路径。

**高面数静态模型**　选中模型，添加组件时搜索「虚拟几何」，选择「多级细节与虚拟几何」，勾选「虚拟几何」。从默认的 1.5 像素误差开始，近看细节不足时调低，远景需要进一步减面时调高。按 F8 查看 GPU 耗时。[适用模型和性能验证](docs/rendering.md#虚拟几何)

**脚本编辑器**　在「编辑 → 首选项 → 脚本编辑器」选择本机检测到的 VS Code、JetBrains Rider 或 Visual Studio，点击「保存」。自动模式按上述顺序选择。安装新版本后可点「重新检测」，也可点「浏览…」选择其他编辑器的 `.exe`。两套编辑器共用这个设置，双击脚本、打开 C# 工程和定位编译错误时均生效。

**脚本补全**　在项目面板双击 `.cs`，Studio 会同步 `CuiGuang.Game.csproj` 并在 IDE 中打开游戏项目和脚本。VS Code 用户需要 .NET 10 SDK 和 [Microsoft C# 扩展](https://marketplace.visualstudio.com/items?itemName=ms-dotnettools.csharp)。在可信工作区等待 C# 加载后，输入 `transform.` 查看引擎成员，按 F12 跳转到定义。

Studio 生成的脚本项目使用 `net10.0`，同步时会保留手动修改过的 `CuiGuang.Game.csproj`。

**脚本补间动画**　用 `transform.DOMoveY(2f, .5f).SetEase(Ease.OutQuad)` 移动物体，也可以用 `DOTween.Sequence()` 编排多段动作。把 [悬浮拾取物脚本](examples/Tweening/FloatingPickup.cs) 放进项目的 `Assets/Scripts`，挂到立方体上，按 Ctrl+P 观察悬浮和转动。[补间、界面动画与协程](docs/tweening.md)

**从资源到场景**　内容浏览器会在后台生成模型、材质球、动画、预制体和粒子缩略图。把模型或预制体拖入关卡视口，按住 Ctrl 吸附，Esc 取消。把材质拖到高亮的模型上即可应用。右键资源打开[引用关系图](docs/asset-references.png)，可逐级查看场景、预制体和父材质。

**材质和特效**　双击项目中的 `.cgmat` 或 `.cgfx` 打开[材质和特效编辑器](docs/asset-editors.md#材质和特效)。首次使用时拖到层级对象或细节面板上。之后保存资源会自动同步当前场景里的关联对象。按 Ctrl+Z 撤销同步，按 Ctrl+S 保存场景。

**试用一维混合空间**　在 [AssetStudio](Samples/AssetStudio/AssetStudio.cgproject) 打开「动画与演出 → 速度混合.cgstate」，点「1 行走」，拖动右侧速度轴预览待机、行走、奔跑的过渡。[混合示例与复合条件](docs/logic-assets.md#给移动状态添加一维混合空间)

**从场景到游戏**　在项目面板点「＋ 新建」创建脚本、挂载组件或保存预制体。检视面板可以绑定场景对象。Ctrl+Alt+S 立即备份，Ctrl+Shift+B 打开构建设置，Ctrl+B 打开构建并运行窗口。

**游戏热更新**　首次在构建设置中勾选「游戏启动时检查热更新」，选择全量发布并点「构建」。后续只更新资源和 C# 业务脚本时，点「导出热更新增量包」，以上一版已上线的发布目录为基线。编辑器只生成 `Update-发布序号/`，无需查找播放器或重新生成游戏目录。先将 `files/` 合并到 HTTPS 站点，再替换 `latest.json`，玩家下次启动即可更新。[首包、增量发布与本机自测](docs/hot-update.md)

**运行时资源**　用 `CuiGuang.Runtime.Resources.Load<T>` 从项目的 `Assets/` 读取资源。支持 GUID 和项目相对路径。短名重复时，使用 `Assets/Characters/Hero.prefab` 这样的完整地址。[加载和实例化示例](docs/framework.md#生成一个预制体实例)

**发布前检查**　游戏导出和资源增量包都会收集支持的资源，即使场景未引用其中的 JSON、文本、音频或视频。请将凭据和敏感配置移出 `Assets`，将仅供编辑器使用的资源放入 `Editor` 子目录。

**项目设置与首选项**　两套编辑器共用「编辑 → 项目设置」。在「玩家设置」选择或拖入游戏图标，在「发布与运行」填写应用标识、构建号，设置后台运行、单实例和日志。「脚本编译」可配置开发构建、条件编译宏与 unsafe。按 Ctrl+F 搜索，点击「保存」写入 `ProjectSettings/Player.json`。「编辑 → 首选项」中的备份、控制台、场景视角与吸附步长只保存在本机。[Windows 播放器与脚本设置](docs/player.md) · [跨平台导出](docs/portable-player.md)

**物体层**　选中物体，打开「细节 → 层」（经典版为「物理层」），点击「添加层…」进入项目设置的「层管理」。在空行输入名称，按 Enter 继续添加。保存后回到下拉菜单，给物体选层。支持多选，改名保留原来的 0–31 层编号。

**碰撞矩阵**　在「编辑 → 项目设置 → 碰撞矩阵」按行、列上的层名找交点。鼠标悬停会高亮双方并显示碰撞状态。每对层只出现一次，对角线控制同层碰撞。例如取消「玩家」与「友方子弹」交点的勾选，保存后下次运行时，两者不会互相阻挡或触发。默认显示已命名、场景中正在使用或已有禁碰规则的层。「显示全部层」可展开所有 32 层，批量按钮只作用于当前显示的层组合。

2D 和 3D 模拟共用这份配置，导出游戏时一同打包。脚本可用 `session.Physics.SetLayerCollision(1, 2, true)` 在本次运行中恢复第 1 和第 2 层的碰撞。射线和重叠查询仍按各自的 `layerMask` 筛选。

选中对象按 **Ctrl+Shift+A** 搜索组件。试试[伴星示例](examples/Orbit/README.md)，用检视面板滑杆调节轨道，再用游戏中的按钮切换伴星显隐。[查看检视面板截图](docs/inspector-components.png)

**Excel 配置表**　进入 `Assets/Xlsx`，右键选择「表格 → Excel 工作簿」创建三行表头模板。保存后，编辑器会在 `Assets/Auto/autoXlsx` 生成 C# 查询类和游戏数据。[表头和查询示例](docs/framework.md#从-excel-生成查询代码)

**UI 管理器**　用 `UiManager.OpenUi<BackpackWindow>()` 打开窗口，`HideUi<T>()` 隐藏并缓存，`Back()` 逐层返回。支持 UI 预制体、`.cgui`、模态弹窗和自动回收。[窗口脚本与生命周期](docs/framework.md#ui-管理器) · [背包和物品详情示例](examples/Backpack/Backpack.cgproject)

**UI 预制体**　在项目面板右键文件夹，选「UI 预制体」，输入 `InventoryPanel`。双击创建实例，修改后选中根节点点击「应用」，编辑器自动更新控件绑定。业务逻辑写在 `Assets/Scripts/UI/InventoryPanel.Fun.cs`，用 `UiManager.OpenUi<InventoryPanel>()` 打开。[窗口模板与自动绑定](docs/framework.md#从预制体生成-ui-窗口)

**场景 UI 绑定脚本**　在层级面板右键选择「生成 UI 绑定脚本」，编辑器会将脚本保存到 `Assets/Auto/AutoScript` 并挂载到选中对象。普通 C# 脚本仍保存在项目面板当前目录。

**2D 工作区**　在项目内编辑并保存 `.cg2d`，再拖到层级对象上挂载 `Stage2DComponent`。按 Ctrl+P 试玩，支持跟随场景导出。A、D 移动，空格跳跃，R 重开。[地图与动画](tools/CuiGuang.Studio2D/README.md)

**预制体**　选中实例根对象，点「同步」预览模板与本地的冲突，勾选需要保留的属性、组件增删和子节点删除记录。「应用」将整棵实例树写回模板，「还原」放弃覆写。更新共享模板前请先保存场景。[预制体同步与覆写](docs/level-tools.md#预制体同步与覆写)

**场景绘制与模型同步**　单选瓦片地图，在「细节」面板选择画笔、擦除、矩形或填充，松开左键提交一笔。覆盖项目内的 GLB、glTF 或 OBJ 后，Studio 会同步当前关卡的外链实例。两种操作都可按 Ctrl+Z 撤销。[分层绘制与自动拼接](docs/2d-components.md#在-studio-主视口绘制瓦片) · [模型刷新规则](docs/modeling-plan.md#保存与交换)

[原生 C# 脚本](docs/compatibility.md) · [资源、配表和背包示例](docs/framework.md) · [渲染与材质](docs/rendering.md) · [独立游戏](docs/player.md)

[多场景、脚本配置与 UI 绑定](docs/workflow.md) · [Rust 帧分析实机截图](docs/studio-profiler.png)

[Rust 编辑器操作与构建](src/CuiGuang.StudioRust/README.md) · [原生模块与性能实测](docs/rust-performance.md)

![关卡视口、世界大纲、细节和内容浏览器](docs/level-editor.jpg)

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

**源码**　使用 Windows 10/11 x64、.NET 10 SDK 和 Rust stable。初次构建需要还原 Cargo 与 NuGet 依赖。工具链要求见上方 Rust 编辑器说明。

双击根目录的 `启动.cmd` 会优先打开 `build/CuiGuang-Studio-win-x64` 中的发行版。若本地没有发行版，脚本会从源码构建并启动 Rust 编辑器。若也找不到 Cargo，则打开完整编辑器。

在源码根目录运行 `.\启动.cmd --rust` 可直接从源码构建并启动 Rust 编辑器，运行 `.\启动.cmd --classic` 可打开完整编辑器。可用 `dotnet run -c Release --project src/CuiGuang.Editor -p:BuildRust=false` 单独启动不编译 Rust 后端的版本。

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
6. 在「文件 → 构建设置与导出」选择启动场景和输出位置。选「当前场景」包含未保存的修改，选项目中的 .cgs 则读取磁盘文件。点击「构建」生成 Windows x64 游戏，或用「构建并运行」在成功后启动。导出器会新建目录，请分发整个文件夹。运行时用 F11 切换全屏，用 Alt+F4 退出，Esc 留给游戏脚本。源码启动时首次导出需要 .NET 10 SDK 和运行时包。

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
- 引擎自动把每份 `Behaviour` 注册为脚本实体，按阶段调度。编译器可提取追击、移动、输入和冷却等数值逻辑，批量计算后在游戏线程依次写回并触发攻击等事件。运行时按 F8 查看批处理、并行和回退数量，详见 [ECS 脚本示例](docs/compatibility.md#保留-behaviour-写法使用-ecs-调度)。
- 选择对象，在「开发 → 事件逻辑图」中添加事件和动作，连接端口并应用。可连接按键、定时、碰撞和触发事件。图中只有已连接节点会保存。
- 「界面元素」提供标签、按钮和进度条，坐标为屏幕百分比，文本支持 `{score}`、`{goal}`、`{time}` 和 `{state}`。音频由 Windows 媒体组件播放，支持 WAV、MP3、WMA 和 M4A，实际解码依赖系统。粒子按三维位置投影到画面。
- F8 查看最近 144 帧的帧间隔曲线、P95、内存、绘制次数和可见三角形。右击分析器标签选择「浮动窗口」，切回视口即可同时采集 GPU 各阶段耗时、资源用量和可用的显存预算。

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
5. 用 Ctrl+S 保存为 `.cgs`。项目场景使用 CGS2 文本，预制体使用 CGP1 文本。未修改的模型、对应动画和材质槽可通过 GUID 引用，请把资源与 `.meta` 一起提交。自制或已修改的网格会内嵌保存。旧版 CGS1 仍可读取，备份和游戏启动快照继续使用自包含二进制格式。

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
- `src/CuiGuang.Core` 包含场景层级、相机、灯光、组件、资源、物理、导航与脚本运行时。通用玩法库在 `src/CuiGuang.Gameplay`，演示内容在 `extensions/CuiGuang.Demos` 和 `extensions/CuiGuang.Adventure`。
- `src/CuiGuang.Rendering` 使用 Direct3D 11 和半精度浮点 HDR 渲染目标。支持不透明、裁剪和透明混合材质、GPU 蒙皮、双级联阴影、粒子深度测试及可选的 BC1/BC3 纹理压缩。
- `src/CuiGuang.Editor` 使用 WPF 组织工具栏、层级、场景、游戏、属性检查器、项目和控制台。视口交替使用两张 WPF 位图，直接把最新完成的 BGRA 帧写入可用的后备缓冲。
- `src/CuiGuang.Player` 通过 Win32 窗口和 DXGI 交换链直接呈现，共用 Rust Studio 的 PlaySession、渲染器、GPU 界面和音频运行时。
- `tests/CuiGuang.Tests` 是独立的控制台测试程序。用临时文件生成测试模型，无需外部美术资源。

## 完整编辑器的位图视口

- 限制排队的帧数，保留最新完成的图像。CPU 向 Direct3D 11 提交绘制命令，等待 GPU 的工作跨帧完成。当前实现仍由 UI 线程提交命令，队列容量为两帧。设计参考 [UE5 并行渲染](https://dev.epicgames.com/documentation/unreal-engine/parallel-rendering-overview-for-unreal-engine)。
- 视口读取前用 `MapFlags.DoNotWait` 检查 GPU 是否就绪，忙时继续处理输入。缩略图继续使用同步读取。设计参考 [Godot 异步纹理读取](https://docs.godotengine.org/en/stable/classes/class_renderingdevice.html#class-renderingdevice-method-texture-get-data-async) 和 [Direct3D 11 Map 标志](https://learn.microsoft.com/en-us/windows/win32/api/d3d11/ne-d3d11-d3d11_map_flag)。
- 相机和方向光分别剔除各自视锥外的网格，避免漏掉画外物体投到画内的阴影。先绘制实体，再绘制湖面。视口的三角形数统计主视图选定精度后、GPU 遮挡剔除前的几何体。设计参考 [Cocos Creator 的场景与阴影剔除](https://github.com/cocos/cocos-engine/blob/v3.8.6/cocos/rendering/scene-culling.ts)。
- 坐标轴复用绘图对象，并与已显示帧的相机矩阵和物体位置对齐。高频鼠标拖动时，属性面板每帧只更新有变化的数字。

## 验证和发布

运行 `.\tools\Test-Engine.ps1` 可构建解决方案并执行全部常规检查和 Studio 文档检查。完成 Rust 发行包构建后，运行 `.\tools\Test-Engine.ps1 -Rust -Player .\build\CuiGuang-Studio-win-x64\classic\Player\CuiGuang.Player.exe` 可同时验证两套 Rust 测试和独立游戏的网络、热更新。

```powershell
dotnet run --project tests/CuiGuang.Tests -c Release
dotnet run --project src/CuiGuang.Editor -c Release -- --check
dotnet run --project src/CuiGuang.Editor -c Release -- --check --motion
.\publish.ps1
```

第二条命令验证撤销重做、组件运行、层级和存档、模型和材质预览、面板拆分与合并、浮动、布局往返、线框以及窗口缩放。截图和帧率记录位于 `work/check`。

第三条命令会在示例场景中自动移动相机并模拟连续拖动，每项预热 0.8 秒、测量约 4 秒，分别测试默认视口和放大视口。结果写在 `work/check/motion.txt`。帧间隔按应用更新视口的时间计算。P95 表示 95% 的采样不超过该值。这项测试不包括物理鼠标、桌面合成和显示器实际呈现的延迟。

**一键打包**　关闭正在运行的 `CuiGuang.exe`，双击源码根目录的 `打包.cmd`。看到「打包成功」后，同目录的 `CuiGuang.exe` 就是新版本。修改源码后再次双击即可更新。命令行也可运行 `.\publish.ps1 -SingleFile`。

使用 `.\publish.ps1 -Rust` 将 Rust 编辑器、渲染桥和完整编辑器一起发布到 `build/CuiGuang-Studio-win-x64`。不带参数时生成完整编辑器到 `build/CuiGuang-v1.0-preview-win-x64`。第三方库信息见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。

发布版可在独立的可写目录执行 `CuiGuang.Editor.exe --check --package` 生成测试项目和游戏，输出路径见 `work/check/demo.txt`。对导出的 `Game.exe` 使用 `--check`，会在工作目录写出 player.png 和 player-check.txt。请只运行自己信任的项目和游戏。

## 预览版范围

- 渲染支持 HDR 经纬全景、近似环境光照、法线与 ORM 贴图、独立材质槽、双级联阴影、屏幕空间反射、雾、泛光、景深、曝光、调色、实例化和自动 LOD。支持父级下的摄像机和方向光，每个视图选择一台主摄像机和一盏主方向光。最近的 64 个局部灯参与光照，点光源和聚光灯共享 12 个动态阴影面。LOD 默认关闭。详见[渲染与性能统计](docs/rendering.md)。
- GLB 和 glTF 支持骨骼与节点动画。使用首组四个权重，符合条件的网格由 GPU 蒙皮，缺少法线时回退到 CPU。透明物体按子网格中心排序，相交表面可能出现顺序误差。OBJ 以几何导入为主。
- 项目默认使用轻量物理。在「项目设置 → 三维物理」启用 BepuPhysics 后，可使用刚体旋转、摩擦和连续碰撞检测。切换物理后端会改变模拟结果，请重新验证回放。导航可用多层寻路与跨层连接。
- 预制体支持嵌套、对象和组件属性覆写、增删组件与子树。新模板按稳定标识匹配组件。旧模板首次仍按类型和序号匹配，建议先同步并保存再调序。场景内嵌网格和底色缓冲区有 512 MiB 预算。剪切变换不能完整保存在平移、旋转、缩放三个属性中。
- 构建窗口支持 Windows x64 独立游戏、Web 静态站点、Linux 桌面启动包、Android Gradle 工程和 iOS Xcode 工程。后四项共用 .NET WebAssembly 和 WebGL 2 播放器。详见[导出、部署和平台限制](docs/portable-player.md)。
