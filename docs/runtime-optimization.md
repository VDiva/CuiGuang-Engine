# 寻路与界面布局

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

同一步中多条探地或可见性射线可以共用一次场景遍历。复用 `CuiGuang.Core.PhysicsEngine.RaycastRequest[]` 和 `PhysicsHit[]`，调用 `Physics.RaycastBatch(scene, requests, hits)`。返回值为命中数，`hits[i]` 对应输入第 i 条射线，未命中时为默认值。每批按射线范围建索引，动态编辑在下一批立即生效。盒形碰撞体可以利用范围筛选，复杂形状仍使用精确查询。

## 长列表与帧分析

[布局缓存](../src/CuiGuang.Core/UI/UiAutoLayout.cs)在组件更新结束和创建视图时核对画布尺寸、子节点顺序与启用状态、布局参数、字号、字体样式、显示文本及测量器。滚动只改变投影，内容变化时重新安排所属画布，并复用其他行仍有效的文本测量。脚本在 `LateUpdate` 改动文字后，下一次构造视图即可看到变化。自定义测量器若仅改变内部状态，可主动调用 `UiLayout.Rebuild` 强制重测。仍需扫描节点校验输入，离屏行也保留在树中。

1000 行测试每种操作预热 160 步、记录 600 步，包含模拟更新和创建游戏视图。静止、滚动、每步改一行分别重排 0、0、600 次，整步中位数为 0.26、0.23、0.32 ms。测试使用无窗口文本测量，未计入真实字形绘制。

[HUD 投影](../src/CuiGuang.Core/UI/UiView.cs)在同一次绘制中复用连续兄弟节点的滚动窗口边界。屏幕叠加画布的直接子行采用顶部锚点、未旋转且缩放为 1 时，先按布局高度和滚动偏移剔除完全在窗口外的行。边界处留出浮点误差余量。场景编辑视图、世界画布、相机画布和不满足条件的行逐个投影。绘制和拾取仍共用同一份可见四边形。

[视口](../src/CuiGuang.Rendering/ViewportHud.cs)最多回收 128 个标签绘制对象。行离开可见区会释放相应的纹理、文本布局和用户对象引用。场景中的对象与绑定保持不变，遍历仍随行数增长。投影基准按相同滚动轨迹分别运行原始逐行投影与当前 HUD 筛选，计时不含布局和栅格化。800 × 600 视口、5000 行、关闭分层编译时，每步平均投影 28 行，耗时中位数从 1.884 ms 降至 0.107 ms。

F8 的寻路项显示规划次数、耗时与展开节点数。布局项统计实际重排的画布数和重排耗时。蓝图项统计执行节点及耗时，数据输入求值计入使用它的节点。最慢项对应一次执行。以上细项包含在更大的阶段内，避免重复相加。

## 批量球体扫掠

需要给路径留出半径时，可复用 `CuiGuang.Core.PhysicsEngine.SphereCastRequest[]` 和 `PhysicsHit[]`，调用 `Physics.SphereCastBatch(scene, requests, hits)`。每项依次指定起点、半径、方向、距离、层掩码、是否命中触发器及忽略的对象。结果按输入顺序写入，返回命中数。每批重新读取场景，球形目标仍逐条精确求交。绳索发射轨迹预览的场景查询分支按最多 16 段一组检测，在首个接触点截断。

## 复测命令

`--crowd-long` 包含目标放在列表末尾的场景并启用分项计时。它与上表中的固定首位目标对照有不同负载。`--ui-list` 记录三种列表操作，`--ui-projection` 比较滚动投影。另见[动态障碍和瓦片碰撞](navigation-optimization.md)与[F8 运行诊断](performance-tools.md#查看图集与导航)。

~~~powershell
dotnet run -c Release --project tests/SimulationBench -- --require-native --crowd-long
dotnet run -c Release --project tests/SimulationBench -- --require-native --ui-list
dotnet run -c Release --project tests/SimulationBench -- --require-native --ui-projection
dotnet run -c Release --project tests/CompatibilityChecks
dotnet run -c Release --project tests/HudChecks
~~~
