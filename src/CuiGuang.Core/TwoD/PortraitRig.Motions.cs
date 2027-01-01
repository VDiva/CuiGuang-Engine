using System.Numerics;

namespace CuiGuang.Core;

public static partial class PortraitRig
{
    // Author keys directly on the handles. There is no procedural animation state
    // to reproduce at runtime, and a hand or foot can be retimed independently.
    static void Animate(Rig2D rig, List<Limb> arms, List<Limb> legs, float bodyAngle)
    {
        // Prefer a visible arm that can bend toward the head without flipping its IK pole.
        var waving = arms.MaxBy(a =>
            (rig.Slots.Exists(s => s.Bone == a.End) ? 4 : 0) + (rig.Slots.Exists(s => s.Bone == a.Lower) ? 2 : 0)
            + (a.Sign == a.Side ? 1 : 0))!;
        float span = legs.Min(l => l.Length);
        static float Ramp(float u, float from, float to)
        {
            float x = Math.Clamp((u - from) / (to - from), 0, 1);
            return x * x * (3 - 2 * x);
        }

        foreach (var (name, duration, steps) in new[]
        {
            ("待机", 2.8f, 16), ("行走", 1f, 20), ("挥手", 2.2f, 28), ("攻击", .8f, 16)
        })
        {
            var clip = new RigClip2D { Name = name, Duration = duration, Loop = name != "攻击" };
            rig.Clips.Add(clip);
            for (int i = 0; i <= steps; i++)
            {
                float t = (float)i / steps;
                // Evaluate both ends at the same phase to avoid a pop at the loop or when returning to idle.
                float u = i == steps ? 0 : t;
                float s = MathF.Sin(MathF.Tau * u), c = MathF.Cos(MathF.Tau * u);
                float breath = (1 - c) * .5f;
                float lift = name == "挥手" ? Ramp(u, .025f, .30f) - Ramp(u, .72f, .975f) : 0;
                float rock = lift * MathF.Sin(MathF.Tau * (u - .26f) * 4);
                float wind = name == "攻击" ? Ramp(u, 0, .25f) - Ramp(u, .25f, .4375f) : 0;
                float strike = name == "攻击" ? Ramp(u, .25f, .4375f) - Ramp(u, .50f, .94f) : 0;
                float dir = waving.Side;
                var shift = name switch
                {
                    "行走" => new Vector2(-s * .027f, -.027f + .023f * s * s),
                    "攻击" => new Vector2(dir * (.047f * strike - .03f * wind), -.045f * wind - .018f * strike),
                    _ => new Vector2(.007f * s - .012f * dir * lift, .002f * breath)
                } * span;
                float lean = name switch
                {
                    "行走" => -1.8f * c,
                    "攻击" => dir * (5 * wind - 11 * strike),
                    _ => .95f * s + dir * (3 * lift + .55f * rock)
                };
                void Key(string bone, Vector2 translation = default, float rotation = 0, float scale = 1)
                {
                    clip.Keys.Add(new()
                    {
                        Bone = bone, Time = duration * t, X = translation.X, Y = translation.Y, Rotation = rotation,
                        ScaleX = scale, ScaleY = scale
                    });
                }

                Key("hips", shift);
                Key("body", rotation: lean, scale: name == "待机" ? 1 + .019f * breath : 1);
                Key("head", rotation: -.54f * lean + (name == "待机" ? 2.6f * breath : -s));
                foreach (var arm in arms)
                {
                    float shoulder = arm.Side * (1.8f * s + 1.2f * breath);
                    float elbow = arm.Sign * breath * 3;
                    float wrist = -arm.Side * (s * 2.5f);
                    if (name == "行走")
                    {
                        // Alternate the leading arm rather than abducting both arms together.
                        shoulder = -10 * c - 3 * arm.Side;
                        elbow = arm.Sign * (5 - 5 * arm.Side * c);
                        wrist = 6 * c - 2.5f * s;
                    }
                    if (name is "挥手" or "攻击" && arm == waving)
                    {
                        // Work in a reflected frame with the active arm on the right.
                        // Inward-pointing elbows use a higher shoulder and a shallower wave.
                        bool normal = arm.Sign == arm.Side;
                        float startAngle = Angle(new(arm.Proximal.X * arm.Side, arm.Proximal.Y));
                        float raise = normal ? -15 : 42;
                        shoulder = arm.Side * (Wrap(raise - startAngle) * lift + 2 * rock +
                            Wrap((normal ? -98 : -25) - startAngle) * wind + Wrap(6 - startAngle) * strike);
                        elbow = arm.Sign * ((normal ? 105 + 12 * rock : 14 + 4 * rock) * lift +
                            (normal ? 95 : 55) * wind + 6 * strike - Math.Abs(arm.Bend) * (lift + wind + strike));
                        wrist = arm.Side * ((normal ? 4 : 32) * lift + 20 * rock - 7 * wind + 5 * strike);
                    }
                    else if (name == "攻击")
                    {
                        shoulder = arm.Side * (-12 * strike + 8 * wind);
                        elbow = arm.Sign * (2 * strike + 6 * wind);
                    }
                    // FK gives an exactly reachable target along an arc, rather than
                    // sliding the wrist through the torso between two straight lines.
                    var movement = Rotate(arm.Proximal, shoulder) - arm.Proximal
                        + (Rotate(arm.Distal, shoulder + elbow) - arm.Distal);
                    Key(arm.Goal, Rotate(movement, -bodyAngle));
                    Key(arm.End, rotation: wrist);
                }

                foreach (var leg in legs)
                {
                    // The support foot is grounded. The advancing foot clears the
                    // ground, tilts slightly, then settles before weight transfer.
                    float swing = name == "行走" ? Math.Max(0, s * leg.Side) : 0;
                    float clearance = swing * swing;
                    var step = span * new Vector2(-leg.Side * clearance * .039f, clearance * .095f);
                    var target = leg.Tip + step - (leg.Start + shift);
                    float bend = leg.Bend + leg.Sign * (18 * clearance + 12 * wind + 6 * strike);
                    var relative = Rotate(leg.Distal, bend - leg.Bend) + leg.Proximal;
                    // Frontal stepping is foreshortened. Uniformly scale both limb
                    // segments so that an ankle lift does not force the knee out sideways.
                    float scale = Math.Clamp(target.Length() / Math.Max(1, relative.Length()), .82f, 1.12f);
                    float turn = Wrap(Angle(target) - Angle(relative)) + bend - leg.Bend;
                    float toe = -14 * leg.Side * c * clearance;
                    Key(leg.Goal, step);
                    Key(leg.Upper, scale: scale);
                    Key(leg.End, rotation: toe - turn, scale: 1 / scale);
                }
            }

            // Omit inert tracks so a planted IK handle doesn't need dozens of edits.
            var inert = clip.Keys.GroupBy(k => k.Bone).Where(g => g.All(k =>
                k.X == 0 && k.Y == 0 && Math.Abs(k.Rotation) < .0001f && Math.Abs(k.ScaleX - 1) < .00001f))
                .Select(g => g.Key).ToHashSet();
            clip.Keys.RemoveAll(k => inert.Contains(k.Bone));
        }
    }
}
