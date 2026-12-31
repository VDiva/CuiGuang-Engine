using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using CuiGuang.Core;

namespace CuiGuang.Networking;

public sealed partial class NetworkManager
{
    readonly Dictionary<string, Func<GameObject>> factories = new(StringComparer.Ordinal);
    readonly Dictionary<string, GameObject> templates = new(StringComparer.Ordinal);

    /// <summary>Only locally registered prefabs may be spawned by the server. Never load a peer-supplied path.</summary>
    public void RegisterPrefab(string key, Func<GameObject> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        Register(key, () =>
        {
            var obj = factory();
            if (obj == null || obj.Parent != null || obj.Source is World.Camera or World.Light || session.Scene.Objects.Contains(obj))
                throw new InvalidOperationException("网络工厂须返回未加入场景的新根对象。");
            session.Scene.Objects.Add(obj);
            return obj;
        });
    }

    public void RegisterPrefab(string key, PrefabAsset prefab)
    {
        ArgumentNullException.ThrowIfNull(prefab);
        Register(key, () => prefab.Instantiate(session.Scene));
    }

    /// <summary>A disabled root in the scene is a convenient editable prefab including its child hierarchy.</summary>
    public void RegisterTemplate(string key, GameObject template)
    {
        if (template.Enabled || template.Parent != null || !session.Scene.Objects.Contains(template) ||
            template.Source is World.Camera or World.Light)
            throw new ArgumentException("玩家模板需要是场景中已停用的普通根对象。");
        Register(key, () => session.Scene.DuplicateTree(template));
        templates[key] = template;
    }

    void Register(string key, Func<GameObject> factory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (key.Length > 128 || Active) throw new InvalidOperationException("请在联机前注册预制体，名称不超过 128 字符。");
        factories[key] = factory;
        templates.Remove(key);
    }

    public NetworkIdentity Spawn(string prefab, uint ownerId = 0, Vector3? position = null) =>
        SpawnInternal(prefab, ownerId, false, position);

    NetworkIdentity SpawnInternal(string prefab, uint ownerId, bool player, Vector3? position)
    {
        if (!IsServer || stopping) throw new InvalidOperationException("只能由运行中的服务端生成网络对象。");
        if (ownerId != 0 && !players.ContainsKey(ownerId)) throw new ArgumentException("玩家不在房间。");
        var id = Create(checked(++nextId), prefab, ownerId, player, position, null);
        // Include OnStartServer changes in the first snapshot. A client must see Spawn before any RPC.
        id.Spawned = true;
        id.PendingRpcs = [];
        Notify(id, static b => b.OnStartServer());
        if (!id.Spawned) return id;
        // A player script may have applied its default spawn formation in OnStartServer.
        if (player && position is { } checkpoint && !id.Actor.TrySetWorldPosition(checkpoint))
        {
            DetachActor(id.Actor);
            id.Actor.Position = checkpoint;
        }
        SnapshotIdentity(id);
        try { BroadcastSpawn(id); }
        catch { Remove(id); throw; }
        var queued = id.PendingRpcs;
        id.PendingRpcs = null;
        StartClientCallbacks(id);
        foreach (var packet in queued)
            if (id.Spawned) Deliver(id.NetId, packet, false);
        return id;
    }

    public void Destroy(NetworkIdentity identity)
    {
        if (!IsServer || stopping) throw new InvalidOperationException("只能由服务端销毁网络对象。");
        if (identity.Manager != this || !identity.Spawned) return;
        if (identity.PendingRpcs == null) BroadcastDestroy(identity.NetId);
        Remove(identity);
    }

    NetworkIdentity Create(uint id, string key, uint owner, bool player, Vector3? position, BinaryReader? initial)
    {
        if (id == 0 || objects.ContainsKey(id) || objects.Count >= 1024 || !factories.TryGetValue(key, out var factory) ||
            player && (owner == 0 || objects.Values.Any(i => i.IsPlayer && i.OwnerId == owner)))
            throw new InvalidDataException("网络对象 ID、数量或预制体无效 · " + key);
        var actor = factory();
        actor.Enabled = true;
        if (position.HasValue) actor.Position = position.Value;
        var identity = actor.Get<NetworkIdentity>() ?? actor.Add(new NetworkIdentity());
        identity.NetId = id;
        identity.OwnerId = owner;
        identity.IsPlayer = player;
        identity.Prefab = key;
        identity.Actor = actor;
        identity.Manager = this;
        objects.Add(id, identity);
        try
        {
            // Never apply the host's keyboard to a remote player. Proxies do not integrate physics.
            foreach (var component in actor.Components)
                if ((!IsServer && component is RigidBodyComponent or NavAgentComponent) ||
                    (component is CharacterComponent && (!IsServer || !identity.IsOwned))) component.Enabled = false;
            session.Scripts.AttachTree(actor, () =>
            {
                identity.Scripts = actor.Components.OfType<ScriptComponent>()
                    .Select(session.Scripts.Lookup).OfType<NetworkBehaviour>().Select(b => new NetworkScript(b)).ToArray();
                if (identity.Scripts.Length > 64) throw new InvalidOperationException("网络脚本超过 64 个。");
                foreach (var item in identity.Scripts) item.Instance.Identity = identity;
                var signature = string.Join("\n", identity.Scripts.Select(s => s.Signature));
                identity.Schema = BinaryPrimitives.ReadUInt64LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes(signature)));
                if (initial != null)
                {
                    if (initial.ReadUInt64() != identity.Schema) throw new InvalidDataException("网络脚本结构不一致 · " + key);
                    ReadSpawnState(identity, initial);
                }
            });
            return identity;
        }
        catch { Remove(identity); throw; }
    }

    void SnapshotIdentity(NetworkIdentity id)
    {
        var actor = id.Actor;
        id.HasLastPose = true;
        id.LastPose = CapturePose(actor);
        id.PoseUnreliablePending = false;
        id.PoseIdleTicks = 0;
        if (actor.Get<NetworkAnimator>() != null && actor.Get<AnimatorComponent>() is { } animator)
        {
            id.HasLastAnim = true;
            id.LastAnimEnabled = true;
            id.LastAnimClip = animator.State >= 0 ? animator.State : animator.Clip;
            id.LastAnimSpeed = animator.Speed;
            id.LastAnimLoop = animator.Loop;
        }
        else
        {
            id.HasLastAnim = true;
            id.LastAnimEnabled = false;
        }
        foreach (var script in id.Scripts) script.Snapshot();
    }

    void FlushObjectState(NetworkIdentity id)
    {
        var actor = id.Actor;
        bool hasTransform = actor.Get<NetworkTransform>() != null;
        var pose = hasTransform ? CapturePose(actor) : default;
        bool poseChanged = hasTransform && (!id.HasLastPose || id.LastPose != pose);
        bool parentChanged = hasTransform && pose.ParentId != id.LastPose.ParentId;

        AnimatorComponent? animComp = actor.Get<NetworkAnimator>() != null ? actor.Get<AnimatorComponent>() : null;
        bool hasAnim = animComp != null;
        int clip = hasAnim ? (animComp!.State >= 0 ? animComp.State : animComp.Clip) : 0;
        float speed = hasAnim ? animComp!.Speed : 0f;
        bool loop = hasAnim && animComp!.Loop;
        bool animChanged = hasAnim && (!id.HasLastAnim || !id.LastAnimEnabled ||
            id.LastAnimClip != clip || id.LastAnimSpeed != speed || id.LastAnimLoop != loop);
        if (!hasAnim) id.LastAnimEnabled = false;

        bool scriptsChanged = false;
        foreach (var script in id.Scripts)
            if (script.PrepareDelta()) scriptsChanged = true;

        // Piggyback a final pose on a reliable animation/script delta, or send it after two idle ticks.
        // A continuously changing animation must not starve the confirmation of a lost last datagram.
        bool confirm = !poseChanged && hasTransform && id.PoseUnreliablePending &&
            (animChanged || scriptsChanged || ++id.PoseIdleTicks >= 2);
        bool sendPose = poseChanged || confirm;
        if (!sendPose && !animChanged && !scriptsChanged) return;

        if (poseChanged)
        {
            id.HasLastPose = true;
            id.LastPose = pose;
        }
        if (animChanged)
        {
            id.HasLastAnim = true;
            id.LastAnimEnabled = true;
            id.LastAnimClip = clip;
            id.LastAnimSpeed = speed;
            id.LastAnimLoop = loop;
        }

        bool unreliableOnly = poseChanged && !parentChanged && !animChanged && !scriptsChanged;
        if (HasKnownPeers(id.NetId))
        {
            var packet = WriteStateDelta(id, sendPose, animChanged, scriptsChanged);
            BroadcastForObject(id.NetId, packet, unreliableOnly ? DeliveryMode.Unreliable : DeliveryMode.Reliable);
            if (sendPose) { id.PoseUnreliablePending = unreliableOnly; id.PoseIdleTicks = 0; }
        }
        else if (sendPose)
        {
            id.PoseUnreliablePending = false;
            id.PoseIdleTicks = 0;
        }

        if (scriptsChanged)
            foreach (var script in id.Scripts)
                if (script.HasDirty) script.CommitDelta();
    }

    void StartClientCallbacks(NetworkIdentity identity)
    {
        identity.Spawned = true;
        if (IsClient) Notify(identity, static b => b.OnStartClient());
        if (identity.Spawned && identity.IsPlayer && identity.IsOwned) Notify(identity, static b => b.OnStartLocalPlayer());
    }

    static void Notify(NetworkIdentity id, Action<NetworkBehaviour> callback)
    {
        bool starting = id.Spawned;
        foreach (var script in id.Scripts)
        {
            if (id.Spawned != starting) break;
            try { callback(script.Instance); }
            catch (Exception ex) { Debug.Log($"{id.Prefab} · {ex.GetBaseException().Message}"); }
        }
    }

    void Remove(NetworkIdentity identity)
    {
        if (!objects.Remove(identity.NetId)) return;
        if (identity.Spawned)
        {
            identity.Spawned = false;
            if (IsClient && identity.PendingRpcs == null) Notify(identity, static b => b.OnStopClient());
            if (IsServer) Notify(identity, static b => b.OnStopServer());
        }
        foreach (var item in identity.Scripts) item.Instance.Identity = null;
        var obj = identity.Actor;
        DetachRiders(obj);
        obj.Enabled = false;
        session.RemoveNetworkTree(obj);
    }

    byte[] WriteSpawn(NetworkIdentity id) => Packet(Message.Spawn, w =>
    {
        w.Write(id.NetId);
        var actor = id.Actor;
        Wire.Text(w, id.Prefab);
        w.Write(id.OwnerId);
        w.Write(id.IsPlayer);
        w.Write(id.Schema);
        WritePose(w, CapturePose(actor));
        if (actor.Get<NetworkAnimator>() != null && actor.Get<AnimatorComponent>() is { } animator)
        {
            w.Write(true);
            w.Write(animator.State >= 0 ? animator.State : animator.Clip);
            w.Write(Wire.Single(animator.Speed));
            w.Write(animator.Loop);
        }
        else w.Write(false);
        foreach (var script in id.Scripts) script.WriteFull(w);
    });

    byte[] WriteStateDelta(NetworkIdentity id, bool pose, bool anim, bool scripts) => Packet(Message.State, w =>
    {
        w.Write(id.NetId);
        byte flags = (byte)((pose ? 1 : 0) | (anim ? 2 : 0) | (scripts ? 4 : 0));
        w.Write(flags);
        var actor = id.Actor;
        if (pose) WritePose(w, id.LastPose);
        if (anim)
        {
            var animator = actor.Get<AnimatorComponent>()!;
            w.Write(animator.State >= 0 ? animator.State : animator.Clip);
            w.Write(Wire.Single(animator.Speed));
            w.Write(animator.Loop);
        }
        if (scripts)
        {
            int maskBytes = (id.Scripts.Length + 7) / 8;
            Span<byte> scriptMask = stackalloc byte[maskBytes];
            scriptMask.Clear();
            for (int i = 0; i < id.Scripts.Length; i++)
                if (id.Scripts[i].HasDirty) scriptMask[i >> 3] |= (byte)(1 << (i & 7));
            w.Write(scriptMask);
            for (int i = 0; i < id.Scripts.Length; i++)
                if (id.Scripts[i].HasDirty) id.Scripts[i].WriteDelta(w);
        }
    });

    void ReadSpawn(BinaryReader reader)
    {
        uint id = reader.ReadUInt32();
        string key = Wire.Text(reader) ?? throw new InvalidDataException();
        uint owner = reader.ReadUInt32();
        bool player = Wire.Boolean(reader);
        StartClientCallbacks(Create(id, key, owner, player, null, reader));
        if (SyncPlatformParents) ReattachRiders(id);
    }

    void ReadSpawnState(NetworkIdentity identity, BinaryReader reader)
    {
        var actor = identity.Actor;
        ReadPose(identity, reader, initial: true);
        if (Wire.Boolean(reader))
        {
            int clip = reader.ReadInt32();
            float speed = Wire.Single(reader.ReadSingle());
            bool loop = Wire.Boolean(reader);
            if (actor.Get<AnimatorComponent>() is { } animator)
            {
                animator.NetworkClip = animator.Clip = clip;
                animator.Speed = speed;
                animator.Loop = loop;
            }
        }
        foreach (var script in identity.Scripts) script.ReadFull(reader);
        Wire.End(reader);
    }

    void ReadStateDelta(NetworkIdentity identity, byte flags, BinaryReader reader)
    {
        if (flags == 0 || (flags & ~7) != 0) throw new InvalidDataException();
        var actor = identity.Actor;
        if ((flags & 1) != 0) ReadPose(identity, reader, initial: false);
        if ((flags & 2) != 0)
        {
            int clip = reader.ReadInt32();
            float speed = Wire.Single(reader.ReadSingle());
            bool loop = Wire.Boolean(reader);
            if (actor.Get<AnimatorComponent>() is { } animator)
            {
                animator.NetworkClip = animator.Clip = clip;
                animator.Speed = speed;
                animator.Loop = loop;
            }
        }
        if ((flags & 4) != 0)
        {
            int maskBytes = (identity.Scripts.Length + 7) / 8;
            if (maskBytes == 0) throw new InvalidDataException();
            Span<byte> scriptMask = stackalloc byte[maskBytes];
            if (reader.Read(scriptMask) != maskBytes) throw new EndOfStreamException();
            int rem = identity.Scripts.Length & 7;
            if (rem != 0 && (scriptMask[^1] & ~((1 << rem) - 1)) != 0) throw new InvalidDataException();
            for (int i = 0; i < identity.Scripts.Length; i++)
                if ((scriptMask[i >> 3] & (1 << (i & 7))) != 0)
                    identity.Scripts[i].ReadDelta(reader);
        }
        Wire.End(reader);
    }

    internal void Call(NetworkBehaviour sender, bool command, string name, object?[] args)
    {
        var id = sender.netIdentity;
        if (stopping || !id.Spawned || (command ? !IsClient || !id.IsOwned : !IsServer))
            throw new InvalidOperationException(command ? "只能由拥有该对象的客户端发送指令。" : "只能由服务端发送 ClientRpc。");
        int index = Array.FindIndex(id.Scripts, s => ReferenceEquals(s.Instance, sender));
        if (index < 0) throw new InvalidOperationException("网络脚本未注册。");
        var packet = Packet(command ? Message.Command : Message.Rpc, w =>
        {
            w.Write(id.NetId);
            w.Write((byte)index);
            id.Scripts[index].WriteCall(w, command, name, args);
        });
        if (!command && id.PendingRpcs != null) id.PendingRpcs.Add(packet);
        else Deliver(id.NetId, packet, command);
    }

    void Deliver(uint netId, byte[] packet, bool command)
    {
        if (!command) BroadcastForObject(netId, packet);
        else if (!IsServer) Transport!.Send(0, packet);
        // The host also goes through the decoder. Never run a client RPC twice on the local player.
        if (IsServer && IsClient)
        {
            using var reader = new BinaryReader(new MemoryStream(packet, 1, packet.Length - 1, writable: false));
            ReceiveCall(reader, command, LocalPlayerId);
        }
    }

    void ReceiveCall(BinaryReader reader, bool command, uint sender)
    {
        uint id = reader.ReadUInt32();
        if (!objects.TryGetValue(id, out var target))
        {
            if (command && id > 0 && id <= nextId) return; // in flight during a server despawn
            throw new InvalidDataException("目标网络对象不存在。");
        }
        int index = reader.ReadByte();
        if (index >= target.Scripts.Length || (command && (sender == 0 || target.OwnerId != sender)))
            throw new InvalidDataException("指令发送方没有对象所有权。");
        target.Scripts[index].Invoke(reader, command);
    }
}
