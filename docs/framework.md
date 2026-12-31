# 迁移 UnityFrameWork 业务代码

把 [背包示例](../examples/FrameWork/Assets) 的内容复制到淬光项目的 `Assets` 下，保留 `Scripts` 和 `FrameWork/Asset` 两个子目录。按 F6 编译，再按 Ctrl+P 运行。背包会显示从 `StartingItem.txt` 读取的物品。点击游戏视口后按 B 收起或重新打开，隐藏十秒后自动销毁。脚本实现了 `IGamePlugin`，无需手动挂载。

## 启动与退出

编辑器、播放器在 `PlaySession.Start` 时创建当前项目的资源索引。脚本可在 `OnLoad` 中发起加载。自定义宿主调用 `session.Start(library, projectRoot)`，其中 `projectRoot` 是包含 `Assets` 的目录。运行时只维护一个活动会话。退出时，框架销毁实例、窗口并清理事件、计时器、配置及资源引用。

- `await Config.InitializeAsync()` 优先读取旧项目的 `Assets/FrameWork/Asset/Base/ConfigData.json`。没有该文件时，会查找 `Assets` 下唯一的 `ConfigData.json`。支持 `versions`、`serverVersion`、`serverIp`、`debugServerIp`、`tcpPort`、`kcpPort` 等原有字段。读取地址不会建立网络连接。
- `FrameworkLauncher.ReportStartupProgress(0.5f, "加载配置表")` 在 `ProgressChanged` 上发布 0 至 1 的进度。`MarkHotUpdateStarted()` 将 `HotUpdateStarted` 标记为真，仅表示业务入口已经启动。
- 独立播放器可在加载场景和 `Scripts.dll` 前检查签名更新。在构建设置中启用后，随资源发布转换好的配置表和编译后的 C# 代码。详见[游戏热更新与本机自测](hot-update.md)。
- 有 UI 根预制体的项目可以先 `await UiManager.InitAsync(new UiRoot())`。为 `UiRoot : UiActor` 添加 `[ActorInfo("Ui", "UiRoot")]` 并提供对应的淬光预制体。`UiManager.GetCamera()` 优先返回根节点或后代中的相机。迁移后的 UI 预制体在名为 `Camera` 的直属子节点提供相机与 RectTransform，不会额外渲染一遍场景。两者都不存在时返回 null。

## Excel 自动转换

新建或打开 `.cgproject` 后，在 `Assets/Xlsx` 右键选择「表格 → Excel 工作簿」创建 `Test.xlsx`。也可直接复制已有的 .xlsx 到该目录或子目录。完整编辑器中的创建命令在「新建资源 → 表格」下。模板的前四行如下。

| 行 | A | B | C | D | E |
| --- | --- | --- | --- | --- | --- |
| 1 说明 | 主键 | 名称 | 数量 | 倍率 | 是否启用 |
| 2 类型 | string | string | int | float | bool |
| 3 字段名 | Key | Name | Count | Rate | Enabled |
| 4 数据 | Test | 示例物品 | 10 | 1.5 | true |

还支持 `long`、`double`、`Vector2`、`Vector3`、`string[]`、`int[]`、`float[]`，向量和数组分量用英文逗号分隔。原工具的单行 `字段名:类型` 表头也能读取。工作簿名请用字母、中文、数字或下划线，字段名不能以数字开头。单个非空工作表沿用文件名，有多个非空工作表时使用 `文件名_工作表名`。不同目录的表名也要避免重复。

保存后，编辑器会将行类型、资源类、枚举和查询类写入 `Assets/FrameWork/Scripts/Xlsx/Xlsx_Test_Query.cs`，将数据写入 `Assets/FrameWork/Asset/Xlsx/XlsxAsset_Test.cgtable`。游戏导出会收集后者。脚本可在游戏会话启动后读取。

```csharp
using Xlsx;

// 在 Start 等游戏方法中调用
var item = Xlsx_Test_Query.XlsxDataAsOneKey.ByKeyGetValue(nameof(Xlsx_Test_Key.Test));
CuiGuang.Debug.Log(item.Name + " × " + item.Count);
```

首列为查询键。重复键可用 `ByKeyGetValues` 读取整组。前两列组合唯一时，也可使用原接口 `XlsxDataAsTowKey.ByKeyGetValue(key1, key2)`。组合重复时，访问双键索引会报错，单键查询不受影响。

请修改源工作簿。转换失败时，控制台会显示错误，保留该表上次成功生成的文件。修正并保存即可重试。删除或改名工作簿时，编辑器只清理未被手动修改的生成文件。请将生成目录中的 `.cuiguang-xlsx.json` 与生成文件一起纳入版本管理。已运行的游戏需重新运行以读取更新后的数据。

## 资源、表格和预制体

`FrameWork.ABMrg` 和 `UnityEngine.Resources.Load/LoadAll` 共用整个 `Assets/` 下的运行时资源索引。可以按业务组织目录，无需把文件集中到 `Resources` 或 `FrameWork/Asset`。在游戏会话中查看 `ABMrg.Addresses` 可获取资源路径、类型和 GUID。

以 `Assets/Characters/Hero.prefab` 为例，查找时优先匹配显式的完整项目路径。也可使用相对路径 `Characters/Hero.prefab`、省略扩展名的 `Characters/Hero`、淬光 GUID 或同类型内唯一的短名 `Hero`。若不同目录里有同名预制体，请写出以 `Assets/` 开头并包含扩展名的完整路径。旧的框架相对地址和 `Resources/` 之后的路径仍然可用，例如 `Assets/FrameWork/Asset/Ui/Bag.prefab` 可用 `Ui/Bag`，`Assets/Shop/Resources/Icons/Coin.png` 可用 `Icons/Coin`。

在游戏线程调用 `await CharacterSpawner.SpawnAsync()` 可直接创建角色，离场时将它交给 `CharacterSpawner.Despawn`。如果需要复用模板，可用 `CloneHero()` 创建克隆，用 `UnityEngine.Object.Destroy` 销毁克隆。

```csharp
using System.Threading.Tasks;
using FrameWork;
using UnityEngine;

public static class CharacterSpawner
{
    public static Task<GameObject> SpawnAsync() =>
        ABMrg.InstantiateAsync("Assets/Characters/Hero.prefab");

    public static void Despawn(GameObject hero) => ABMrg.ReleaseInstantiate(hero);

    public static GameObject? CloneHero()
    {
        var template = Resources.Load<GameObject>("Characters/Hero");
        return template == null ? null : UnityEngine.Object.Instantiate(template);
    }

    public static GameObject[] CharacterTemplates() =>
        Resources.LoadAll<GameObject>("Assets/Characters");
}
```

**发布范围**　游戏导出和 `ContentRelease` 资源包都按 [AssetIndex.KindOf](../src/CuiGuang.Core/FrameWork/AssetIndex.cs) 和 [RuntimeAssets.Enumerate](../src/CuiGuang.Core/Runtime/RuntimeAssets.cs) 的规则收集资源。即使没有场景引用，支持的 JSON、文本、音视频等文件也会进入发布清单。导出保留项目相对路径和淬光 GUID。增量包按基线记录变更和删除，只携带新增或修改过的文件。

**请将凭据和敏感配置移出 `Assets`。** 仅供编辑器使用的资源放在 `Editor` 子目录。运行时索引跳过 `Editor` 目录、隐藏项、链接、脚本源码、DLL、`.xlsx` 原表和无效的 `.asset` 文件。Excel 转换后的 `.cgtable` 会随游戏发布。

| 资源 | 加载类型 |
| --- | --- |
| txt、json、csv、tsv 等文本 | `string` 或 `UnityEngine.TextAsset` |
| .asset 脚本配置 | 对应的 `ScriptableObject` 子类 |
| 图像、音频、glTF 等二进制 | `byte[]` |
| .prefab、.cgui、.cgtable | `PrefabAsset` 或 `UnityEngine.GameObject`、`HudAsset`、`TableAsset` |
| .cgs、.cgmat、.cgmi、.cgtimeline | `Scene`、`MaterialAsset`、`MaterialInstanceAsset`、`TimelineAsset` |

`ABMrg` 按类型和文件缓存资源。每次成功调用 `ABMrg.Load<T>` 或 `ABMrg.LoadAsync<T>` 都增加一次引用，`ReleaseAsset<T>` 只在最后一次释放时返回 true。`TryGetLoaded` 不增加引用，批量 `PreloadAsync<T>` 失败或取消会回滚本次已取得的引用。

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

Rust Studio、完整编辑器和独立播放器使用 LibVLC 播放项目视频。单击项目面板中的音频或视频即可在右侧预览。在 Rust Studio 中给场景对象添加「视频播放器」，将 File 设为项目路径。完整编辑器也可以通过「添加组件 → 视频播放器 → 选择并导入视频」将文件存入 `Assets/Video`。勾选「启动播放」后按 Ctrl+P，切换到游戏视口。位置、宽高使用游戏视口百分比，画面按原始比例缩放，显示在游戏画面上方、按钮和文字下方。

游戏界面的按钮、事件逻辑图和分支动作都可选择「播放视频」「暂停视频」「继续视频」「停止视频」。目标名称指向挂有视频播放器的对象，留空则操作当前对象。选择「播放视频」会从头播放，「继续视频」从暂停位置开始。

脚本可用 `ABMrg.Load<VideoClip>` 取得视频资源，再交给 `FrameworkVideoPlayer` 或 `CuiGuang.Core.VideoPlayerComponent` 播放。下面的示例使用 `Assets/Video/Opening.mp4`。

```csharp
using FrameWork;
using FrameWork.Video;
using UnityEngine;
using UnityEngine.Video;

public sealed class Intro : MonoBehaviour
{
    void Start()
    {
        var player = GetComponent<FrameworkVideoPlayer>() ?? gameObject.AddComponent<FrameworkVideoPlayer>();
        player.OnError += message => Debug.Log(message);
        player.OnCompleted += () => Debug.Log("片头结束");
        player.SetVolume(.5f);
        const string key = "Video/Opening";
        var clip = ABMrg.Load<VideoClip>(key);
        player.Play(clip, isLoop: false);
        ABMrg.ReleaseAsset<VideoClip>(key);
    }
}
```

`VideoClip` 保存索引解析出的项目路径。播放器按需读取文件，适合较大的视频。也支持 `await ABMrg.LoadAsync<VideoClip>(key)` 和 `Resources.Load<VideoClip>(key)`。

### 流式播放

用 `ABMrg.LoadStream` 打开项目里的大视频，LibVLC 会在播放和拖动进度条时按需读取。每次调用都返回一个独立的只读流，可按完整路径、资源别名或 GUID 寻址。不同类型的资源也可能重名，遇到重名请使用带扩展名的完整路径。

```csharp
player.Play(ABMrg.LoadStream("Assets/Video/Opening.mp4"));
```

对于「打包项目资源」生成的 `.cgpack`，可用包内完整键直接打开视频，无需先把视频解压到磁盘。下面的 `packFile` 是游戏已取得的本地包路径。

```csharp
var pack = new CuiGuang.Runtime.AssetPack(packFile);
player.Play(pack.OpenStream("Assets/Video/Opening.mp4"), isLoop: true);
```

`Play(Stream)` 从流开头播放，要求流可读且可定位。传入后由播放器负责关闭，暂停和循环会继续使用原流，停止、替换、播放结束或失败时自动释放。请勿在播放过程中自行读写、定位或释放同一条流。流不进入 `ABMrg` 的对象缓存，无需调用 `ReleaseAsset`。未交给播放器的流应由调用者用 `using` 释放。

新资源包对视频条目使用直接存储，拖动进度条可直接定位到对应字节。旧包中的压缩视频也能播放，向后拖动时需要从头解压到目标位置，可能较慢。自定义资源包的导出范围和容量限制见[扩展说明](extensions.md)。

### 从内存播放

如果已有完整的视频数据，可以直接调用 `Play(byte[])`。例如在异步方法中从资源系统加载视频并交给 LibVLC。

```csharp
const string key = "Assets/Video/Opening.mp4";
var data = await ABMrg.LoadAsync<byte[]>(key);
try { player.Play(data); }
finally { ABMrg.ReleaseAsset<byte[]>(key); }
```

这个用法会将整个文件读入内存。播放器在本次播放期间持有原数组，释放资源缓存引用不会中断播放。播放结束或停止前请勿改写数组。LibVLC 从内存流读取数据，不生成临时视频文件。内存播放时 `CurrentSource` 为空字符串。

- 也可直接调用 `player.Play("Opening.mp4")`，优先查找 `Assets/StreamingAssets/Opening.mp4`，或传入 `Assets/Video/Opening.mp4` 等项目内路径。绝对路径、网络 URL、父目录跳转和链接文件会被拒绝。
- 导出会收集整个 `Assets/` 中符合运行时规则的视频，包括仅由脚本按路径播放的视频。不同目录有同名文件时，建议传入完整项目路径。项目检查器可以定位失效的场景视频引用。
- `Pause()` 与 `Resume()` 保留当前帧，`Stop()` 结束播放。支持 `SetLoop`、`SetMute`、`SetVolume`、`SetPlaybackRate`、按进度 `Seek` 和按毫秒 `SetTimeMs`。在 `OnPrepared` 中读取尺寸、时长，通过 `OnTimeChanged`、`OnSeekCompleted`、`OnLoopPointReached` 和 `OnCompleted` 接收通知。宿主暂停或禁用对象时同步暂停播放。
- 项目视频支持 MP4、M4V、WMV、AVI、MOV、MKV、WebM、MPG、MPEG。可用 `player.BackendName` 查看后端名称 `LibVLC`。Windows x64 发行包及导出游戏随附解码库，请保留 `libvlc/win-x64` 及其中的插件和许可文件。
- Windows 下执行 `dotnet run --project tests/VideoChecks -c Release`，用本地生成的无声 AVI 和 WAV 验证编辑器预览、游戏视口、内存解码、进度、暂停、跳转、循环与停止。

## 兼容范围与验证

这些运行时接口根据原 UnityFrameWork 的业务工具适配。预制体和表格需先转换为淬光支持的格式。资源从本地目录加载，未集成 Unity 运行时、YooAsset 远端包更新、HybridCLR 或原项目的第三方插件。通用脚本迁移可参考[兼容层说明](compatibility.md)。

在仓库根目录执行 `dotnet run --project tests/FrameWorkChecks -c Release`，验证资源导出、引用与取消、配置、表格、角色生命周期、导航、UI、计时器、会话重置、视频动作以及上述背包示例。
