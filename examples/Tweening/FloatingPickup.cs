using CuiGuang;
using System.Numerics;

[AddComponentMenu("示例/悬浮拾取物")]
public sealed class FloatingPickup : Behaviour
{
    [Range(0, 2)] public float Height = .35f;
    [Range(.1f, 5)] public float Period = 1.6f;
    Tween? motion;

    void OnEnable()
    {
        motion = DOTween.Sequence()
            .Append(transform.DOLocalMoveY(Height, Period / 2)
                .SetRelative().SetEase(Ease.InOutSine).SetLoops(2, LoopType.Yoyo))
            .Join(transform.DOLocalRotate(new Vector3(0, 360, 0), Period, RotateMode.FastBeyond360)
                .SetRelative().SetEase(Ease.Linear))
            .SetLoops(-1);
    }

    void OnDisable()
    {
        motion?.Rewind();
        motion?.Kill();
        motion = null;
    }
}
