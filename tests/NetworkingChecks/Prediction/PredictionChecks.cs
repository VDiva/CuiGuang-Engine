using System.Numerics;
using CuiGuang;
using CuiGuang.Core;
using CuiGuang.Editor;
using CuiGuang.Networking;

static class PredictionChecks
{
    static void Check(bool passed, string label)
    {
        if (!passed) throw new InvalidOperationException(label);
    }

    public static void Run()
    {
        var owner = new ClientPrediction<int, int>(0, (state, value) => state * 10 + value, capacity: 3);
        Check(owner.TryPredict(1, out var first) && first.Sequence == 1 &&
            owner.TryPredict(2, out _) && owner.TryPredict(3, out _) && owner.State == 123 &&
            !owner.TryPredict(4, out _), "Bounded prediction history");
        Check(owner.Reconcile(5, 1, 9) && owner.State == 923 && owner.PendingCount == 2 &&
            !owner.Reconcile(5, 2, 8) && !owner.Reconcile(4, 2, 8) && !owner.Reconcile(6, 0, 8) &&
            !owner.Reconcile(6, 4, 8) && owner.State == 923, "Ignore duplicate, stale, regressing and unissued acknowledgements");
        Check(owner.Reconcile(6, 1, 7) && owner.State == 723 && owner.Reconcile(7, 3, 53) &&
            owner.PendingCount == 0 && owner.State == 53, "Replay in order over idle server corrections");

        var server = new ServerInputQueue<int>(maxAgeTicks: 2, capacity: 2);
        Check(server.TryEnqueue(first) && !server.TryEnqueue(first) && !server.TryEnqueue(new(2, 1, 2)) &&
            server.Advance(out var input) && input == 1 && !server.Advance(out _), "Reject duplicate and future inputs");
        Check(server.TryEnqueue(new(2, 0, 2)) && server.TryEnqueue(new(3, 2, 3)) &&
            !server.TryEnqueue(new(4, 2, 4)) && server.Advance(out input) &&
            input == 3 && server.Acknowledged == 3 && server.ExpiredCount == 1,
            "Expired inputs do not move the player and are included in the acknowledgement");
        Check(server.TryEnqueue(new(4, 0, 4)) && !server.Advance(out _) &&
            server.Acknowledged == 4 && server.ExpiredCount == 2, "A lone expired command cannot keep a prediction alive");
        Console.WriteLine("PASS  bounded input history / timeout / duplicate rejection / ordered replay");
        DelayedAvatar();
    }

    static void DelayedAvatar()
    {
        var compiled = GameCompiler.Compile([Path.GetFullPath("tests/NetworkingChecks/Prediction/PredictedAvatar.cs")]);
        if (compiled.Assembly == null) throw new InvalidOperationException(string.Join(" ", compiled.Issues.Select(i=>i.Message)));
        using var library = new ScriptLibrary(compiled.Assembly);
        using var host = new PlaySession(World.Create(false));
        using var client = new PlaySession(World.Create(false));
        foreach (var game in new[] { host, client })
        {
            game.Start(library);
            game.Network.RegisterPrefab("runner", () => new GameObject("Runner")
            {
                Components = { new ScriptComponent { ClassName = "PredictedAvatar" } }
            });
        }
        var clock = new SimulationClock();
        var listener = TcpTransport.Listen(0);
        host.Network.StateSendRate = 60;
        host.Network.StartServer(new SimulatedTransport(listener, 50, 0, timeProvider:clock), "runner");
        client.Network.StartClient(new SimulatedTransport(TcpTransport.Connect("127.0.0.1", listener.Port), 50, 0, timeProvider:clock));

        // Poll both transports but advance the authority's physics one tick at a time.
        void Until(Func<bool> condition)
        {
            for (int i=0;i<1500 && !condition();i++)
            {
                clock.Advance(17);
                host.Step(0);
                client.Step(Time.fixedDeltaTime);
                Check(host.Network.Active && client.Network.Active, host.Network.LastError ?? client.Network.LastError ?? "Prediction disconnected");
                Thread.Sleep(1);
            }
            Check(condition(), "Prediction loopback timed out");
        }
        static int Count(NetworkIdentity id, string property)
        {
            var script = id.GetBehaviour<NetworkBehaviour>()!;
            return (int)script.GetType().GetProperty(property)!.GetValue(script)!;
        }
        static bool Near(Vector3 actual, Vector3 expected) => Vector3.DistanceSquared(actual, expected) < 1e-8f;
        Until(() => client.Network.LocalPlayer != null);
        var owner = client.Network.LocalPlayer!;
        var authority = host.Network.Objects[owner.NetId];
        try
        {
            Input.Sample(["D"], default, []);
            client.Step(Time.fixedDeltaTime);
            Input.Sample(["S"], default, []);
            client.Step(Time.fixedDeltaTime);
        }
        finally { Input.Sample([], default, []); }
        Check(Near(owner.Actor.WorldPosition, new(.1f, 0, .1f)) && Count(owner,"Pending")==2 &&
            authority.Actor.WorldPosition==Vector3.Zero, "Owner applies two inputs before the server sees them");
        Until(() => Count(authority,"Buffered")==2);
        authority.Actor.WorldPosition = new(10,0,0);
        host.Step(Time.fixedDeltaTime);
        Until(() => Count(owner,"Pending")==1);
        Check(Near(authority.Actor.WorldPosition, new(10.1f,0,0)) &&
            Near(owner.Actor.WorldPosition, new(10.1f,0,.1f)), "Correction keeps only the second input in the predicted position");
        host.Step(Time.fixedDeltaTime);
        Until(() => Count(owner,"Pending")==0);
        Check(Near(authority.Actor.WorldPosition, new(10.1f,0,.1f)) &&
            owner.Actor.WorldPosition==authority.Actor.WorldPosition, "Authoritative acknowledgement converges without double movement");
        Console.WriteLine("PASS  compiled player script / TCP 100 ms simulated RTT / owner prediction / correction and replay");
    }
}
