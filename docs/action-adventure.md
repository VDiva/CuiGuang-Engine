# 第三人称动作与协作

先打开 [摆荡工坊](../Samples/SwingLab/README.md)。单人示例的 [SwingCourse.cs](../Samples/SwingLab/Assets/Scripts/SwingCourse.cs) 控制移动平台、收绳、弹射和重置，全部使用引擎自带体块。

## 角色与碰撞

在项目设置中启用 Bepu 3D。给角色添加「物理 → 碰撞体 → 胶囊碰撞体」和「物理 → 角色控制器」。已有碰撞体时直接调整形状，避免重叠。胶囊高度含两端半球，可从宽深 1、高 2 开始。轻量后端以包围盒近似胶囊。

- `Acceleration`、`Deceleration` 以米/秒²计，0 保持即时响应。`AirControl` 在 0 到 1 之间。打开 `CameraRelative` 后按主相机朝向移动。
- `CoyoteTime` 和 `JumpBufferTime` 默认均为 0.1 秒，分别允许刚离地起跳、提前按跳。`MaxSlopeAngle` 控制最大站立坡度。`StepHeight` 默认关闭，填 0.3 可试跨 30 厘米的平顶静态箱体，头顶需有足够空间。
- 角色分别维护主动速度、外力和平台速度。用 `body.AddImpulse(...)` 击飞，避免每帧覆盖全部速度。在固定帧移动或旋转平台。用 `GroundObject`、`GroundNormal`、`PlatformVelocity` 检查落脚状态。
- 每个玩家调用各自的 `actor.SetInput(move, jump)`。第一次调用会关闭该角色的本地输入，方向沿用至下一次调用，跳跃只消费一次。恢复键鼠或手柄时设 `UseLocalInput = true`。

## 绳索与弹射

在角色上添加「物理 → 绳索」。绳段从物体原点出发，`Anchor` 指向唯一且激活的场景名称，`AnchorOffset` 使用锚点局部坐标。留空名称时偏移就是世界坐标。挂点缺失或重名会暂停约束和显示。脚本可读取 `AnchorResolved`、`AnchorPosition` 和 `Tension`。

```csharp
rope.Attach("挂钩", Vector3.Zero, 5.5f);
rope.ReelSpeed = 1.2f;
var path = rope.PreviewLaunch(session, player, direction, steps: 90, radius: .25f);
rope.Launch(body, direction);
```

正速度收绳，负速度放绳，零保持绳长。`Elasticity` 为软化约束的时间，0 表示绷紧。动态锚点承受反作用力。自由松手调用 `Release()`。两侧拉动时可用 `LaunchBetween(player, first, second, balance)` 按两个世界坐标和权重选取发射方向。发射会叠加速度并解开绳索。

轨迹预览沿用固定步长、重力、阻力和球形扫掠，遇障碍截断。连续绘制时可传入复用的 `Span<Vector3>` 和 `out PhysicsHit`。移动障碍、后续操作和其他力会改变实际落点。绳段松弛属于渲染效果，暂未模拟绕柱或绕桌角。将 `RopeRadius` 设为 0 可保留物理并隐藏绳段。

## 镜头

给主摄像机添加「渲染 → 第三人称相机」，将 `Target` 设为玩家名称，关闭同一物体上原有的跟随组件。

- 鼠标或手柄右摇杆转向。按住 Fire2 或手柄左扳机进入肩侧瞄准。脚本也可设置 `Aiming`、`LockTarget`，或调用 `Orbit`。关闭 `UseLocalInput` 后仅由脚本操作。
- 用 `CollisionRadius` 和 `CollisionMask` 控制避障。镜头忽略触发器、玩家及其子层级，遇障碍立即缩进，离开后按 `RecoverySpeed` 回弹。
- `SpeedFov` 控制速度带来的视野变化，`LookAhead` 设置水平预判秒数。调用 `Shake(1.5f, .2f)` 产生衰减震动，`ShakeScale = 0` 关闭震动。
- 给空物体添加「渲染 → 镜头区域」。`Size` 和 `CameraOffset` 使用区域局部坐标。重叠区域按 `Priority` 选择，较大值优先，`BlendSeconds` 控制过渡。主相机的时间轴优先，退出后按 `ReturnBlend` 过渡回跟随镜头。

## 模型、动画和分区

Windows 上两套编辑器、场景重载和运行时共用 OBJ、glTF、GLB 导入器。遇到异常切线或法线时尝试在内存中修复，原文件保持不变。用 `ModelLoader.Load(path, out var report)` 读取网格、顶点、三角形、动画、法线贴图槽、解码失败数量和修复标记。

把模型放在项目 Assets 下并保留 .meta。保存 CGS2 时，已核实匹配的几何、动画和贴图通过外部资源引用，单独修改法线强度仍可共享图片。替换动画数据请赋予新数组，多个实例会共享原数组对应的骨架与曲线。

- 导入时建立中、远两档简化索引，首帧按需上传。首帧姿态就绪后可在渲染线程分批调用 `next = renderer.Prewarm(actor, next, 4)`，从 0 直到 `actor.Meshes.Count`。建议在进场前调用，长期不用的资源会被回收。预热按网格数限量，单个大网格仍可能耗时。
- GPU 蒙皮共享绑定姿态顶点、权重和索引，角色各用自己的关节矩阵。动画包围盒使用保守的关节范围，可能比精确顶点范围略大。精确拾取和显式读取顶点仍会计算变形。
- 调用 `await stream.MoveManyAsync(playerPositions, predictedLandings, radius: 1)` 保留所有玩家和预计落点附近的单元。空集合卸载流式单元，常驻对象仍保留。请在所属同步上下文调用。

## 联机接入

1. 默认协议为 CGN2。需要同步网络平台和乘客的父子关系时，各端启动联机前都打开 `SyncPlatformParents`，启用 CGN3。仅直接网络父节点同步局部姿态，平台超出可见范围时退回世界姿态。不要混用协议。
2. 在联机房间或管理器启用 `KeepAliveOnSceneLoad` 保持连接，各端仍需分别加载关卡。房主设置 `JoinCheckpoint` 指定新加入和重连的公共安全点。重连分配新 ID，角色身份、道具和剧情进度需由游戏存档恢复。
3. 房主可调整 `StateSendRate`，默认每秒 20 次，受实际更新频率限制。普通同步用 `NetworkTransform` 接收快照。过期快照会在瞬移判定之前被拒绝。
4. 本地预测为可选脚本接口。在固定步用 `ClientPrediction.TryPredict` 立即移动，上传输入及序号。房主用 `ServerInputQueue` 逐步消费输入，返回权威状态、时钟和确认序号。客户端用 `Reconcile` 只重演尚未确认的输入。游戏须提供无副作用、确定性的移动函数，同一预测对象不要同时使用变换插值。该接口不回滚整个物理世界。源码示例位于 `tests/NetworkingChecks/Prediction/PredictedAvatar.cs`。
5. 本地弱网测试可用 `new SimulatedTransport(transport, 50, .02, seed: 42)` 包装双端。每端延迟 50 毫秒，随机丢弃 2% 的不可靠消息，连接和断开事件即时处理。真实公网和 Steam 仍要单独测。

## 复测

在源码根目录执行，替换为自己的带动画模型路径。基准优先选取 Walk，找不到时播放第一段。四角色更新测试预热 35 帧、测量 120 帧。1920 × 1080 渲染计时包含更新、GPU 和整帧读回，单独记录每档首次进入的耗时，再预热并测量 60 帧。空场景中的四份同款角色不能代表完整关卡性能。

```powershell
dotnet run --project tests/RenderBench -c Release -- --character "D:\Models\Hero.glb"
dotnet run --project tests/RenderBench -c Release -- --character "D:\Models\Hero.glb" --prewarm
.\tools\Test-Engine.ps1 -Rust
```
