using CuiGuang.Core;
using CuiGuang.Editor;
using U = UnityEngine;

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
            using UnityEngine;
            namespace DependencyTests
            {
                [RequireComponent(typeof(Rigidbody), typeof(BoxCollider))]
                [DisallowMultipleComponent]
                public abstract class Driver : MonoBehaviour {}

                [RequireComponent(typeof(Left), typeof(Right), typeof(SphereCollider))]
                [RequireComponent(typeof(Collider), typeof(BoxCollider))]
                public class Vehicle : Driver
                {
                    void Awake()
                    {
                        var l = GetComponent<Left>();
                        if (GetComponent<Rigidbody>() && GetComponent<BoxCollider>() &&
                            GetComponent<SphereCollider>() && GetComponent<Right>() && l)
                            Debug.Log("driver-" + l.setting);
                    }
                }
                public class Rival : Driver { void Awake() => Debug.Log("unexpected-rival"); }

                [RequireComponent(typeof(Right))]
                public class Left : MonoBehaviour
                {
                    public int setting = 1;
                    void Awake()
                    {
                        if (GetComponent<Right>() && GetComponent<Vehicle>()) Debug.Log("left");
                    }
                }
                [RequireComponent(typeof(Left))]
                public class Right : MonoBehaviour
                {
                    void Awake()
                    {
                        if (GetComponent<Left>() && GetComponent<Vehicle>()) Debug.Log("right");
                    }
                }

                [RequireComponent(typeof(Rigidbody), typeof(string))]
                public class Invalid : MonoBehaviour { void Awake() => Debug.Log("unexpected-invalid"); }

                public class Explosion : MonoBehaviour
                {
                    public Explosion() => throw new System.Exception("invalid-constructor");
                }
                [RequireComponent(typeof(BoxCollider), typeof(Explosion))]
                public class Failing : MonoBehaviour {}

                [RequireComponent(typeof(Free))]
                public class Free : MonoBehaviour {}

                [RequireComponent(typeof(Canvas))]
                public class DynamicUi : MonoBehaviour {}

                public class Factory : MonoBehaviour
                {
                    void Start()
                    {
                        var obj = new GameObject("dynamic");
                        var v = obj.AddComponent<Vehicle>();
                        if (v && !obj.AddComponent<Vehicle>() && !obj.AddComponent(typeof(Rival))
                            && obj.GetComponents<Driver>().Length == 1) Debug.Log("dynamic-ready");
                        var invalid = new GameObject("rejected");
                        if (!invalid.AddComponent<Invalid>() && !invalid.AddComponent<Failing>()
                            && !invalid.GetComponent<Rigidbody>() && !invalid.GetComponent<BoxCollider>())
                            Debug.Log("atomic");
                        var free = new GameObject("free");
                        free.AddComponent<Free>();
                        free.AddComponent<Free>();
                        if (free.GetComponents<Free>().Length == 2) Debug.Log("two");
                        var ui = new GameObject("canvas");
                        ui.SetActive(false);
                        ui.AddComponent<DynamicUi>();
                        if (ui.GetComponent<Canvas>() && ui.transform is RectTransform &&
                            ui.GetComponents<RectTransform>().Length == 1) Debug.Log("ui-ready");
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
                "inherited Rigidbody must be reused");
            Check(actor.Components.OfType<ColliderComponent>().Count() == 2, "multiple attributes / collider reuse");
            Check(U.GameObject.Wrap(actor).GetComponents<U.MonoBehaviour>().Length == 3 &&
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
        var spawned = U.GameObject.Wrap(play.Find("dynamic")!);
        Check(spawned.GetComponents<U.Rigidbody>().Length == 1 && spawned.GetComponents<U.Collider>().Length == 2 &&
            spawned.GetComponents<U.MonoBehaviour>().Length == 3, "dynamic body or script duplicates");
        Console.WriteLine("PASS  RequireComponent / cycles / inherited DisallowMultipleComponent / atomic rejection / reload");
    }
}
