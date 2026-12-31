# 多场景、脚本配置与 UI 绑定

打开 WorkflowLab 后按 Ctrl+P，点击左上角第二个按钮切换场景。用第一个按钮检查切换后的事件绑定。打开 [示例脚本](../examples/Orbit/README.md) 可以查看完整配置。

## 脚本和资源

- 在 Rust 编辑器按 F6 单独检查脚本。双击诊断查看出错行。Ctrl+Shift+A 添加组件，层级中的对象可拖入脚本引用框。多选对象后可整体启停、移动父级、复制或删除。
- 在脚本中继承 ScriptableObject 并添加 CreateAssetMenu。选择「新建 → 脚本配置」，在 Assets/Resources 生成 JSON 格式的 .asset。项目脚本可通过 Resources.Load&lt;TravelPlan&gt;("Travel") 或检视面板引用访问它。仅使用支持的类型和字段，原始 Unity YAML 资产需要转换。自定义 OnEnable 在加载时执行。
- 数组、List 和带 Serializable 标记的嵌套对象支持基本字段、私有 SerializeField、引用及 JSON 读写。用列表的 Size 行调整长度，编辑器最多编辑 1024 项。嵌套字段的检视以源码声明为准，不能求值任意初始化代码。Clone 会更新数组和列表内的场景组件引用。
- 层级右键「生成 UI 绑定脚本」可生成并挂载脚本，按具体组件实例写入引用。撤销挂载会保留源文件。在预制体实例上可应用修改或还原，外部变更引起冲突时停止写入。逐属性覆盖、嵌套变体仍有差异。
- 播放时可选择「保留位置」或「保留变换」。停止播放后可撤销。场景切换、父级变化或目标已销毁时拒绝写回。

## 运行与导出

- SceneManager 支持单场景替换、Additive 加载、卸载、切换活动场景、生命周期通知和异步进度。使用 DontDestroyOnLoad 保留根对象。主摄像机与主灯跟随活动场景，当前一次使用一组。Windows 导出时启动场景排在索引 0，其他场景按 Assets 相对路径排序。重名场景使用路径。发布前检查包含的关卡和配置。
- UI 支持 Image、RawImage、Button、Toggle、Slider、InputField、三种布局组及部分持久事件。Rust 预览支持基础键盘输入，完整编辑器可使用中文输入法。当前 Canvas 以屏幕坐标布局。
- Physics 提供 Raycast、Linecast、OverlapSphere、OverlapSphereNonAlloc、CheckSphere 以及层和触发器筛选。盒体使用世界轴对齐边界，球体按最大缩放轴计算。优先复用查询数组与 UnityEngine.Pool.ObjectPool。
- 动画控制器面向 glTF 动画片段，提供基础层的 Play、CrossFade、参数、触发条件和按秒触发的无参脚本回调。可在原生 AnimatorComponent 上配置 Transitions 与 Markers。不能直接读取 Unity Animator Controller 或 Blend Tree。
- F8 可查看最近 120 帧的 CPU 帧间隔、模拟时间、渲染提交与呈现等待。大型可见性计算和蒙皮使用 Rust 多线程，较小批次保持顺序执行。CPU 计时无法直接表示 GPU 执行耗时。

## 旧框架

转换器能识别此次测试所用的 UnityFrameWork 脚本结构。转换到新目录后，UiRoot 六个分部文件参与编译，GameEntry 和 Test 的受支持异步模式改写为 Task，配置表保留强类型 Rows。未匹配的写法需检查转换记录。播放器使用本地脚本和配置，未包含原热更新系统或第三方 DLL。
