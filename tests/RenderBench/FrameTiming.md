# 帧时间与动态分辨率复测

## 原生窗口基准

在 PowerShell 里将 `$bench` 设为构建好的 RenderBench.exe 路径，`$project` 设为项目根目录。依次运行，避免多个实例争用 GPU。

```powershell
& $bench --native-fps $project High60 3600 fixed.csv --simulate --pace=60 --scale=0.85 --fixed --temporal-scale
& $bench --native-fps $project High60 3600 dynamic.csv --simulate --pace=60 --scale=0.85 --dynamic=0.75 --temporal-scale
& $bench --native-fps $project High60 3600 paced-unsynced.csv --simulate --pace=60 --no-sync --scale=0.85 --dynamic=0.75 --temporal-scale
& $bench --native-fps $project High60 3600 native.csv --simulate --pace=60 --scale=1 --fixed --taa
```

窗口始终隐藏，输出 1920 × 1080。默认先跑 60 帧预热，再记录请求的帧数。最后提交 16 帧，用于回收异步 GPU 时间戳。不要把隐藏窗口的提交频率当成屏幕实际显示帧率。模拟模式每帧推进场景与粒子 1/60 秒，预览 HUD。完整的游戏脚本、网络和输入路径应在播放器中复测。

| 参数 | 用途 |
| --- | --- |
| `--cold` | 从首帧开始计数。初始化设备和读取场景在计数前完成。 |
| `--cut-every=120` | 每 120 帧切换相机位置，重置镜头的时序、反射、测光与焦点，保留布料和空气运动。 |
| `--pace=60`、`--sync`、`--no-sync` | 可分别对照 60 Hz 节拍加同步、仅同步、节拍加非同步。三项全省略时无节拍且无同步。 |
| `--scale=0.85`、`--fixed`、`--dynamic=0.75` | 前者设置上限。后两项择一，分别关闭动态调整或设置以 60 FPS 为目标的自适应下限。全省略时沿用项目资产。 |
| `--temporal-scale`、`--spatial` | 前者开启主灯后处理体的 TAA、HDR 粒子及输出尺寸时序重建。后者关闭输出尺寸时序重建，内部 TAA 沿用场景设置。 |
| `--temporal-ssr` | 开启主灯后处理体的 TAA 与 High60 屏幕空间反射历史。场景仍须有反射强度及可反光的接收表面。 |
| `--no-ssr`、`--no-dof`、`--no-bloom`、`--no-local`、`--no-taa` | 依次绕过屏幕空间反射、景深、泛光、局部曝光、TAA。以固定比例、无节拍且无同步的同一镜头逐项测量，避免动态调档干扰开销对照。 |

## 可见播放器

先指定一个未占用的输出文件，再启动播放器。目录会自动创建，已有文件会保留。多实例可在路径里使用 `{pid}` 区分进程。

```powershell
$env:CUIGUANG_FRAME_CSV = "$pwd\capture\player-{pid}.csv"
try { & $player } finally { Remove-Item Env:CUIGUANG_FRAME_CSV }
```

播放器仅在成功打开记录文件时启用逐阶段计时。CSV 由后台线程写入，按设备编号和渲染帧号关联异步 GPU 数据。退出前不足 24 帧的尾部可能缺少 GPU 查询结果。程序不会同步等待 GPU 来填表。

## 分析慢帧

- 用 `interval_ms` 筛选超过 25 ms 的样本，同时查看前后各 10 帧。用 `wait_ms`、`simulation_ms`、`render_submit_ms` 和 `present_ms` 区分节拍、更新、渲染准备和交换链等待。基准原有的 `submit_ms` 包含模拟与提交。播放器中粒子更新在游戏模拟之后独立计时。
- `cloth_ms` 是场景更新的子项。实例上传、可见性与排序属于提交阶段。粒子 GPU 绘制、时序、测光、界面和缩放已包含在 GPU 总计中。同一阶段的总量与子项不能相加。
- 将 `displayed_present_id` 与当前或此前行的 `submitted_present_id` 关联，检查显示刷新计数和同步计数。统计不受支持、窗口被遮挡或刷新事件未到时可能为空或重复。同步 QPC 只描述刷新计数的参照时刻。不要把 Present 耗时推断成同帧 GPU 着色耗时。
- 以 `decision`、`budget_frame`、`budget_p90_ms`、内部宽高、`retained_history` 核对调档。自适应模式仅消费已完成的新 GPU 样本。连续 5 个样本超过预算 115% 可快速降档。常规降档检查最近至多 24 个样本的 P90 是否超过预算 95%，且其中约三分之一超过预算 88%。回升需要整窗样本，按下一档像素量估算的 P90 连续 48 个有效样本低于预算 83%。降档和升档后分别冷却 12 和 30 个有效样本。
- 项目配置 `DynamicResolution.AdaptiveBudget` 缺省为关闭，沿用原调档策略。启用后 75% 和 85% 之间增加 80% 档。时序反射通过单独的 `TemporalReflections` 开启，双缓冲额外占用内部像素数乘 16 字节。它只累积有效 SSR 命中的线性辐射亮度，无法恢复从未在画面中出现的物体。
- 在反应遮罩视图中，红色为亮度变化，绿色为运动或遮挡造成的历史不匹配，蓝色为 HDR 粒子或形变透明布料引起的局部覆盖反应。颜色可以叠加。该视图用于诊断，调试色不会进入历史。
