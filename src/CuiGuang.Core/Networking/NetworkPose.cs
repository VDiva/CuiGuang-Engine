using System.Numerics;
using CuiGuang.Core;

namespace CuiGuang.Networking;

internal readonly record struct PoseTRS(Vector3 Position, Vector3 Rotation, Vector3 Scale)
{
    internal static PoseTRS Local(GameObject actor) => new(actor.Position, actor.Rotation, actor.Scale);

    internal static PoseTRS World(GameObject actor)
    {
        if (actor.Parent == null) return Local(actor);
        var m = actor.World;
        if (Matrix4x4.Decompose(m, out var scale, out var rotation, out var position))
            return new(position, GameObject.ToEulerDegrees(rotation), scale);
        // A nonuniform scale followed by rotation may introduce shear. CGN2 only stores TRS.
        var x = new Vector3(m.M11, m.M12, m.M13);
        var y = new Vector3(m.M21, m.M22, m.M23);
        var z = new Vector3(m.M31, m.M32, m.M33);
        return new(m.Translation, GameObject.ToEulerDegrees(actor.WorldRotation),
            new(m.GetDeterminant() < 0 ? -x.Length() : x.Length(), y.Length(), z.Length()));
    }

    internal void Write(BinaryWriter writer)
    {
        Wire.Vector(writer, Position);
        Wire.Vector(writer, Rotation);
        Wire.Vector(writer, Scale);
    }

    internal static PoseTRS Read(BinaryReader reader) => new(Wire.Vector(reader), Wire.Vector(reader), Wire.Vector(reader));
}

internal readonly record struct NetworkPose(PoseTRS World, uint ParentId, PoseTRS Local);

public sealed partial class NetworkManager
{
    NetworkPose CapturePose(GameObject actor)
    {
        var world = PoseTRS.World(actor);
        if (SyncPlatformParents && actor.Get<NetworkTransform>() != null &&
            actor.Parent?.Get<NetworkIdentity>() is { Spawned: true } platform &&
            platform.Manager == this && platform.Actor.Get<NetworkTransform>() != null)
            return new(world, platform.NetId, PoseTRS.Local(actor));
        return new(world, 0, default);
    }

    void WritePose(BinaryWriter writer, NetworkPose pose)
    {
        writer.Write(Wire.Double(serverTime));
        pose.World.Write(writer);
        if (!SyncPlatformParents) return;
        writer.Write(pose.ParentId);
        if (pose.ParentId != 0) pose.Local.Write(writer);
    }

    void ReadPose(NetworkIdentity id, BinaryReader reader, bool initial)
    {
        double time = Wire.Double(reader.ReadDouble());
        var world = PoseTRS.Read(reader);
        uint parent = SyncPlatformParents ? reader.ReadUInt32() : 0;
        var local = parent == 0 ? default : PoseTRS.Read(reader);
        if (parent == id.NetId) throw new InvalidDataException("网络对象不能挂接自身。");
        // Consume the complete pose before discarding it. A reliable packet can still contain newer script data.
        if (!initial && id.HasLastPose && time <= id.LastPoseTime) return;
        id.HasLastPose = true;
        id.LastPoseTime = time;
        id.LastPose = new(world, parent, local);
        ApplyPose(id, initial);
    }

    void ApplyPose(NetworkIdentity id, bool initial)
    {
        var actor = id.Actor;
        var pose = id.LastPose;
        // AOI and paced late joins can hide the platform. Keep rendering its rider in world space.
        var parent = objects.GetValueOrDefault(pose.ParentId)?.Actor;
        if (actor.Parent != parent)
        {
            initial = true; // old snapshots belong to a different coordinate system
            if (!session.Scene.Reparent(actor, parent, keepWorld: false))
            {
                // Parent and child can swap places on adjacent ticks with packets in flight.
                parent = null;
                session.Scene.Reparent(actor, null, keepWorld: false);
            }
        }
        SetPose(id, parent == null ? pose.World : pose.Local, initial);
    }

    static void SetPose(NetworkIdentity id, PoseTRS pose, bool initial)
    {
        var actor = id.Actor;
        if (actor.Get<NetworkTransform>() is { } sync)
            sync.Receive(actor, pose.Position, pose.Rotation, pose.Scale, initial, id.LastPoseTime);
        else (actor.Position, actor.Rotation, actor.Scale) = (pose.Position, pose.Rotation, pose.Scale);
    }

    void ReattachRiders(uint parent)
    {
        foreach (var rider in objects.Values)
            if (rider.LastPose.ParentId == parent) ApplyPose(rider, initial: true);
    }

    void DetachActor(GameObject actor)
    {
        var world = PoseTRS.World(actor);
        if (!session.Scene.Reparent(actor, null, keepWorld: false)) return;
        if (!IsServer && actor.Get<NetworkIdentity>() is { Spawned: true } id)
            SetPose(id, world, initial: true);
        else (actor.Position, actor.Rotation, actor.Scale) = (world.Position, world.Rotation, world.Scale);
    }

    // A network identity has its own lifetime, even when attached through a non-network socket.
    void DetachRiders(GameObject platform)
    {
        if (platform.Children.Count == 0) return;
        var stack = new Stack<GameObject>(platform.Children);
        while (stack.TryPop(out var actor))
        {
            if (actor.Get<NetworkIdentity>() is { Spawned: true } id && id.Manager == this) DetachActor(actor);
            else foreach (var child in actor.Children) stack.Push(child);
        }
    }
}
