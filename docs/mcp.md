# 让外部 AI 操作淬光 Studio

同一份 MCP 配置可操作正在编辑的场景和[模型工作台](modeling-plan.md#通过-mcp-制作动作)。例如，让 AI 新建网格、绑骨、制作动画，最后将 GLB 放进场景。操作过程在对应窗口中可见。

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

## 模型工作台工具

**选择窗口。** 已经手动打开工作台时，调用 `model_list`，按 `projectRoot`、`name` 和 `path` 核对目标。需要新窗口时，给 `model_create` 或 `model_open` 传入场景的 `sessionId`。后续工作台工具用返回的 `modelId`。同类窗口有多个时必须指定对应 ID。场景和各个工作台分别维护自己的文档和撤销记录。

| 功能 | 工具与用法 |
| --- | --- |
| 新建与打开 | `model_create` 默认打开未保存的立方体。传 `empty:true` 从空网格开始，或传新路径 `path` 直接创建立方体 FBX。`model_open` 按 `path` 打开 FBX、OBJ、GLB 或 glTF。骨架或动画不兼容时，可传 `staticOnly:true` 仅打开静态网格副本。 |
| 查询 | `model_get` 读文档版本、选区、包围盒、帧和保存状态。`model_geometry` 的 `kind` 选 `vertices`、`faces`、`bones` 或 `keys`。按 `offset`、`limit` 分页，每页最多 200 项。读关键帧时可指定 `bone`，默认 0。 |
| 网格 | `model_primitive` 添加并选中部件。`model_select` 的 `mode` 可选 `face`、`part`、`vertex`、`all`。面和连通部件用三角面编号作 `index`，全选省略编号。`model_transform` 对选区缩放、旋转或平移，`position` 是位移量。 |
| 改形 | `model_extrude` 沿法线挤出选中面，`model_delete` 删除面或部件，`model_subdivide` 细分整个网格。`model_sculpt` 支持 `draw`、`inflate`、`smooth` 和 `mirrorX` 对称绘制。 |
| 骨骼与权重 | `model_bone_add` 用 `parent`、`head`、`tail` 建骨，根骨的 `parent` 为 -1。`model_bone_edit` 调整名称和端点。`model_bind` 支持快速双骨 `quick`、自动权重 `auto`、整模刚性绑定 `rigid` 和部件绑定 `part`。后两者需传 `bone`，部件还需传 `face`。`model_weight` 为指定骨骼绘制权重。 |
| 动画 | `model_keyframe` 用 `set` 记录姿态或 `delete` 删除整帧。传 `bone` 和 `rotation` 可指定该骨骼的绝对局部 XYZ 角度。`model_animation` 支持 `seek`、`play`、`pause`，以及用 `settings` 设置 `fps` 和预览结束帧 `endFrame`。 |
| 查看与撤销 | `model_view` 切换模式、调整镜头或线框。`model_capture` 返回模型视口 PNG。`model_undo`、`model_redo` 与工作台手工编辑共用历史。 |

**核对编辑版本。** 工作台写操作可带上最近一次读取或编辑返回的 `version` 作为 `ifVersion`。版本不符时请求会被拒绝，先用 `model_get` 重新核对。撤销可能恢复旧版本，单纯改变选区或视角不会更新文档版本。顶点、三角面和骨骼编号从 0 开始，修改网格结构后重新查询。雕刻和权重工具都需传 `radius`、`strength`，并在模型空间中指定一个 `center` 或 1 到 128 个 `points`。

**保存与导出。** 模型工具的文件参数只接受当前项目内的 `Assets/...` 相对路径。目标目录须已存在，新文件名及对应的 `.meta` 不能被占用。未关联项目的工作台可编辑和截图，无法通过 MCP 写入文件。

- `model_save` 传新路径会另存为 GLB 或 FBX，后续保存将写回该文件。仅在 `canSave:true` 时可省略路径。导入副本不能覆盖原件。
- `model_export` 需指定新路径，可写 GLB、FBX 或静态 OBJ，保留原来的保存位置。读外部 FBX 和写出 FBX 需要本机 Blender。
- 保存模型不会自动在场景中创建对象。用同一项目的 `sessionId` 和 GLB 路径调用 `asset_apply` 即可放入场景。参见[完整调用示例](modeling-plan.md#通过-mcp-制作动作)。

## 权限和边界

- Windows 本机同一用户访问默认开启。该用户下的其他进程也可向场景和模型工作台发送工具请求。只接入可信客户端。可在首选项中关闭并保存，或设置环境变量 `CUIGUANG_MCP=0` 后重启 Studio 和工作台。重新启用时，其他场景窗口可重开首选项，工作台可重新激活窗口。
- MCP 服务由客户端通过标准输入输出启动，使用本机命名管道转发请求。无需网络端口、插件或 API 密钥。编辑器关闭后会话随之失效，客户端可保持运行。
- 会话对应窗口。切换场景或重启后请重新核对路径。对象 ID 和组件索引从 0 开始，层级变化后重新查询。写请求超时时先检查实际结果，避免重复创建。
- 播放时对象查询读取场景编辑文档，实时效果用视口截图查看。修改场景前先停止游戏。其他独立资源编辑器、任意脚本执行、任意文件写入及导出构建尚未开放 MCP 工具。

## 开发验证

在 Windows 上构建后，执行 `src\CuiGuang.StudioBridge\bin\Release\net10.0-windows\CuiGuang.StudioBridge.exe --check-mcp-tools` 检查编辑命令。以下集成检查使用临时项目。

- `pwsh -File tests/ProjectTemplateChecks/CheckMcp.ps1` 验证 stdio 握手、工具发现、窗口隔离、场景编辑、撤销、截图、保存和运行控制。
- `pwsh -File tests/ProjectTemplateChecks/CheckModelMcp.ps1` 验证多工作台、版本冲突、建模、绑骨、动画、文件保护和场景放置。加 `-Blender` 可附加 FBX 写入检查。
