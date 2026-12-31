# 迁移 UnityFrameWork 业务代码

把 [背包示例](../examples/FrameWork/Assets) 的内容复制到淬光项目的 `Assets` 下，保留 `Scripts` 和 `FrameWork/Asset` 两个子目录。按 F6 编译，再按 Ctrl+P 运行。背包会显示从 `StartingItem.txt` 读取的物品。点击游戏视口后按 B 收起或重新打开，隐藏十秒后自动销毁。脚本实现了 `IGamePlugin`，无需手动挂载。

## 启动与退出

编辑器、播放器在 `PlaySession.Start` 时创建当前项目的资源索引。脚本可在 `OnLoad` 中发起加载。自定义宿主调用 `session.Start(library, projectRoot)`，其中 `projectRoot` 是包含 `Assets` 的目录。运行时只维护一个活动会话。退出时，框架销毁实例、窗口并清理事件、计时器、配置及资源引用。

- `await Config.InitializeAsync()` 从 `Assets/FrameWork/Asset/Base/ConfigData.json` 加载配置。支持 `versions`、`serverVersion`、`serverIp`、`debugServerIp`、`tcpPort`、`kcpPort` 等原有字段。读取地址不会建立网络连接。
- `FrameworkLauncher.ReportStartupProgress(0.5f, "加载配置表")` 在 `ProgressChanged` 上发布 0 至 1 的进度。`MarkHotUpdateStarted()` 将 `HotUpdateStarted` 标记为真，仅表示业务入口已经启动。
- 有 UI 根预制体的项目可以先 `await UiManager.InitAsync(new UiRoot())`。为 `UiRoot : UiActor` 添加 `[ActorInfo("Ui", "UiRoot")]` 并提供对应的淬光预制体。`UiManager.GetCamera()` 优先返回根节点或后代中的相机。迁移后的 UI 预制体在名为 `Camera` 的直属子节点提供相机与 RectTransform，不会额外渲染一遍场景。两者都不存在时返回 null。

## 资源、表格和预制体

将需要随游戏导出的业务资源放进 `Assets/FrameWork/Asset/`。启动时递归索引已支持的格式。导出时保留相对路径和淬光 GUID，跳过链接、隐藏项、脚本源码和 DLL。这里的 JSON 等文件会一起发布，请勿放入凭据。可通过 `ABMrg.Addresses` 检查索引。

| 资源 | 加载类型 |
| --- | --- |
| txt、json、csv、tsv 等文本 | `string` |
| 图像、音频、glTF 等二进制 | `byte[]` |
| .prefab、.cgui、.cgtable | `PrefabAsset` 或 `UnityEngine.GameObject`、`HudAsset`、`TableAsset` |
| .cgs、.cgmat、.cgmi、.cgtimeline | `Scene`、`MaterialAsset`、`MaterialInstanceAsset`、`TimelineAsset` |

短名、带扩展名的文件名、资源目录内相对路径、以 `Assets/` 开头的完整路径和 GUID 均可定位资源。同类型短名重复时请带上子目录和扩展名。类型和文件共同决定缓存条目。每次成功调用 `Load<T>` 或 `LoadAsync<T>` 都增加一次引用，`ReleaseAsset<T>` 只在最后一次释放时返回 true。`TryGetLoaded` 不增加引用，批量 `PreloadAsync<T>` 失败或取消会回滚本次已取得的引用。

```csharp
using FrameWork;
using CuiGuang.Core;

// 在异步业务方法中执行
await Tool.LoadAllXlsx();
var sheet = Tool.LoadXlsxAsset<TableAsset>("Items");
var rows = new XlsxData<string, (string Id, int Count)>(
    row => row.Id, new[] { ("potion", 3), ("potion", 5) });
var first = rows.ByKeyGetValue("potion");
var group = rows.ByKeyGetValues("potion");

var hero = await ABMrg.InstantiateAsync("Models/Hero.prefab");
ABMrg.ReleaseInstantiate(hero);
```

`Tool.LoadAllXlsx()` 预加载 .cgtable 和 Xlsx 子目录的文本表。提前把表名加入 `Tool.DeferredXlsxAssets` 即可延后至 `LoadDeferredXlsxAsync()`。单键索引按原数据顺序保留重复项，双键 `XlsxData<TKey,TSecond,TRow>` 拒绝重复的组合键。查询代码通过字段选择器建立索引。

`InstantiateAsync` 创建独立场景对象，传入第二个参数可指定父节点。通过该方法创建的对象用 `ReleaseInstantiate` 释放整棵子树。也可用 `ABMrg.Load<UnityEngine.GameObject>` 加载模板，通过 `UnityEngine.Object.Instantiate` 和 `Destroy` 管理克隆，并单独释放模板引用。

## 角色、窗口与服务

- `[ActorInfo("Models", "Hero")]` 把 `Actor` 子类绑定到资源名。优先查找指定目录中的模板，同一预制体的角色共享已解码资源和网格。构造时登记请求，下一次游戏更新执行实例化、Awake、OnEnable、Start。使用对象前等待 `actor.Initialization`，在游戏线程访问场景，避免同步阻塞等待。支持 Update、FixedUpdate、LateUpdate、触发与碰撞进入、OnDisable 和 OnDestroy。主动调用 `Dispose()` 可取消待创建请求或销毁实例。
- `UiActor` 支持 .prefab 与 .cgui。用 `[UiMode(Mode.Popup, AutoDestroyDelaySeconds = 10)]` 设置层级与回收延时。重叠的 `OpenUi<T>` 请求共享同一窗口，`HideUi<T>` 隐藏，`Back()` 隐藏最近打开的窗口，`RemoveUi<T>` 销毁。隐藏期间按实际游戏帧经过的时间计时，重新打开会取消回收。`Permanent = true` 可保留常驻窗口。普通窗口通过 `OnGameplayPauseChanged` 通知业务层决定是否暂停游戏。
- `EventMrg.Subscribe<int>(1, 2, callback)` 订阅事件，用 `EventMrg.Trigger(1, 2, 3)` 传值。派发过程中增删监听会在下一次生效。事件组和事件编号也可用整数枚举。
- `UiManager.Init()` 或 `InitAsync(root)` 会订阅旧框架的 UI 消息。初始化后可用 `EventMrg.Trigger(MessageType.UiMessage, UiMessageType.Hide, window.GetIndex())` 操作指定窗口，编号 -1 可隐藏或移除所有窗口。提供根节点时，`GetTransform(Mode.Popup)` 会返回或创建该层的父节点。
- `FrameWork.Timer.DelayCall(1f, callback)` 默认遵循暂停和时间缩放。可传入 `true` 忽略缩放。还可按键重设、限次循环，或用 `DestroyTimer` 取消。
- `ObjectPool<T>` 支持异步工厂，`await pool.DeQueue()` 取出，`pool.EnQueue(item)` 归还。达到容量上限时取出返回 null。异步创建中的实例也会占用容量。

## 寻路

`FrameWork.Pathfinding.PathfindingSystem` 支持平面 A*、固定高度飞行和三维飞行。默认 XZ 网格间距 0.5，半径 0.2，搜索上限 4096 个节点。可在游戏线程用 `new PathGrid(scene, cellSize, radius, GridPlane.XY)` 创建二维快照，传给 `FindPathSync`、`FindPathAsync` 或 `FindPathsBatchAsync` 复用。异步与批量调用支持取消。

仅启用的静态或无刚体的非触发碰撞体参与避障。路径按膨胀后的轴对齐包围盒检查，旋转物体附近会较保守。地面搜索固定在起点高度，不会自动贴合斜坡或补充动态避让。障碍物变化后重新创建快照。需要限制搜索量时设置 `PathOptions.MaxExpandedNodes`，开启 `AllowPartialPath` 后还需判断返回的 `Status` 是否为 `PartialPath`。

## 本地视频

完整编辑器与独立播放器支持在游戏视口中播放本地视频。打开项目，在对象检查器中选「添加组件 → 视频播放器 → 选择并导入视频」。新文件存入 `Assets/Video`。勾选「启动播放」后按 Ctrl+P，也可在运行时用检查器播放、暂停、继续、停止。位置、宽高使用游戏视口百分比，画面按原始比例缩放，显示在游戏画面上方、按钮和文字下方。

游戏界面的按钮、事件逻辑图和分支动作都可选择「播放视频」「暂停视频」「继续视频」「停止视频」。目标名称指向挂有视频播放器的对象，留空则操作当前对象。选择「播放视频」会从头播放，「继续视频」从暂停位置开始。

脚本可直接操作 `CuiGuang.Core.VideoPlayerComponent`。原框架的组件用法如下。

```csharp
using FrameWork.Video;
using UnityEngine;

public sealed class Intro : MonoBehaviour
{
    void Start()
    {
        var clip = GetComponent<FrameworkVideoPlayer>() ?? gameObject.AddComponent<FrameworkVideoPlayer>();
        clip.OnError += message => Debug.Log(message);
        clip.OnCompleted += () => Debug.Log("片头结束");
        clip.SetVolume(.5f);
        clip.Play("Opening.mp4", isLoop: false);
    }
}
```

- `Opening.mp4` 指向 `Assets/StreamingAssets/Opening.mp4`。也可传入 `Assets/Video/Opening.mp4` 等项目内路径。绝对路径、网络 URL、父目录跳转和链接文件会被拒绝。
- 导出会复制场景引用的视频、`Assets/StreamingAssets` 内的视频和框架资源目录下支持的文件。仅由脚本在运行时按文件名选择的视频，请放在后两个目录之一。项目检查器可以定位失效的场景视频引用。
- `Pause()` 与 `Resume()` 保留当前帧，`Stop()` 结束播放。支持 `SetLoop`、`SetMute`、`SetVolume`、`SetPlaybackRate`、按进度 `Seek` 和按毫秒 `SetTimeMs`。在 `OnPrepared` 中读取尺寸、时长，通过 `OnTimeChanged`、`OnSeekCompleted`、`OnLoopPointReached` 和 `OnCompleted` 接收通知。宿主暂停或禁用对象时同步暂停播放。
- 播放使用 Windows WPF 媒体后端，支持 MP4、M4V、WMV、AVI 文件，实际解码能力取决于本机编解码器。未接入网络推流、LibVLC 或 3D 材质贴图。Windows 下执行 `dotnet run --project tests/VideoChecks -c Release`，使用本地生成的无声 AVI 在屏幕外验证真实解码、进度、暂停、跳转、循环与停止。

## 兼容范围与验证

这些运行时接口根据原 UnityFrameWork 的业务工具适配。预制体和表格需先转换为淬光支持的格式。资源从本地目录加载，未集成 Unity 运行时、YooAsset 远端包更新、HybridCLR 或原项目的第三方插件。通用脚本迁移可参考[兼容层说明](compatibility.md)。

在仓库根目录执行 `dotnet run --project tests/FrameWorkChecks -c Release`，验证资源导出、引用与取消、配置、表格、角色生命周期、导航、UI、计时器、会话重置、视频动作以及上述背包示例。
