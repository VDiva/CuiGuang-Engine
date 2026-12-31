namespace CuiGuang.Networking;

public enum NetworkEventKind { Connected, Data, Disconnected, Error }

public enum DeliveryMode { Reliable, Unreliable }

public readonly record struct NetworkEvent(NetworkEventKind Kind, ulong Peer, byte[]? Payload = null, string? Reason = null);

public static class NetworkLimits
{
    public const int MaxPacketSize = 64 * 1024;
    public const int MaxPlayers = 32;
}

/// <summary>
/// Ordered reliable and optional unreliable packets. Poll delivers events on the caller's game thread.
/// A client addresses the server as 0. A server uses nonzero transport-specific peer IDs.
/// Send takes an immutable packet. Disconnect terminates one peer, Error terminates the transport.
/// </summary>
public interface INetworkTransport : IDisposable
{
    bool IsServer { get; }
    void Poll(Action<NetworkEvent> dispatch);
    void Send(ulong peer, byte[] payload);
    void Send(ulong peer, ReadOnlySpan<byte> payload, DeliveryMode mode = DeliveryMode.Reliable) =>
        Send(peer, payload.ToArray());
    void Disconnect(ulong peer);
}
