using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using CuiGuang.Core;

namespace CuiGuang.Networking;

public sealed partial class NetworkManager
{
    readonly Dictionary<string, Func<GameObject>> factories = new(StringComparer.Ordinal);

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
    }

    void Register(string key, Func<GameObject> factory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (key.Length > 128 || Active) throw new InvalidOperationException("请在联机前注册预制体，名称不超过 128 字符。");
        factories[key] = factory;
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
        try { Broadcast(State(id, true)); }
        catch { Remove(id); throw; }
        var queued = id.PendingRpcs;
        id.PendingRpcs = null;
        StartClientCallbacks(id);
        foreach (var packet in queued)
            if (id.Spawned) Deliver(packet, false);
        return id;
    }

    public void Destroy(NetworkIdentity identity)
    {
        if (!IsServer || stopping) throw new InvalidOperationException("只能由服务端销毁网络对象。");
        if (identity.Manager != this || !identity.Spawned) return;
        if (identity.PendingRpcs == null) Broadcast(Packet(Message.Destroy, w => w.Write(identity.NetId)));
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
                    ReadState(identity, initial, true);
                }
            });
            return identity;
        }
        catch { Remove(identity); throw; }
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
        obj.Enabled = false;
        session.RemoveNetworkTree(obj);
    }

    static byte[] State(NetworkIdentity id, bool spawn) => Packet(spawn ? Message.Spawn : Message.State, w =>
    {
        w.Write(id.NetId);
        var actor = id.Actor;
        if (spawn)
        {
            Wire.Text(w, id.Prefab);
            w.Write(id.OwnerId);
            w.Write(id.IsPlayer);
            w.Write(id.Schema);
        }
        bool pose = spawn || actor.Get<NetworkTransform>() != null;
        w.Write(pose);
        if (pose)
        {
            Wire.Vector(w, actor.Position);
            Wire.Vector(w, actor.Rotation);
            Wire.Vector(w, actor.Scale);
        }
        if (actor.Get<NetworkAnimator>() != null && actor.Get<AnimatorComponent>() is { } animator)
        {
            w.Write(true);
            w.Write(animator.State >= 0 ? animator.State : animator.Clip);
            w.Write(Wire.Single(animator.Speed));
            w.Write(animator.Loop);
        }
        else w.Write(false);
        foreach (var script in id.Scripts) script.Write(w);
    });

    void ReadSpawn(BinaryReader reader)
    {
        uint id = reader.ReadUInt32();
        string key = Wire.Text(reader) ?? throw new InvalidDataException();
        uint owner = reader.ReadUInt32();
        bool player = Wire.Boolean(reader);
        StartClientCallbacks(Create(id, key, owner, player, null, reader));
    }

    static void ReadState(NetworkIdentity identity, BinaryReader reader, bool initial)
    {
        var actor = identity.Actor;
        if (Wire.Boolean(reader))
        {
            var position = Wire.Vector(reader);
            var angles = Wire.Vector(reader);
            var size = Wire.Vector(reader);
            if (actor.Get<NetworkTransform>() is { } sync) sync.Receive(actor, position, angles, size, initial);
            else (actor.Position, actor.Rotation, actor.Scale) = (position, angles, size);
        }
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
        foreach (var script in identity.Scripts) script.Read(reader);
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
        else Deliver(packet, command);
    }

    void Deliver(byte[] packet, bool command)
    {
        if (!command) Broadcast(packet);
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
