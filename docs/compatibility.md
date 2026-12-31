# 从 Unity 2022.3 迁移 C# 行为脚本

淬光在 `CuiGuang.Core` 内提供一组 `UnityEngine` 同名 API，适合迁移只依赖基础生命周期、物体层级、键鼠输入和基础碰撞的脚本。运行时仍然使用淬光的场景、物理和 C# 程序集。请移植脚本源码，避免加载 Unity 的引擎 DLL。仅运行可信项目中的脚本。

## 最小可运行示例

将下面的代码保存到项目的 `Assets/Scripts/MoveHero.cs`。在编辑器中按 F6 编译，把脚本挂到一个游戏对象，再按 Ctrl+P。按 A 或 D 移动，在检查器中可以编辑移动速度。输出首次启动消息后，协程会等待半秒。

```csharp
using System.Collections;
using UnityEngine;

public class MoveHero : MonoBehaviour
{
    [SerializeField] float speed = 3f;
    IEnumerator Start()
    {
        Debug.Log("已启动");
        yield return new WaitForSeconds(0.5f);
        Debug.Log("已就绪");
    }

    void Update()
    {
        float dx = Input.GetAxisRaw("Horizontal") * speed * Time.deltaTime;
        transform.Translate(Vector3.right * dx, Space.World);
    }

    void OnTriggerEnter(Collider other)
    {
        Debug.Log("进入 " + other.gameObject.name);
    }
}
```

项目可以同时包含淬光原生 `Behaviour` 和带 `using UnityEngine;` 的行为。编译器按文件选择默认导入，迁移文件需要显式引入 `System.Collections` 等所用命名空间。使用别名 `using U = UnityEngine;` 可以在原生脚本里只引用某个兼容类型。IDE 的 SDK 工程只能按项目设置默认导入，因此混合项目在 IDE 中也请给原生脚本显式添加 `using CuiGuang;`、`using CuiGuang.Core;` 以及所需的系统命名空间。已有工程文件会保留。

## 已实现的接口和行为

- **生命周期**。激活的对象调用 `Awake`，启用脚本后调用 `OnEnable`。场景初始脚本的 `Start` 在这些步骤完成后执行一次。运行中可用 `enabled`、`SetActive`，并能收到 `OnDisable`、`OnDestroy` 和会话结束时的 `OnApplicationQuit`。`RuntimeInitializeOnLoadMethod` 支持无参静态初始化函数。淬光将其分为场景脚本绑定前和绑定后两组。
- **字段**。支持公开字段及私有 `[SerializeField]`，包括继承的私有字段。支持 `int`、`float`、`bool`、`string`、`Vector3` 与枚举。接受 Unity 文本中的 0/1 布尔值和 `FormerlySerializedAs` 旧字段名。`HideInInspector` 保留序列化值，`NonSerialized`、静态及只读字段不参与。Rust 检视面板识别 `[Header]`、`[Tooltip]`，用数字字面量指定边界的 `[Range]` 会显示滑杆。输入越界值时按边界修正，拖动一次只记录一步撤销。脚本在运行时仍可以自行赋值。
- **添加组件**。选中对象，按 Ctrl+Shift+A 按中文名称、类型名或菜单路径查找。用 [AddComponentMenu](https://docs.unity3d.com/ScriptReference/AddComponentMenu.html) 指定脚本路径和顺序。挂载脚本时自动补齐 [RequireComponent](https://docs.unity3d.com/ScriptReference/RequireComponent.html) 声明的依赖，阻止重复添加标有 [DisallowMultipleComponent](https://docs.unity3d.com/ScriptReference/DisallowMultipleComponent.html) 的类型。运行时通过 `AddComponent<T>()` 或 `AddComponent(Type)` 添加时也会检查依赖。
- **界面与点击**。支持[覆盖、摄像机和世界空间三种画布](workflow.md#画布模式和坐标)。`RectTransform` 支持锚点、轴心、局部深度、旋转、缩放和世界顶点。`Camera.WorldToScreenPoint`、`ScreenToWorldPoint` 和 `RectTransformUtility` 可在屏幕、控件与世界坐标间转换。未配置矩形的旧 HUD 仍按百分比布局。遮罩和复杂布局组尚不能完整还原。`UnityEngine.Events.UnityEvent` 支持零至四个参数。使用 `GetComponent<Button>().onClick.AddListener(方法名)` 注册运行时监听器。导入时会保留支持的本地 UI 持久化事件。含未解析目标或第三方参数的回调需要复查导入报告。
- **物体与层级**。可创建对象、查找标签、读取层、通过 `GetComponent`、`TryGetComponent`、父子级查询及 `AddComponent` 访问脚本和物理组件。支持 `Instantiate` 克隆层级、`Destroy` 帧末或延时删除。`UnityEngine.GameObject.Wrap(raw)` 和 `.Raw` 能在原生对象与兼容视图间转换。
- **变换**。支持世界与本地位置、四元数旋转、缩放、点和方向变换、`Find("A/B")`、`GetChild` 与 `SetParent`。保留世界变换时无法表示的剪切会被拒绝。兼容脚本的 `Vector3.forward` 为正 Z，淬光相机默认看向负 Z，迁移相机与移动代码请核对朝向。
- **输入与协程**。支持常用键盘 `KeyCode`、鼠标前三键、数字方向轴，`Time.timeScale`、`unscaledDeltaTime` 等计时。鼠标位置沿用淬光视口坐标。`StartCoroutine` 运行到首次挂起，支持嵌套、句柄等待、取消、`yield return null`、`WaitForSeconds`、`WaitForSecondsRealtime`、`WaitUntil`、`WaitWhile`、`WaitForFixedUpdate` 和 `WaitForEndOfFrame`。停用对象会取消协程。仅禁用行为时已启动的协程继续推进。
- **物理**。支持球体、轴对齐盒体与刚体的常用属性、力和冲量。碰撞与触发器提供 Enter、Stay、Exit，接受无参形式和对应的 `Collision` 或 `Collider` 参数，保留原生 `CuiGuang.Core.GameObject` 参数。Stay 每个固定步最多一次。碰撞参数只暴露对方的物体、变换、碰撞体及刚体。
- **相机与文字**。`Camera.main` 返回首个激活的淬光相机，提供只读的 `fieldOfView`。画布文字可以沿用 [UI.Text 和 TMP 脚本](#画布文字与-textmeshpro)。

## 画布文字与 TextMeshPro

把下面的脚本挂到画布中的文字对象。运行后会显示加粗的分数，数字保留一位小数。可用 `GetComponent<TMP_Text>()`、`GetComponent<TextMeshProUGUI>()` 或 `GetComponent<UnityEngine.UI.Text>()` 访问同一标签。运行时新建 `TextMeshProUGUI` 会自动补齐 `RectTransform`。

```csharp
using TMPro;
using UnityEngine;

public class ScoreLabel : MonoBehaviour
{
    void Awake()
    {
        var label = GetComponent<TMP_Text>();
        label.richText = true;
        label.alignment = TextAlignmentOptions.Center;
        label.enableAutoSizing = true;
        label.fontSizeMin = 14;
        label.fontSizeMax = 32;
        label.SetText("<b>得分</b> <color=#FFD26A>{0:0.0}</color>", 92.5f);
        Debug.Log(label.GetParsedText());
    }
}
```

| 用途 | TMP 接口 | 迁移时需注意 |
| --- | --- | --- |
| 设置文字 | `text`、`SetText`、`SetCharArray`、`GetParsedText` | `SetText` 的数字参数使用 .NET 复合格式。解析后的字符串会去掉支持的富文本标签。 |
| 控制排版 | `fontSize`、`fontStyle`、`alignment`、`enableWordWrapping`、`overflowMode`、`maxVisibleCharacters` | 支持九种对齐方式和加粗、斜体、下划线、删除线。超出矩形时可截断或显示省略号。 |
| 调整间距 | `characterSpacing`、`wordSpacing`、`lineSpacing`、`paragraphSpacing` | 按画布单位增减间距。旧版 `UI.Text.lineSpacing` 仍接收行距倍数。 |
| 设置颜色和描边 | `color`、`alpha`、`outlineColor`、`outlineWidth`、`enableVertexGradient`、`colorGradient` | 四角渐变会分别取上下两排的平均颜色。描边宽度从 0 到 1，取 1 时约为字号的十分之一。 |

富文本的 `<color=#RRGGBBAA>` 和 `ColorUtility` 把透明度放在最后，场景文件的八位颜色值采用 `#AARRGGBB`。旧版 `UI.Text` 还可用 `supportRichText`、`resizeTextForBestFit`、`resizeTextMinSize`、`resizeTextMaxSize` 与 `horizontalOverflow`。

导入 Unity 文本场景或预制体时，转换器读取旧版 `m_FontData` 和常用 TMP 排版、颜色与渐变字段。它会在项目 `Assets` 内查找引用的 TTF、OTF 或 TMP 字体资源指向的源字体。每个可嵌入的字体文件上限为 24 MiB。找不到源字体时会尝试系统字体。TMP 的原始图集、材质预设和自定义着色器需另行适配。接口名称可对照 Unity 的 [TMP_Text 文档](https://docs.unity3d.com/Packages/com.unity.textmeshpro@3.0/api/TMPro.TMP_Text.html)。

## 场景中已有对象和组件的引用

导入 Unity 文本场景或预制体时，脚本可以通过同一文档的 `fileID` 指向 `GameObject`、`Transform`、主相机、已转换组件或其他已编译的脚本。例如，一个跟随脚本可以把视角目标设为角色头部的变换。

```csharp
using UnityEngine;

public class Follow : MonoBehaviour
{
    [SerializeField] Transform target;
    [SerializeField] Vector3 offset;

    void LateUpdate()
    {
        if (target) transform.position = target.position + offset;
    }
}
```

运行时先创建所有脚本实例，再绑定这些字段，最后调用 `Awake`。同名对象、未激活的子级、同一对象上的多个同类组件都可以区分。保存场景、重命名、重排和重新加载会保留引用。复制对象树或实例化预制体时，树内的引用指向对应副本，外部引用继续查找原场景中的目标。找不到目标、标识重复或字段类型不兼容时，该字段设为 `null`，控制台给出类名与字段名。Unity 的 `fileID: 0` 对应正常空值。

在原生 C# 工具中，使用 `ScriptLibrary.Reference(obj)`、`ScriptLibrary.Reference(obj, true)` 和 `ScriptLibrary.Reference(component)` 分别生成对象、变换和组件的字段值，直接写入 `ScriptComponent.Fields`。标识按需分配，工具不应自行拼接或使用对象名称。数组、List 和嵌套可序列化对象中的场景引用会在复制时重映射。独立资源 GUID 与跨场景引用仍需单独处理。

## 迁移边界

淬光沿用原有主循环，顺序为 Update、组件更新、零次或多次 60 Hz FixedUpdate 与物理步进、普通协程、LateUpdate、帧末协程。这里的帧末指逻辑帧结束，不保证 GPU 已完成呈现。帧末删除在此后生效。暂停整个 PlaySession 会暂停脚本与协程。用 `SceneManager.LoadSceneAsync` 切换场景，`DontDestroyOnLoad` 可在同一次运行中保留根对象及其子树。结束运行后常驻对象会随会话释放。

旧框架的 Actor 挂接、缓存组件和查找子节点可使用上述接口。YooAsset、HybridCLR、通用 UniTask、完整 UGUI、第三方插件、UnityEditor、复杂序列化引用、完整 PhysX 以及 2D 物理仍要逐项适配。已有 Unity 预制体和场景须先转换为淬光资源。编译成功并不能验证所有玩法交互。

## 回归检查

```powershell
dotnet run -c Release --project tests/CompatibilityChecks
dotnet run -c Release --project tests/HudChecks
dotnet run -c Release --project tests/MigrationChecks
```

第一项使用编辑器实际的 Roslyn 编译器生成混合脚本程序集，覆盖字段重命名和隐藏、协程取消、触发及碰撞三个阶段、禁用再启用、动态添加行为、层级变换和延迟销毁。它还会导入一个包含重名子级和循环脚本引用的 Unity 文本场景，验证复制、预制体实例化、保存重载以及失效引用。

第二项在 Windows 隐藏窗口中使用 WARP 检查 HUD 像素、按钮顺序、胜利条件、缩放和停止运行后的清理。音频测试使用内存输出，检查路径限制、音量、混音、暂停、循环和采样率转换，不打开扬声器。Rust Studio 游戏预览只播放本地项目 `Assets` 目录下的 WAV 和 MP3 文件，支持 8 至 192 kHz 单声道和双声道，MP3 依赖 Windows ACM 解码器。无 `RectTransform` 的旧 HUD 仍使用单行系统字体和十六进制颜色，最多显示 1024 个 UTF-16 代码单元。

第三项会导入 Unity 文本场景和预制体，验证旧版 `UI.Text` 与 TMP 样式、源字体解析、场景保存重载以及编译后的脚本赋值。

迁移语义参考 Unity 2022.3 的[生命周期](https://docs.unity3d.com/2022.3/Documentation/Manual/ExecutionOrder.html)、[协程](https://docs.unity3d.com/2022.3/Documentation/ScriptReference/MonoBehaviour.StartCoroutine.html)和[字段序列化](https://docs.unity3d.com/2022.3/Documentation/Manual/script-Serialization.html)。
