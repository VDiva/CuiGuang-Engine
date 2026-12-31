using CuiGuang;
using CuiGuang.Core;
using CuiGuang.Editor;
using System.Numerics;
using System.Reflection.Metadata;
using System.Security.Cryptography;

static class BehaviourEcsChecks
{
    public static void Run(string folder, List<string> logs)
    {
        string file = Path.Combine(folder, "BehaviourOrder.cs");
        File.WriteAllText(file, """
            public class Probe : Behaviour
            {
                public int id;
                void FixedUpdate() => Debug.Log("fixed" + id);
                void Update() => Debug.Log("update" + id);
                void LateUpdate() => Debug.Log("late" + id);
            }
            public class Spawner : Behaviour
            {
                void Update()
                {
                    Debug.Log("spawn");
                    for (int i = 0; i < 128; i++) AddComponent<Worker>();
                    Destroy(this);
                }
                void LateUpdate() => Debug.Log("late-spawn");
                void OnDestroy() => Debug.Log("destroy");
            }
            public class Worker : Behaviour
            {
                IEnumerator Awake()
                {
                    yield return null;
                    gameObject.Tint += Vector4.UnitX;
                }
                void Start() => transform.Translate(Vector3.UnitX);
                void FixedUpdate() => transform.Translate(Vector3.UnitY);
                void Update() => transform.Translate(Vector3.UnitZ);
            }
            public class Fault : Behaviour
            {
                void Update() => throw new InvalidOperationException("isolated fault");
                void LateUpdate() => Debug.Log("unexpected");
            }
            """);
        var compiled = GameCompiler.Compile([file]);
        if (compiled.Assembly == null) throw new Exception(string.Join("\n", compiled.Issues.Select(i => i.Message)));
        using var library = new ScriptLibrary(compiled.Assembly);
        using var reload = new ScriptLibrary(compiled.Assembly);
        var scene = new Scene();
        var actor = new GameObject("actor");
        scene.AddObject(actor);
        actor.Add(new ScriptComponent { ClassName = "Fault" });
        var first = actor.Add(new ScriptComponent { ClassName = "Probe", Fields = new() { ["id"] = "1" } });
        actor.Add(new ScriptComponent { ClassName = "Spawner" });
        actor.Add(new ScriptComponent { ClassName = "Probe", Fields = new() { ["id"] = "2" } });
        using var play = new PlaySession(scene);
        play.Start(library);
        if (play.Scripts.EcsStats != new BehaviourEcsStats(4, 2, 4, 4, 0))
            throw new Exception($"Wrong initial phase queries: {play.Scripts.EcsStats}");

        void Step(Vector3 expected, params string[] order)
        {
            logs.Clear();
            play.Step(Time.fixedDeltaTime);
            var trace = logs.Select(line => line.Contains("isolated fault") ? "fault" : line);
            if (!trace.SequenceEqual(order) || actor.Position != expected)
                throw new Exception($"Behaviour dispatch at frame {Time.frameCount} · {actor.Position} · {string.Join(", ", logs)}");
        }

        // XYZ count worker Start, FixedUpdate and Update calls. A worker added during Update
        // first starts on the next Update, after that frame's physics step.
        Step(Vector3.Zero, "fixed1", "fixed2", "fault", "update1", "spawn", "update2", "late1", "late-spawn", "late2", "destroy");
        var expected = new BehaviourEcsStats(131, 130, 131, 3, 256);
        if (play.Scripts.EcsStats != expected)
            throw new Exception($"Wrong phase queries after growth and removal: {play.Scripts.EcsStats}");
        first.Enabled = false;
        Step(new(128, 0, 128), "fixed2", "update2", "late2");
        if (actor.Tint.X != 129) throw new Exception("Lost coroutines during row compaction");
        first.Enabled = true;
        Step(new(128, 128, 256), "fixed1", "fixed2", "update1", "update2", "late1", "late2");
        play.Scripts.Bind(scene, reload);
        Step(new(256, 256, 384), "fixed1", "fixed2", "fault", "update1", "update2", "late1", "late2");
        if (play.Scripts.EcsStats != expected) throw new Exception("Reload duplicated phase entries");
        play.Scripts.Bind(scene, null);
        if (play.Scripts.EcsStats != default) throw new Exception("Unbound scripts still scheduled");
        Console.WriteLine("PASS  Behaviour order / growth during Update / deferred destroy / failure isolation / reload");
    }

    public static void Motion(string folder)
    {
        string file = Path.Combine(folder, "Motion.cs");
        File.WriteAllText(file, """
            namespace Game;
            public class Driver : Behaviour
            {
                void Update() => GetComponent<Move>().Speed += 1;
            }
            public class Move : Behaviour
            {
                [Serialize] Vector3 axis = Vector3.UnitX;
                public float Speed = 1;
                void FixedUpdate() => transform.Rotate(Vector3.UnitY * 60f * Time.deltaTime);
                void Update() { transform.position += axis * Speed * Time.deltaTime; }
                void LateUpdate() => transform.eulerAngles += new Vector3(0, 0, 2);
            }
            public class Observer : Behaviour
            {
                float Factor { get { gameObject.Name += "!"; return 2; } }
                void Update() => transform.Translate(Vector3.UnitX * Factor);
                void LateUpdate() => gameObject.Tint = new Vector4(transform.position, 1);
            }
            public class Custom : Behaviour
            {
                new Transform transform => Find("other").GetComponent<Move>().transform;
                void Update() => transform.Translate(Vector3.UnitZ);
            }
            public class Empty : Behaviour { void Start() { } }
            """);
        var preview = GameCompiler.Compile([file]);
        var export = GameCompiler.Compile([file], forExport: true);
        if (preview.Symbols == null || export.Assembly == null || preview.Assembly == null)
            throw new Exception(string.Join("\n", preview.Issues.Concat(export.Issues).Select(i => i.Message)));
        using (var pdb = MetadataReaderProvider.FromPortablePdbStream(new MemoryStream(preview.Symbols)))
        {
            var reader = pdb.GetMetadataReader();
            var source = reader.Documents.Select(reader.GetDocument).Single(d => reader.GetString(d.Name) == file);
            if (!reader.GetBlobBytes(source.Hash).SequenceEqual(SHA256.HashData(File.ReadAllBytes(file))))
                throw new Exception("Motion lowering changed the script checksum");
        }
        if (!export.Assembly.SequenceEqual(GameCompiler.Compile([file], forExport: true).Assembly!))
            throw new Exception("Non-deterministic motion metadata");
        foreach (var build in new[] { preview, export })
        {
            using var scripts = new ScriptLibrary(build.Assembly!, build.Symbols);
            var scene = new Scene();
            var parent = new GameObject("parent") { Position = new(10, 0, 0), Scale = new(2, 2, 2) };
            var actor = new GameObject("actor");
            var other = new GameObject("other");
            scene.Objects.AddRange([parent, actor, other]);
            scene.Reparent(actor, parent, false);
            actor.Add(new ScriptComponent { ClassName = "Driver" });
            actor.Add(new ScriptComponent { ClassName = "Move", Fields = new()
                { ["axis"] = ScriptLibrary.Serialize(Vector3.UnitY), ["Speed"] = "4" } });
            actor.Add(new ScriptComponent { ClassName = "Observer" });
            actor.Add(new ScriptComponent { ClassName = "Custom" });
            actor.Add(new ScriptComponent { ClassName = "Empty" });
            other.Add(new ScriptComponent { ClassName = "Move", Enabled = false });
            using var play = new PlaySession(scene);
            play.Start(scripts);
            if (play.Scripts.EcsStats != new BehaviourEcsStats(6, 2, 5, 3, 6))
                throw new Exception($"Unexpected motion components: {play.Scripts.EcsStats}");
            play.Step(Time.fixedDeltaTime);
            parent.Enabled = false;
            play.Step(Time.fixedDeltaTime);
            parent.Enabled = true;
            play.Step(Time.fixedDeltaTime);
            var expected = new Vector3(14, 11 * Time.fixedDeltaTime, 0);
            if (Vector3.Distance(actor.WorldPosition, expected) > 1e-5f || actor.Tint != new Vector4(actor.WorldPosition, 1)
                || actor.Name != "actor!!" || other.Position != 2 * Vector3.UnitZ || actor.Rotation != new Vector3(0, 2, 4))
                throw new Exception($"Managed + motion order, transform, fields or hierarchy: {actor.Name}, {actor.WorldPosition}, {actor.Rotation}");
        }
        Console.WriteLine("PASS  automatic motion lowering / live fields / managed fallback / hierarchy / preview and export");
    }
}
