using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Buffers.Binary;
using System.Net.Sockets;
using System.Numerics;
using CuiGuang.Core;

namespace CuiGuang.Runtime;

/// <summary>World-space root transform. Angles use the same degree convention as GameObject.Rotation.</summary>
public readonly record struct PlayerState(int Id, Vector3 Position, Vector3 Rotation)
{
    internal static bool InRange(Vector3 value) => Math.Abs(value.X) <= 1_000_000 &&
        Math.Abs(value.Y) <= 1_000_000 && Math.Abs(value.Z) <= 1_000_000;

    /// <summary>Call on the game thread. Parented transforms would mix world and local rotation.</summary>
    public bool TryApply(GameObject actor)
    {
        if (actor.Parent != null || !InRange(Position) || !InRange(Rotation)) return false;
        actor.Position = Position;
        actor.Rotation = Rotation;
        return true;
    }
}

// A connection starts with a versioned hello and welcome. Subsequent packet types are fixed by direction.
// A client can only submit its own pose. Only the server serializes player IDs in snapshots.
static class MultiplayerProtocol
{
    public const int MaxPlayers = 32;
    public const int PoseSize = 24;
    public const int RecordSize = 4 + PoseSize;
    public const int MaxFrame = MaxPlayers * RecordSize;
    public static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(50);
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan Handshake = TimeSpan.FromSeconds(5);
    public static ReadOnlySpan<byte> Hello => "CGM1"u8;

    public static byte[] Frame(int size)
    {
        var data = new byte[size + 4];
        BinaryPrimitives.WriteInt32BigEndian(data, size);
        return data;
    }

    public static byte[] Greeting(int? assignedId = null)
    {
        var data = Frame(assignedId.HasValue ? 8 : 4);
        Hello.CopyTo(data.AsSpan(4));
        if (assignedId.HasValue) BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(8), assignedId.Value);
        return data;
    }

    public static async ValueTask<int> ReadFrame(NetworkStream stream, byte[] buffer, int unit, int max,
        CancellationToken token)
    {
        await stream.ReadExactlyAsync(buffer.AsMemory(0, 4), token).ConfigureAwait(false);
        int length = BinaryPrimitives.ReadInt32BigEndian(buffer);
        if (length <= 0 || length > max || length % unit != 0)
            throw new InvalidDataException("Invalid multiplayer frame length.");
        await stream.ReadExactlyAsync(buffer.AsMemory(0, length), token).ConfigureAwait(false);
        return length;
    }

    static void WriteVector(Span<byte> buffer, Vector3 vector)
    {
        BinaryPrimitives.WriteSingleBigEndian(buffer, vector.X);
        BinaryPrimitives.WriteSingleBigEndian(buffer[4..], vector.Y);
        BinaryPrimitives.WriteSingleBigEndian(buffer[8..], vector.Z);
    }

    static Vector3 ReadVector(ReadOnlySpan<byte> buffer)
    {
        var v = new Vector3(BinaryPrimitives.ReadSingleBigEndian(buffer),
            BinaryPrimitives.ReadSingleBigEndian(buffer[4..]), BinaryPrimitives.ReadSingleBigEndian(buffer[8..]));
        if (!PlayerState.InRange(v)) throw new InvalidDataException("Invalid player transform.");
        return v;
    }

    public static void WritePose(Span<byte> destination, PlayerState pose)
    {
        WriteVector(destination, pose.Position);
        WriteVector(destination[12..], pose.Rotation);
    }

    public static PlayerState ReadPose(ReadOnlySpan<byte> source, int id) =>
        new(id, ReadVector(source), ReadVector(source[12..]));

    public static bool Closed(Exception e) => e is IOException or SocketException or OperationCanceledException
        or ObjectDisposedException or InvalidDataException;

    // Stop both halves on EOF, timeout, protocol rejection or shutdown. Always observe both tasks.
    public static async Task Duplex(TcpClient socket, CancellationToken lifetime, Func<CancellationToken, Task> read,
        Func<CancellationToken, Task> write)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        var input = read(stop.Token);
        var output = write(stop.Token);
        await Task.WhenAny(input, output).ConfigureAwait(false);
        stop.Cancel();
        socket.Dispose();
        try { await Task.WhenAll(input, output).ConfigureAwait(false); }
        catch (Exception e) when (Closed(e)) { }
    }
}
