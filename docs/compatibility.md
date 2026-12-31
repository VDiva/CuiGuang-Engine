# 淬光 C# 行为脚本

把脚本放入项目的 `Assets/Scripts`，编译后将行为类挂到场景对象上。引擎会为每个挂载点创建独立实例。只运行你信任的项目脚本和插件。

## 让物体左右移动

将代码保存为 `Assets/Scripts/MoveHero.cs`，挂到场景中的立方体。开始运行后，点击游戏视口，按 A 或 D。检查器里的 `speed` 决定每秒移动的世界单位数。

```csharp
using CuiGuang;
using CuiGuang.Core;
using System.Collections;
using System.Numerics;

[AddComponentMenu("示例/左右移动")]
public sealed class MoveHero : Behaviour
{
    [Serialize, Range(0, 12)] float speed = 3f;

    IEnumerator Start()
    {
        Debug.Log($"{gameObject.Name} 已就绪");
        yield return new WaitForSeconds(.5f);
        Debug.Log("按 A 或 D 移动");
    }

    void Update()
    {
        float axis = Input.GetAxis("Horizontal");
        transform.Translate(Vector3.UnitX * axis * speed * Time.deltaTime);
    }
}
```

脚本编译器自动引入 `CuiGuang`、`CuiGuang.Core`、`System`、`System.Collections`、`System.Collections.Generic`、`System.Linq` 和 `System.Numerics`。资源加载另加 `using CuiGuang.Runtime;`。普通 .NET 工程使用这些类型时，请自行写明所需命名空间。

## 用补间动画移动物体

在 `Start()` 中调用 `transform.DOLocalMoveY(1f, .5f).SetRelative().SetLoops(2, LoopType.Yoyo);`，物体会在半秒内沿父级 Y 轴上升一个单位，再用半秒回到原位。引擎会自动推进补间。串并行动作、UI 淡入和等待动画结束见 [DOTween 风格的补间动画](tweening.md)。

## 保留 Behaviour 写法，使用 ECS 调度

运行时为每个挂载的 `Behaviour` 建立一个脚本实体。同一物体上挂两份同类脚本就有两个实体。原来的场景、检查器字段和 `GetComponent<T>()` 用法都不变。引擎分别为 `FixedUpdate`、`Update`、`LateUpdate` 建表，每个阶段只访问声明了该回调的脚本，按原挂载顺序执行。只写了 `Start` 的脚本不占这些表的条目。

例如，把下面的脚本保存为 `Assets/Scripts/Drift.cs` 并挂到一个物体上。复制该物体后，可以给两个实例分别设置不同的速度。

```csharp
public sealed class Drift : Behaviour
{
    public float Speed = 2f;
    void Update() => transform.Translate(Vector3.UnitX * Speed * Time.deltaTime);
}
```

用引擎编译后运行，按 **F8** 查看「ECS 脚本实体」。在只有两份 `Drift` 的场景中，实体、Update 和运动组件各有 2 个，Fixed 和 Late 均为 0。面板统计已注册条目，包含暂时禁用的脚本。代码里也可以读取 `PlaySession.Current.Scripts.EcsStats`。

编译器会把上面的 `Update` 转成运动组件。它在执行时读取当前 `Speed`，立即通过原有 `Transform` 写入结果。其他脚本在同一帧对速度或位置的读写仍然有效。父子层级、UI 坐标转换、固定步长和时间缩放沿用原有规则。

- 自动转换适用于顶层非泛型行为类中无特性、非虚、同步、无参数的 `void` 帧回调。整个方法只含一次 `transform.Translate(v)`、`transform.Rotate(v)`、`transform.position += v` 或 `transform.eulerAngles += v`。
- `v` 可以是 `Vector3.UnitX`、`UnitY`、`UnitZ`、`One`、常量构造的 `Vector3` 或本类的向量字段。后面可依次乘以一个常量或本类的 `float` 字段，再乘以 `Time.deltaTime`。
- 旧脚本程序集也可参与分阶段调度。要生成运动组件和下文的批处理代码，请使用新版引擎重新编译脚本，导出时使用配套的播放器模板。

### 怪物追击、冷却和攻击

将下面的 `Monster` 挂到怪物上，在检查器里把 `Target` 指向玩家的 Transform。它和其他脚本一样支持复制和预制体，无需定义实体或编写系统。

```csharp
public sealed class Monster : Behaviour
{
    public Transform Target;
    public float Speed = 3f;
    public float AttackRange = 2f;
    float cooldown;

    void Update()
    {
        if (Target == null) return;
        cooldown -= Time.deltaTime;
        var dir = Target.position - transform.position;
        if (dir.Length() > AttackRange)
            transform.Translate(Vector3.Normalize(dir) * Speed * Time.deltaTime);
        else if (cooldown <= 0f)
        {
            cooldown = 1f;
            Attack();
        }
    }

    void Attack() => Debug.Log(gameObject.Name + " 攻击");
}
```

引擎先在游戏线程读取目标、位置、速度和冷却值。编译器为同一回调生成只包含值类型的结构体，引擎将实例数据放进连续数组，批量计算距离、移动量、冷却和攻击条件。结果按原挂载顺序写回，命中时在游戏线程执行 `Attack()`。如果先执行的脚本移动了目标、修改了另一个实例的速度或禁用了它，后面的实例会核对输入，必要时丢弃计算结果、执行原方法或跳过该实例。

| 写法 | 执行方式 |
| --- | --- |
| 本类的布尔、整数、浮点和向量字段，局部变量、四则运算、比较、条件分支和提前返回 | 可生成批处理代码 |
| 常用 `MathF`、`Math`、向量运算，`Time`、常量键名的 `Input.GetAxis` / `GetKey` / `GetKeyDown` / `GetKeyUp` | 在游戏线程采样时间和输入，数值部分可批量计算 |
| 自身及目标字段的变换读取，分支末尾的自身平移、旋转、位置或缩放写入 | 读取快照，游戏线程提交变换 |
| 分支末尾调用本类无参数的普通 `void` 方法 | 计算是否触发，游戏线程按顺序调用一次 |
| 自定义属性、任意集合遍历、网络、协程、动态创建和销毁等 | 保留原方法。若只有个别分支无法转换，进入该分支的实例可单独改用原方法 |

同一阶段里连续的同一批处理回调组成一批。桌面多核环境中，一批有至少 1,024 条有效输入时使用 `Parallel.For`，每块 128 行。小批次、单核和浏览器使用串行计算。不同类型的回调之间会先提交前一批，以保持跨脚本的读写顺序。实际耗时还取决于输入采集、计算量和游戏线程写回的成本。

**观察执行情况**　运行时按 F8，或读取 `PlaySession.Current.Scripts.BatchStats`。可批处理项是已注册的批处理回调数量，单句运动组件单独计数。计算行数和提交并行计算的行数按游戏帧累计，包含该帧内的所有物理步。回退行数统计批次中实际改用原方法的实例，主线程收尾次数统计生成代码触发的末尾方法调用。直接使用原方法的普通回调不计入回退行数。

编译器保留原始方法和源码校验信息。直接调用原方法时仍执行原代码。自动转换成功的帧回调由生成代码执行，原方法体内的断点不会命中。要观察攻击等事件，可以在 `Attack()` 中设置断点。

## 初始化、更新与清理

| 回调 | 适合做的事 |
| --- | --- |
| `Awake()` | 第一次激活对象时缓存组件和字段引用 |
| `OnEnable()`、`OnDisable()` | 成对地订阅和取消事件，响应行为或对象的启停 |
| `Start()` | 首次启用后初始化玩法，可返回 `IEnumerator` |
| `FixedUpdate()` | 在每次物理步进前调整速度和冲量 |
| `Update()` | 处理本帧输入和玩法 |
| `LateUpdate()` | 在普通更新后跟随目标 |
| `OnApplicationQuit()`、`OnDestroy()` | 处理会话退出与实例销毁，释放自己持有的资源 |

一个显示帧可能执行零次或多次物理步进。`FixedUpdate` 中的 `Time.deltaTime` 等于 `Time.fixedDeltaTime`，当前为 1/60 秒。普通更新读取缩放后的 `Time.deltaTime`。需要真实经过时间时读取 `Time.unscaledDeltaTime`。将 `Time.timeScale` 设为零会停止模拟时间推进。暂停整个 `PlaySession` 还会跳过常规更新和协程调度。

`StartCoroutine(routine)` 会立即执行到第一次等待。可以保存返回的 `Coroutine`，随后用 `StopCoroutine(handle)` 停止它。停用整个对象或销毁行为时，引擎会清理挂起的协程。单独禁用行为时，需要停止的任务可在 `OnDisable` 里主动取消。

| 等待表达式 | 恢复时机 |
| --- | --- |
| `yield return null` | 下一帧的普通协程阶段 |
| `yield return new WaitForSeconds(.5f)` | 模拟时间经过半秒 |
| `yield return new WaitForSecondsRealtime(.5f)` | 未缩放时间经过半秒，并且调度器正在运行 |
| `yield return new WaitForFixedUpdate()` | 下一次物理步进后 |
| `yield return new WaitForEndOfFrame()` | 帧末，晚于 `LateUpdate` |
| `yield return new WaitUntil(() => ready)` | 条件首次为真 |
| `yield return Child()` | 子迭代器结束 |

## 字段、组件与层级

- 公共可写字段和带 `[Serialize]` 的私有字段可供检查器编辑。`[HideInInspector]` 隐藏字段。`[FormerlySerializedAs("oldSpeed")]` 能让已保存的旧字段名继续读入。
- 可直接声明 `GameObject`、`Transform`、具体组件、其他行为类和 `DataAsset` 字段，再在检查器里赋值。对象同名时优先使用引用。嵌套数据类可加 `[Serializable]`，集合可用数组或 `List<T>`。
- `GetComponent<T>()` 包含已禁用的组件和运行中的脚本实例。`GetComponents<T>()` 返回全部匹配项。`gameObject.Get<T>()` 用于查找第一个已启用的引擎组件。
- `[RequireComponent(typeof(RigidBodyComponent))]` 声明组件依赖。`[DisallowMultipleComponent]` 限制同一对象上重复安装该行为。
- `gameObject.Position`、`Rotation`、`Scale` 在父级坐标系中，`Rotation` 使用角度。`WorldPosition` 和 `WorldRotation` 表示世界坐标与四元数。行为上的 `transform.position`、`transform.rotation` 也表示世界姿态。
- `scene.Reparent(child, parent)` 默认保持世界变换。遇到不可逆父矩阵或无法表达的剪切时会返回 `false`。希望保留局部变换可传 `keepWorld: false`。
- `Instantiate(template)` 复制对象树，`Destroy(target, delay)` 将移除安排在到期帧末。直接调用 `scene.RemoveObject(node)` 只移除该节点，并尝试保留子节点的世界姿态。删除整棵树可用 `scene.RemoveTree(root)`。

## 输入与界面

`Input.GetKeyDown(KeyCode.E)` 只在按下的那一帧为真。`GetKey` 检测持续按住，`GetKeyUp` 检测释放。也可以用 `Input.BindButton("Interact", KeyCode.E, KeyCode.JoystickButton0)` 在当前会话注册操作名，再调用 `Input.GetButtonDown("Interact")`。

把下面的行为挂到按钮对象上，将 `panel` 指向另一棵界面子树。按钮点击后切换该面板的显示状态。

```csharp
using CuiGuang;
using CuiGuang.Core;

public sealed class PanelSwitch : Behaviour
{
    [Serialize] GameObject panel;
    HudComponent button;

    void Awake() => button = GetComponent<HudComponent>();
    void OnEnable()
    {
        if (button != null) button.Clicked += Toggle;
    }
    void OnDisable()
    {
        if (button != null) button.Clicked -= Toggle;
    }
    void Toggle()
    {
        if (panel != null) panel.Enabled = !panel.Enabled;
    }
}
```

滑块、开关和输入框分别提供 `SliderChanged`、`ToggleChanged`、`TextChanged`、`EditEnded` 事件。代码修改时可调用 `UiInput.SetSlider(control, value)`、`SetToggle`、`SetText`，结束编辑时调用 `UiInput.EndEdit(control)`。滑块会应用上下限及整数选项。文本框会应用字符限制。

## 碰撞与寻路

给移动物体添加 `RigidBodyComponent` 和 `ColliderComponent`，给地面添加启用 `Static` 的碰撞体。勾选 `Trigger` 可接收重叠事件。回调可写成 `void OnTriggerEnter(GameObject other)` 或 `void OnCollisionEnter(Collision hit)`，对应的持续和结束阶段为 `Stay`、`Exit`。

- 同一对象可挂多个实体碰撞体与触发器，分别设置中心偏移。刚体带动所有形状一起运动。静态实体碰撞体会固定整个对象。默认的 BepuPhysics 支持精确模拟胶囊、圆柱、凸包和静态三角网格。凸包与三角网格采用对象自身的网格数据。轻量求解器对这些形状使用包围盒近似。
- XY 平面玩法使用独立的 [2D 精灵、瓦片与碰撞组件](2d-components.md)，对应的脚本回调以 `2D` 结尾。
- 从对象发射向下的射线可调用 `Physics.Raycast(gameObject.WorldPosition, -Vector3.UnitY, out var hit, 10)`。频繁查询附近物体时，给 `Physics.OverlapSphere` 传入可复用的 `PhysicsHit[]`，按返回的数量读取结果。`PhysicsHit` 位于 `CuiGuang.Core.PhysicsEngine`。
- 预览和导出游戏在启动时读取 `ProjectSettings/Player.json` 的 `UseBepu3D`。新项目和缺少该字段的旧项目默认启用 BepuPhysics。旧版保存时可能省略关闭值，若需沿用轻量求解器，请在「项目设置 → 物理模拟 → 三维物理」取消勾选「使用 BepuPhysics」并保存，配置会保留 `false`。切换后请重新验证碰撞、移动手感与回放。运行中可用 `PlaySession.Current.Physics.EnableBepu3D()` 切换。在第一次物理步进后，`TryGetBepuBody` 可获取对象的原生句柄。切换后端或重建碰撞体后要重新获取。
- `NavAgentComponent.Target` 指定目标对象名。多层场景可用 `CuiGuang.Core.Navigation.RuntimeNavMesh.BakeScene(scene)` 烘焙静态表面，用 `AddOffMeshLink` 连接上下层，再赋给代理的 `NavMesh`。保存场景时会写入显式指定的导航网格，重载后自动恢复节点、连线、权重和通行状态。
- 也可启用代理的 `AutoBakeNavMesh`，在场景中放置 `NavLinkComponent` 并设置起终点偏移、连接类型、代价倍率和通行方向。未显式指定网格的代理在运行时共享场景烘焙结果。清空 `NavMesh` 即可从手工网格切回自动烘焙。

## 摄像机与场景切换

原生相机和方向光可以放在带旋转的父节点下。`World.FindMainCamera(scene)` 选择当前激活场景中标记为 `IsMain` 的启用相机，深度较大的优先。`World.FindPrimaryLight(scene)` 优先使用启用的方向光组件。`FlyCamera.Match(camera)` 从场景相机读取视角，`Align(camera)` 将当前视角写回。

`SceneManager.LoadSceneAsync("Assets/Levels/Tower.cgs", LoadSceneMode.Additive)` 会保留已有场景。等操作的 `isDone` 为真并检查 `error`，再调用 `SceneManager.SetActiveScene(SceneManager.GetSceneByName("Tower"))` 切换主视角。设为 `allowSceneActivation = false` 可暂缓切换，解码完成时进度约为 0.9。卸载可调用 `SceneManager.UnloadSceneAsync(handle)`。

## 项目入口与热重载

实现 `IGamePlugin` 的类可通过 `OnLoad(Scene scene)`、`OnFrame(float dt)`、`OnUnload()` 管理整个会话的功能，无需挂到场景对象。可参考[背包示例](../examples/Backpack/Assets/Scripts/BackpackDemo.cs)。

托管依赖放入 `Assets/Plugins`。项目编译时会引用并嵌入这些依赖。重载时请停止自己创建的后台任务、清理外部事件和资源，避免旧脚本程序集仍被外部对象引用。

[资源、数据资产与 Excel 配表](framework.md) · [原生脚本回归用例](../tests/CompatibilityChecks/Program.cs)
