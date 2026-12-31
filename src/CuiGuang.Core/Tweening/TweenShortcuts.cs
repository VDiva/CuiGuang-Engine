using System.Numerics;
using CuiGuang.Core;
using CuiGuang.Mathematics;

namespace CuiGuang;

public enum RotateMode
{
    /// <summary>Interpolate along the shortest quaternion arc.</summary>
    Fast,
    /// <summary>Interpolate Euler angles in degrees, preserving full turns.</summary>
    FastBeyond360
}

public static class TweenShortcuts
{
    // Use Transform so that moving a UI object respects its canvas and anchors.
    public static Tweener DOMove(this Transform target, Vector3 endValue, float duration) =>
        DOTween.To(() => target.position, v => target.position = v, endValue, duration).SetTarget(target);

    // Read the other axes at write time so independent axis tweens can run together.
    public static Tweener DOMoveX(this Transform target, float endValue, float duration) =>
        DOTween.To(() => target.position.X, v => target.position = target.position with { X = v }, endValue, duration).SetTarget(target);

    public static Tweener DOMoveY(this Transform target, float endValue, float duration) =>
        DOTween.To(() => target.position.Y, v => target.position = target.position with { Y = v }, endValue, duration).SetTarget(target);

    public static Tweener DOMoveZ(this Transform target, float endValue, float duration) =>
        DOTween.To(() => target.position.Z, v => target.position = target.position with { Z = v }, endValue, duration).SetTarget(target);

    public static Tweener DOLocalMove(this Transform target, Vector3 endValue, float duration) =>
        DOTween.To(() => target.localPosition, v => target.localPosition = v, endValue, duration).SetTarget(target);

    public static Tweener DOLocalMoveX(this Transform target, float endValue, float duration) =>
        DOTween.To(() => target.localPosition.X, v => target.localPosition = target.localPosition with { X = v }, endValue, duration).SetTarget(target);

    public static Tweener DOLocalMoveY(this Transform target, float endValue, float duration) =>
        DOTween.To(() => target.localPosition.Y, v => target.localPosition = target.localPosition with { Y = v }, endValue, duration).SetTarget(target);

    public static Tweener DOLocalMoveZ(this Transform target, float endValue, float duration) =>
        DOTween.To(() => target.localPosition.Z, v => target.localPosition = target.localPosition with { Z = v }, endValue, duration).SetTarget(target);

    public static Tweener DOScale(this Transform target, float endValue, float duration) =>
        target.DOScale(new Vector3(endValue), duration);

    public static Tweener DOScale(this Transform target, Vector3 endValue, float duration) =>
        DOTween.To(() => target.localScale, v => target.localScale = v, endValue, duration).SetTarget(target);

    public static Tweener DOScaleX(this Transform target, float endValue, float duration) =>
        DOTween.To(() => target.localScale.X, v => target.localScale = target.localScale with { X = v }, endValue, duration).SetTarget(target);

    public static Tweener DOScaleY(this Transform target, float endValue, float duration) =>
        DOTween.To(() => target.localScale.Y, v => target.localScale = target.localScale with { Y = v }, endValue, duration).SetTarget(target);

    public static Tweener DOScaleZ(this Transform target, float endValue, float duration) =>
        DOTween.To(() => target.localScale.Z, v => target.localScale = target.localScale with { Z = v }, endValue, duration).SetTarget(target);

    public static Tweener DORotateQuaternion(this Transform target, Quaternion endValue, float duration) =>
        DOTween.To(() => target.rotation, v => target.rotation = v, endValue, duration).SetTarget(target);

    public static Tweener DOLocalRotateQuaternion(this Transform target, Quaternion endValue, float duration) =>
        DOTween.To(() => target.localRotation, v => target.localRotation = v, endValue, duration).SetTarget(target);

    // Transform.eulerAngles stores local degrees. Parented objects need the world quaternion here.
    public static Tweener DORotate(this Transform target, Vector3 endValue, float duration, RotateMode mode = RotateMode.Fast) =>
        mode switch
        {
            RotateMode.Fast => target.DORotateQuaternion(GameObject.FromEulerDegrees(endValue), duration),
            RotateMode.FastBeyond360 => DOTween.To(
                () => target.Owner.Parent == null ? target.eulerAngles : GameObject.ToEulerDegrees(target.rotation),
                v =>
                {
                    if (target.Owner.Parent == null) target.eulerAngles = v;
                    else target.rotation = GameObject.FromEulerDegrees(v);
                }, endValue, duration).SetTarget(target),
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };

    public static Tweener DOLocalRotate(this Transform target, Vector3 endValue, float duration, RotateMode mode = RotateMode.Fast) =>
        mode switch
        {
            RotateMode.Fast => target.DOLocalRotateQuaternion(GameObject.FromEulerDegrees(endValue), duration),
            RotateMode.FastBeyond360 => DOTween.To(() => target.eulerAngles, v => target.eulerAngles = v, endValue, duration).SetTarget(target),
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };

    public static Tweener DOAnchorPos(this RectTransformComponent target, Vector2 endValue, float duration) =>
        DOTween.To(() => target.AnchoredPosition, v => target.AnchoredPosition = v, endValue, duration).SetTarget(target);

    public static Tweener DOAnchorPosX(this RectTransformComponent target, float endValue, float duration) =>
        DOTween.To(() => target.AnchoredPosition.X, v => target.AnchoredPosition = target.AnchoredPosition with { X = v }, endValue, duration).SetTarget(target);

    public static Tweener DOAnchorPosY(this RectTransformComponent target, float endValue, float duration) =>
        DOTween.To(() => target.AnchoredPosition.Y, v => target.AnchoredPosition = target.AnchoredPosition with { Y = v }, endValue, duration).SetTarget(target);

    public static Tweener DOSizeDelta(this RectTransformComponent target, Vector2 endValue, float duration) =>
        DOTween.To(() => target.SizeDelta, v => target.SizeDelta = v, endValue, duration).SetTarget(target);

    public static Tweener DOFade(this UiControllerComponent target, float endValue, float duration)
    {
        if (target.Kind != UiControllerKind.CanvasGroup)
            throw new InvalidOperationException("DOFade 需要 CanvasGroup 控制器。");
        return DOTween.To(() => target.Alpha, v => target.Alpha = Math.Clamp(v, 0, 1), endValue, duration).SetTarget(target);
    }

    public static Tweener DOValue(this HudComponent target, float endValue, float duration)
    {
        if (target.Widget is not { Kind: UiKind.Slider })
            throw new InvalidOperationException("DOValue 需要滑动条。");
        return DOTween.To(() => target.Widget.Value, v => UiInput.SetSlider(target, v), endValue, duration).SetTarget(target);
    }

    public static Tweener DOFillAmount(this HudComponent target, float endValue, float duration)
    {
        if (target.Widget is not { Kind: UiKind.Image })
            throw new InvalidOperationException("DOFillAmount 需要图片控件。");
        return DOTween.To(() => target.Widget.Fill, v => target.Widget.Fill = Math.Clamp(v, 0, 1), endValue, duration).SetTarget(target);
    }

    public static Tweener DOColor(this HudComponent target, Color endValue, float duration) =>
        DOTween.To(() => Color.FromArgb(target.Color), v => target.Color = v.Argb(), endValue, duration).SetTarget(target);

    public static Tweener DOFade(this HudComponent target, float endValue, float duration) =>
        DOTween.To(() => Color.FromArgb(target.Color).a,
            v => target.Color = (Color.FromArgb(target.Color) with { a = v }).Argb(), endValue, duration).SetTarget(target);

    public static Tweener DOColor(this Graphic2DComponent target, Vector4 endValue, float duration) =>
        DOTween.To(() => target.Tint, v => target.Tint = v, endValue, duration).SetTarget(target);

    public static Tweener DOFade(this Graphic2DComponent target, float endValue, float duration) =>
        DOTween.To(() => target.Tint.W, v => target.Tint = target.Tint with { W = Math.Clamp(v, 0, 1) }, endValue, duration).SetTarget(target);

    public static Tweener DOFieldOfView(this CameraComponent target, float endValue, float duration) =>
        DOTween.To(() => target.FieldOfView, v => target.FieldOfView = Math.Clamp(v, 1, 179), endValue, duration).SetTarget(target);

    public static Tweener DOOrthoSize(this CameraComponent target, float endValue, float duration) =>
        DOTween.To(() => target.OrthographicSize, v => target.OrthographicSize = Math.Clamp(v, .0075f, 150), endValue, duration).SetTarget(target);

    public static Tweener DOIntensity(this LightComponent target, float endValue, float duration) =>
        DOTween.To(() => target.Intensity, v => target.Intensity = Math.Max(v, 0), endValue, duration).SetTarget(target);

    public static Tweener DOColor(this LightComponent target, Vector3 endValue, float duration) =>
        DOTween.To(() => target.Color, v => target.Color = v, endValue, duration).SetTarget(target);
}
