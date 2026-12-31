using System.Numerics;
using System.Text.Json.Serialization;
using CuiGuang.Core;

namespace CuiGuang.Networking;

[AttributeUsage(AttributeTargets.Method)]
public sealed class CommandAttribute : Attribute { }

[AttributeUsage(AttributeTargets.Method)]
public sealed class ClientRpcAttribute : Attribute { }

[AttributeUsage(AttributeTargets.Field)]
public sealed class SyncVarAttribute : Attribute { }

/// <summary>Contents are replicated from the server. Declare an initialized instance on a NetworkBehaviour.</summary>
public sealed class SyncList<T> : List<T> { }

/// <summary>Runtime-only identity. IDs are scoped to one room, and are never saved as scene data.</summary>
public sealed class NetworkIdentity : GameComponent
{
    [JsonIgnore] public NetworkManager Manager { get; internal set; } = null!;
    [JsonIgnore] public GameObject Actor { get; internal set; } = null!;
    [JsonIgnore] public uint NetId { get; internal set; }
    [JsonIgnore] public uint OwnerId { get; internal set; }
    [JsonIgnore] public string Prefab { get; internal set; } = "";
    [JsonIgnore] public bool IsPlayer { get; internal set; }
    [JsonIgnore] public bool IsOwned => OwnerId != 0 && OwnerId == Manager.LocalPlayerId;
    internal NetworkScript[] Scripts = [];
    internal byte[] LastState = [];
    internal ulong Schema;
    internal bool Spawned;
    internal List<byte[]>? PendingRpcs;
    public T? GetBehaviour<T>() where T : NetworkBehaviour => Scripts.Select(x => x.Instance).OfType<T>().FirstOrDefault();
    public override Component Clone() => new NetworkIdentity();
}

public abstract class NetworkBehaviour : Behaviour
{
    internal NetworkIdentity? Identity;
    public NetworkIdentity netIdentity => Identity ?? throw new InvalidOperationException("脚本尚未绑定网络对象。");
    public NetworkManager Network => netIdentity.Manager;
    public uint netId => netIdentity.NetId;
    public bool isServer => Identity?.Manager.IsServer == true;
    public bool isClient => Identity?.Manager.IsClient == true;
    public bool isOwned => Identity?.IsOwned == true;
    public bool isLocalPlayer => isOwned && netIdentity.IsPlayer;
    public virtual void OnStartServer() { }
    public virtual void OnStartClient() { }
    public virtual void OnStartLocalPlayer() { }
    public virtual void OnStopClient() { }
    public virtual void OnStopServer() { }

    protected void SendCommand(string method, params object?[] args) => Network.Call(this, true, method, args);
    protected void SendClientRpc(string method, params object?[] args) => Network.Call(this, false, method, args);
}

/// <summary>Server to client smoothing in seconds. Set to zero to snap to the received pose.</summary>
public sealed class NetworkTransform : GameComponent
{
    public float Interpolation { get; set; } = .075f;
    public float TeleportDistance { get; set; } = 5f;
    Vector3 from, angles, size, target, rotation, scale;
    float progress = 1;

    public override Component Clone() => new NetworkTransform
        { Enabled = Enabled, Interpolation = Interpolation, TeleportDistance = TeleportDistance };

    internal void Receive(GameObject obj, Vector3 position, Vector3 euler, Vector3 newScale, bool initial)
    {
        from = obj.Position;
        angles = obj.Rotation;
        size = obj.Scale;
        target = position;
        rotation = euler;
        scale = newScale;
        progress = 0;
        if (initial || Interpolation <= 0 || TeleportDistance > 0 && Vector3.Distance(target, from) >= TeleportDistance)
            Apply(obj, 1);
    }

    public override void Update(GameObject owner, float dt)
    {
        if (owner.Get<NetworkIdentity>()?.Manager is { IsServer: false })
            Apply(owner, Interpolation > 0 ? Math.Min(1, progress + dt / Interpolation) : 1);
    }

    void Apply(GameObject obj, float t)
    {
        progress = t;
        obj.Position = Vector3.Lerp(from, target, t);
        obj.Scale = Vector3.Lerp(size, scale, t);
        var d = rotation - angles;
        obj.Rotation = t >= 1 ? rotation : angles + t * new Vector3(
            MathF.IEEERemainder(d.X, 360), MathF.IEEERemainder(d.Y, 360), MathF.IEEERemainder(d.Z, 360));
    }
}

/// <summary>Replicate the server's selected animation clip, playback rate and loop setting.</summary>
public sealed class NetworkAnimator : GameComponent { }
