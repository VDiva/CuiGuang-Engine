# 一张立绘制作原生骨骼动画

适合正面、全身、四肢尽量分开的单人 PNG。原图保留在本地。编辑器用内置模型估计人体姿态，按轮廓和服装边缘拆分部件，推补关节被遮挡的区域，再生成蒙皮、IK 和关键帧。运行时只读取淬光的 `.cgrig2d` 和部件 PNG，不需要识别模型、外部动画编辑器或在线服务。

## 从图片开始

1. 在内容浏览器点「＋ → 动画与演出 → 2D 骨骼角色」。双击新建角色，点击工具栏的「立绘建角」，选一张 PNG。可以试试[晴岚原画](../examples/Portrait/晴岚.png)。
2. 在「关节校正」中核对肩、肘、腕、胯、膝、踝。滚轮缩放，中键平移，拖动圆点校正，双击空白处复位。置信度反映整个人体姿态的检测结果，个别关节仍可能偏移。左右按人物自身区分，正面人物的 `.L` 在画面右侧。
3. 点「部件预览」，检查头、躯干、髋部和四肢。勾选「补全关节遮挡」后，原本被前层盖住的地方会用本部件边缘颜色延伸补绘，旋转时不易露底。图案复杂时，可在生成后继续修改单张 PNG。
4. 点「生成角色与动作」。系统创建新的部件目录，替换当前草稿。Ctrl+Z 撤销草稿变更，已写入的贴图会保留。Ctrl+S 保存角色。切换「待机」「行走」「挥手」「攻击」后按空格播放，按 B 隐藏骨骼。
5. 把角色拖到场景中的空对象。在组件上选动作并调整每单位像素数，或缩放游戏对象。角色原点在双脚中间的地面。保存场景，按 Ctrl+P 运行。

![单图识别的十九个控制点](screenshots/portrait-portrait.png)

![头、身体和四肢的拆分结果](screenshots/portrait-parts.png)

## 交给 MCP

启动项目并保持场景打开。MCP 只读取该项目 `Assets/` 下的 PNG，使用当前场景的 `sessionId`。以下两种操作可以任选。

- **一次生成**　调用 `rig2d_from_image`，传入 `image` 和新的 `path` 即可。源文件不变，生成同名 `.parts/` 和角色文件。目标名称或对应元数据存在时会拒绝覆盖。
- **先检查关节**　调用只读的 `rig2d_recognize`，AI 收到关节坐标、姿态评分和标注 PNG。把原图像素坐标校正写进 `joints`，附上刚返回的 `ifImageVersion` 再生成。图像坐标原点在左上，Y 朝下。只传需要修正的点。

```json
{
  "sessionId": "<场景会话>",
  "image": "Assets/立绘.png",
  "path": "Assets/信使.cgrig2d",
  "background": "auto",
  "fill": true
}
```

可直接给 AI 这条指令。

> 在当前场景读取 Assets/立绘.png。先用 rig2d_recognize 核对关节，必要时修正偏移，再用 rig2d_from_image 创建 Assets/信使.cgrig2d。保留原画，补全遮挡，检查挥手和攻击的截图。发现撕裂时读取权重并局部补刷。将角色挂到新空对象上，选用待机。

生成后仍可用 [MCP 的权重、IK 和动画工具](mcp.md#2d-骨骼角色)继续修改，或在人机共用的骨骼编辑器里调整。

![晴岚挥手的手腕目标与动作轨道](screenshots/portrait-editor.png)

## 游戏脚本调用

场景里已挂好角色时，在同一个对象的 `Behaviour` 中获取组件即可。完整键盘示例见 [PortraitController.cs](../examples/Portrait/PortraitController.cs)。

```csharp
using CuiGuang;
using CuiGuang.Core;
using System.Numerics;

public sealed class Courier : Behaviour
{
    Skeleton2DComponent actor = null!;

    void Start()
    {
        actor = GetComponent<Skeleton2DComponent>()!;
        if (actor.Asset.Length == 0)
            actor.Load("Assets/晴岚.cgrig2d", "待机");
        else
            actor.Play("待机");
    }

    void Update()
    {
        if (Input.GetKeyDown("J")) actor.Play("攻击");
        if (actor.Clip == "攻击" && !actor.Playing) actor.Play("待机");
    }
}
```

| API | 用法 |
| --- | --- |
| `Load(pathOrId, clip, play)` | 在游戏会话中按项目路径或资源 GUID 加载。若是已有挂载，直接 Play 即可。 |
| `Play("挥手")`、`Pause()`、`Play(restart: false)`、`Stop()` | 切换动作、暂停、继续、停止。攻击为单次，其余循环。只在切换时调用 Play，默认会从头开始。 |
| `Seek(0.6f)`、`Speed` | 按秒定位，或修改速度。Seek 保留原播放状态。 |
| `ClipNames`、`CurrentTime`、`CurrentDuration`、`IkTargets` | 查询动作列表、时间、时长和可用目标。 |
| `SetIkTarget("hand.L.target", new Vector2(260, 920))` | 让左手腕尝试到达角色局部像素位置，原点在脚下，Y 向上。目标名还有 `hand.R.target`、`foot.L.target`、`foot.R.target`。 |
| `ClearIkTarget("hand.L.target")` | 交回动画控制。省略参数清除全部。目标覆盖跨动作保留，Stop 和重新加载会清空。 |
| `GetBonePosition("forearm.L", 1)` | 获取 IK 求解后的骨骼末端，第二个参数为 0 时获取起点。用于定位武器或特效。 |

## 输入和限制

- PNG 文件不超过 32 MiB，宽高各 32 至 4096 像素。超过 1600 的长边会等比缩至 1600 后拆图。透明底优先，纯色底其次。自动模式按透明度、底色、人体分割顺序处理。保留模式使用原始透明度，去背景模式会尝试重新抠图。
- 模型针对单人全身。大头角色、侧背身、宽裙、披风、长发和交叉肢体可能分错，检查分层预览后再生成。关节补绘基于可见的邻近颜色，无法还原画面里从未出现的手指、花纹或整条肢体。
- 游戏里要一起保留 `.cgrig2d`、`.parts/` 和各自的资源元数据。可继续使用[手动绑骨、刷权重和编辑 IK](rig2d.md)。识别阶段在本机使用 [MediaPipe Pose](https://developers.google.com/edge/mediapipe/solutions/vision/pose_landmarker) 的 [OpenCV Zoo ONNX 版](https://github.com/opencv/opencv_zoo/tree/main/models/pose_estimation_mediapipe)，许可见[第三方声明](../THIRD-PARTY-NOTICES.md)。
