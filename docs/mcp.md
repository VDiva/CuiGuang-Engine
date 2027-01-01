# 让外部 AI 操作淬光 Studio

同一份 MCP 配置可操作正在编辑的场景、[2D 骨骼角色](#2d-骨骼角色)和[模型工作台](modeling-plan.md#通过-mcp-制作动作)。可以让 AI 设计角色、搭骨架、制作动画、截图检查，再将角色放进场景。

## 连接到正在编辑的场景

1. 启动新版淬光 Studio，打开一个可信项目和场景。停留在项目中心时没有场景会话。
2. 在「编辑 → 首选项 → 外部 AI 与 MCP」查看本机访问开关。用 Codex 时点击「复制 Codex 配置」，将复制的配置段放进 `config.toml`。使用 JSON 时点击「复制 MCP 配置」，把 `cuiguang` 项合并到客户端已有的 `mcpServers` 中。客户端若使用命令表单，填写引擎可执行文件的绝对路径，参数单独填 `--mcp`，传输选 stdio。
3. 让客户端重新加载配置，先让 AI 「列出淬光中打开的场景，告诉我场景路径和选中的对象，暂时不做修改」。确认路径正确后再开始编辑。

例如单文件版安装在 `D:\CuiGuang` 时，JSON 配置如下。

```json
{
  "mcpServers": {
    "cuiguang": {
      "command": "D:\\CuiGuang\\CuiGuang.exe",
      "args": ["--mcp"]
    }
  }
}
```

使用 TOML 的客户端可按对应的服务器配置格式添加。以下示例使用 Codex 的配置结构。

```toml
[mcp_servers.cuiguang]
command = 'D:\CuiGuang\CuiGuang.exe'
args = ["--mcp"]
```

目录版可使用 `cuiguang-studio.exe` 或同目录下的 `bridge\CuiGuang.StudioBridge.exe`，参数均为 `--mcp`。源码版先运行 `.\src\CuiGuang.StudioRust\Build.ps1`，用 `src\CuiGuang.StudioRust\target\release\cuiguang-studio.exe` 打开场景。源码版客户端可使用 `dotnet` 和两个参数，即编译好的 `src\CuiGuang.StudioBridge\bin\Release\net10.0-windows\CuiGuang.StudioBridge.dll` 的绝对路径、`--mcp`。

如果客户端只列出场景工具，请检查 `--mcp` 指向的程序是否与正在运行的 Studio 和工作台来自同一新版安装，重启服务并刷新工具列表。

## 试一次可撤销的编辑

> 在我打开的测试场景里建一个叫「路标」的立方体，放在 (0, 1, 0)，缩放为 (0.25, 2, 0.25)。选中并聚焦它，截一张视口图给我看。先别保存。

客户端可按以下顺序调用。假设 `session_list` 返回的目标 `sessionId` 为 1234，创建结果的 `selected` 为 5。实际调用要用刚读到的数字。

| 工具 | arguments |
| --- | --- |
| `session_list` | `{}` |
| `scene_get` | `{"sessionId":1234}` |
| `object_create` | `{"sessionId":1234,"shape":"cube","name":"路标"}` |
| `object_transform` | `{"sessionId":1234,"id":5,"position":[0,1,0],"scale":[0.25,2,0.25]}` |
| `object_select` | `{"sessionId":1234,"id":5,"focus":true}` |
| `viewport_capture` | `{"sessionId":1234}` |

上述创建和变换各占一条撤销记录。期间没有其他编辑时，按两次 Ctrl+Z 即可恢复。截图只包含主视口，最长边为 1280 像素，按 PNG 图像返回。客户端需支持 MCP 图像结果才能显示。

## 场景工具

| 功能 | 工具与用法 |
| --- | --- |
| 窗口 | `session_list` 查找窗口。只有一个窗口时可省略 `sessionId`。多个窗口必须指定。用 `session_info` 查看当前场景、选择、运行状态、可用的 `shapes` 和 `componentTypes`。 |
| 查询 | `scene_get` 和 `asset_list` 可传 `search`、`offset`、`limit`。每页默认 100 条，最多 200 条。`object_get` 可指定对象 `id`，默认读取选中对象。 |
| 对象 | `object_create`、`object_rename`、`object_duplicate`、`object_reparent`、`object_delete`。根级的 `parent` 为 -1。复制和删除会包含子对象。 |
| 变换与查看 | `object_transform` 一次设置局部位置、欧拉角（度）、缩放或启用状态。`object_select` 可加 `focus:true`，`viewport_capture` 获取场景或游戏画面。 |
| 组件 | `component_add` 用类型名，`component_set` 和 `component_remove` 用组件 `index`。先从 `object_get` 取字段名、格式和选项。 |
| 资源 | `asset_apply` 用 `asset_list` 返回的 `Assets/...` 路径。模型和预制体可指定 `parent`。材质、动画、特效、现有脚本等按目标对象 `id` 应用。 |
| 历史和保存 | `history_undo`、`history_redo` 和手工编辑共用历史。`scene_save` 会保存当前场景里包括人工操作在内的所有未保存修改。新场景需先在 Studio 指定保存位置。 |
| 运行 | `script_diagnose` 调用 F6 脚本编译检查。`play_control` 的 `action` 支持 `play`、`pause`、`step`、`resume`、`stop`。启动游戏会执行该项目的脚本。 |

## 2D 骨骼角色

先打开项目场景，再给 AI 一条任务。

> 在当前项目新建 Assets/星灯.cgrig2d，使用内置角色。保留原有动作，加一段一秒钟的点头动画，让头在半秒时低下 14 度再回正。给我看动作开始和半秒时的两张图。把角色挂到新的空对象上，选中点头动作，先别保存场景。

每次调用都用 `session_list` 查到的**场景** `sessionId`。下表省略了这个参数。`ifVersion` 要换成最近一次读取或写入返回的顶层 `version` 字符串，`id` 要换成创建对象时返回的 `selected`。

| 工具 | arguments |
| --- | --- |
| `rig2d_create` | `{"path":"Assets/星灯.cgrig2d","template":"demo"}` |
| `rig2d_get` | `{"path":"Assets/星灯.cgrig2d","summary":true}` |
| `rig2d_update` | `{"path":"Assets/星灯.cgrig2d","ifVersion":"上一步的版本","clip":{"name":"点头","duration":1,"loop":true,"keys":[{"bone":"head","time":0,"curve":"smooth"},{"bone":"head","time":0.5,"rotation":-14,"curve":"smooth"}]}}` |
| `rig2d_pose` | `{"path":"Assets/星灯.cgrig2d","clip":"点头","time":0.5}` |
| `rig2d_capture` | `{"path":"Assets/星灯.cgrig2d","clip":"点头","time":0}` |
| `rig2d_capture` | `{"path":"Assets/星灯.cgrig2d","clip":"点头","time":0.5,"showBones":true}` |
| `object_create` | `{"shape":"empty","name":"星灯"}` |
| `asset_apply` | `{"path":"Assets/星灯.cgrig2d","id":5}` |

然后用 `object_get` 查找该对象的 `Skeleton2DComponent` 组件索引和 `Clip` 字段，调用 `component_set` 选用 `点头`。未指定动作时播放第一段。

**从头制作角色。** `rig2d_create` 可选 `template:"blank"` 从一根根骨开始，省略时使用示例。也可省略 `template`，直接传入完整的 `rig`。下面的角色由一个圆脑袋和一对跟着头部倾斜的眼睛组成。

```json
{
  "path": "Assets/小蓝.cgrig2d",
  "rig": {
    "bones": [
      {"name": "root", "length": 20},
      {"name": "head", "parent": "root", "y": 50, "length": 36}
    ],
    "slots": [
      {"name": "face", "bone": "head", "shape": "ellipse", "width": 100, "height": 86, "color": "#70DAF0"},
      {"name": "left", "bone": "head", "shape": "ellipse", "x": -16, "width": 9, "height": 17, "color": "#163345"},
      {"name": "right", "bone": "head", "shape": "ellipse", "x": 16, "width": 9, "height": 17, "color": "#163345"}
    ],
    "clips": [
      {"name": "歪头", "duration": 2, "loop": true, "keys": [
        {"bone": "head", "time": 0, "rotation": -12, "curve": "smooth"},
        {"bone": "head", "time": 1, "rotation": 12, "curve": "smooth"}
      ]}
    ]
  }
}
```

- 骨骼 `bones` 按父骨在前、子骨在后排列，`parent` 填父骨名称。原点是父骨起点，X 向右、Y 向上，按像素定位，骨沿局部 +X 伸展，逆时针为正角度。默认 100 像素对应一个场景单位。
- 附件 `slots` 从后往前绘制，中心相对绑定骨起点定位。`shape` 支持 `rect`、`ellipse`、`triangle` 和 `image`。图片用 `texture` 指定项目内现有 PNG，例如 `Assets/Parts/hand.png`，可先用 `asset_list` 查找。
- 动作 `clips` 的 `duration` 和关键帧 `time` 单位为秒。每个关键帧的 `x`、`y`、`rotation` 是相对绑定姿势的增量，`scaleX`、`scaleY` 默认 1。`curve` 控制到下一帧的过渡，支持 `linear`、`smooth`、`step`。循环动作没有末帧时自动过渡回开头。
- `rig2d_get` 默认返回完整 `rig`，加 `summary:true` 可快速查看骨名、附件名、网格大小、IK 约束和动作列表。`rig2d_update` 只替换传入的整组 `bones`、`slots`、`ik` 或 `clips`。只改一个动作时用 `clip` 传完整动作，同名替换，异名新增。单次请求上限为 256 KiB。
- `rig2d_pose` 返回各骨的起点和终点，`rig2d_capture` 返回 PNG。默认采样第一段动作的第 0 秒。可传 `setup:true` 并省略 `clip` 和 `time` 查看绑定姿势。

**保存和冲突。** 资源路径必须位于当前项目已存在的 `Assets/` 目录内。创建时同名文件和对应 `.meta` 都不能存在。工具读取磁盘上的版本，不包含编辑器中尚未保存的改动。创建和更新立即写入资源文件，版本不符时先重新读取并核对差异。`history_undo` 可撤销场景挂载，无法撤销文件写入。

### 从一张 PNG 生成角色

> 先识别 Assets/立绘.png，给我看关节标注图。对照图片检查人物左右手和膝盖，纠正偏移后生成 Assets/立绘角色.cgrig2d。保留原图，自动拆分身体部件、补全关节处的遮挡、绑定网格和 IK，展示一个生成动作的关键姿势。

两项工具直接使用当前项目里的 PNG 和淬光骨骼资源，无需安装 Spine。先用 `asset_list` 找到图片，再调用 `rig2d_recognize`。每次调用均需使用目标场景的 `sessionId`。下表中的 `H` 替换成第一次识别返回的 `imageVersion`，示例坐标和动作名称以实际图片及返回值为准。

| 工具 | arguments |
| --- | --- |
| `rig2d_recognize` | `{"image":"Assets/立绘.png","background":"auto"}` |
| `rig2d_recognize` | `{"image":"Assets/立绘.png","background":"auto","ifImageVersion":"H","joints":{"wrist.L":[375,296]}}` |
| `rig2d_from_image` | `{"image":"Assets/立绘.png","path":"Assets/立绘角色.cgrig2d","background":"auto","ifImageVersion":"H","joints":{"wrist.L":[375,296]},"fill":true}` |
| `rig2d_capture` | `{"path":"Assets/立绘角色.cgrig2d","setup":true,"showBones":true}` |
| `rig2d_capture` | `{"path":"Assets/立绘角色.cgrig2d","clip":"挥手","time":0.8}` |

- **素材。** 建议用单个正面全身人物，四肢与躯干之间留出空隙。PNG 每边 32 至 4096 像素，文件最多 32 MiB。长边超过 1600 像素时缩小处理。背景参数 `background` 支持自动处理 `auto`、保留 `keep` 和去背景 `remove`。
- **检查识别。** `rig2d_recognize` 只读，返回原图 `width`、`height`、识别方法 `method`、置信度 `confidence`、关节 `joints` 和提示 `warnings`。MCP 响应里有一张单独的标注 PNG，传 `preview:false` 可省略。若从标注图取点，横坐标乘 `width / previewWidth`，纵坐标乘 `height / previewHeight`。大头角色、肢体交叉或衣物遮挡时，应对照原画检查关节。
- **纠正关节。** 每个点用原图像素 `[x,y]`，左上角为原点，向右、向下为正，即使预览图已缩放也相同。中线为 `head`（头中心）、`neck`、`pelvis`。左右各有 `shoulder`、`elbow`、`wrist`、`hand`（指尖）、`hip`、`knee`、`ankle`、`foot`（脚尖），加后缀 `.L` 或 `.R`。`.L` 是人物左侧，正面朝向观者时位于画面右边。只传需要修正的点。识别不会保存修正，创建时须再传入同一组 `joints` 和 `background`。
- **创建。** 可直接调用 `rig2d_from_image`，只需 `image` 和新文件 `path`。传入 `ifImageVersion` 后，原图发生变化会拒绝生成，便于重新校正。角色文件和同名 `.parts` 贴图目录一起创建，已存在时拒绝覆盖。默认用邻近颜色延伸关节遮挡，`filledPixels` 返回补全像素数，可传 `fill:false` 关闭。原图中被完全挡住的图案仍需手工补画。
- **查看动作。** `clips` 包含待机、行走、挥手和攻击，`ik` 返回手脚的四个目标约束。先用 `rig2d_capture` 核对动作，再根据 `directory`、`textures`、`bones` 和 `meshes` 查找需要修改的部件。继续刷权重或修改动画时，`ifVersion` 使用角色文件的 `version`。

### 自动绑骨、刷权重与 IK

> 用项目里的正面人物 PNG 做一份新角色。按图片大小建一个图片附件，自动生成正面人形骨架和网格。检查手腕附近的权重，减弱前臂对手指的影响。给左前臂加双骨 IK，移动目标骨做一秒钟的抬手动作。给我看起始和抬手时的图片及手腕坐标。

下面用一条矩形布带演示完整流程。每次调用都带上目标窗口的 `sessionId`。把表中的 `V` 换成上一次成功返回的 `version`，按实际返回的 `generatedBones` 和 `ik[].target` 填写骨名。

| 工具 | arguments |
| --- | --- |
| `rig2d_create` | `{"path":"Assets/布带.cgrig2d","rig":{"bones":[{"name":"root"}],"slots":[{"name":"cloth","bone":"root","x":60,"width":120,"height":24,"color":"#FF7040"}],"clips":[{"name":"待机","duration":1,"keys":[]}]}}` |
| `rig2d_bind` | `{"path":"Assets/布带.cgrig2d","ifVersion":"V","slot":"cloth","prefix":"strip","count":3,"axis":"x","columns":12,"rows":4,"influences":3}` |
| `rig2d_weights` | `{"path":"Assets/布带.cgrig2d","slot":"cloth","limit":65}` |
| `rig2d_weight` | `{"path":"Assets/布带.cgrig2d","ifVersion":"V","slot":"cloth","strokes":[{"bone":"strip2","x":40,"y":0,"radius":12,"strength":0.25}]}` |
| `rig2d_ik` | `{"path":"Assets/布带.cgrig2d","ifVersion":"V","action":"add","tip":"strip3","length":2,"bendPositive":true}` |
| `rig2d_animate` | `{"path":"Assets/布带.cgrig2d","ifVersion":"V","name":"卷起","duration":1,"keys":[{"bone":"strip3.ik.target","time":0,"curve":"smooth"},{"bone":"strip3.ik.target","time":0.5,"x":-30,"y":36,"curve":"smooth"}]}` |
| `rig2d_weights` | `{"path":"Assets/布带.cgrig2d","slot":"cloth","clip":"卷起","time":0.5,"limit":65}` |
| `rig2d_capture` | `{"path":"Assets/布带.cgrig2d","clip":"卷起","time":0.5,"showBones":true}` |

- **建骨。** `rig2d_bind` 传 `prefix` 会在附件所属骨下新建并绑定骨骼。`axis` 选 `x`、`y` 或默认的 `auto` 长边，`count` 为 1 至 32，默认 3。正面人物使用 `"axis":"humanoid"`，省略 `count`。它根据附件矩形按比例布置 15 根骨骼，使用前请裁掉多余留白，绑定后检查关节位置。
- **校正关节。** 通过 `rig2d_get` 读取 `rig.bones`，调整骨骼的绑定位置、旋转或长度。再用 `rig2d_update` 传入完整 `bones` 数组和 `"keepMeshPose":true`，省略 `slots`。工具会重算骨骼局部坐标，保持蒙皮顶点的绑定位置。默认关闭，此时顶点会跟随骨骼移动。可在调整前后用 `rig2d_weights` 对照顶点的 `x,y`。
- **重新分配权重。** 省略 `prefix`，用 `bones:["arm","forearm"]` 指定已有骨骼，省略 `bones` 则排除 IK 目标后使用其余全部骨骼。新网格默认横向 8 段、纵向 6 段，各可选 1 至 63。已有网格保留几何和 UV，使用 `rebuild:true` 才重建分段。两种操作都会重算权重。`influences` 控制每点参与的骨骼上限，范围 1 至 8。`falloff` 越大越偏向近骨，范围 0.1 至 8。
- **刷权重。** `rig2d_weights` 通过 `offset` 和 `limit` 分页，默认每页 50 点，最多 200 点。画笔用绑定姿势下的角色像素坐标 `x,y`，动画中的坐标是 `posedX,posedY`。每次 `rig2d_weight` 按顺序刷 1 至 64 笔，半径 `radius` 为像素，`strength` 为 -1 至 1，负数减弱、正数增强。工具自动归一化并按笔返回 `painted` 顶点数。任一笔参数无效则整批不保存。
- **自定义网格。** 可通过 `rig2d_create` 或 `rig2d_update` 设置附件的 `mesh`。`vertices` 最多 4096 点，左上角 UV 为 (0,0)。每点含 `u`、`v`、`weights`，每项权重含 `bone`、骨骼局部坐标 `x,y` 和正数 `weight`，各项之和为 1。`triangles` 每三个从 0 开始的顶点索引表示一个三角形。
- **调整 IK。** `rig2d_ik` 的 `action:"add"` 可传末端骨 `tip` 和骨数 `length`（1 或 2），也可改传 `constraint:{"name":"左手","bones":["arm","forearm"],"target":"handGoal"}` 使用已有目标骨。目标骨须在受控分支外。用 `action:"edit"` 和 `name` 修改 `target`、`mix`（0 至 1）或 `bendPositive`。用 `action:"remove"` 和 `name` 删除约束，保留目标骨及其动画。
- **生成动作。** `rig2d_animate` 可指定 `preset` 和 `bones` 生成完整循环动作，替换同名动作。按骨链顺序传入 `bones`，`wave` 依次摆动，`sway` 同步摆动，`bounce` 沿父骨局部 Y 轴平移。`duration` 默认 1 秒，`amplitude` 默认 20，摆动用度数，平移用像素。要保留已有轨道时，改传 `keys`，仅替换骨名和时间均相同的整帧。

### Spine 交换

| 工具 | arguments |
| --- | --- |
| `rig2d_spine_export` | `{"path":"Assets/布带.cgrig2d","ifVersion":"V","spine":"Assets/布带.json"}` |
| `rig2d_spine_import` | `{"path":"Assets/布带回读.cgrig2d","spine":"Assets/布带.json","images":"Assets/布带.images"}` |

`path` 总是淬光角色文件，`spine` 总是 Spine 文件。两者及图片都须位于当前项目的 `Assets` 内。JSON 导出默认使用 4.2，可加 `spine43:true` 输出 4.3。导出同时创建同名 `.images` 目录。导入默认读取 JSON 中的贴图目录，必要时用 `images` 指向独立 PNG 所在目录。输出使用新名称，文件和图片目录均不会覆盖。

原生 `.spine` 工程将 `spine` 路径换成对应扩展名即可，需要本机已安装、激活的 Spine 4.2 或 4.3。工程导出还会保留同名 JSON 和 PNG。多骨架工程请先在 Spine 中按骨架分别导出 JSON。转换后检查返回的 `warnings`，再用 `rig2d_capture` 核对关键姿势。

## 模型工作台工具

**选择窗口。** 已经手动打开工作台时，调用 `model_list`，按 `projectRoot`、`name` 和 `path` 核对目标。需要新窗口时，给 `model_create` 或 `model_open` 传入场景的 `sessionId`。后续工作台工具用返回的 `modelId`。同类窗口有多个时必须指定对应 ID。场景和各个工作台分别维护自己的文档和撤销记录。

| 功能 | 工具与用法 |
| --- | --- |
| 新建与打开 | `model_create` 默认打开未保存的立方体。传 `empty:true` 从空网格开始，或传新路径 `path` 直接创建立方体 FBX。`model_open` 按 `path` 打开 FBX、OBJ、GLB 或 glTF。骨架或动画不兼容时，可传 `staticOnly:true` 仅打开静态网格副本。 |
| 查询 | `model_get` 读文档版本、选区、当前材质槽 `activeSlot`、包围盒、帧和保存状态。`model_geometry` 的 `kind` 选 `vertices`、`faces`、`parts`、`materials`、`bones` 或 `keys`。按 `offset`、`limit` 分页，每页最多 200 项。面数据包含材质槽 `slot`，材质数据包含参数、贴图名和面数。读关键帧时可指定 `bone`，默认 0。 |
| 网格 | `model_primitive` 添加并选中部件。`model_select` 的 `mode` 可选 `face`、`part`、`vertex`、`all`。面和连通部件用三角面编号作 `index`，全选省略编号。`model_transform` 对选区缩放、旋转或平移，`position` 是位移量。 |
| 材质 | `model_material` 用 `action` 新增、修改、选取、分配或移除材质槽。新建部件默认使用当前槽，也可传 `slot`。 |
| 改形 | `model_extrude` 沿法线挤出选中面。传 `inset:0.2` 会让新面向中心收缩 20%，用负的 `distance` 做凹槽。`model_delete` 删除面或部件。`model_sculpt` 支持 `draw`、`inflate`、`smooth` 和 `mirrorX` 对称绘制。 |
| 细分 | `model_subdivide` 默认将整模每个三角形平分为四个。传 `smooth:true` 做一次 Loop 平滑细分，同时指定 `face` 则只细分该面所属部件。 |
| 骨骼与权重 | `model_bone_add` 用 `parent`、`head`、`tail` 建骨，根骨的 `parent` 为 -1。`model_bone_edit` 调整名称和端点。`model_bind` 支持快速双骨 `quick`、自动权重 `auto`、整模刚性绑定 `rigid` 和部件绑定 `part`。后两者需传 `bone`，部件还需传 `face`。`model_weight` 为指定骨骼绘制权重。 |
| 动画 | `model_get` 返回当前动作索引 `clip` 和动作列表 `clips`。`model_animation` 用 `select` 加从 0 开始的 `clip` 切换动作，支持 `seek`、`play`、`pause`，以及用 `settings` 设置当前动作的 `fps` 和结束帧 `endFrame`。`model_keyframe` 用 `set` 记录姿态或 `delete` 删除整帧。传 `bone` 和 `rotation` 可指定该骨骼的绝对局部 XYZ 角度。 |
| 查看与撤销 | `model_view` 用 `mode: "shape"` 或 `mode: "material"` 切到曲面或材质面板，用布尔值 `sky`、`smooth`、`wire` 控制天空球、平滑着色和线框。预览设置不会改动模型。`model_capture` 返回当前模型视口 PNG。`model_undo`、`model_redo` 与工作台手工编辑共用历史。 |
| 引擎预览 | `model_view.shading` 可选 `lit`（默认，项目渲染管线）、`unlit`（基础色）、`normal`（世界法线）、`simple`（简易显示）。`exposure` 是 –3 到 3 的曝光补偿，`shadows` 和 `highQuality` 为布尔值。`model_get.camera` 返回 `pipeline`、`renderPath` 和实际显示模式，权重绘制期间为 `weights`。 |

**核对编辑版本。** 工作台写操作可带上最近一次读取或编辑返回的 `version` 作为 `ifVersion`。版本不符时请求会被拒绝，先用 `model_get` 重新核对。撤销可能恢复旧版本，单纯改变选区或视角不会更新文档版本。顶点、三角面和骨骼编号从 0 开始，修改网格结构后重新查询。雕刻和权重工具都需传 `radius`、`strength`，并在模型空间中指定一个 `center` 或 1 到 128 个 `points`。

**保存与导出。** 模型工具的文件参数只接受当前项目内的 `Assets/...` 相对路径。目标目录须已存在，新文件名及对应的 `.meta` 不能被占用。未关联项目的工作台可编辑和截图，无法通过 MCP 写入文件。

- `model_save` 传新路径会另存为 GLB 或 FBX，后续保存将写回该文件。仅在 `canSave:true` 时可省略路径。导入副本不能覆盖原件。
- `model_export` 需指定新路径，可写 GLB、FBX 或静态 OBJ，保留原来的保存位置。FBX 读写使用引擎内置的转换器。
- 保存模型不会自动在场景中创建对象。用同一项目的 `sessionId` 和 GLB 路径调用 `asset_apply` 即可放入场景。参见[完整调用示例](modeling-plan.md#通过-mcp-制作动作)。

### 让 AI 编辑现成的机器人

用 `model_create` 传入 `sessionId` 和 `"template":"robot"` 即可打开一份未保存的修理机器人。也可传 `"template":"fox"` 打开[毛绒狐狸](modeling-plan.md#毛绒狐狸)，或传 `"template":"arm"` 打开带动作的机械臂。使用模板时省略 `path` 和 `empty`。

调用 `model_geometry` 时传入返回的 `modelId` 和 `"kind":"parts"`，可以分页读取每个连通部件的包围盒、面数、材质槽和代表面 `face`。用这个 `face` 作为 `model_select` 的 `index`，并指定 `"mode":"part"`，即可变换部件。也可以直接把 `face` 传给 `model_material` 或 `model_copy_part`。改变拓扑后需重新查询。

### 材质和曲面部件

`model_material` 的 `action: "add"` 新建并选中一个槽，返回的 `activeSlot` 就是新槽编号。其余操作都传 `slot`，编号从 0 开始，最多 256 个槽。

- `add` 或 `edit` 可传 `assetPath` 读取项目内的 `.cgmat` 或 `.cgmi`，例如 `{"action":"edit","slot":0,"assetPath":"Assets/Materials/釉面.cgmi","sourceSlot":1}`。源槽从 0 开始，默认使用第一个可用槽。可以同时指定局部参数。操作只修改模型副本，保留材质图和项目源标识。`model_geometry` 的 `materials` 结果包含 `sourceId`、`sourceSlot`、`graphNodes` 和 `shader`。
- `edit` 只修改传入的字段。新增和修改均支持 `name`、`color`（`#RRGGBB` 或 `#AARRGGBB`）、`metallic`、`roughness`、`opacity`、`emission`、`doubleSided`。金属度、粗糙度和不透明度范围为 0 到 1，自发光强度为 0 到 16。单独传入的 `opacity` 优先于颜色中的透明度。`alphaMode` 可选 `opaque`、`blend` 或 `mask`，裁剪阈值 `alphaCutoff` 为 0 到 1。传 `weathered:true` 可生成斑驳旧漆，替换对应贴图。
- `select` 只改变当前槽。`assign` 需要指定 `mode`，用 `face` 或 `part` 给共面选区或连通部件分配材质。可指定三角面编号 `face`，省略时使用当前所选面。用 `whole` 给整模分配材质时省略面编号。
- `remove` 移除指定槽，受影响的面改用新的首槽，至少保留一个槽。多个面共用一个槽时，编辑参数会同时改变这些面的材质。GLB 会保留槽和贴图，静态 OBJ 仅导出网格、UV 和法线。

`model_primitive` 返回的 `selection.face` 可直接用于复制、绑骨或局部细分。除管道外，省略 `center` 时新部件放在已有模型的右边，空模型从原点开始。

| `shape` | 参数 |
| --- | --- |
| `cube`、`sphere`、`cylinder`、`plane` | `size` 是全宽，默认 2。 |
| `roundedBox` | `dimensions` 是 XYZ 三个方向的完整边长。`radius` 最大为最短边的一半，默认取最短边的 10%。圆角 `segments` 为 1 到 64，默认 4。 |
| `roundCylinder` | 轴向为 Y，`radius` 是半径，`height` 是总高度。`bevel` 最大为半径与半高中的较小值，默认取该上限的 10%。圆角 `segments` 为 1 到 64，默认 3。 |
| `torus` | 环平面平行于 XZ，管半径 `tube` 要小于主半径 `radius`。管截面 `segments` 为 3 到 256，默认 12。 |
| `tube` | 传 2 到 1024 个模型空间坐标 `points`，或传 `curve: [起点, 控制点, 终点]` 生成二次贝塞尔曲线。曲线 `segments` 为 2 到 256，默认 24。`radius` 为管半径，`ribs` 为波纹数量，0 到 128，默认 0。 |

圆柱、圆环和管道的圆周分段数 `sides` 为 3 到 256。已有长方体可用 `model_round_box` 设置 `radius` 和 `segments`。该操作重建选中部件和 UV，要求原长方体未经挤出、细分或变形，顶点权重一致，每个平面只用一种材质。可传 `face` 指定部件。

`model_copy_part` 复制当前部件或 `face` 所在部件，`count` 是额外副本数，1 到 256，默认 1。用 `offset` 指定每份位移，用 `mirrorAxis` 镜像，用 `rotationAxis` 创建环形阵列，轴名可选 `x`、`y`、`z`。镜像和旋转中心 `pivot` 默认为原点。旋转步长 `stepDegrees` 默认将原件和副本均匀分布一圈，可同时使用位移做螺旋排列。一次调用可整体撤销。

### 示例：机器人头部

先调用 `model_create` 并传 `empty:true` 和场景的 `sessionId`。下表每行调用一次，实际使用时在每个参数对象里加上返回的 `modelId`。两只眼睛共用发光材质，镜像时保留了材质槽。

| 工具 | arguments |
| --- | --- |
| `model_material` | `{"action":"edit","slot":0,"name":"金属外壳","color":"#D8DFE8","metallic":0.7,"roughness":0.3}` |
| `model_primitive` | `{"shape":"roundedBox","dimensions":[2,1.4,1.2],"radius":0.26,"segments":6}` |
| `model_material` | `{"action":"add","name":"深色橡胶","color":"#18232F","roughness":0.7}` |
| `model_primitive` | `{"shape":"roundedBox","dimensions":[1.7,0.8,0.22],"center":[0,0.04,0.54],"radius":0.11}` |
| `model_material` | `{"action":"add","name":"蓝光","color":"#30BDFF","emission":3}` |
| `model_primitive` | `{"shape":"roundedBox","dimensions":[0.18,0.42,0.1],"center":[0.38,0.04,0.65],"radius":0.05}` |
| `model_copy_part` | `{"mirrorAxis":"x"}` |
| `model_primitive` | `{"shape":"tube","slot":1,"curve":[[-0.6,0.62,0],[-1,1.55,0],[0.1,0.65,0]],"radius":0.07,"ribs":10}` |
| `model_select` | `{"mode":"all"}` |
| `model_view` | `{"mode":"material","fit":true,"yaw":20,"pitch":10,"sky":true,"smooth":true,"shading":"lit","exposure":0,"shadows":true}` |
| `model_capture` | `{}` |

## 权限和边界

- Windows 本机同一用户访问默认开启。该用户下的其他进程也可向场景和模型工作台发送工具请求。只接入可信客户端。可在首选项中关闭并保存，或设置环境变量 `CUIGUANG_MCP=0` 后重启 Studio 和工作台。重新启用时，其他场景窗口可重开首选项，工作台可重新激活窗口。
- MCP 服务由客户端通过标准输入输出启动，使用本机命名管道转发请求。无需网络端口、插件或 API 密钥。编辑器关闭后会话随之失效，客户端可保持运行。
- 会话对应窗口。切换场景或重启后请重新核对路径。对象 ID 和组件索引从 0 开始，层级变化后重新查询。写请求超时时先检查实际结果，避免重复创建。
- 播放时对象查询读取场景编辑文档，实时效果用视口截图查看。修改场景前先停止游戏。其他独立资源编辑器、任意脚本执行、任意文件写入及导出构建尚未开放 MCP 工具。

## 开发验证

在 Windows 上构建后，执行 `src\CuiGuang.StudioBridge\bin\Release\net10.0-windows\CuiGuang.StudioBridge.exe --check-mcp-tools` 检查编辑命令。以下集成检查使用临时项目。

- `pwsh -File tests/ProjectTemplateChecks/CheckMcp.ps1` 验证 stdio 握手、工具发现、窗口隔离、立绘识别与校正、角色生成、2D 自动绑骨、权重读写、IK、动作、Spine JSON 往返、截图、挂载、场景编辑、撤销、保存和运行控制。已安装并激活 Spine 时可加 `-CheckSpineProject` 验证原生工程往返。
- `pwsh -File tests/ProjectTemplateChecks/CheckModelMcp.ps1` 验证多工作台、版本冲突、建模、绑骨、动画、文件保护和场景放置。默认检查 FBX 保存和导出。
