using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using CuiGuang;
using CuiGuang.Core;
using CuiGuang.Editor;

static class BehaviourBatchChecks
{
    public static void Run(string folder, List<string> logs)
    {
        string file = Path.Combine(folder, "Monster.cs");
        File.WriteAllText(file, """
            public class Monster : Behaviour
            {
                public Transform Target;
                public float Speed = 4f;

                void Update()
                {
                    var delta = Target.position - transform.position;
                    if (delta.Length() > 1f)
                        transform.Translate(Vector3.Normalize(delta) * Speed * Time.deltaTime);
                    else Attack();
                }

                void Attack()
                {
                    Debug.Log("attack-" + Environment.CurrentManagedThreadId);
                    Target.position = -8f * Vector3.UnitX;
                    Find("boosted").GetComponent<Monster>().Speed = 12f;
                    Find("disabled").Enabled = false;
                }
            }
            public class TimerProbe : Behaviour
            {
                public float Cooldown = .09375f;
                void Update()
                {
                    Cooldown -= Time.deltaTime;
                    if (Cooldown <= 0f) Cooldown = 1f;
                }
            }
            public class GetterProbe : Behaviour
            {
                float Speed { get { Debug.Log("read-" + Environment.CurrentManagedThreadId); return 2f; } }
                void Update()
                {
                    float distance = Speed * Time.deltaTime;
                    transform.Translate(Vector3.UnitY * distance);
                }
            }
            """);
        var compiled = GameCompiler.Compile([file]);
        if (compiled.Assembly == null) throw new Exception(string.Join("\n", compiled.Issues.Select(i => i.Message)));
        using var play = new PlaySession(new Scene());
        var weak = Exercise(play, compiled.Assembly, logs);
        for (int i = 0; i < 12 && weak.IsAlive; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
        if (weak.IsAlive || play.Scripts.BatchStats.Kernels != 0) throw new Exception("Batch survived script unload");
        Console.WriteLine("PASS  Behaviour batch / chase / main-thread calls / stale rows / cooldown / script unload");
        CheckExport(folder, logs);
        CheckDependencies(folder);
    }

    static void CheckDependencies(string folder)
    {
        string file = Path.Combine(folder, "Follow.cs");
        File.WriteAllText(file, """
            public sealed class Follow : Behaviour
            {
                public Transform Target;
                void Update()
                {
                    if (Target == null) return;
                    transform.position = (Target.position + transform.position) * .5f;
                }
            }
            """);
        var compiled = GameCompiler.Compile([file]);
        using var library = new ScriptLibrary(compiled.Assembly!);
        var goal = new GameObject("goal") { Position = Vector3.UnitX * 8 };
        var leader = new GameObject("leader");
        var child = new GameObject("child");
        var follower = new GameObject("follower");
        var missing = new GameObject("missing");
        var scene = new Scene { Objects = { goal, leader, child, follower, missing } };
        scene.Reparent(child, leader, false);
        void Follow(GameObject actor, GameObject target) => actor.Add(new ScriptComponent
        {
            ClassName = "Follow", Fields = new() { ["Target"] = ScriptLibrary.Reference(target, true) }
        });
        Follow(leader, goal);
        Follow(child, goal);
        Follow(follower, child);
        Follow(follower, goal);
        missing.Add(new ScriptComponent { ClassName = "Follow" });
        using var play = new PlaySession(scene);
        play.Start(library);
        play.Step(.01f);
        if (leader.WorldPosition.X != 4 || child.WorldPosition.X != 6 || follower.WorldPosition.X != 5.5f ||
            missing.Position != Vector3.Zero || play.Scripts.BatchStats is not { Kernels: 5, Evaluated: 4, Replayed: 4 })
            throw new Exception($"Transform dependencies, duplicate writer or null target: {play.Scripts.BatchStats}");
        Console.WriteLine("PASS  batch dependencies / parent transform / repeated owner / null guard");
    }

    static void CheckExport(string folder, List<string> logs)
    {
        string file = Path.Combine(folder, "InputBatch.cs");
        File.WriteAllText(file, """
            public class InputBatch : Behaviour
            {
                public Transform Target;
                int ticks;
                void FixedUpdate()
                {
                    ticks++;
                    if (ticks == 2) Debug.Log("tick-" + ticks);
                }
                void Update()
                {
                    var move = new Vector3(Input.GetAxis("Horizontal"), 0, -Input.GetAxis("Vertical"));
                    if (move.LengthSquared() > 1) move = Vector3.Normalize(move);
                    transform.Translate(move * 6f * Time.deltaTime);
                }
                void LateUpdate()
                {
                    if (Target == null) return;
                    transform.localScale = Vector3.One * MathF.Max(1f, Target.position.X + ticks);
                }
            }
            """);
        var compiled = GameCompiler.Compile([file], forExport: true);
        if (compiled.Assembly == null || !compiled.Assembly.SequenceEqual(GameCompiler.Compile([file], forExport: true).Assembly!))
            throw new Exception("Non-deterministic batch export");
        using var library = new ScriptLibrary(compiled.Assembly);
        var actor = new GameObject("user");
        var target = new GameObject("target") { Position = new(3, 0, 0) };
        actor.Add(new ScriptComponent { ClassName = "InputBatch", Fields = new()
            { ["Target"] = ScriptLibrary.Reference(target, transform: true) } });
        using var play = new PlaySession(new Scene { Objects = { actor, target } });
        logs.Clear();
        play.Start(library);
        Input.Sample(["D", "W"], default, []);
        play.Step(Time.fixedDeltaTime * 2);
        var stats = play.Scripts.BatchStats;
        var expected = Vector3.Normalize(new Vector3(1, 0, -1)) * 6 * Time.fixedDeltaTime * 2;
        if (stats.Kernels != 3 || stats.Evaluated != 4 || stats.Replayed != 1 || !logs.SequenceEqual(["tick-2"]) ||
            Vector3.Distance(actor.Position, expected) > 1e-5f || actor.Scale != Vector3.One * 5)
            throw new Exception($"Input, multi-step physics or speculative write escaped: {stats}, {actor.Position}, {actor.Scale}");
        Console.WriteLine("PASS  batch export / input / multiple fixed steps / branch fallback exactly once / late write");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference Exercise(PlaySession play, byte[] assembly, List<string> logs)
    {
        using var library = new ScriptLibrary(assembly);
        const int count = 2048;
        const float dt = .0625f;
        int thread = Environment.CurrentManagedThreadId;
        var shared = new GameObject("shared") { Position = 8 * Vector3.UnitX };
        var stable = new GameObject("stable") { Position = shared.Position };
        play.Scene.Objects.AddRange([shared, stable]);
        var rows = new GameObject[count];
        for (int i = 0; i < count; i++)
        {
            var actor = rows[i] = new GameObject("monster");
            var target = i is 0 or 1 or 4 ? shared : stable;
            actor.Add(new ScriptComponent { ClassName = "Monster", Fields = new()
                { ["Target"] = ScriptLibrary.Reference(target, transform: true) } });
            play.Scene.AddObject(actor);
        }
        rows[2].Name = "boosted";
        rows[3].Name = "disabled";
        var probe = new GameObject("probe");
        probe.Add(new ScriptComponent { ClassName = "TimerProbe" });
        probe.Add(new ScriptComponent { ClassName = "GetterProbe" });
        play.Scene.AddObject(probe);
        logs.Clear();
        play.Start(library);
        var timer = probe.GetComponent<Behaviour>()!;
        float Cooldown() => (float)timer.GetType().GetField("Cooldown")!.GetValue(timer)!;
        var weak = new WeakReference(AssemblyLoadContext.GetLoadContext(timer.GetType().Assembly)!);
        play.Step(dt);
        var stats = play.Scripts.BatchStats;
        if (stats.Kernels != count + 1 || stats.Evaluated < count || stats.MainThreadCalls != 0 || stats.Replayed != 0 ||
            Environment.ProcessorCount > 1 && stats.ParallelRows < count || !logs.SequenceEqual([$"read-{thread}"]) ||
            rows.Any(o => o.Position != .25f * Vector3.UnitX) || Cooldown() != .03125f)
            throw new Exception($"Batch dispatch, getter or cooldown: {stats}");

        // Rows 0 and 4 initially both choose Attack. Only row 0 may fire after it moves
        // their common target. Row 2 observes a speed change independent of that target.
        rows[0].Position = rows[4].Position = shared.Position;
        logs.Clear();
        play.Step(dt);
        stats = play.Scripts.BatchStats;
        if (stats.MainThreadCalls != 1 || stats.Replayed == 0 || !logs.SequenceEqual([$"attack-{thread}", $"read-{thread}"]) ||
            rows[1].Position != Vector3.Zero || rows[2].Position != Vector3.UnitX || rows[3].Enabled ||
            rows[3].Position != .25f * Vector3.UnitX || rows[4].Position != 7.75f * Vector3.UnitX ||
            rows[^1].Position != .5f * Vector3.UnitX || Cooldown() != 1f || probe.Position != .25f * Vector3.UnitY)
            throw new Exception($"Stale attack, target, speed or activation: {stats}");
        play.Scripts.Bind(play.Scene, null);
        return weak;
    }
}
