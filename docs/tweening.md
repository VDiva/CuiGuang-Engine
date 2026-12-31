# DOTween 风格的补间动画

淬光在 `CuiGuang.Core` 内置了补间调度器。行为脚本自动引入 `CuiGuang` 和 `System.Numerics`，可直接使用 `DOTween`、`Tween` 和 `transform.DO…` 方法。这里实现的是常用脚本功能子集，不依赖 Unity 或第三方插件 DLL。迁移脚本时请移除 `using DG.Tweening;`，把向量和颜色改为引擎类型。

## 让物体悬浮和旋转

把 [FloatingPickup.cs](../examples/Tweening/FloatingPickup.cs) 复制到项目的 `Assets/Scripts`，编译后挂到一个没有动态刚体的立方体。按 Ctrl+P 运行。立方体每 1.6 秒绕自身 Y 轴转一圈，同时上浮 0.35 个单位再落回起点。可在运行前调整检查器中的 `Height` 和 `Period`。禁用后脚本会还原位置和角度。

从源码试用时，若本地已有旧发行包，可在仓库根目录运行 `启动.cmd --rust` 重新构建并启动 Studio。导出游戏时也请使用配套版本的播放器模板。

## 串行、并行与等待

下面的脚本让物体向右移动，同时放大。停留 0.2 秒后缩回原尺寸，协程在整个序列结束时继续。

```csharp
public sealed class Reward : Behaviour
{
    IEnumerator Start()
    {
        Vector3 size = transform.localScale;
        var motion = DOTween.Sequence()
            .Append(transform.DOLocalMoveX(2f, .4f).SetRelative().SetEase(Ease.OutCubic))
            .Join(transform.DOScale(size * 1.15f, .3f).SetEase(Ease.OutBack))
            .AppendInterval(.2f)
            .Append(transform.DOScale(size, .15f))
            .OnComplete(() => Debug.Log("动画播放完毕"));

        yield return motion.WaitForCompletion();
        if (motion.IsComplete()) Debug.Log("领取奖励");
    }
}
```

- `Append` 接在目前最长的一段之后，`Join` 与上次插入的动作同时开始。`Insert(.2f, tween)` 在序列的第 0.2 秒开始。可嵌套有限时长的序列。
- `AppendCallback(action)` 和 `InsertCallback(seconds, action)` 添加时间标记。往返播放时，正向和反向经过标记都会触发。
- 在加入序列前配置子动作。加入后由整个序列统一负责播放、暂停、时间缩放和释放。无限循环请设在最外层。
- 每段在首次开始时读取起点。连续两次移动同一属性时，后者会从前者的落点开始。并行动画应操作不同属性或不同轴。

## 常用方法

| 对象 | 方法与单位 |
| --- | --- |
| `Transform` | `DOMove` 使用世界坐标，`DOLocalMove` 使用父级坐标，`DOScale` 支持统一缩放或三轴向量。三者都有 X、Y、Z 单轴方法 |
| `Transform` 旋转 | `DORotate` 和 `DOLocalRotate` 接收度数，默认沿四元数最短弧转动。整圈旋转传 `RotateMode.FastBeyond360`。也可直接传四元数给 `DORotateQuaternion` 或 `DOLocalRotateQuaternion` |
| `RectTransformComponent` | `DOAnchorPos`、`DOAnchorPosX`、`DOAnchorPosY`、`DOSizeDelta` 使用 UI 布局单位 |
| `UiControllerComponent` | 对 CanvasGroup 调用 `DOFade` 改变整组透明度 |
| `HudComponent` | `DOColor` 接收 `CuiGuang.Mathematics.Color`，`DOFade` 改变透明度。图片支持 `DOFillAmount`，滑动条的 `DOValue` 沿用取整、限幅和数值变化事件 |
| `Graphic2DComponent` | `DOColor(Vector4, duration)` 改变 RGBA 色调，`DOFade` 只改变透明度 |
| `CameraComponent`、`LightComponent` | 相机支持 `DOFieldOfView`、`DOOrthoSize`，灯光支持 `DOIntensity`、`DOColor(Vector3, duration)` |

数值字段可直接用 `DOTween.To`。支持 `float`、`Vector2`、`Vector3`、`Vector4`、`Quaternion` 和 `CuiGuang.Mathematics.Color`。下面的 `charge` 是行为脚本里的浮点字段。

```csharp
DOTween.To(() => charge, value => charge = value, 1f, .5f)
    .SetLink(gameObject)
    .SetId("charge")
    .SetEase(Ease.InOutSine);
```

## 时间与生命周期

- 时间单位为秒。普通补间默认 `Ease.OutQuad`，序列默认 `Ease.Linear`。可用 `SetEase` 传入 31 种内置缓动之一，或传入横轴从 0 到 1 的 `AnimationCurve`。用 `SetRelative()` 把目标值当作增量。
- `SetDelay` 仅在开始前等待一次。`SetLoops(2, LoopType.Yoyo)` 表示一次正放加一次倒放，`LoopType.Restart` 每轮从头播放，`-1` 表示无限循环。
- 在游戏线程创建补间。引擎在 `Update` 和组件动画更新之后、普通协程和 `LateUpdate` 之前推进补间。默认跟随 `Time.timeScale`，`SetUpdate(true)` 使用未缩放时间，适合暂停菜单。调试器完全停止步进时所有补间都会停住。
- `Pause()`、`Play()`、`Rewind()`、`Restart()` 控制播放。默认完成后自动释放，复用时先设 `SetAutoKill(false)`，不用时调用 `Kill()`。有限补间可用 `Complete()` 跳到结尾。可注册 `OnStart`、`OnUpdate`、`OnStepComplete`、`OnComplete` 和 `OnKill`。
- `Kill()` 取消动画并保留当前值，`Kill(true)` 先完成有限补间。`WaitForCompletion()` 在完成和取消时都会解除等待，可用 `IsComplete()` 判断。用 `transform.DOKill()` 或 `DOTween.Kill("charge")` 按目标或 ID 取消。匹配到序列里的动作时会取消整个序列。
- 快捷方法自动绑定目标。自定义读写委托若依赖场景物体，请加 `SetLink(gameObject)`。目标被销毁或随场景卸载时，相关补间会取消。仅禁用物体时可在 `OnDisable` 中主动暂停或取消。脚本重载和会话结束时引擎静默清空剩余补间。
