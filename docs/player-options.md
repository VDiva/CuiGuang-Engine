# 输入、音量和本地存档

## 在 Studio 设置输入

打开「编辑 → 项目设置 → 输入映射」。内置动作可以改键及重置，点击「＋ 添加动作」可以添加任意具名动作。保存后配置写入 `ProjectSettings/Player.json`，下次预览和导出时生效。

| 字段 | 示例 | 用途 |
| --- | --- | --- |
| 动作名 | `Attach` | 供 C# 按名称查询，忽略大小写。移动轴使用 MoveLeft、MoveRight、MoveForward、MoveBack。 |
| 按键 | `E,JoystickButton2` | 逗号分隔可替代的按键。手柄 0、1、2、3 分别对应 A、B、X、Y。 |
| 组合键 | `LeftShift+F` | 必须同时按住两个键，一组最多四个按键。 |
| 长按和双击 | `hold:E,double:F` | 按住 E 至少 0.45 秒，或在 0.32 秒内再按一次 F。 |
| 触屏文字 | 抓绳 | 触屏自动创建按钮。留空隐藏。最多显示 12 个按钮，每个标签最多 8 个字符。 |

触屏默认左侧为模拟摇杆，取消勾选后改为方向按钮。右侧按钮直接触发动作，键盘改键后仍可使用。使用 `Input.GetButton`、`GetButtonDown`、`GetButtonUp` 读取。原来的 `GetKey` 系列仍然可用于物理按键。可用 [摆荡工坊](../Samples/SwingLab/README.md) 对照键盘、手柄和触屏操作。

「导入 .cginput」读取 PlayKit 当前选中的键位方案。W、A、S、D 对应移动动作，Space 对应 Jump，其他项沿用原动作名。仅导入键位和支持的触发方式，文件变动后需要重新导入。超出引擎 `KeyCode` 范围的键会报错。

### 玩家改键

在游戏设置菜单的回调中调用以下接口。脚本里的 `using CuiGuang;` 提供 `Input` 和 `KeyCode`。玩家改键按项目隔离，优先级高于项目默认值。

```csharp
// 键位设置页读取当前绑定
string hint = Input.GetBinding("Attach");
// 玩家选择新按键后保存，下一次启动自动读取
Input.RebindButton("Attach", KeyCode.G, KeyCode.JoystickButton2);
Input.RebindChord("Launch", "LeftShift+F,JoystickButton3");
// 恢复项目配置
Input.ResetBinding("Attach");
```

`Input.BindButton` 只改本次会话。需要允许玩家改键时，请把默认值放在项目设置，避免每次启动都由脚本覆盖。

## 音频混音

「编辑 → 项目设置 → 音频混音」提供主音量、音乐、音效、语音四个滑块，取值 0 到 1。可导入 .cgaudio 中的四路音量。PlayKit 混响效果仍在其试听器内使用。为音频源选择混音分组 `Music`、`Sfx` 或 `Voice`。未分组的原有音频源按音效处理。播放音量等于音源音量乘以分组和主音量。

在游戏中设置音量会同步到正在播放的声音，包括循环音乐。下一次运行重新读取项目值。如需保留玩家修改，可将混音设置一并写入存档。

```csharp
var session = CuiGuang.Core.PlaySession.Current!;
session.SetAudioMix(session.Mixer with { Music = 0, Effects = .8f });
```

## 存档与迁移

使用 `PlaySession.Current.SaveDirectory` 作为游戏的默认存档目录。以下代码在进入关卡时读取进度。旧版数据使用 `Coins` 字段，版本 2 将其改成 `Gold`。

```csharp
using CuiGuang;
using CuiGuang.Core;
using CuiGuang.Gameplay;

public sealed class Profile : Behaviour
{
    public sealed class Progress
    {
        public int Gold;
    }

    SaveSlots<Progress> saves = null!;
    Progress state = new();

    void Start()
    {
        saves = new SaveSlots<Progress>(PlaySession.Current!.SaveDirectory, version: 2,
            migrate: (version, data) => version == 1
                ? new Progress { Gold = data.GetProperty("Coins").GetInt32() }
                : null,
            validate: progress => progress.Gold >= 0);
        if (saves.TryLoad(1, out var loaded, out bool backup))
        {
            state = loaded;
            if (backup) Debug.Log("已从备份恢复");
        }
    }

    public void SaveCheckpoint() => saves.Save(1, state);
}
```

默认三个槽位，每份 JSON 最大 8 MiB。读取时会检查版本和内容，主档损坏时回退到备份。迁移函数收到原版本号及 Data 对象，返回 null 表示无法迁移。读档不会改写磁盘，下一次主动保存时才会更新主档、保留可用的上一版。请不要把个人改键使用的 `Controls` 子目录作为普通进度目录。

| 平台 | 存储与隔离 |
| --- | --- |
| Windows | 默认在 `%LOCALAPPDATA%\CuiGuang\Games\应用标识\Saves`。没有应用标识时按游戏数据目录区分。建议发布前设置稳定、唯一的应用标识。 |
| Web、Android | 使用 IndexedDB，按浏览器来源和应用标识区分。若标识为空，再按页面路径和标题区分。 |
| Linux | 通过固定的本机来源使用浏览器 IndexedDB。换浏览器、配置文件或端口会看到另一组存档。 |
| iOS | 通过 WKWebView 与应用内的 Application Support 交换槽位，跨临时端口保留。总数据上限为 64 MiB。 |

便携平台先更新内存数据，再异步提交持久化写入。出现存储警告时可能无法跨重启保留更改。清除浏览器站点数据、卸载应用或系统回收存储都可能删除本机记录。普通脚本自行写到 Web 虚拟文件系统的文件仍只在当前页面内存在。
