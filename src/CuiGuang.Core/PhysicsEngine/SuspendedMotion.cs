using System.Numerics;

namespace CuiGuang.Core;

/// <summary>Damped two-axis pendulum for a suspended assembly. Parent its
/// meshes and lights to this pivot. Strands read its pose after scene update.</summary>
[ComponentDiscriminator("suspendedMotion")]
public sealed class SuspendedMotionComponent : GameComponent
{
    public float Length { get; set; } = 4;
    public float Damping { get; set; } = .45f;
    public float WindInfluence { get; set; } = .4f;
    public float InitialAngle { get; set; } = 2;
    public float MaxAngle { get; set; } = 15;
    Vector3 origin, rotation;
    Vector2 angle, speed;
    float time;

    public override void Start(GameObject owner)
    {
        origin = owner.Position;
        rotation = owner.Rotation;
        angle = new(Math.Clamp(InitialAngle,-75,75)*GameObject.Rad,0);
        speed = default;
        time = 0;
    }

    internal void Advance(Scene scene,GameObject owner,float dt)
    {
        if (!(dt>0) || !float.IsFinite(dt)) return;
        dt = Math.Min(.125f,dt);
        float length = Math.Clamp(Length,.1f,500);
        float limit = Math.Clamp(MaxAngle,0,75)*GameObject.Rad;
        var wind = WindField.Sample(scene,owner.WorldPosition,time);
        if (owner.Parent is { } parent)
            wind = Vector3.Transform(wind,Quaternion.Conjugate(parent.WorldRotation));
        var force = new Vector2(wind.X,wind.Z)*Math.Clamp(WindInfluence,0,20);
        int steps = (int)MathF.Ceiling(dt*90);
        float h = dt/steps;
        for (int i=0; i<steps; i++)
        {
            time += h;
            speed += (force-9.81f*new Vector2(MathF.Sin(angle.X),MathF.Sin(angle.Y)))*(h/length);
            speed *= MathF.Exp(-Math.Clamp(Damping,0,20)*h);
            angle += speed*h;
            if (angle.LengthSquared()>limit*limit)
            {
                var n = Vector2.Normalize(angle);
                angle=n*limit;
                speed-=n*Math.Max(0,Vector2.Dot(speed,n));
            }
        }
        var arm=Vector3.Transform(-Vector3.UnitY,Quaternion.CreateFromYawPitchRoll(0,-angle.Y,angle.X));
        owner.Position=origin+length*(arm+Vector3.UnitY);
        owner.Rotation=rotation+new Vector3(-angle.Y,0,angle.X)/GameObject.Rad;
    }
}
