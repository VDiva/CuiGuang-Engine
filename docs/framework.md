# 资源、数据资产与 Excel 配表

游戏启动时，`PlaySession` 为项目的 `Assets` 建立资源索引。预览和导出游戏使用相同的资源地址。脚本里引入 `CuiGuang.Runtime` 即可调用 `Resources`。

## 从背包示例开始

在 Studio 打开 [Backpack.cgproject](../examples/Backpack/Backpack.cgproject)，按 Ctrl+P 运行。点击「查看详情」打开弹窗，点「返回背包」或按 B 返回，再按 B 收起或展开背包。示例使用 `IGamePlugin`，不用在场景里挂启动脚本。

| 示例文件 | 用法 |
| --- | --- |
| `Assets/Backpack.cgui` | `BackpackWindow` 使用的按钮，点击时把物品名传给详情窗口 |
| `Assets/ItemDetails.prefab` | `ItemDetails` 使用的模态弹窗，带 `Bg` 和 `View` 动画，隐藏 10 秒后回收 |
| `Assets/StartingItem.txt` | `Resources.Load<string>("Assets/StartingItem.txt")` 读取物品名称 |
| [`Assets/Scripts/BackpackDemo.cs`](../examples/Backpack/Assets/Scripts/BackpackDemo.cs) | 在 `OnLoad` 打开界面，在 `OnFrame` 处理按键，在 `OnUnload` 移除界面 |

## 从预制体生成 UI 窗口

1. 打开 `.cgproject`，在项目面板右键目标文件夹，选择「UI 预制体」，输入窗口类名，例如 `InventoryPanel`。支持中文，类名在项目内应当唯一。
2. Studio 会在该目录创建 `InventoryPanel.prefab`，带有画布、背景 `Bg`、内容区 `View`、标题 `Title` 和关闭按钮 `Close`。双击创建实例，编辑子节点后选中实例根节点，点击检查器里的「应用」。只保存场景会保留实例修改，预制体仍沿用上次应用的内容。经典编辑器也可以直接打开预制体并保存。
3. 在游戏脚本中调用 `_ = UiManager.OpenUi<InventoryPanel>(["背包"]);`。如果场景里的实例仅用于编辑，应用修改后可以把它从场景移除，避免运行时显示两份窗口。

| 文件 | 维护方式 |
| --- | --- |
| `Assets/Auto/AutoScript/UI/InventoryPanel.g.cs` | 编辑器维护资源路径和控件绑定。新增、改名、移动或删除控件后自动更新，内容相同时跳过写入。 |
| `Assets/Scripts/UI/InventoryPanel.Fun.cs` | 首次创建后由你编辑。可调整 `UiMode` 层级和模态设置，在 `Start` 里注册事件，在 `Open` 里刷新数据。 |

例如，把业务文件中的 `Open` 改成下面的写法。

```csharp
public override void Open(object[] objects)
{
    TextTitle.Text = objects.Length > 0 ? objects[0]?.ToString() ?? "背包" : "背包";
}
```

窗口在 `Awake` 前绑定各节点和 UI 组件，按「类型 + 节点名」生成属性，如 `GameObjectView`、`TextTitle` 和 `ButtonClose`。重名时追加 `_2`、`_3`。模板中的 `View/Close` 按钮会调用 `CloseUi()`，无需重复注册。改名或删除控件后，手写代码中对旧属性的引用需要随之调整。

项目打开期间会监听外部预制体修改。移动或重命名预制体文件会更新资源路径，保留窗口类名和业务代码。重新打开项目、检查脚本、运行和导出前也会同步。自动生成只处理通过「UI 预制体」创建的窗口，已有普通预制体和手写 `UiActor` 保持原样。

## UI 管理器

给每个窗口写一个 `UiActor` 子类。下面的例子复用背包示例的单按钮布局。把 `ShowNotice` 挂到场景对象，按 E 打开窗口，点击按钮关闭。

```csharp
using CuiGuang;
using CuiGuang.Core;

[UiMode(UiLayer.Popup, "Assets/Backpack.cgui", Modal = true)]
public sealed class Notice : UiActor
{
    HudComponent button;

    public override void Start()
    {
        button = gameObject.Get<HudComponent>();
        button.Clicked += CloseUi;
    }

    public override void Open(object[] objects) =>
        button.Text = objects.Length > 0 ? $"获得 {objects[0]}    确定" : "确定";
}

public sealed class ShowNotice : Behaviour
{
    void Update()
    {
        if (Input.GetKeyDown("E")) _ = UiManager.OpenUi<Notice>(["回春丹"]);
    }
}
```

**资源和根节点**　`UiMode` 的第二个参数可填 `.prefab`、`.cgui` 的地址或 GUID。省略地址时按窗口类名查找，优先加载预制体。同名资源请指定完整路径。预制体上的脚本和控件引用会一起实例化。可在 `Start` 里用 `gameObject.GetComponent<你的绑定脚本>()` 取根对象上挂载的 UI 绑定脚本。

第一次打开时管理器自动创建常驻的 `UiRoot`。如需复用设计好的根画布，准备 `Assets/UiRoot.prefab`，声明 `public sealed class UiRoot : UiActor { }`，在游戏入口调用 `await UiManager.InitAsync(new UiRoot());`。初始化期间提交的打开请求会等待根节点就绪。替换根节点会移除旧窗口。可用 `UiManager.GetTransform(UiLayer.Popup).Owner` 取得层节点，用 `UiManager.GetCamera()` 查找根节点下的相机对象。

**加载和复用**　在游戏线程调用管理器。需要返回值时用 `var window = await UiManager.OpenUi<Notice>(["回春丹"]);`。首次读取在后台进行，`PlaySession.Step` 在游戏线程创建实例，避免在游戏线程调用 `.Wait()` 或 `.Result`。同一类型只保留一个窗口。加载中的重复请求共用第一次的参数。加载失败或请求失效时返回 `null`。

| 调用 | 效果 |
| --- | --- |
| `OpenUi<T>()` | 首次创建时调用 `Awake`、`OnEnable`、`Start`。每次打开调用 `Open`、`OpenAnim` 并在同层置顶 |
| `GetUi<T>()`、`IsOpenUi<T>()` | 查询已创建的实例，包括已隐藏的窗口 |
| `IsShowUi<T>()` | 判断窗口当前是否可见 |
| `HideUi<T>()`、`HideAllUi()` | 立即隐藏并保留实例，取消未完成的打开请求。隐藏时调用 `OnClose` 和 `OnDisable` |
| `window.CloseUi()`、`UiManager.Back()` | 前者播放关闭动画后隐藏，后者立即隐藏最近打开的可见窗口 |
| `RemoveUi<T>()`、`RemoveAllUi()` | 移除窗口及子树并调用 `OnDestroy`。已隐藏的窗口不会重复触发 `OnClose` |

打开、隐藏和移除也可以传入 `typeof(Notice)` 或已创建窗口的 `window.GetIndex()`。切换主场景前自动隐藏全部窗口并取消未完成的请求。叠加加载保留当前窗口。脚本热重载或结束运行时会清理实例和事件订阅。

**层级和输入**　同一画布渲染模式下，窗口从下到上按 `Background`、`Normal`、`Popup`、`Control`、`Fx` 排列。设置 `Modal = true` 后，下方 UI 无法接收点击、键盘导航和文本输入。游戏脚本仍可读取按键。带 `View` 直接子节点的预制体默认播放缩放动画，给 `Bg` 和 `View` 添加 CanvasGroup 可同时淡入淡出。关闭中重开会取消旧动画的隐藏回调。

**缓存**　隐藏后默认保留 60 秒，暂停期间仍计时，重开会取消回收。将 `UiManager.DefaultAutoDestroyDelaySeconds` 设为负数可关闭全局回收。单个窗口可在 `UiMode` 中指定 `Permanent = true` 常驻，或指定 `AutoDestroyDelaySeconds = 0` 立即销毁。自动回收默认也移除没有其他窗口使用的模板缓存，可用 `AutoUnloadMemoryOnAutoDestroy = false` 关闭。主动清空窗口及其模板可用 `UiManager.RemoveAllUi(unloadMemory: true)`。

**业务事件**　`OnUiOpened` 接收窗口类名。第一个普通窗口显示时，`OnGameplayPauseChanged` 发出 `true`，最后一个隐藏时发出 `false`。项目自行决定是否暂停游戏。沿用主界面占用一个普通窗口的约定，`IsCanPlay()` 在最多一个普通窗口可见时返回 `true`，`IsCanPlay(window)` 则检查排除该窗口后是否还剩普通窗口。提示与特效样式由项目提供，分别注册返回 `Task` 的 `TipsHandler`、`UiFxHandler` 后调用 `ShowTips(text)`、`ShowUiFx(name, seconds)`。

## 地址与缓存

以 `Assets/Characters/Hero.prefab` 为例，最明确的地址是完整项目路径。也可以传入项目数据库里的 GUID、`Characters/Hero.prefab`、`Characters/Hero`，或在同类型中唯一的短名 `Hero`。

索引会先按请求类型筛选，再依次匹配完整项目路径、相对路径、`Resources/` 子目录下的相对地址和短名。同一级别下，带扩展名的精确匹配优先。地址不区分大小写。两个文件在同一优先级匹配时，`Load<T>` 返回 `null`，请改用完整路径或 GUID。普通资源可以直接按游戏功能分目录。

| 文件 | `Resources.Load<T>` 的类型 |
| --- | --- |
| `.txt`、`.json`、`.csv`、`.xml` | `string` |
| `.png`、`.wav`、`.glb`、`.bytes` 等二进制资源 | `byte[]` |
| `.asset` | 项目中声明的 `DataAsset` 子类 |
| `.prefab`、`.cgs` | `PrefabAsset`、`Scene` |
| `.cgmat`、`.cgmi` | `MaterialAsset`、`MaterialInstanceAsset` |
| `.cgui`、`.cgtimeline` | `HudAsset`、`TimelineAsset` |
| `.cgtable`、`.cgquest`、`.cgdialogue` | `TableAsset`、`QuestAsset`、`DialogueAsset` |

同一资源通过不同地址读取时共用缓存。请把模板和配置当作共享数据，给每个角色单独保存当前生命值、库存等可变状态。项目脚本热重载时，会清理旧脚本类型的数据资产缓存。

- 批量读取可用 `Resources.LoadAll<PrefabAsset>("Assets/Characters")`。传入空字符串可获取索引中该类型的全部资源。
- 音频、视频和大文件可用 `using var stream = Resources.OpenStream("Assets/Movies/Intro.mp4");`。每次打开都有独立的读取位置。缺失文件会抛出 `FileNotFoundException`，地址重名会抛出 `InvalidDataException`。
- 加载场景对象模板时读取 `Scene`。需要在当前游戏中切换场景时，用 `SceneManager.LoadSceneAsync` 管理生命周期。

## 异步加载和卸载

同一资源的短名、GUID 和项目路径共用正在进行的读取。后台最多并行解码四个资源。用 `LoadAllAsync<T>(folder, token)` 批量读取或用 `LoadAsync<T>(path, token)` 读取单项。取消令牌仅取消当前等待，其他请求仍然可用。缺失或重名的地址返回 `null`，读取和解析错误会让任务失败。

需要操作场景时，使用带回调的重载。以下代码把结果交给下一次可用的游戏逻辑帧，在游戏线程执行生成操作。

```csharp
using CuiGuang.Runtime;
using CuiGuang.Core;
using System.Threading;
using System.Threading.Tasks;

public static class Spawner
{
    public static Task<PrefabAsset?> Spawn(Scene scene, CancellationToken token) =>
        Resources.LoadAsync<PrefabAsset>("Assets/Characters/Hero.prefab", prefab =>
        {
            prefab?.Instantiate(scene);
        }, token);
}
```

脚本配置的文件读取和 JSON 解析在后台进行。对象初始化、引用解析和 `OnEnable` 由 `PlaySession.Step` 在游戏线程完成，依赖的其他配置会按需同步解析。请勿在游戏线程用 `.Result` 或 `.Wait()` 阻塞这些任务。普通 `await` 的延续线程取决于宿主，涉及场景操作时请使用上面的回调。停止运行、重新绑定脚本或调用 `ClearCache()` 会取消未完成的读取及排队的回调。

- `Resources.CacheBudgetBytes = 128L * 1024 * 1024;` 为当前会话设置 128 MiB 缓存预算。默认不限，设置为 0 时停止保留缓存。超过预算时先移除最久未使用的项，单个资源大于预算时仍可读取。
- `Resources.CachedCount` 和 `Resources.CachedBytes` 返回缓存项数及估计字节数。二进制数据按字节、字符串按 UTF-16 字节数计算，其他对象按源文件大小估算。实际内存还包括解码结果、显存及外部引用持有的对象。
- `Resources.Unload<PrefabAsset>("Hero")` 按地址移除单项，也会取消该项正在进行的读取。`Resources.UnloadAsset(template)` 按实例移除。已经生成的对象和其他代码持有的引用继续有效。

## 生成一个预制体实例

准备 `Assets/Characters/Hero.prefab`，把脚本挂到出生点。每次按 E 生成一个角色，五秒后自动清理。行为的 `Instantiate` 会接入新对象树里的脚本。

```csharp
using CuiGuang;
using CuiGuang.Core;
using CuiGuang.Runtime;

public sealed class SpawnHero : Behaviour
{
    PrefabAsset template;

    void Awake()
    {
        template = Resources.Load<PrefabAsset>("Assets/Characters/Hero.prefab");
        if (template == null) Debug.Log("未找到角色预制体");
    }

    void Update()
    {
        if (template == null || !Input.GetKeyDown(KeyCode.E)) return;
        var hero = Instantiate(template);
        hero.WorldPosition = gameObject.WorldPosition;
        Destroy(hero, 5f);
    }
}
```

脚本里还可以传入父对象，例如 `Instantiate(template, gameObject)`。在编辑器工具中直接构造场景数据时可调用 `template.Instantiate(scene, parent)`。

## 创建类型化数据资产

在项目中定义一类物品配置。编译后，用资源菜单中的“道具/武器”创建 `Assets/Items/Sword.asset`，填写伤害和各等级消耗。

```csharp
using CuiGuang;
using CuiGuang.Runtime;

[AssetMenu(MenuName = "道具/武器", FileName = "Sword", Order = 1)]
public sealed class WeaponDef : DataAsset
{
    public int damage = 42;
    public int[] costs = { 2, 9 };
}

public sealed class ShowWeapon : Behaviour
{
    [Serialize] WeaponDef weapon;

    void Start()
    {
        weapon ??= Resources.Load<WeaponDef>("Assets/Items/Sword.asset");
        if (weapon != null) Debug.Log($"{weapon.name} 伤害 {weapon.damage}");
    }
}
```

可在检查器中直接给 `weapon` 赋值。需要从文件准备测试数据时，同一份资产的最小内容如下。

```json
{
  "type": "WeaponDef",
  "fields": { "damage": 42, "costs": [2, 9] }
}
```

如果类在命名空间下，`type` 使用完整类型名。资源字段读入后会调用无参数的 `OnEnable()`。只想创建一份临时数据可用 `DataAsset.CreateInstance<WeaponDef>()`。普通可序列化数据可以通过 `JsonUtility.ToJson` 和 `JsonUtility.FromJson<T>` 转换。

## 从 Excel 生成查询代码

把单工作表文件 `Test.xlsx` 保存到 `Assets/Xlsx`。第一行写说明，第二行写类型，第三行写字段名，第四行起填写数据。

| 行 | A | B | C | D | E |
| --- | --- | --- | --- | --- | --- |
| 1 | 物品键 | 名称 | 数量 | 倍率 | 启用 |
| 2 | string | string | int | float | bool |
| 3 | Key | Name | Count | Rate | Enabled |
| 4 | Test | 示例物品 | 10 | 1.5 | true |
| 5 | Test | 示例奖励 | 2 | 1 | false |

也支持 `long`、`double`、`Vector2`、`Vector3`、`string[]`、`int[]`、`float[]`。数组和向量分量用英文逗号分隔。字段名以字母或下划线开头。工作簿名称可使用字母、中文、数字和下划线。含多个有效工作表时，生成名称采用 `工作簿名_工作表名`。不同目录下的生成名称也应保持唯一。

编辑器转换完成后，请核对两个输出文件。

- `Assets/Auto/autoXlsx/Xlsx_Test_Query.cs` 包含行类型、枚举、资源类与查询类。
- `Assets/Auto/autoXlsx/XlsxAsset_Test.cgtable` 保存运行时数据，随游戏导出。

编译后可在行为里使用生成的查询类。

```csharp
using CuiGuang;
using Xlsx;

public sealed class ReadItems : Behaviour
{
    void Start()
    {
        var group = Xlsx_Test_Query.XlsxDataAsOneKey.ByKeyGetValues("Test");
        if (group != null)
            foreach (var row in group)
                Debug.Log($"{row.Name} × {row.Count}");

        var reward = Xlsx_Test_Query.XlsxDataAsTowKey.ByKeyGetValue("Test", "示例奖励");
        if (reward != null) Debug.Log($"奖励数量 {reward.Count}");
    }
}
```

首列是查询键。单键的 `ByKeyGetValue` 返回表格顺序中的第一行，`ByKeyGetValues` 返回该键的全部行。生成的双键属性实际拼写为 `XlsxDataAsTowKey`，使用前两列建立索引。联合键重复时，首次访问双键索引会报错，单键查询仍可使用。

只需要原始表格时可调用 `Resources.Load<TableAsset>("Assets/Auto/autoXlsx/XlsxAsset_Test.cgtable")`。需要类型化的全部行可以读取 `Xlsx_Test_Query.data`。项目自定义索引可用 `XlsxData<TKey, TRow>` 或 `XlsxData<TKey, TSecond, TRow>`，构造函数接收键选择器和行列表。

请在源工作簿中改数据，保留生成目录下的 `.cuiguang-xlsx.json`。它记录已生成文件的内容摘要。旧项目首次同步时，编辑器根据这份清单将未经修改的生成文件及其 `.meta` 移入 `Assets/Auto/autoXlsx`，保留资源 ID。手工修改过的输出不会被自动覆盖。遇到冲突时先备份并移走同名文件，再重新转换、编译和运行。

## 检查导出结果

自定义宿主使用 `session.Start(library, projectRoot)`，传入包含 `Assets` 的项目根目录。工具可用 `RuntimeAssets.InspectAssets(projectRoot)` 列出已识别的路径、类型和 GUID。运行时资源索引按扩展名收集文件，跳过脚本源码、工作簿、隐藏目录和链接目录。项目脚本由编译器单独打包。

Windows 独立游戏会自动挂载[加密资源包](player.md#游戏资源包)。自定义宿主若使用构建目录，可在读取启动场景前调用 `using var mount = GameFiles.Mount(gameRoot);`，保持挂载直到会话结束。游戏脚本通过 `Resources` 访问包内内容。

导出后缺少资源时，先确认完整地址和类型，再在源项目检查资源扩展名、工作簿生成结果及对应的 `.meta` 文件。可参考[资源索引与导出测试](../tests/FrameWorkChecks/Program.cs)、[配表生成测试](../tests/ProjectTemplateChecks/WorkbookChecks.cs)和[脚本指南](compatibility.md)。
