# 淬光游戏数据表

在游戏项目中使用 Excel 配置表时，把 [Test.xlsx 示例](Examples/Test.xlsx) 或已有工作簿放入自动创建的 `Assets/Xlsx`，也可以在该目录右键选择「表格 → Excel 工作簿」创建模板。保存后，编辑器会在 `Assets/Auto/autoXlsx` 生成强类型查询和 `.cgtable` 数据，详见[表头与用法](../../docs/framework.md#从-excel-生成查询代码)。下文介绍独立工具箱的 JSON 发布流程。

在独立工具箱中选择数据表。启动时会打开两张互相引用的示例表。改动只留在内存，关闭工具箱前请保存。

## 第一次试用

1. 在 Enemies 表双击山狼的 Hp，把 75 改为 120。右上角点击「模拟」查看回合数和净收入的变化。
2. 把 Drop 改为不存在的主键，点击「校验全部」。改回 fur 后再次校验。
3. 点击「保存工作簿」，另存为一个新的 .xlsx 文件。修改山狼的 Gold 再点击「对比旧表」，选择刚才的文件，查看差异。
4. 点击「生成 C# 类」再点击「发布 JSON」。这些操作会校验并包含所有已打开的表。生成的 GameData.g.cs 已经包含热更新加载器。

## 编辑与交换

- 「导入 Excel / CSV」可多选文件。第一次导入或新建时，未修改的默认示例会自动移除。后续导入会追加新表并询问是否替换同名表。示例在 [Enemies.csv](Examples/Enemies.csv) 与 [Items.csv](Examples/Items.csv)。
- 工作簿保存全部工作表，写入的是纯文本值。原始工作簿中的公式、格式、链接及宏不会保存。请另存新文件。读取公式只接受已有缓存值，不运行公式。日期按原始值读取，不推断显示格式。工作表名要符合 Excel 限制。
- 「另存 CSV」只存当前表，编码为带 BOM 的 UTF-8。读取时支持 UTF-8 CSV、逗号、双引号转义和引号内换行。CSV 文件名会用作表名。若单元格以公式符号开头，工具会提示风险，请用工作簿另存不可信内容。
- 首行为字段定义，用英文逗号分隔。每个列名单独写在 Excel 的一个单元格里。名称使用字母、中文、数字或下划线，首位不能为数字。文件名及工作表名中的不支持字符会转成下划线。示例表头如下。

```text
Id:string,Name:string,Hp:int,Attack:int,Armor:int,Gold:int,Drop:ref(Items)
```

| 写法 | 约束 |
| --- | --- |
| Id:string | 字符串。未指定类型时默认为 string |
| Hp:int | 32 位有符号整数 |
| Weight:float | 有限单精度数，小数点使用英文句点 |
| Tradable:bool | true、false、1、0 |
| Drop:ref(Items) | 必填，精确匹配 Items 表首列主键，导出的引用值为字符串 |

首列为唯一主键，限 string 或 int，不可留空或包含首尾空格。整数主键按标准十进制填写，例如 1。需要保留 001 时使用 string，并在 Excel 中把列设为文本。

修改字段定义后点击「应用」。旧数据按列位置保留，减少列数会删除尾部数据并提示确认。重命名表后需要同步调整其他表的 ref。对比按主键和同名字段逐一检查原始文本，显示字段变化、增删行和修改值，不考虑行顺序，最多显示 500 处差异。校验最多报告 50 处问题。

单文件最多 16 MiB，每张表最多 256 列和约 50 万格。Excel 的单个 XML 部件最多 32 Mi 字符，读取预算为 64 MiB 解压数据。只支持 .xlsx 和 CSV，不支持旧版 .xls。

## 在游戏中热更新数值

1. 使用默认示例，生成的 GameData.g.cs 放在游戏项目的 Assets/Scripts。项目只需一份生成代码。
2. 将 [TableDemo.cs.txt](Examples/TableDemo.cs.txt) 复制到同一目录并命名为 TableDemo.cs。在场景中挂载 TableDemo，FilePath 填写本地发布的 GameData.json 绝对路径。预览时可在控制台看到各怪物属性。
3. 运行中修改数值，重新「发布 JSON」到同一路径。示例每秒轮询一次，有变化才切换到新数据。新文件缺失、格式错误、类型不符、主键重复或引用无效时，保留最近一次有效数据，并在 Error 中给出原因。
4. 创建独立游戏后，现有游戏导出器不会自动复制 JSON。将 FilePath 留空并把 GameData.json 手动放在 Game.exe 旁，或指定该环境的绝对路径。
5. 增删字段或调整表结构时重新生成同一份 GameData.g.cs，并同步修改游戏中引用这些字段的代码。Poll 从文件读取完整文本，适合在游戏线程低频调用，不建议每帧执行。

```csharp
var config = new CuiGuang.Config.HotConfig<CuiGuang.Config.GameData>(filePath);
if (config.Poll())
{
    foreach (var enemy in config.Current.T_Enemies)
        CuiGuang.Debug.Log($"{enemy.F_Name}  生命 {enemy.F_Hp}");
}
```

## 模拟规则

使用 Enemies 表，包含 Hp、Attack、Armor、Gold 整数列。可选 Name 和 Drop。Items 表可通过 Id、Price、Tradable 提供掉落物出售价格。每次战斗双方满血，玩家先攻，伤害为攻击减防御且至少 1。胜利可得金币并自动出售可交易掉落，每次战斗均扣除支出。模拟为确定性数值估算，不包含随机暴击、技能或实际物理战斗。

## 验证

由工具箱在 STA 线程调用 `CuiGuang.Tables.TablesPanel.SelfTest(tempDir)`。测试覆盖 CSV 引号与换行、Excel 多表和稀疏单元格、工作簿再导入、类型与引用校验、变更比较、战斗收益、JSON 热更新和界面表结构编辑。模块仅依赖 .NET 10 Windows Desktop。
