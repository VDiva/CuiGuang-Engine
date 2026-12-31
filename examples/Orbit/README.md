# 伴星跟随

[OrbitFollower.cs](OrbitFollower.cs) 演示跨对象的 Transform 引用。它使用游戏时间计算水平环绕轨迹和竖向浮动，跟随目标的位置。暂停时停止更新。

1. 把脚本放入可信工程的 Assets/Scripts。在 Studio 中打开 .cgproject，创建一个小球，移除碰撞体。
2. 选中小球，双击 OrbitFollower.cs 挂载。也可在这一步把小球保存成预制体，再双击预制体创建实例。
3. 在检视面板的 Target 选择玩家。Radius 控制轨道半径，Height 控制高度，Speed 是弧度每秒，Bob 控制上下浮动。
4. Ctrl+S 保存，Ctrl+P 运行。停止后可以再调整参数。若希望伴星始终停在玩家右侧，可将 Speed 设为 0 并关闭 Bob。
5. Ctrl+B 导出到 Assets 以外的目录。双击输出目录的 Game.exe 运行完整游戏。

预制体中的 Target 可留空。实例进入场景后再指定目标，就能把同一份预制体绑定给不同的玩家。

## 在游戏里开关伴星

将两个脚本一起放到 Assets/Scripts，选中空对象按 Ctrl+Shift+A 搜索 Canvas，添加后创建一个空子对象。选中子对象，按 Ctrl+Shift+A 搜索「伴星开关」并回车。编辑器自动添加 RectTransform 和 Button。把按钮的 Text 改为「显示 / 隐藏伴星」，再将脚本的 star 指向场景中的伴星。Ctrl+P 运行后点按钮，两次点击应恢复原状。

[OrbitSwitch.cs](OrbitSwitch.cs) 在 OnEnable 中注册按钮事件，在 OnDisable 中移除监听。脚本始终挂在按钮上，隐藏伴星后仍能接收下一次点击。

## 在两条轨道间切换

本次发行包中的 OpenWorkflowLab.cmd 打开完整演示。按 Ctrl+P，左上角第二个按钮从 OrbitTrial 异步加载 Twilight。伴星的旋转方向和半径随场景改变。再点一次可以返回，两个场景都支持上方的显隐按钮。

从头搭建时，请将 [SceneGate.cs](SceneGate.cs) 和 [TravelPlan.cs](TravelPlan.cs) 放入 Assets/Scripts，将 [Travel.asset](Travel.asset) 放入 Assets/Resources。创建两个场景，保存为 OrbitTrial.cgs 和 Twilight.cgs。在每个场景的 Canvas 下建立独立的按钮对象，挂载 SceneGate，将 route 选为 Travel。tips.Size 可调整提示数量。默认场景随项目上次打开的场景而定。
