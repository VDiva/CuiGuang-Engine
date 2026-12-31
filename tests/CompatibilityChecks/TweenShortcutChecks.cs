using System.Numerics;
using CuiGuang;
using CuiGuang.Core;
using CuiGuang.Mathematics;

internal static class TweenShortcutChecks
{
    static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    internal static void Run()
    {
        const float duration = .125f;
        var scene = new Scene();
        var parent = new GameObject("parent") { Position = new(4, 2, -3), Rotation = new(0, 90, 0), Scale = new(2) };
        var child = new GameObject("child");
        var panel = new GameObject("panel");
        scene.AddObject(parent);
        scene.AddObject(child);
        scene.AddObject(panel);
        Check(scene.Reparent(child, parent, keepWorld: false), "parent tween target");
        var transform = new Transform(child);
        var sprite = child.Add(new SpriteRendererComponent { Tint = new(1, .5f, .25f, 1) });
        var rect = panel.Add(new RectTransformComponent());
        var group = panel.Add(new UiControllerComponent { Kind = UiControllerKind.CanvasGroup });
        var image = panel.Add(new HudComponent { Color = "#80123456", Widget = new() { Kind = UiKind.Image } });
        var slider = panel.Add(new HudComponent { Widget = new() { Kind = UiKind.Slider, Max = 7, WholeNumbers = true } });
        using var game = new PlaySession(scene);
        game.Start();

        transform.DOMoveX(10, duration).SetEase(Ease.Linear);
        transform.DOMoveY(6, duration).SetEase(Ease.Linear);
        transform.DORotate(Vector3.Zero, duration).SetEase(Ease.Linear);
        transform.DOScale(3, duration).SetEase(Ease.Linear);
        Check(DOTween.IsTweening(new Transform(child)), "transform wrappers share the owner");
        game.Step(duration / 2);
        Check(Vector3.Distance(child.WorldPosition, new(7, 4, -3)) < .0001f && child.Scale == new Vector3(2),
            "joined world axes preserve Z and scale stays local");
        game.Step(duration / 2);
        Check(Vector3.Distance(child.WorldPosition, new(10, 6, -3)) < .0001f && MathF.Abs(child.WorldRotation.W) > .99999f,
            "parented world position and rotation");

        child.Rotation = Vector3.Zero;
        transform.DOLocalMove(new(3, 2, 1), duration).SetEase(Ease.Linear);
        transform.DOLocalRotate(new(0, 720, 0), duration, RotateMode.FastBeyond360).SetEase(Ease.Linear);
        rect.DOAnchorPos(new(24, -12), duration).SetEase(Ease.Linear);
        rect.DOSizeDelta(new(200, 60), duration).SetEase(Ease.Linear);
        group.DOFade(0, duration).SetEase(Ease.Linear);
        image.DOFade(0, duration).SetEase(Ease.Linear);
        image.DOFillAmount(0, duration).SetEase(Ease.Linear);
        sprite.DOFade(0, duration).SetEase(Ease.Linear);
        List<float> changes = [];
        slider.SliderChanged += changes.Add;
        slider.DOValue(9.5f, duration).SetEase(Ease.Linear);
        game.Step(duration / 2);
        Check(child.Rotation.Y == 360, "full turn at the midpoint");
        Check(rect.AnchoredPosition == new Vector2(12, -6) && rect.SizeDelta == new Vector2(150, 80) &&
              UiLayout.Opacity(panel) == .5f, "rect and group opacity");
        Check(image.Color == "#40123456" && image.Widget!.Fill == .5f && sprite.Tint == new Vector4(1, .5f, .25f, .5f),
            "ARGB HUD and RGBA sprite fades retain RGB");
        game.Step(duration / 2);
        Check(child.Position == new Vector3(3, 2, 1) && child.Rotation.Y == 720, "local position and multi-turn angles");
        Check(changes.SequenceEqual([5f, 7f]), "slider rounds, clamps and raises change events");

        image.DOColor(Color.cyan, duration / 2);
        sprite.DOColor(Vector4.UnitW, duration / 2);
        game.Step(duration / 2);
        Check(image.Color == "#FF00FFFF" && sprite.Tint == Vector4.UnitW, "HUD and sprite color endpoints");
        Console.WriteLine("PASS  tween shortcuts for parented transforms, UI, sprites and slider events");
    }
}
