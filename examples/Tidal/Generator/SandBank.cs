using static System.MathF;
public static class SandBank
{
    public static float Bottom(float x, float z)
    {
        // A raised tidal shelf, a gentle change in slope and the offshore dropoff.
        float shelf = Max(0, 3.1f - z);
        float outer = Max(0, -z - 5f);
        float ripple = Sin(x * 2.9f + .91f * z) * Cos(2.44f * z - x * .58f);
        float variation = .084f * Sin(.73f*x + .52f*z) + .05f*Cos(.51f*x - 1.27f*z) + .022f*ripple;
        float r2 = x*x + (z-1.62f)*(z-1.62f);
        float shoal=.215f*Exp(-.16f*(x+1.71f)*(x+1.71f)-.30f*(z+1.84f)*(z+1.84f));
        return -.78f + shoal - .054f * (shelf - 1.48f) - .0018f * (shelf*shelf-1.48f*1.48f)
             - .048f * outer + variation*(1-Exp(-1.82f*r2));
    }

}
