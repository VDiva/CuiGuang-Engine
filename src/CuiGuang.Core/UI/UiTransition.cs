using System.Numerics;

namespace CuiGuang.Core;

/// <summary>Optional window animation on the direct Bg and View children, in unscaled time.</summary>
internal sealed class UiTransition
{
    readonly GameObject? view;
    readonly UiControllerComponent? background, content;
    readonly Vector3 scale;
    readonly UiWindowMotion? motion;
    readonly float backgroundAlpha, contentAlpha;
    Vector3 fromScale;
    float fromBackground, fromContent, elapsed;
    bool opening;
    Action? closed;

    internal UiTransition(GameObject root)
    {
        static UiControllerComponent? Group(GameObject? node) => node?.Components
            .OfType<UiControllerComponent>().FirstOrDefault(c => c.Kind == UiControllerKind.CanvasGroup);
        motion = root.Get<CanvasComponent>()?.WindowMotion;
        view = root.Children.FirstOrDefault(child => child.Name == "View");
        background = Group(root.Children.FirstOrDefault(child => child.Name == "Bg"));
        content = Group(view);
        scale = view?.Scale ?? Vector3.One;
        backgroundAlpha = background?.Alpha ?? 1;
        contentAlpha = content?.Alpha ?? 1;
    }

    Vector3 Scaled(float factor) => new(scale.X * factor, scale.Y * factor, scale.Z);
    static float Square(float x) => x * x;

    internal void Open()
    {
        closed = null;
        elapsed = 0;
        opening = view != null || background != null;
        Tick(0);
    }

    internal void Close(Action done)
    {
        if (closed != null) return;
        if (view == null && background == null) { done(); return; }
        // A press during the opening animation starts the exit from the current pose.
        opening = false;
        fromScale = view?.Scale ?? scale;
        fromBackground = background?.Alpha ?? 0;
        fromContent = content?.Alpha ?? 0;
        elapsed = 0;
        closed = done;
        if (motion is { CloseSeconds: <= 0 }) Tick(0);
    }

    internal void Tick(float unscaledDt)
    {
        if (!opening && closed == null) return;
        elapsed += unscaledDt;
        float Progress(float duration) => duration > 0 ? Math.Min(elapsed / duration, 1) : 1;
        if (motion != null)
        {
            float t = Progress(opening ? motion.OpenSeconds : motion.CloseSeconds);
            float blend = motion.Ease switch
            {
                UiWindowEase.Linear => t,
                UiWindowEase.Smooth => t * t * (3 - 2 * t),
                _ => opening ? 1 - Square(1 - t) : Square(t)
            };
            if (opening)
            {
                if (background != null) background.Alpha = backgroundAlpha * blend;
                if (content != null) content.Alpha = contentAlpha * blend;
                if (view != null)
                {
                    float easing = motion.Ease == UiWindowEase.Spring
                        ? 1 + Square(t - 1) * (2.15f * (t - 1) + 1.15f) : blend;
                    view.Scale = Scaled(float.Lerp(motion.StartScale, 1, easing));
                }
                opening = t < 1;
            }
            else
            {
                if (background != null) background.Alpha = fromBackground * (1 - blend);
                if (content != null) content.Alpha = fromContent * (1 - blend);
                if (view != null) view.Scale = Vector3.Lerp(fromScale, Scaled(motion.EndScale), blend);
                if (t >= 1)
                {
                    var finished = closed;
                    closed = null;
                    finished?.Invoke();
                }
            }
            return;
        }
        if (opening)
        {
            if (background != null) background.Alpha = backgroundAlpha * (1 - Square(1 - Progress(.18f)));
            if (content != null) content.Alpha = contentAlpha * (1 - Square(1 - Progress(.15f)));
            if (view != null)
            {
                // OutBack, with 1.15 overshoot, starting at 90% of the authored size.
                float t = Progress(.22f) - 1;
                view.Scale = Scaled(1 + .1f * Square(t) * (2.15f * t + 1.15f));
            }
            opening = elapsed < (view == null ? .18f : .22f);
        }
        else if (closed is { } done)
        {
            float t = Progress(.14f);
            if (background != null) background.Alpha = fromBackground * Square(1 - t);
            if (content != null) content.Alpha = fromContent * Square(1 - Progress(.12f));
            if (view != null) view.Scale = Vector3.Lerp(fromScale, Scaled(.92f), Square(t));
            if (t < 1) return;
            closed = null;
            done();
        }
    }

    internal void Reset()
    {
        opening = false;
        closed = null;
        if (view != null) view.Scale = scale;
        if (background != null) background.Alpha = backgroundAlpha;
        if (content != null) content.Alpha = contentAlpha;
    }
}
