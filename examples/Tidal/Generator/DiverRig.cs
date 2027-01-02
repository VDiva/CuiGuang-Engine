using System;
using System.Linq;
using System.Numerics;
using CuiGuang.Core;
using static System.MathF;

// +Y is up, the suit faces -Z. The caller owns the root pose at the sand surface.
public sealed class DiverRig
{
    readonly GameObject hips, chest, helmet;
    readonly GameObject[] thigh = new GameObject[2], shin = new GameObject[2], foot = new GameObject[2];
    readonly GameObject[] arm = new GameObject[2], elbow = new GameObject[2], glove = new GameObject[2];

    public DiverRig(Scene scene)
    {
        var root = scene.Objects.First(o => o.Name == "潜水员");
        var parts = scene.DescendantsOf(root).Where(o => o.Name.StartsWith("潜水员 · ", StringComparison.Ordinal))
            .ToDictionary(o => o.Name);
        GameObject Part(string name) => parts["潜水员 · " + name];
        hips = Part("髋");
        chest = Part("上身");
        helmet = Part("头盔");
        for (int i = 0; i < 2; ++i)
        {
            string s = i == 0 ? "左" : "右";
            thigh[i] = Part(s + "大腿");
            shin[i] = Part(s + "胫");
            foot[i] = Part(s + "足");
            arm[i] = Part(s + "上臂");
            elbow[i] = Part(s + "前臂");
            glove[i] = Part(s + "手");
        }
    }

    static Quaternion X(float angle) => Quaternion.CreateFromAxisAngle(Vector3.UnitX, angle);
    static Quaternion Y(float angle) => Quaternion.CreateFromAxisAngle(Vector3.UnitY, angle);
    static Quaternion Z(float angle) => Quaternion.CreateFromAxisAngle(Vector3.UnitZ, angle);

    public void Pose(float phase, float amount)
    {
        float a = Math.Clamp(amount, 0, 1);
        float turn = a * Cos(phase), sway = a * Sin(phase);
        hips.Position = new Vector3(.035f * sway, .868f - a * (.033f + .017f * Cos(2 * phase)), 0);
        var hipQ = Y(.13f * turn) * Z(.049f * sway);
        // The shoulders counter-rotate over each planted leg. Lean into the
        // current while the helmet stays level, above the line of the spine.
        var chestQ = Y(-.23f * turn) * Z(-.073f * sway) * X(-.094f - .144f * a);
        hips.LocalRotation = hipQ;
        chest.LocalRotation = Quaternion.Inverse(hipQ) * chestQ;
        helmet.LocalRotation = Quaternion.Inverse(chestQ) * Y(-.063f * turn) * X(-.052f);

        for (int i = 0; i < 2; ++i)
        {
            float s = i == 0 ? -1 : 1;
            float p = (phase + (i == 0 ? PI : 0)) / Tau;
            float stride = 2 * (p - Floor(p));
            float reach = stride < 1 ? 2 * stride - 1 : Cos(PI * (stride - 1));
            float swing = stride < 1 ? 0 : Sin(PI * (stride - 1));
            // The foot stays planted through the first half of the cycle.
            // During recovery it clears the bottom, flexing at the knee and ankle.
            var ankle = new Vector3(s * .094f, .087f + a * .163f * swing * swing, .226f * a * reach);
            var delta = ankle - hips.Position - Vector3.Transform(thigh[i].Position, hipQ);
            float roll = Atan2(delta.X, -delta.Y);
            float pitch = Atan2(-delta.Z, Sqrt(delta.X * delta.X + delta.Y * delta.Y));
            float flex = Acos(Math.Clamp(delta.Length() / .796f, 0, 1));
            var thighQ = Z(roll) * X(pitch + flex);
            var kneeQ = X(-2 * flex);
            thigh[i].LocalRotation = Quaternion.Inverse(hipQ) * thighQ;
            shin[i].LocalRotation = kneeQ;
            foot[i].LocalRotation = Quaternion.Inverse(thighQ * kneeQ) *
                Y(-s * .09f) * X(-.36f * a * swing * swing);

            float counter = s * turn;
            float back = Max(0, counter);
            arm[i].LocalRotation = Z(s * (.151f + .105f * a + .094f * back)) * X(-.146f - .53f * counter);
            elbow[i].LocalRotation = Z(s * (.047f + .035f * a)) * X(.42f + .27f * a - .195f * counter);
            glove[i].LocalRotation = Y(s * .17f) * Z(-s * .15f) * X(-.16f + .075f * counter);
        }
    }
}
