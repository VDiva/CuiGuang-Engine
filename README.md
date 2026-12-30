# CuiGuang-Engine

## 淬光引擎 · CuiGuang Engine

Windows x64 上的 C# 实时 3D 编辑器原型。v0.1 启动后打开「云霞渡」，整座庭院由程序化网格构成，可以逐个选择山门、檐瓦、灯笼、树木、石阶和湖面。所有光照、山雾、天空和水面均在本地实时渲染。

![淬光编辑器实机截图](docs/editor.png)

## 第一次运行

**运行包**　解压后双击 `CuiGuang.Editor.exe`，已包含 .NET 运行时。若驱动不支持 D3D11 硬件渲染，引擎自动尝试 Windows WARP 软件渲染，也可以用 `CuiGuang.Editor.exe --warp` 强制启用。软件模式会限制分辨率和帧率。

**源码**　使用 Windows 10/11 x64 和 .NET 8 SDK。双击 `Run.cmd`，或打开 `CuiGuangEngine.sln`，将 `CuiGuang.Editor` 设为启动项目。首次构建需要联网还原 NuGet 包。

```powershell
dotnet build CuiGuangEngine.sln -c Release
dotnet run --project src/CuiGuang.Editor -c Release
```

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

1. 在底部「项目」选择「模型」，双击立方体，或将它拖入场景。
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
| 切换网格、放大视口 | G、Shift + 空格 |
| 新建、打开、保存、另存为 | Ctrl+N、Ctrl+O、Ctrl+S、Ctrl+Shift+S |
| 导入模型、导出视口图片 | Ctrl+I、F12 |
| 撤销、重做、复制、删除 | Ctrl+Z、Ctrl+Y、Ctrl+D、Delete |
| 预览、停止、查看帮助 | Ctrl+P、Esc、F1 |

「场景」使用自由相机，「游戏」使用主摄像机。选择「平行光」后修改 X、Y 旋转角可改变太阳高度和方位。窗口之间的分隔条可拖动。

## 代码结构

- `src/CuiGuang.Core` 包含场景、对象、组件、相机、三角形拾取、网格生成、模型加载和 CGS1 序列化。
- `src/CuiGuang.Rendering` 通过 Vortice.Windows 调用 Direct3D 11。HLSL 实现 GGX 材质、方向光与阴影贴图、灯笼局部光、环境遮蔽、泛光及程序化大气和水面。显卡支持时使用 4× MSAA。
- `src/CuiGuang.Editor` 使用 WPF 组织工具栏、层级、场景、游戏、属性检查器、项目和控制台。视口交替使用两张 WPF 位图，直接把最新完成的 BGRA 帧写入可用的后备缓冲。
- `tests/CuiGuang.Tests` 是独立的控制台测试程序。用临时文件生成测试模型，无需外部美术资源。

## 移动时的渲染流程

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

发布脚本将独立程序生成到 `build/CuiGuang-v0.1-win-x64`。第三方库信息见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。

## v0.1 范围

- 支持 OBJ 几何和静态 glTF 2.0 / GLB 三角网格。glTF 可读取顶点色、底色贴图、金属度和粗糙度系数，导入时自动缩放并放到视角前。暂不处理 OBJ 的 MTL、骨骼动画、压缩几何、透明混合及完整贴图通道。
- 单一主摄像机和方向光。层级支持父子嵌套和同级排序，暂不支持预制体继承。资产面板展示当前场景、可复用模型和材质预设。材质调整覆盖对象的全部材质槽。
- 内置两个 C# 运行时组件。新增自定义组件需修改源码、登记类型并重新编译。当前尚无用户脚本热加载、物理模拟或独立游戏导出。
- 场景格式为原型格式，网格和纹理缓冲区总量限 512 MiB。当前预览以桌面窗口为目标，复杂模型和大贴图的性能需按场景实测。
