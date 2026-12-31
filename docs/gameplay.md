# 守灯人和玩法框架

## 从一局游戏开始

在编辑器中创建「守灯人」示例场景。按 Ctrl+P 运行，点一下「游戏」视口以接收按键。场景也可在 C# 中用 `CuiGuang.Gameplay.AdventureDemo.Create()` 创建，存为普通的 `.cgs`。

1. 出生点旁边的金袍人是提灯翁。按 E 交谈，Y 接受，N 婉拒。婉拒后按 E 结束对话，之后还能再接。
2. 按 K 佩上青霜剑。用 WASD 移动，碰到金色灯芯会拾取，并在 7 秒内增加 6 点攻击。再次拾取会刷新时间。
3. 靠近赤面兽后按住 J 连续攻击。单次冷却 0.48 秒，攻击距离 2.25。受伤时按 H 消耗一杯药茶，最多回复 35 点生命。
4. 击败赤面兽并集齐三枚灯芯后，回到提灯翁身边按 E、Y 领取长明冠和两杯药茶。死亡或完成后可按 R 重玩。

按 L 可随时切换中文和英文，包括正在显示的对话。O 循环切换三个槽位，U 保存，I 读取。对话期间与死亡后不能保存，仍然可以读档。切换槽位不会自动覆盖进度。

接取任务、收集灯芯、击败赤面兽和领取奖励时，系统会更新单独的自动存档。按 B 读取最近的自动存档。它保存在存档目录下的 `Auto` 文件夹，独立于三个手动槽位。

进度位于 `%LOCALAPPDATA%\CuiGuang\Keeper\Saves\slot-1.json` 等文件。再次保存成功后，上一份有效进度保存在同名文件加 `.bak` 的备份中。主文件无效时，读取会尝试备份。游戏会还原位置、生命、增益、技能冷却、背包、装备、任务、灯芯状态、巡逻目标和语言。镜头特效、对话窗口和逐帧动画不写入存档。

## 编写自己的玩法

下列 API 位于 `CuiGuang.Gameplay`，随 Core 一起构建。数据定义由调用者提供，可在脚本中独立组合。

| 模块 | 入口与用法 |
| --- | --- |
| 行为树 | `BehaviorTree<T>.Selector` 按顺序尝试分支，`Sequence` 需要所有节点成功，`Condition` 检查条件。每次更新从根重新判断。示例的 `GuardBrain.Tick` 优先攻击，其次追击，最后巡逻。移动位于无障碍的 XZ 平面。 |
| 属性与技能 | `Combatant` 持有当前生命、装备加成和临时效果。每帧调用一次 `Tick(dt)`，用 `TryCast` 触发技能。实际伤害为攻击加技能威力减目标防御，最低为零，最高为目标当前生命。相同 ID 的增益覆盖并刷新。射程由游戏决定。 |
| 背包与装备 | `Inventory` 按格数限制容量。`TryAddAll` 可整批发放奖励，格子不足时全部回退。装备不堆叠，`TryEquip` 可在满包时原位交换。`TryUse` 在满血时不会浪费纯治疗物品。 |
| 任务 | `Quest.Accept` 后用 `Report` 上报事件，所有目标完成后才能 `TryClaim`。奖励只能领取一次，发放失败时可再试。 |
| 分支对话 | `DialogueLine` 包含文本键和选项。`DialogueChoice` 可带条件、回调和下一行 ID，下一行为空表示结束。用 `Choices` 枚举当前可选项，`Choose` 按文本键选择。 |
| 多槽存档 | `SaveSlots<T>` 接受游戏私有目录、槽位数、版本号和可选校验函数。槽号从 1 开始，单份 JSON 限 8 MiB。同目录写临时文件后替换，版本不匹配时拒绝读取。当前由单个写入者使用，版本升级需由游戏提供迁移逻辑。 |
| 对象池 | `ObjectPool<T>` 支持预热、容量上限和归还时重置。池满时 `TryRent` 返回 false。重复归还或归还外部实例也会返回 false。示例从场景中的四道剑影预热，命中后约 0.2 秒归还。 |
| 本地化 | `TextCatalog.Set` 注册语言，`Use` 切换，`Changed` 通知缓存文本的界面。缺词时先找默认语言，再显示原键。`Format` 支持占位符。 |

下面是一个可单独挂到对象上的脚本。按 J 释放技能，`Start` 初始化属性，`Update` 使用引擎时间推进冷却。

```csharp
using CuiGuang;
using CuiGuang.Gameplay;

public sealed class Practice : Behaviour
{
    readonly Skill strike = new("cut", 0.5f, 4, new Buff("focus", 2, Attack: 3));
    Combatant player = null!, dummy = null!;

    public void Start()
    {
        var items = new Inventory(4, [new ItemDefinition("blade", EquipmentSlot: "hand", Attack: 5)]);
        items.TryAdd("blade");
        items.TryEquip("blade");
        player = new Combatant(new Attributes(100, 8, 2), items);
        dummy = new Combatant(new Attributes(150, 0, 3));
    }

    public void Update()
    {
        player.Tick(Time.deltaTime);
        dummy.Tick(Time.deltaTime);
        if (Input.GetKeyDown("J") && player.TryCast(strike, dummy, out int damage))
            Debug.Log($"命中 {damage}，木桩剩余生命 {dummy.Health}");
    }
}
```

示例玩法组件在 `Adventure.cs` 中按名字绑定角色、灯芯和剑影。直接修改示例层级时应保留这些名字，并保留「守灯人 · 玩法」下的三个 HUD 组件。若要把这些机制用于另一款游戏，可直接使用各独立模块，换成自己的场景绑定与交互规则。

## 自动验证

```powershell
dotnet run --project tests/GameplayChecks -c Release
```

测试使用临时目录，不会覆盖实际存档。除独立 API 外，会将示例存为 CGS1，加载并克隆后使用 `PlaySession` 模拟输入，走完拒绝、接取、战斗、交付、切换槽位、恢复损坏备份和死亡重试。
