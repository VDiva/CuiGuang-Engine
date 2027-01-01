using System.Numerics;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelDocument
{
    readonly record struct TubeProfile(float Start, float Middle, float End, float Aspect)
    {
        public float Radius(float t)
        {
            // Two monotone halves meet with a horizontal tangent. Ease into
            // rounded caps, but retain a finite slope at a pointed tip.
            float outer = t < .5f ? Start : End;
            if (outer == Middle) return Middle;
            float x = MathF.Abs(2 * t - 1);
            return float.Lerp(Middle, outer, x * x * (outer == 0 ? 1 : 3 - 2 * x));
        }
    }

    public int AddProfileTube(Vector3 start, Vector3 control, Vector3 end,
        float startRadius, float middleRadius, float endRadius, float aspect = 1,
        int sides = 24, int segments = 24, int slot = 0)
    {
        if (startRadius != 0) CheckLength(startRadius);
        CheckLength(middleRadius);
        if (endRadius != 0) CheckLength(endRadius);
        if (!(aspect > 0 && aspect <= 1)) throw new InvalidDataException("厚宽比应大于 0 且不超过 1。");
        var path = QuadraticPath(start, control, end, segments);
        return SweepTube(path, new(startRadius, middleRadius, endRadius, aspect), sides, 0, slot);
    }
}
