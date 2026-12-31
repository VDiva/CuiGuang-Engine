using System.Collections;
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

internal enum SyncListOp : byte { Clear = 0, Add = 1, Set = 2, Insert = 3, RemoveAt = 4, ReplaceAll = 5 }

internal readonly record struct SyncListChange(SyncListOp Op, int Index, object? Value);

internal interface ISyncList : IList
{
    int ChangeVersion { get; }
    bool TryDrainChanges(List<SyncListChange> target);
    void DiscardChanges();
}

/// <summary>Contents are replicated from the server with delta operations. Declare an initialized instance on a NetworkBehaviour.</summary>
public sealed class SyncList<T> : List<T>, ISyncList
{
    const int MaxTrackedOps = 64;
    readonly List<SyncListChange> changes = [];
    bool overflow;
    int version;

    int ISyncList.ChangeVersion => version;

    void Record(SyncListOp op, int index, object? value)
    {
        version++;
        if (overflow) return;
        if (changes.Count >= MaxTrackedOps) { changes.Clear(); overflow = true; return; }
        changes.Add(new(op, index, value));
    }

    bool ISyncList.TryDrainChanges(List<SyncListChange> target)
    {
        target.Clear();
        if (overflow) { overflow = false; changes.Clear(); return false; }
        target.AddRange(changes);
        changes.Clear();
        return true;
    }

    void ISyncList.DiscardChanges()
    {
        changes.Clear();
        overflow = false;
    }

    public new T this[int index]
    {
        get => base[index];
        set { base[index] = value; Record(SyncListOp.Set, index, value); }
    }

    public new void Add(T item)
    {
        base.Add(item);
        Record(SyncListOp.Add, Count - 1, item);
    }

    public new void AddRange(IEnumerable<T> collection)
    {
        ArgumentNullException.ThrowIfNull(collection);
        foreach (var item in collection) Add(item);
    }

    public new void Insert(int index, T item)
    {
        base.Insert(index, item);
        Record(SyncListOp.Insert, index, item);
    }

    public new void InsertRange(int index, IEnumerable<T> collection)
    {
        base.InsertRange(index, collection);
        version++;
        changes.Clear();
        overflow = true;
    }

    public new bool Remove(T item)
    {
        int index = IndexOf(item);
        if (index < 0) return false;
        RemoveAt(index);
        return true;
    }

    public new void RemoveAt(int index)
    {
        base.RemoveAt(index);
        Record(SyncListOp.RemoveAt, index, null);
    }

    public new void RemoveRange(int index, int count)
    {
        base.RemoveRange(index, count);
        if (count > 0) { version++; changes.Clear(); overflow = true; }
    }

    public new void Clear()
    {
        if (Count == 0) return;
        base.Clear();
        changes.Clear();
        overflow = false;
        Record(SyncListOp.Clear, 0, null);
    }

    public new void Sort() { base.Sort(); version++; changes.Clear(); overflow = true; }
    public new void Reverse() { base.Reverse(); version++; changes.Clear(); overflow = true; }
}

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
    internal ulong Schema;
    internal bool Spawned;
    internal List<byte[]>? PendingRpcs;
    internal bool HasLastPose;
    internal NetworkPose LastPose;
    internal double LastPoseTime;
    internal bool PoseUnreliablePending;
    internal int PoseIdleTicks;
    internal bool HasLastAnim, LastAnimEnabled, LastAnimLoop;
    internal int LastAnimClip;
    internal float LastAnimSpeed;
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

/// <summary>Server to client smoothing via a timestamped snapshot interpolation buffer. Set Interpolation to zero to snap.</summary>
public sealed class NetworkTransform : GameComponent
{
    const int MaxSnapshots = 32;
    readonly record struct Snapshot(double Time, Vector3 Position, Vector3 Rotation, Vector3 Scale);
    readonly List<Snapshot> snapshots = [];
    double renderTime, lastServerTime;
    bool initialized;

    public float Interpolation { get; set; } = .075f;
    public float TeleportDistance { get; set; } = 5f;

    public override Component Clone() => new NetworkTransform
        { Enabled = Enabled, Interpolation = Interpolation, TeleportDistance = TeleportDistance };

    internal void Receive(GameObject obj, Vector3 position, Vector3 euler, Vector3 newScale, bool initial, double serverTime = 0)
    {
        // A stale datagram can be far enough away to look like a teleport, even after a reliable correction.
        if (!initial && initialized && serverTime <= lastServerTime) return;
        if (initial || !initialized || Interpolation <= 0 ||
            (TeleportDistance > 0 && Vector3.Distance(position, obj.Position) >= TeleportDistance))
        {
            snapshots.Clear();
            snapshots.Add(new(serverTime, position, euler, newScale));
            initialized = true;
            lastServerTime = serverTime;
            renderTime = serverTime;
            ApplyPose(obj, position, euler, newScale);
            return;
        }
        lastServerTime = serverTime;

        if (snapshots.Count == 0 || renderTime >= snapshots[^1].Time)
        {
            // Caught up or resuming from idle: interpolate from current pose over Interpolation seconds.
            snapshots.Clear();
            double start = serverTime - Interpolation;
            snapshots.Add(new(start, obj.Position, obj.Rotation, obj.Scale));
            snapshots.Add(new(serverTime, position, euler, newScale));
            renderTime = start;
            return;
        }
        if (snapshots.Count >= MaxSnapshots) snapshots.RemoveAt(0);
        snapshots.Add(new(serverTime, position, euler, newScale));
    }

    public override void Update(GameObject owner, float dt)
    {
        if (owner.Get<NetworkIdentity>()?.Manager is not { IsServer: false } || !initialized || snapshots.Count == 0)
            return;
        if (Interpolation <= 0 || snapshots.Count == 1)
        {
            var only = snapshots[^1];
            ApplyPose(owner, only.Position, only.Rotation, only.Scale);
            return;
        }
        double latest = snapshots[^1].Time;
        double target = latest - Interpolation;
        double drift = target - renderTime;
        if (drift > Interpolation * 3 + 0.25) renderTime = target;
        else
        {
            double rate = drift > Interpolation * 0.5 ? Math.Min(1.25, 1.0 + drift) : 1.0;
            renderTime += dt * rate;
        }
        if (renderTime >= latest)
        {
            var last = snapshots[^1];
            snapshots.Clear();
            snapshots.Add(last);
            renderTime = latest;
            ApplyPose(owner, last.Position, last.Rotation, last.Scale);
            return;
        }
        while (snapshots.Count > 2 && snapshots[1].Time <= renderTime) snapshots.RemoveAt(0);
        var a = snapshots[0];
        var b = snapshots[1];
        double span = b.Time - a.Time;
        float t = span > 1e-6 ? Math.Clamp((float)((renderTime - a.Time) / span), 0f, 1f) : 1f;
        var pos = Vector3.Lerp(a.Position, b.Position, t);
        var scale = Vector3.Lerp(a.Scale, b.Scale, t);
        var d = b.Rotation - a.Rotation;
        var rot = t >= 1f ? b.Rotation : a.Rotation + t * new Vector3(
            MathF.IEEERemainder(d.X, 360), MathF.IEEERemainder(d.Y, 360), MathF.IEEERemainder(d.Z, 360));
        ApplyPose(owner, pos, rot, scale);
    }

    static void ApplyPose(GameObject obj, Vector3 pos, Vector3 rot, Vector3 scale)
    {
        obj.Position = pos;
        obj.Rotation = rot;
        obj.Scale = scale;
    }
}

/// <summary>Replicate the server's selected animation clip, playback rate and loop setting.</summary>
public sealed class NetworkAnimator : GameComponent { }
