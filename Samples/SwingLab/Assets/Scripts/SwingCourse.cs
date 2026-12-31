using CuiGuang;
using CuiGuang.Core;
using System;
using System.Numerics;

// The scene uses Y up and runs towards -Z. All distances are in metres.
public sealed class SwingCourse : Behaviour
{
    RigidBodyComponent body;
    CharacterComponent actor;
    RopeComponent rope;
    GameObject shuttle;
    HudComponent hint;
    Vector3 spawn, shuttleOrigin, bullseye;
    bool launched, landed, released;
    float seconds;

    void Start()
    {
        body = GetComponent<RigidBodyComponent>();
        actor = GetComponent<CharacterComponent>();
        rope = GetComponent<RopeComponent>();
        shuttle = Find("移动平台");
        hint = Find("玩法提示").Get<HudComponent>();
        spawn = gameObject.Position;
        shuttleOrigin = shuttle.Position;
        bullseye = Find("落点").WorldPosition + Vector3.UnitY * 1.08f;
    }

    void FixedUpdate()
    {
        seconds += Time.fixedDeltaTime;
        shuttle.Position = shuttleOrigin + Vector3.UnitX * (.93f * MathF.Sin(seconds * 1.25f));
        if (rope.Attached)
            rope.ReelSpeed = Math.Clamp((rope.Length - 5.35f) / Time.fixedDeltaTime, 0, 5);
        if (body.Grounded)
        {
            // Brake only residual horizontal motion, leaving platform carry and steering intact.
            var drift = actor.ExternalVelocity;
            body.Velocity -= new Vector3(drift.X, 0, drift.Z) * .18f;
        }
    }

    void Update()
    {
        if (Input.GetButtonDown("Reset") || gameObject.Position.Y < -4)
            ResetCourse();

        string floor = actor.GroundObject?.Name ?? "";
        if (body.Grounded) released = false;
        if (body.Grounded && floor == "落点")
        {
            landed = true;
            launched = false;
            actor.UseLocalInput = true;
        }

        bool ready = floor == "挂绳台";
        if (ready && Input.GetButtonDown("Attach") && !rope.Attached)
        {
            var delta = Find("挂钩").WorldPosition - gameObject.WorldPosition;
            rope.Attach("挂钩", Vector3.Zero, delta.Length());
            actor.ResetRuntimeState();
            actor.UseLocalInput = false;
            body.Velocity = new Vector3(delta.X * .85f, 5.7f, -6.2f);
        }
        if (rope.Attached)
        {
            if (Input.GetButtonDown("Release"))
            {
                rope.Release();
                released = true;
                actor.UseLocalInput = true;
            }
            else if (Input.GetButtonDown("Launch"))
            {
                var boost = VelocityForTarget(66) - body.Velocity;
                rope.LaunchSpeed = boost.Length();
                launched = rope.Launch(body, boost);
            }
        }

        hint.Text = landed ? "摆荡工坊    /    着陆成功！    按 R 再来一次"
            : launched ? "摆荡工坊    /    04    飞向红白靶心"
            : rope.Attached ? "摆荡工坊    /    03    按 F 弹射到靶心，或按 Q 自由松手"
            : released ? "摆荡工坊    /    自由松手    按 R 回到起跳台"
            : ready ? "摆荡工坊    /    02    按 E 抓绳，自动摆出"
            : floor == "移动平台" ? "摆荡工坊    /    01    向前跳到红色箭头处"
            : "摆荡工坊    /    01    沿白色箭头跳上绿色踏板";
    }

    // Solve the Bepu fixed-step gravity and damping recurrence for the desired touchdown.
    Vector3 VelocityForTarget(int ticks)
    {
        float dt = Time.fixedDeltaTime;
        float decay = MathF.Exp(-body.Drag * dt);
        float unitSpeed = 1, travel = 0;
        Vector3 gravitySpeed = default, drop = default;
        for (int i = 0; i < ticks; i++)
        {
            unitSpeed *= decay;
            travel += unitSpeed * dt;
            gravitySpeed = (gravitySpeed + PlaySession.Current.Physics.Gravity * dt) * decay;
            drop += gravitySpeed * dt;
        }
        return (bullseye - gameObject.WorldPosition - drop) / travel;
    }

    void ResetCourse()
    {
        rope.Release();
        actor.ResetRuntimeState();
        actor.UseLocalInput = true;
        body.Velocity = default;
        gameObject.Position = spawn;
        gameObject.Rotation = default;
        var camera = Find("主相机").Get<ThirdPersonCameraComponent>();
        camera.Yaw = 0;
        camera.Pitch = 17;
        launched = landed = released = false;
        seconds = 0;
    }
}
