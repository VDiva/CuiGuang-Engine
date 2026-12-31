using System.Numerics;
using CuiGuang;
using CuiGuang.Networking;

// GameCompiler compiles this as a normal game script. Use it without NetworkTransform:
// prediction drives the owner, and other clients display the last server snapshot.
public sealed class PredictedAvatar : NetworkBehaviour
{
    readonly ServerInputQueue<Vector2> commands = new(maxAgeTicks: 60);
    ClientPrediction<Vector3, Vector2> prediction;
    [SyncVar] public ulong ServerTick;
    [SyncVar] public ulong Acknowledged;
    [SyncVar] public Vector3 ServerPosition;
    public int Buffered => commands.Count;
    public int Pending => prediction?.PendingCount ?? 0;

    public override void OnStartServer() => ServerPosition = transform.position;
    public override void OnStartLocalPlayer()
    {
        if (!isServer) prediction = new(transform.position, Move);
    }

    static Vector3 Move(Vector3 position, Vector2 input)
    {
        input = Vector2.Clamp(input, -Vector2.One, Vector2.One);
        if (input.LengthSquared() > 1) input = Vector2.Normalize(input);
        return position + new Vector3(input.X, 0, input.Y) * (6 * Time.fixedDeltaTime);
    }

    [Command]
    void CmdMove(ulong sequence, ulong seenTick, Vector2 input)
    {
        commands.TryEnqueue(new(sequence, seenTick, input));
    }

    public void FixedUpdate()
    {
        var axis = isLocalPlayer ? new Vector2(Input.GetAxis("Horizontal"), -Input.GetAxis("Vertical")) : Vector2.Zero;
        if (isServer)
        {
            bool received = commands.Advance(out var input);
            if (isLocalPlayer) transform.position = Move(transform.position, axis);
            else if (received) transform.position = Move(transform.position, input);
            ServerTick = commands.Tick;
            Acknowledged = commands.Acknowledged;
            ServerPosition = transform.position;
        }
        else if (isLocalPlayer)
        {
            prediction.Reconcile(ServerTick, Acknowledged, ServerPosition);
            if (axis != Vector2.Zero && prediction.TryPredict(axis, out var frame))
                CmdMove(frame.Sequence, frame.ServerTick, frame.Value);
            transform.position = prediction.State;
        }
        else transform.position = ServerPosition;
    }
}
