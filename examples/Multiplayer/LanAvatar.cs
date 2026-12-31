using System;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using CuiGuang;
using CuiGuang.Core;
using CuiGuang.Runtime;

// Copy this file and the Standalone directory into Assets/Scripts, then attach LanAvatar to one root actor per running game.
public sealed class LanAvatar : Behaviour
{
    public bool Host = false;
    public string Address = "127.0.0.1";
    public int Port = 31241;
    public float Speed = 3;

    CancellationTokenSource lifetime = null!;
    MultiplayerServer server = null!;
    Task<MultiplayerClient> connecting = null!;
    MultiplayerClient client = null!;
    MultiplayerReplicas replicas = null!;

    public void OnEnable()
    {
        if (gameObject.Parent != null || Port < 1 || Port > 65535)
        {
            Debug.Log("LanAvatar 需要根对象和 1 至 65535 的端口号。");
            return;
        }
        try
        {
            lifetime = new CancellationTokenSource();
            if (Host) server = new MultiplayerServer(Port, bindAddress: Address);
            connecting = MultiplayerClient.ConnectAsync(Port, Address, lifetime.Token);
        }
        catch (Exception error)
        {
            Debug.Log(error.Message);
            Close();
        }
    }

    public void Update()
    {
        if (connecting != null && connecting.IsCompleted)
        {
            var pending = connecting;
            connecting = null!;
            try
            {
                client = pending.GetAwaiter().GetResult();
                replicas = new MultiplayerReplicas(scene, client, MakeRemote);
                Debug.Log($"已加入房间，玩家 {client.Id}。");
            }
            catch (Exception error)
            {
                Debug.Log(error.Message);
                Close();
            }
        }
        if (client == null) return;
        if (!client.Connected)
        {
            Debug.Log("与房间断开连接。");
            Close();
            return;
        }
        var direction = new Vector3(Input.GetAxis("Horizontal"), 0, -Input.GetAxis("Vertical"));
        if (direction.LengthSquared() > 1) direction = Vector3.Normalize(direction);
        transform.Translate(direction * Speed * Time.deltaTime);
        client.TryPublish(gameObject);
        replicas.Sync();
    }

    static GameObject MakeRemote(int id)
    {
        var actor = World.Primitive("球体");
        actor.Name = "远端玩家 " + id;
        actor.Tint = new Vector4(1, .48f, .14f, 1);
        return actor;
    }

    public void OnDisable() => Close();
    public void OnDestroy() => Close();

    void Close()
    {
        replicas?.Dispose();
        replicas = null!;
        lifetime?.Cancel();
        if (connecting != null)
        {
            // ConnectAsync does not capture the UI context. Cancellation also covers an in-flight handshake.
            try { client = connecting.GetAwaiter().GetResult(); }
            catch (Exception) { }
            connecting = null!;
        }
        if (client != null) client.DisposeAsync().AsTask().GetAwaiter().GetResult();
        if (server != null) server.DisposeAsync().AsTask().GetAwaiter().GetResult();
        client = null!;
        server = null!;
        lifetime?.Dispose();
        lifetime = null!;
    }
}
