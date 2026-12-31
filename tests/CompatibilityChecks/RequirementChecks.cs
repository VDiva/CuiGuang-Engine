using CuiGuang.Core;
using CuiGuang.Editor;
using CuiGuang;

static class RequirementChecks
{
    static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason);
    }

    public static void Run(string folder, List<string> logs)
    {
        string path = Path.Combine(folder, "Dependencies.cs");
        File.WriteAllText(path, """
            namespace DependencyTests
            {
                [RequireComponent(typeof(RigidBodyComponent), typeof(ColliderComponent))]
                [DisallowMultipleComponent]
                public abstract class Driver : Behaviour {}

                [RequireComponent(typeof(Left), typeof(Right), typeof(AnimatorComponent))]
                [RequireComponent(typeof(ColliderComponent), typeof(Transform))]
                public class Vehicle : Driver
                {
                    void Awake()
                    {
                        var l = GetComponent<Left>();
                        if (GetComponent<RigidBodyComponent>() != null && GetComponent<ColliderComponent>() != null &&
                            GetComponent<AnimatorComponent>() != null && GetComponent<Right>() != null && l != null)
                            Debug.Log("driver-" + l.setting);
                    }
                }
                public class Rival : Driver { void Awake() => Debug.Log("unexpected-rival"); }

                [RequireComponent(typeof(Right))]
                public class Left : Behaviour
                {
                    public int setting = 1;
                    void Awake()
                    {
                        if (GetComponent<Right>() != null && GetComponent<Vehicle>() != null) Debug.Log("left");
                    }
                }
                [RequireComponent(typeof(Left))]
                public class Right : Behaviour
                {
                    void Awake()
                    {
                        if (GetComponent<Left>() != null && GetComponent<Vehicle>() != null) Debug.Log("right");
                    }
                }

                [RequireComponent(typeof(RigidBodyComponent), typeof(string))]
                public class Invalid : Behaviour { void Awake() => Debug.Log("unexpected-invalid"); }

                public class Explosion : Behaviour
                {
                    public Explosion() => throw new System.Exception("invalid-constructor");
                }
                [RequireComponent(typeof(ColliderComponent), typeof(Explosion))]
                public class Failing : Behaviour {}

                [RequireComponent(typeof(Free))]
                public class Free : Behaviour {}

                [RequireComponent(typeof(CanvasComponent))]
                public class DynamicUi : Behaviour {}

                public class Factory : Behaviour
                {
                    void Start()
                    {
                        var obj = new GameObject("dynamic"); scene.AddObject(obj);
                        var v = obj.AddComponent<Vehicle>();
                        if (v != null && obj.AddComponent<Vehicle>() == null && obj.AddComponent<Rival>() == null
                            && obj.GetComponents<Driver>().Length == 1) Debug.Log("dynamic-ready");
                        var invalid = new GameObject("rejected"); scene.AddObject(invalid);
                        if (invalid.AddComponent<Invalid>() == null && invalid.AddComponent<Failing>() == null
                            && invalid.GetComponent<RigidBodyComponent>() == null && invalid.GetComponent<ColliderComponent>() == null)
                            Debug.Log("atomic");
                        var free = new GameObject("free"); scene.AddObject(free);
                        free.AddComponent<Free>();
                        free.AddComponent<Free>();
                        if (free.GetComponents<Free>().Length == 2) Debug.Log("two");
                        var ui = new GameObject("canvas"); scene.AddObject(ui);
                        ui.Enabled=false;
                        ui.AddComponent<DynamicUi>();
                        if (ui.GetComponent<CanvasComponent>() != null &&
                            ui.GetComponents<RectTransformComponent>().Length == 1) Debug.Log("ui-ready");
                    }
                }
            }
            """);
        var compiled = GameCompiler.Compile([path]);
        Check(compiled.Assembly != null, string.Join("\n", compiled.Issues.Select(i => i.Message)));
        using var library = new ScriptLibrary(compiled.Assembly!);

        var scene = new Scene();
        var actor = new GameObject("vehicle");
        actor.Add(new ScriptComponent { ClassName = "Vehicle" });
        // Serialized dependencies must be bound before Awake and retain their fields.
        actor.Add(new ScriptComponent { ClassName = "Left", Fields = new() { ["setting"] = "17" } });
        actor.Add(new ScriptComponent { ClassName = "Rival" });
        var original = actor.Add(new RigidBodyComponent { Mass = 7 });
        var invalid = new GameObject("invalid");
        invalid.Add(new ScriptComponent { ClassName = "Invalid" });
        scene.Objects.AddRange([actor, invalid]);
        using var play = new PlaySession(scene);
        logs.Clear();
        play.Start(library);
        void Validate()
        {
            Check(logs.Count(x => x == "driver-17") == 1 && logs.Count(x => x == "left") == 1 &&
                logs.Count(x => x == "right") == 1, "cyclic and forward dependency binding before Awake");
            Check(actor.Components.OfType<RigidBodyComponent>().Single() == original && original.Mass == 7,
                "inherited RigidBodyComponent must be reused");
            Check(actor.Components.OfType<ColliderComponent>().Count() == 1 && actor.Get<AnimatorComponent>() != null, "multiple attributes / collider reuse");
            Check(actor.GetComponents<Behaviour>().Length == 3 &&
                logs.Any(x => x.Contains("DisallowMultipleComponent")), "base-class exclusion");
            Check(invalid.Components.Count == 1 && logs.All(x => !x.StartsWith("unexpected")),
                "invalid scene dependency must not mutate owner or run script");
        }
        Validate();
        int count = actor.Components.Count;
        logs.Clear();
        using var reload = new ScriptLibrary(compiled.Assembly!);
        play.Scripts.Bind(scene, reload);
        Validate();
        Check(actor.Components.Count == count, "hot reload must not duplicate generated components");

        var maker = new GameObject("factory");
        maker.Add(new ScriptComponent { ClassName = "Factory" });
        scene.Objects.Add(maker);
        logs.Clear();
        play.Scripts.Bind(scene, reload);
        foreach (var expected in new[] { "driver-1", "dynamic-ready", "atomic", "two", "ui-ready" })
            Check(logs.Contains(expected), "dynamic component dependency " + expected);
        Check(play.Find("rejected")!.Components.Count == 0, "failed closure left components");
        var spawned = play.Find("dynamic")!;
        Check(spawned.GetComponents<RigidBodyComponent>().Length == 1 && spawned.GetComponents<ColliderComponent>().Length == 1 &&
            spawned.GetComponents<Behaviour>().Length == 3, "dynamic body or script duplicates");
        Console.WriteLine("PASS  RequireComponent / cycles / inherited DisallowMultipleComponent / atomic rejection / reload");
    }
}
