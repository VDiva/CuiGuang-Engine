# 模型工作台

## 在项目里创建和打开模型

1. 在 Studio 内容浏览器中进入目标文件夹，点击「＋」或右键空白处，选择「新建 FBX 模型…」。输入名称并按 Enter，项目会创建带立方体的 `.fbx` 和对应的 `.meta`，并自动打开模型工作台。
2. 选中一个面按 E 挤出，按 Ctrl+S 保存回这个 FBX。工作台会通过本机 Blender 写出标准 FBX。需要在关卡中使用模型时，点「另存 GLB」并保存到项目的 `Assets` 目录。
3. 双击内容浏览器中的 FBX、OBJ、GLB、glTF 都会进入模型工作台。「导入模型…」可直接选择外部文件，也可以把模型从资源管理器拖到 Studio 打开。外部文件按副本编辑，首次保存时选择项目内的路径。要把已有的 OBJ、GLB 或 glTF 放入场景，请拖到视口或右键选择「添加到场景」。

「模式 → 模型工作台…」可以直接开始建模。工作台是引擎自带的独立窗口。新建初始 FBX、建模、雕刻、绑骨、绘制权重、制作关键帧动画和保存 GLB 都能在这里完成，无需安装 Blender。读取外部 FBX 和写入 FBX 需要本机 Blender。

![项目里的新建 FBX 模型](model-project-fbx.png)

## 先试机械臂

![模型工作台中的机械臂、两根骨骼和时间轴](model-studio.png)

1. 在左侧「示例」中点「机械臂」，按空格播放。底部时间轴的三个菱形对应第 0、24、48 帧。按空格暂停，拖动时间轴观察肘部运动。
2. 在第 24 帧，选中右侧「骨骼层级」里的第二根骨骼。左右拖动视口里的前臂骨骼，让它绕局部 Z 轴旋转。工作台会自动更新这一帧。要绕其他轴旋转，在右侧输入 XYZ 增量角度并应用。
3. 按 Ctrl+S，将模型保存到项目的 `Assets` 目录。回到 Studio，从内容浏览器把 GLB 拖入场景，按 Ctrl+P 运行。带动作的 GLB 会自动获得 `AnimatorComponent`。也可以在[动画控制器](logic-assets.md#动画控制器与状态机)里选它作预览模型。

## 从网格做到动作

| 模式 | 操作 |
| --- | --- |
| 网格建模 | 初始模型是立方体。点「新建」清空后可添加立方体、球体、圆柱体或平面。左键拖动面或顶点，按 X、Y、Z 限制移动方向，再按一次解除。选中面按 E 沿法线挤出，Delete 删除。相邻共边的同向共面三角形会一起选中。单个顶点只能移动，点空白取消选择后，数值变换作用于整个网格。 |
| 部件 | 选择「部件」后左键点一下网格，即可选中整个连通部件。可移动、旋转、缩放或删除，也可以将部件刚性绑定到指定骨骼。比如做机械臂时，把夹爪绑定到前臂骨骼，弯肘时夹爪就会跟随前臂转动并保持形状。 |
| 雕刻 | 点「细分网格」增加顶点，再用「堆积」「膨胀」或「平滑」笔刷。左键绘制，Ctrl 反向，Shift 临时平滑，方括号键调半径。勾选「X 轴对称」后，笔刷会同时作用于模型原点左右两侧。 |
| 骨骼绑定 | 在正视图点「绘制骨链」，拖出第一根骨骼，再拖出子骨。右侧能改名和调整骨头、骨尾的位置。点「自动权重」按顶点到骨段的距离绑定。未绑骨的网格也可点「快速双骨」，沿高度创建两根骨骼并分配权重。 |
| 权重绘制 | 在右侧选骨骼，蓝色表示影响小，红色表示影响大。左键增加权重，Ctrl 加左键减少权重。每个顶点最多受两根骨骼影响。「整模绑定到当前骨」会替换全模型的权重。 |
| 关键帧动画 | 在第 0 帧按 I 记录整套姿态。移到第 24 帧拖动骨骼自动插帧。再移到第 48 帧点「恢复静止姿态」，就能预览一次往返。可复制、粘贴姿态，按 Delete 删除当前关键帧。要调整帧率或预览范围，填写左侧数值后点「应用时间」。 |

右键拖动环绕，中键拖动平移，滚轮缩放，F 聚焦全部。Ctrl+Z 撤销，Ctrl+Y 重做，Esc 取消正在进行的拖动。输入数值后先把焦点切回视口，再用单键快捷键。

## 保存与交换

工作台能识别项目中新建的 FBX，Ctrl+S 会保存到原文件。工作台会在项目的 `Library/ModelStudio` 中缓存编辑用的 GLB，按资源 ID 和 FBX 文件内容匹配，避免反复转换把少量手工关键帧变成逐帧采样。清理本地缓存、换电脑或用外部程序修改 FBX 后，工作台会重新读取实际文件并按副本打开。建议另存一份 GLB 随项目一起管理。

其他导入文件按副本打开，默认另存 GLB。Ctrl+Shift+S 可换名保存。模型按三角网格编辑，保留一组 UV，重新计算法线。导入时会合并网格，材质与贴图需要另行设置。遇到不支持的骨骼或动作，工作台会询问是否仅打开静态网格副本。

**保存后刷新关卡**　在当前项目中覆盖原有 GLB、glTF 或 OBJ，保留同名 `.meta` 和资源标识。Studio 会自动同步当前场景里该模型的外链实例，保留变换、组件、关联材质和实例单独调整的材质字段。glTF 在项目内引用的外部缓冲和贴图也会触发刷新。Ctrl+Z 可整批撤销，Ctrl+S 保存同步后的场景。若导入失败或导入动画的片段名称、顺序不兼容，场景会保留原数据。需要时可在内容浏览器右键模型，手动更新关联对象。另存为新资源和已经内嵌保存的私有网格不属于这次自动替换。

| 格式 | 用途与限制 |
| --- | --- |
| GLB | 默认保存格式。一个文件可保存网格、UV、骨架、蒙皮和一个动作，能重开继续编辑。帧率和骨尾位置放在 `extras` 中。动作时长取决于最后一个关键帧，要保留末尾停顿请在结束帧插入相同姿态。 |
| glTF | 支持导入。外部缓冲区和贴图须位于模型目录或子目录内，不支持链接。编辑后保存为 GLB。 |
| OBJ | 导入和导出静态网格。导出采用静止姿态，骨骼与动作仅保留在工作台中，需另存 GLB。 |
| FBX | 通过本机 Blender 后台转换，已用 Blender 5.3 验证双骨单动作往返。转换可能增加采样帧。点「在 Blender 中继续」会先保存 GLB，再启动 Blender 并导入该文件。 |

GLB、glTF 和 OBJ 的导入上限为 128 MiB，glTF 含外部资源。工作台最多支持 25 万个顶点、50 万个三角面、256 根骨骼和 16,384 个关键帧。动画使用一套骨架的局部旋转和四元数插值。导入复杂角色时，请先单独导出所需动作，限制为每顶点两根骨骼，烘焙为固定帧率的原地线性旋转动画。形态键、多骨架、动态位移或缩放轨道暂不支持。

## 通过 MCP 制作动作

按 [MCP 接入说明](mcp.md)连接 Studio 后，可以让外部 AI 在工作台里创建一根会弯曲的方柱。以下每行是一次调用。假设 `session_list` 返回目标场景的 `sessionId` 为 1234，`model_create` 返回 `modelId` 为 5678、`version` 为 1。实际使用时替换为返回值，并选一个尚未使用的 GLB 文件名。

| 工具 | arguments |
| --- | --- |
| `session_list` | `{}` |
| `model_create` | `{"sessionId":1234}` |
| `model_transform` | `{"modelId":5678,"ifVersion":1,"scale":[0.25,1,0.25]}` |
| `model_subdivide` | `{"modelId":5678}` |
| `model_bind` | `{"modelId":5678,"mode":"quick"}` |
| `model_keyframe` | `{"modelId":5678,"action":"set","frame":0}` |
| `model_keyframe` | `{"modelId":5678,"action":"set","frame":24,"bone":1,"rotation":[0,0,60]}` |
| `model_keyframe` | `{"modelId":5678,"action":"set","frame":48,"bone":1,"rotation":[0,0,0]}` |
| `model_animation` | `{"modelId":5678,"action":"seek","frame":24}` |
| `model_capture` | `{"modelId":5678}` |
| `model_save` | `{"modelId":5678,"path":"Assets/弯曲方柱.glb"}` |
| `asset_apply` | `{"sessionId":1234,"path":"Assets/弯曲方柱.glb"}` |

第 24 帧时，第二根骨骼绕局部 Z 轴转了 60 度，截图里能看到方柱弯曲。最后两步会写入模型并将它放进场景，场景本身尚未保存。要接着编辑手动打开的工作台，用 `model_list` 找到窗口，再用 `model_get` 核对选区和版本。与人协作时，可在每次编辑时将最新返回的 `version` 作为 `ifVersion` 传入。详见[工作台工具和文件限制](mcp.md#模型工作台工具)。

## 运行与验证

单文件版可直接运行 `CuiGuang.exe --model-studio`，也可依次传入项目目录和模型路径。源码版可运行以下命令，输出目录须尚未创建。

```powershell
dotnet run --project src/CuiGuang.StudioBridge -c Release -- --check-model-studio work/model-check
```

检查涵盖项目 FBX 新建与重名保护、网格、雕刻、骨骼、关键帧、MCP 编辑、视口选取、撤销和文件回读，输出工作台截图、机械臂 GLB 和 OBJ。设置环境变量 `CUIGUANG_TEST_BLENDER=1` 可附加 FBX 写回、关键帧缓存和外部修改检查。

工作台独立实现。设计时参考了 Blender 的[网格挤出](https://github.com/blender/blender/blob/main/source/blender/editors/mesh/editmesh_extrude.cc)、[雕刻笔刷](https://github.com/blender/blender/blob/main/source/blender/editors/sculpt_paint/mesh/brushes/draw.cc)和[关键帧操作](https://github.com/blender/blender/blob/main/source/blender/editors/animation/keyframing.cc)。安装包不包含 Blender 源码或二进制程序。FBX 转换和继续编辑通过独立进程调用安装在 `Program Files\Blender Foundation\Blender *` 下的 Blender。[Blender 许可说明](https://github.com/blender/blender/blob/main/COPYING)

## 后续方向

后续可扩展多动作片段、骨骼位移与缩放曲线、UV 展开。
