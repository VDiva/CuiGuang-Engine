using System;
using System.Numerics;
using CuiGuang;
using CuiGuang.Core;
using CuiGuang.Networking;

// Attach to the disabled player template, with a NetworkTransform. Only the server moves avatars.
public sealed class NetworkAvatar : NetworkBehaviour
{
    [SyncVar] public int Health = 100;
    [SyncVar] public int Hits;
    public readonly SyncList<uint> RecentAttackers = new();

    Vector2 input;
    float sendIn, cooldown, flash, idle;
    HudComponent stats;

    public override void OnStartServer()
    {
        float x = ((netIdentity.OwnerId - 1) % 4) * 1.6f - .8f;
        float z = ((netIdentity.OwnerId - 1) / 4 % 4) * 1.5f - .75f;
        transform.position = new Vector3(x, 1, z);
    }

    public override void OnStartLocalPlayer() => stats = Find("战况")?.Get<HudComponent>();

    public void Update()
    {
        if (isLocalPlayer)
        {
            sendIn -= Time.unscaledDeltaTime;
            if (sendIn <= 0)
            {
                CmdMove(new Vector2(Input.GetAxis("Horizontal"), -Input.GetAxis("Vertical")));
                sendIn = .05f;
            }
            if (Input.GetKeyDown("Space")) CmdAttack();
            if (stats != null)
                stats.Text = $"玩家 {netIdentity.OwnerId}     生命 {Health}     命中 {Hits}     WASD 移动    空格 近战";
        }
        if (isServer)
        {
            cooldown -= Time.deltaTime;
            idle += Time.deltaTime;
            if (idle < .35f)
            {
                var delta = new Vector3(input.X, 0, input.Y) * (4 * Time.deltaTime);
                var p = transform.position + delta;
                transform.position = new Vector3(Math.Clamp(p.X, -4, 4), 1, Math.Clamp(p.Z, -3, 3));
                if (input.LengthSquared() > .001f)
                    transform.eulerAngles = new Vector3(0, MathF.Atan2(input.X, input.Y) / GameObject.Rad, 0);
            }
        }
        flash -= Time.deltaTime;
        gameObject.Tint = flash > 0 ? new Vector4(1, .07f, .05f, 1) :
            isLocalPlayer ? new Vector4(.06f, .85f, .96f, 1) : new Vector4(1, .50f, .09f, 1);
    }

    [Command]
    void CmdMove(Vector2 direction)
    {
        if (MathF.Abs(direction.X) > 1 || MathF.Abs(direction.Y) > 1) return;
        input = direction.LengthSquared() > 1 ? Vector2.Normalize(direction) : direction;
        idle = 0;
    }

    [Command]
    void CmdAttack()
    {
        if (cooldown > 0) return;
        cooldown = .5f;
        foreach (var other in Network.Objects.Values)
        {
            if (!other.IsPlayer || other == netIdentity || Vector3.Distance(other.Actor.Position, transform.position) > 2.3f)
                continue;
            var target = other.GetBehaviour<NetworkAvatar>();
            if (target == null) continue;
            ++Hits;
            target.Health -= 20;
            if (target.RecentAttackers.Count == 4) target.RecentAttackers.RemoveAt(0);
            target.RecentAttackers.Add(netIdentity.OwnerId);
            target.RpcHit();
            if (target.Health <= 0)
            {
                target.Health = 100;
                target.transform.position = new Vector3(-3, 1, 2);
            }
        }
    }

    [ClientRpc]
    void RpcHit() => flash = .18f;

    public override void OnStopClient()
    {
        if (stats != null) stats.Text = "WASD 移动    空格 近战    青色是自己，橙色是对手";
    }
}
