namespace CuiGuang;

public enum Ease
{
    Linear,
    InSine, OutSine, InOutSine,
    InQuad, OutQuad, InOutQuad,
    InCubic, OutCubic, InOutCubic,
    InQuart, OutQuart, InOutQuart,
    InQuint, OutQuint, InOutQuint,
    InExpo, OutExpo, InOutExpo,
    InCirc, OutCirc, InOutCirc,
    InBack, OutBack, InOutBack,
    InElastic, OutElastic, InOutElastic,
    InBounce, OutBounce, InOutBounce
}

public static class Easing
{
    /// <summary>Clamp the input to [0, 1]. Back and Elastic may overshoot the output range.</summary>
    public static float Evaluate(Ease ease, float t)
    {
        if (t <= 0 || float.IsNaN(t)) return 0;
        if (t >= 1) return 1;

        const float overshoot = 1.70158f;
        float u = 1 - t;
        // Fold both halves of an InOut curve onto the same ease-in function.
        float x = 2 * MathF.Min(t, u);
        float Mirror(float value) => t < .5f ? value * .5f : 1 - value * .5f;

        return ease switch
        {
            Ease.Linear => t,
            Ease.InSine => 1 - MathF.Cos(t * (MathF.PI / 2)),
            Ease.OutSine => MathF.Sin(t * (MathF.PI / 2)),
            Ease.InOutSine => .5f * (1 - MathF.Cos(t * MathF.PI)),
            Ease.InQuad => t * t,
            Ease.OutQuad => t * (2 - t),
            Ease.InOutQuad => Mirror(x * x),
            Ease.InCubic => t * t * t,
            Ease.OutCubic => 1 - u * u * u,
            Ease.InOutCubic => Mirror(x * x * x),
            Ease.InQuart => Square(t * t),
            Ease.OutQuart => 1 - Square(u * u),
            Ease.InOutQuart => Mirror(Square(x * x)),
            Ease.InQuint => t * Square(t * t),
            Ease.OutQuint => 1 - u * Square(u * u),
            Ease.InOutQuint => Mirror(x * Square(x * x)),
            Ease.InExpo => MathF.Pow(2, -10 * u),
            Ease.OutExpo => 1 - MathF.Pow(2, -10 * t),
            Ease.InOutExpo => Mirror(MathF.Pow(2, 10 * (x - 1))),
            Ease.InCirc => 1 - MathF.Sqrt(1 - t * t),
            Ease.OutCirc => MathF.Sqrt(t * (2 - t)),
            Ease.InOutCirc => Mirror(1 - MathF.Sqrt(1 - x * x)),
            Ease.InBack => Back(t, overshoot),
            Ease.OutBack => 1 - Back(u, overshoot),
            Ease.InOutBack => Mirror(Back(x, overshoot * 1.525f)),
            Ease.InElastic => Elastic(u, .3f),
            Ease.OutElastic => 1 - Elastic(t, .3f),
            Ease.InOutElastic => Mirror(Elastic(1 - x, .45f)),
            Ease.InBounce => 1 - Bounce(u),
            Ease.OutBounce => Bounce(t),
            Ease.InOutBounce => Mirror(1 - Bounce(1 - x)),
            _ => throw new ArgumentOutOfRangeException(nameof(ease))
        };
    }

    static float Square(float x) => x * x;
    static float Back(float t, float amount) => t * t * (t + amount * (t - 1));
    static float Elastic(float t, float period) => MathF.Pow(2, -10 * t) * MathF.Cos(MathF.Tau * t / period);

    static float Bounce(float t)
    {
        const float gravity = 7.5625f, span = 2.75f;
        if (t < 1 / span) return gravity * Square(t);
        if (t < 2 / span) return gravity * Square(t - 1.5f / span) + .75f;
        if (t < 2.5f / span) return gravity * Square(t - 2.25f / span) + .9375f;
        return gravity * Square(t - 2.625f / span) + .984375f;
    }
}
