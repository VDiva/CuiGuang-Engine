# 寻路与界面布局

## 只有静态碰撞体的固定步

物理准备阶段会在每次 FixedUpdate 后重新读取组件列表。没有刚体、触发器、水流、网格碰撞体以及 2D 物理输入时，可以省去轻量求解器的碰撞对构造。上一步存在 3D 接触，或 BEPU 后端仍有动态或运动学物体时，继续检查 2D 组件，防止接触回调新增的组件延迟到下一步。空输入仍会清理 2D 地形并派发离开事件。

BEPU 仍保留可供射线查询的静态形状。若物件顺序与后端记录一致，且每个物件只有一个启用的静态基础形状，逐项核对物件引用、组件引用、层、世界变换版本及形状属性即可复用。顺序改变、后端直接编辑、组件替换或属性变化会走完整同步。可用 `PhysicsTests.StaticOrderAndEdits` 和 `StaticSync` 检查这些边界。

## 本机复测

Windows x64、Ryzen 7 7840HS、.NET 10、Release、Rust 原生模块。用相同的长测探针比较 `b76ad8b` 和优化版。目标固定并放在对象列表首位。按旧、新、新、旧的次序各跑三轮，每轮预热 160 步再测 600 步，固定步长 1/60 秒。每个场景每版合并 3600 步，其中 42 步发生集体重规划。单位为毫秒，箭头表示改动前后。测量范围为完整的 `PlaySession.Step`，不含绘制。

| 场景 | 发生重规划的整步中位数 | 全部模拟步 P99 | 超过 16.67 ms 的步数 |
| --- | ---: | ---: | ---: |
| 512 人，空地 | 2.92 → 0.14 | 1.93 → 1.43 | 1 → 0 |
| 1024 人，空地 | 9.88 → 0.32 | 7.81 → 0.75 | 2 → 0 |
| 512 人，另有 4096 个无碰撞物件 | 29.29 → 0.67 | 25.24 → 2.94 | 42 → 1 |
| 64 人绕墙 | 16.23 → 4.49 | 10.32 → 3.13 | 19 → 2 |

绕墙重规划步的当前线程平均分配从 11,154,793 降至 3,179 字节。四组独立轨迹校验中，每组连续 760 步的全部角色位置摘要一致。结果受机器负载和分层编译影响，不能直接换算为游戏帧率。

[批量查询](../src/CuiGuang.Core/Navigation/NavigationBatch.cs)只在同一次更新中连续执行导航代理及无副作用组件时共享按名查询结果与碰撞体候选。遇到可改动场景的组件会清空缓存。碰撞范围和父级位置仍按当前值计算。[平面 A*](../src/CuiGuang.Core/Navigation/GridSearch.cs)按场景复用搜索表、优先队列和障碍分组，保留 4096 个节点的停止阈值、原有邻居顺序与重规划周期。大量角色同时改目标仍可能产生尖峰。多层导航按查询租借临时数组，允许权限回调中嵌套寻路。

## 固定行高的虚拟列表

在游戏中为背包、日志或排行榜创建一个独立的竖向 ScrollView。保留 RectTransform 和 ScrollView，移除同一对象上的布局组与 ContentSizeFitter。数据放在列表中，无需为每条数据创建场景节点。下面的脚本挂在这个滚动窗口上。

~~~csharp
using CuiGuang;
using CuiGuang.Core;
using System.Linq;

public sealed class InventoryList : Behaviour
{
    UiVirtualList rows;
    void Start()
    {
        var data = Enumerable.Range(1, 5000).Select(i => $"物品 {i}").ToList();
        rows = new UiVirtualList(PlaySession.Current, gameObject, data, 24,
            i => Debug.Log(data[i]));
        rows.ScrollTo(100);
    }
    void OnDestroy() => rows?.Dispose();
}
~~~

索引从 0 开始。不传最后的回调时显示纯文本，传入时显示按钮。仅在游戏线程更新数据，下一次创建游戏视图会读取可见区，处理缩放、行数变化和滚动边界。池中最多保留视口所需的行数再加一行，按下后换行会取消旧点击。行对象用于显示，持久状态应按数据项保存。释放列表会恢复原滚动范围和偏移，退出游戏也会释放列表。

可用 `dotnet run -c Release --project tests/SimulationBench -- --ui-virtual` 比较普通和虚拟列表的模拟、布局与投影。对于动态行高、带独立行为或需要持久对象身份的行，继续使用常规布局。

## 批量射线

同一步中多条探地或可见性射线可以共用一次场景遍历。复用 `CuiGuang.Core.PhysicsEngine.RaycastRequest[]` 和 `PhysicsHit[]`，调用 `Physics.RaycastBatch(scene, requests, hits)`。返回值为命中数，`hits[i]` 对应输入第 i 条射线，未命中时为默认值。每批按射线范围建索引，动态编辑在下一批立即生效。

`RaycastBatch` 和 `RaycastAllBatch` 为同一个球、胶囊或圆柱复用世界变换，胶囊和圆柱还会复用 Bepu 求交所需的姿态与形状。有限射程的请求按组内最大射程筛掉足够远的目标。筛选范围留有余量，候选仍交给原来的求交算法，保留擦边命中。

可以在同一批中混用长、短和无限射程。引擎把相近的有限射程放在同一组，球体扫掠还会计入查询半径。比如 15 条 10 米的射线与 1 条 200 米的射线会分组筛选，前 15 条仍按 10 米判断。射程相近时跳过排序。无限射程、超大起点等无法安全按距离筛选的请求使用独立索引。所有组共用一次场景遍历，盒形目标还可按整批范围一次排除。分组不改变输出位置、层掩码、触发器和忽略层级的语义。

对于整批长射线，引擎还根据起点的分布、目标到起点的距离和线段经过的范围，排除偏离射线路径很远的球、胶囊与圆柱。短射线能靠射程直接排除的目标会跳过额外的距离计算。起点分散或方向相差较大时，整批范围会变宽，收益通常小于从相邻位置向同一方向探测的情况。

斜向长射线的轴对齐包围盒可能覆盖离射线很远的物体。引擎从可安全按距离筛选的有限射线中选取第一条作为参考直线，根据起点分布、各条射线的方向偏差、长度和扫掠半径确定横向范围。对横向距离过大的盒、球、胶囊和圆柱，可一次跳过所有有限射程分组。起点或方向过于分散、参考方向接近坐标轴时，跳过这项额外筛选。单条查询的算法和精确求交结果保持原样。

不适合按距离筛选的末组若全部是正无限射程，且归一化方向完全一致或相反，批量射线和球体扫掠可用独立的参考直线排除横向距离很远的目标。这也适用于十五条有限射线混入一条无限射线的情况。筛选余量包含本组的起点散布、扫掠半径、目标尺寸和随目标距离增长的浮点误差。两组可以分别被排除，有限组的距离上限不会截断无限组。实际命中仍按原算法求交，保留原请求顺序和同距命中顺序。

末组内含极长的有限射线、起点或半径超出保守范围、方向有偏差时沿用原路径。射线与胶囊或圆柱的求交仅对无旋转目标启用这项筛选，并对接近平行于圆柱端盖的非零纵向分量回退。运行 SimulationBench 的 `--check` 核对仅有限组命中、仅无限组命中、反向、起点平移、触发器、截断及极小方向分量等情况。

### 一条射线的多个命中

需要获取沿途的全部命中时，可调用 `Physics.RaycastAll(scene, origin, direction, hits, maxDistance, mask, false)`。传入可复用的 `Span<PhysicsHit>` 后，返回值为实际写入数。容量不足时保留与原数组版排序后相同的前缀。仅需要最近一个命中时，仍建议使用 `Raycast` 或 `RaycastBatch`。

多条射线可使用 [RaycastAllBatch](../src/CuiGuang.Core/PhysicsEngine/RaycastAllBatch.cs)。请求、命中和范围类型位于 `CuiGuang.Core.PhysicsEngine`。以下三个数组可在初始化时分配并跨帧复用。

~~~csharp
const int capacity = 8;
RaycastRequest[] rays = [
    new(left, direction, 10, mask, false, owner),
    new(right, direction, 10, mask, false, owner)
];
var hits = new PhysicsHit[rays.Length * capacity];
var ranges = new OverlapRange[rays.Length];

int written = Physics.RaycastAllBatch(scene, rays, hits, capacity, ranges);
foreach (var range in ranges)
{
    var contacts = hits.AsSpan(range.Start, range.Count);
    // range.Truncated 表示空间不足，range.TotalCount 为这条射线的完整命中数。
}
~~~

每组按距离升序排列，同距离时沿用原数组版的排序结果，不能假定同距命中保持场景顺序。未写入的槽位可能保留旧值。只需计数时将容量设为 0 并传入空命中缓冲区。非零容量不足时会从数组池借用空间保存完整命中，再排序截断，因此密集场景的临时内存仍取决于实际命中数。

## 长列表与帧分析

[布局缓存](../src/CuiGuang.Core/UI/UiAutoLayout.cs)在组件更新结束和创建视图时核对画布尺寸、子节点顺序与启用状态、布局参数、字号、字体样式、显示文本及测量器。滚动只改变投影，内容变化时重新安排所属画布，并复用其他行仍有效的文本测量。脚本在 `LateUpdate` 改动文字后，下一次构造视图即可看到变化。自定义测量器若仅改变内部状态，可主动调用 `UiLayout.Rebuild` 强制重测。仍需扫描节点校验输入，离屏行也保留在树中。

1000 行测试每种操作预热 160 步、记录 600 步，包含模拟更新和创建游戏视图。静止、滚动、每步改一行分别重排 0、0、600 次，整步中位数为 0.26、0.23、0.32 ms。测试使用无窗口文本测量，未计入真实字形绘制。

[HUD 投影](../src/CuiGuang.Core/UI/UiView.cs)在同一次绘制中复用连续兄弟节点的滚动窗口边界。屏幕叠加画布的直接子行采用顶部锚点、未旋转且缩放为 1 时，先按布局高度和滚动偏移剔除完全在窗口外的行。边界处留出浮点误差余量。场景编辑视图、世界画布、相机画布和不满足条件的行逐个投影。绘制和拾取仍共用同一份可见四边形。

[视口](../src/CuiGuang.Rendering/ViewportHud.cs)最多回收 128 个标签绘制对象。行离开可见区会释放相应的纹理、文本布局和用户对象引用。场景中的对象与绑定保持不变，遍历仍随行数增长。投影基准按相同滚动轨迹分别运行原始逐行投影与当前 HUD 筛选，计时不含布局和栅格化。800 × 600 视口、5000 行、关闭分层编译时，每步平均投影 28 行，耗时中位数从 1.884 ms 降至 0.107 ms。

F8 的寻路项显示规划次数、耗时与展开节点数。布局项统计实际重排的画布数和重排耗时。蓝图项统计执行节点及耗时，数据输入求值计入使用它的节点。最慢项对应一次执行。以上细项包含在更大的阶段内，避免重复相加。

## 批量球体扫掠

需要给路径留出半径时，可复用 `CuiGuang.Core.PhysicsEngine.SphereCastRequest[]` 和 `PhysicsHit[]`，调用 `Physics.SphereCastBatch(scene, requests, hits)`。每项依次指定起点、半径、方向、距离、层掩码、是否命中触发器及忽略的对象。结果按输入顺序写入，返回命中数。每批重新读取场景，筛选远球时计入扫掠半径，保留的候选仍逐条精确求交。绳索发射轨迹预览的场景查询分支按最多 16 段一组检测，在首个接触点截断。

## 盒体扫掠与重叠

沿方向移动盒体并查找第一次接触时，用 `Physics.BoxCastBatch(scene, requests, hits)`。每个 `BoxCastRequest` 对应一个 `PhysicsHit`，未命中时该位置会写入默认值。

查询当前位置的多个重叠对象时，可在 `Physics.OverlapBox` 的旋转参数后传入可复用的 `Span<PhysicsHit>`，写满即停。如果要同时检查多个盒体，可使用[批量重叠](../src/CuiGuang.Core/PhysicsEngine/OverlapBoxBatch.cs)。请求、命中和范围类型位于 `CuiGuang.Core.PhysicsEngine`。数组可在初始化时分配并跨帧复用。

~~~csharp
const int capacity = 8;
OverlapBoxRequest[] requests = [
    new(left, halfExtents, rotation, mask, false, owner),
    new(right, halfExtents, rotation, mask, false, owner)
];
var hits = new PhysicsHit[requests.Length * capacity];
var ranges = new OverlapRange[requests.Length];

int written = Physics.OverlapBoxBatch(scene, requests, hits, capacity, ranges);
foreach (var range in ranges)
{
    var contacts = hits.AsSpan(range.Start, range.Count);
    // range.Truncated 表示本组空间不足，range.TotalCount 为实际命中总数。
}
~~~

返回值为所有请求实际写入的命中总数。每个请求占用独立的固定长度区间，命中保留场景和组件顺序，未写入的位置可能保留旧值。只需计数时传入空命中缓冲区并将容量设为 0，然后读取每组的 `TotalCount`。

## 球体重叠查询

检查单个球体时，可以调用 `Physics.OverlapSphere(scene, center, radius, hits, mask, false)`，把命中写入已有缓冲区。它写满即停，返回本次实际写入数。需要同时检测多个位置或了解是否发生截断时，使用 `OverlapSphereBatch`。球体和盒体批量查询共用 `OverlapRange`，可以复用同一组输出数组。

~~~csharp
const int capacity = 8;
OverlapSphereRequest[] spheres = [
    new(left, .25f, mask, false, owner),
    new(right, .4f, mask, false, owner)
];
var hits = new PhysicsHit[spheres.Length * capacity];
var ranges = new OverlapRange[spheres.Length];

// 每帧更新球心后再查询，重复使用上面的数组。
int written = Physics.OverlapSphereBatch(scene, spheres, hits, capacity, ranges);
var leftContacts = hits.AsSpan(ranges[0].Start, ranges[0].Count);
~~~

每个请求独立指定层掩码、是否命中触发器和要忽略的对象。忽略范围包括该对象及其后代。半径为零时检测球心，负半径和 NaN 半径得到空结果。省略 `scene` 使用当前播放会话。查询索引仅在本批有效，下一批会重新读取场景、父级变换和碰撞体数据。

## 复测命令

`--crowd-long` 包含目标放在列表末尾的场景并启用分项计时。它与上表中的固定首位目标对照有不同负载。`--ui-list` 记录三种列表操作，`--ui-projection` 比较滚动投影。另见[动态障碍和瓦片碰撞](navigation-optimization.md)与[F8 运行诊断](performance-tools.md#查看图集与导航)。

~~~powershell
dotnet run -c Release --project tests/SimulationBench -- --require-native --crowd-long
dotnet run -c Release --project tests/SimulationBench -- --require-native --ui-list
dotnet run -c Release --project tests/SimulationBench -- --require-native --ui-projection
dotnet run -c Release --project tests/CompatibilityChecks
dotnet run -c Release --project tests/HudChecks
~~~
