# 制作与发布工具

## 在同一个项目里试用新版功能

1. 在 Studio 打开 [摆荡工坊](../Samples/SwingLab/SwingLab.cgproject)。进入「编辑 → 项目设置 → 输入映射」，查看抓绳等动作的键鼠、手柄和触屏按钮。在「音频混音」调整音乐、音效和语音。保存后按 Ctrl+P 重新运行。个人改键可通过 `Input.RebindButton` 保存，`Input.ResetBinding` 恢复项目配置。
2. 在「项目设置 → 插件管理」选择「安装或升级」，指向 [浮动展示台插件](../examples/StudioPlugin)。按 F6 后可给场景对象添加 HoverDisplay 脚本。在插件的「工具与模板」菜单选择「从模板新建」，填写新项目名，再打开生成的 .cgproject。展示台模板自带独立脚本。
3. 在展示台的「项目设置 → 光照烘焙」先用预览质量，选择 2 × 2 探针，点「开始烘焙」。确认耗时和占用后，点「应用结果」再点底部「保存」。返回场景可用 Ctrl+Z 撤销，用 Ctrl+S 写入 .cgs。要移除结果，点「清除烘焙」后保存设置和场景。
4. 按 Ctrl+Shift+B 切换目标，选启动场景，点「发布检查与体积对比」。报告可保存成文本。成功构建后显示完整输出目录体积，并在下次检查时列出同平台各资源的增减。

## 从搭关卡到角色联调

| 操作 | 入口与适用范围 |
| --- | --- |
| 预制体覆写与冲突 | [实例同步](level-tools.md)。新版本按组件标识匹配，旧资源首次匹配仍依赖同类型序号。 |
| 模型刷新 | [模型工作台](modeling-plan.md)。场景中单独改变并内嵌的网格保留本地修改。 |
| 画地图 | [主视口瓦片工具](2d-components.md)。单选带 Tilemap 的对象，选择图层、画笔、矩形、填充或四邻拼接。 |
| 观察守卫 | [行为树](logic-assets.md)。载入守卫模板，选择观察场景。脚本用 ReportNoise 上报声音事件。 |
| 复用逻辑 | [蓝图函数](logic-assets.md#制作并复用带参数的函数)。每次调用隔离局部变量，可传两个数值参数并返回一个数值。 |
| 适配骨架 | [骨架与 IK](logic-assets.md#共享动作贴地和骨骼动力学)。共享 GLB 动作要求对应骨骼的坐标轴兼容。头发和衣物由绑定的骨链模拟。 |
| 存档与混音 | [输入、混音与存档示例](player-options.md)和[便携平台](portable-player.md)。建议为每个游戏设置独立应用标识，并用真实发布域名或宿主验证重启恢复。 |

## 静态光照

Windows 前向管线与延迟管线均可显示烘焙。使用延迟管线时，带烘焙信息的物体在 G-buffer 阶段完成着色。烘焙计算平行光遮挡、近处漫反射、环境光与反射探针。场景仍可使用动态阴影，关闭动态阴影后，烘焙阴影仍然可见。

- 每个静态物体生成一张线性 BGRA 光照贴图。预览、标准、精细分别使用每面 16、32、64 像素，按面朝向投影到六个分区。投影重叠时取外侧表面。室内凹面、深洞和超长地板建议拆成较小物体。透明材质与水面不参与，裁剪材质按实体计算。反弹色来自顶点和物体颜色。
- 祖先或自身带动画、刚体、脚本等动态组件的物体跳过静态烘焙。勾选「仅包含带静态碰撞体的对象」可进一步限制范围。每次最多处理 200 万个三角形，光照贴图累计上限 128 MiB。烘焙可取消，超时会保留之前的结果。
- 探针按场景静态范围沿 XZ 排布，也可选择场景对象的位置生成单个探针。物体使用最近探针的环境光和经纬反射贴图。静态物体移动后停用其原位置贴图，改变太阳方向后停用原静态阴影。场景换模、改变遮挡或光源后应重新烘焙。
- 代码可对场景副本调用 `LightBaker.Bake(copy, new BakeSettings(BakeQuality.Standard))`，在主线程调用 `LightBaker.Apply(scene, copy)`。请勿在计算期间编辑该副本。

## 虚拟几何缓存

桌面版首次构建后在 `%LOCALAPPDATA%\CuiGuang\ClusterCache` 缓存簇层级。相同顶点与索引内容可跨进程复用。缓存损坏、目录不可写或网格发生变化时自动重建。默认总预算为 1 GiB，单条最大 256 MiB，写入后按最近使用时间回收。宿主可设置 `GeometryCache.BudgetBytes`，设为 0 停用磁盘缓存。用 `GeometryCache.Hits` 和 `Builds` 观察本进程命中与重建次数。

## 本地插件与工具

在插件根目录创建 `Editor/cuiguang.plugin.json`。名称和标识必填，版本采用 1.2.0 等数字格式。下例展示全部可选字段，实际使用时可省略没有的依赖、工具和模板。

```json
{
  "Id": "studio.scene-tools",
  "Name": "场景工具",
  "Version": "1.2.0",
  "Dependencies": { "studio.common": "1.0.0" },
  "Tools": [
    { "Title": "打开检查窗口", "Assembly": "SceneTools.dll", "Type": "SceneTools.Inspector" }
  ],
  "Templates": { "测试关卡": "Templates/Level" }
}
```

- 插件启用时位于 `Assets/Plugins/<Id>`，可添加 Behaviour 脚本和托管程序集。Editor 子目录不会作为游戏资源导出。禁用后连同元数据移到 `Packages/Disabled`，恢复启用时移回。请把两个目录一同纳入版本控制。
- 安装与启用前检查依赖最低版本和循环引用。依赖正在被使用时禁止卸载或禁用。升级选择相同标识的更高版本，旧文件和卸载内容保留在 `Library/RemovedPackages`。更改插件会直接修改项目文件，取消设置窗口不会回滚这些操作。
- 工具程序集和模板路径相对于 Editor 子目录。工具类实现 `CuiGuang.Core.IStudioTool` 并提供无参数构造函数。在 `Open(string projectRoot, nint ownerWindow)` 中可创建自己的模态窗口并设置所有者。仅在用户选择工具并确认后加载程序集。模板目录需有 Assets，可选 ProjectSettings 与 .cgproject。新项目使用全新目录。
- 仅安装可信插件。请先备份有插件组件的项目，移除相关引用后再禁用插件。

## 发布检查

报告按游戏实际收集规则列出资源源文件体积、最大的十个文件、引用和平台差异。体积明细不含播放器、生成的快照、元数据和压缩开销。完整输出目录体积包含这些内容，其中 Android 与 iOS 是工程目录体积。对比记录只写入项目的 `Library/BuildReports`。不自动移除可能由脚本间接加载的资源。对脚本的平台检查使用文本匹配，仍需测试目标设备。

在 Rust 发行包根目录可运行以下命令获得 JSON 报告。检查不编译或运行游戏脚本。

```powershell
.\bridge\CuiGuang.StudioBridge.exe --review-game .\classic\Samples\SwingLab\SwingLab.cgproject Web
```

