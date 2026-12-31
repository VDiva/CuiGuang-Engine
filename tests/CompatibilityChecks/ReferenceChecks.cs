using System.Reflection;
using CuiGuang.Core;
using CuiGuang.Editor;
using CuiGuang;

static class ReferenceChecks
{
    static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason);
    }

    public static void Run(string folder, List<string> logs)
    {
        var follow = Path.Combine(folder, "Follow.cs");
        var buddy = Path.Combine(folder, "Buddy.cs");
        File.WriteAllText(follow, """

            public class Follow : Behaviour
            {
                [Serialize, FormerlySerializedAs("oldTarget")] private GameObject target;
                public Transform point;
                [HideInInspector] public ColliderComponent exact;
                public RigidBodyComponent body;
                public Buddy peer;
                public HudComponent label;
                public GameObject external;
                public GameObject optional;
                public CameraComponent lens;
                public bool Ready;
                void Awake()
                {
                    Ready = target != null && point.Owner == target && target.Parent == gameObject &&
                        !target.Enabled && exact == target.GetComponents<ColliderComponent>()[1] &&
                        exact.Trigger && body == target.GetComponent<RigidBodyComponent>() && body.Mass == 7 &&
                        peer.gameObject == target && peer.owner == this && label.Text == "UI";
                }
            }
            """);
        File.WriteAllText(buddy, """
            public class Buddy : Behaviour { public Follow owner; }
            """);
        var compiled = GameCompiler.Compile([follow, buddy]);
        Check(compiled.Assembly != null, string.Join("\n", compiled.Issues.Select(i => i.Message)));
        using var library = new ScriptLibrary(compiled.Assembly!);

        // Two identically named children, one inactive. The later child has two
        // ColliderComponents. Both scripts point forward/backward across the hierarchy.
        var source = World.Create(false);
        var root = new GameObject("Root");
        var first = new GameObject("Twin");
        var second = new GameObject("Twin") {Enabled=false};
        source.Objects.AddRange([root, first, second]);
        source.Reparent(first,root,false);
        source.Reparent(second,root,false);
        second.Add(new ColliderComponent());
        var exact = second.Add(new ColliderComponent {Trigger=true});
        var body = second.Add(new RigidBodyComponent {Mass=7});
        var peer = second.Add(new ScriptComponent {ClassName="Buddy"});
        var label = second.Add(new HudComponent {Text="UI"});
        var spec = root.Add(new ScriptComponent {ClassName="Follow",Fields = new()
        {
            ["oldTarget"]=ScriptLibrary.Reference(second), ["point"]=ScriptLibrary.Reference(second,true),
            ["exact"]=ScriptLibrary.Reference(exact), ["body"]=ScriptLibrary.Reference(body),
            ["peer"]=ScriptLibrary.Reference(peer), ["label"]=ScriptLibrary.Reference(label),
            ["optional"]="null"
        }});
        peer.Fields["owner"]=ScriptLibrary.Reference(spec);
        Check(typeof(Component).GetProperty("ScriptId")!.SetMethod?.IsPublic == false, "runtime ID in inspector");
        var camera = source.Objects.Single(o => o.Source == World.Camera);
        spec.Fields["external"] = ScriptLibrary.Serialize(camera);
        spec.Fields["lens"] = ScriptLibrary.Reference(camera.Get<CameraComponent>() ?? camera.Add(new CameraComponent()));
        var prefabPath = Path.Combine(folder, "refs.prefab");
        PrefabAsset.Save(source, root, prefabPath);
        var asset = PrefabAsset.Load(new ProjectAsset("refs", prefabPath, false, 0, 0));

        var scene = source.Clone();
        var original = scene.Objects.Single(o => o.Name == "Root");
        var duplicate = scene.DuplicateTree(original);
        var instance = asset.Instantiate(scene);
        var refreshed = asset.RefreshInstance(scene, asset.Instantiate(scene));
        var targets = new[] { original, duplicate, instance, refreshed };
        Check(targets.Select(o => o.Get<ScriptComponent>()!.Fields["oldTarget"]).Distinct().Count() == 4,
            "clone and prefab references must be local");
        // Names and serialization order can change without breaking a link.
        scene.Objects.Reverse();
        foreach (var obj in scene.Objects.Where(x => x.Name == "Twin")) obj.Name = "Renamed";
        var saved = Path.Combine(folder, "refs.cgs");
        SceneFile.Save(scene, saved);
        var active = SceneFile.Load(saved);
        static object? Field(GameObject owner, string name)
        {
            var view = owner.GetComponent<Behaviour>()!;
            return view.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!.GetValue(view);
        }
        static GameObject[] Roots(Scene s) => s.Objects.Where(o => o.Get<ScriptComponent>()?.ClassName == "Follow").ToArray();
        logs.Clear();
        using (var play = new PlaySession(active))
        {
            play.Start(library);
            var loaded = Roots(active);
            var dynamicCopy = loaded[0].GetComponent<Behaviour>()!.Instantiate(loaded[0]);
            Check(loaded.Length == 4 && Roots(active).Length == 5, "runtime spawn");
            foreach (var owner in Roots(active))
            {
                Check(Field(owner, "Ready") is true && Field(owner, "optional") == null, "references must be bound before Awake");
                Check(ReferenceEquals(Field(owner, "lens"), World.FindMainCamera(active)!.Get<CameraComponent>()) && ReferenceEquals(Field(owner, "external"), World.FindMainCamera(active)), "external references");
                Check(ScriptLibrary.Serialize(Field(owner, "exact")) == owner.Get<ScriptComponent>()!.Fields["exact"], "component serialization");
            }
            Check(logs.Count == 0, "valid references should not emit errors");
            var victim = (GameObject)Field(dynamicCopy, "target")!;
            dynamicCopy.GetComponent<Behaviour>()!.Destroy(victim);
            play.Step(.02f);
            Check(!active.Objects.Contains(victim) && active.Objects.Contains((GameObject)Field(loaded[0], "target")!), "destroy should invalidate only the copied target");
        }

        var broken = SceneFile.Load(saved);
        var links = Roots(broken)[0];
        var fields = links.Get<ScriptComponent>()!.Fields;
        fields["point"] = "@t:unknown";
        fields["body"] = ScriptLibrary.Reference(links.Get<ScriptComponent>()!);
        fields["peer"] = "malformed";
        var same = broken.Objects.Single(o => "@g:" + o.ScriptId == fields["oldTarget"]);
        broken.Objects.Add(same.Clone());
        logs.Clear();
        using (var play = new PlaySession(broken))
        {
            play.Start(library);
            foreach (string field in new[] { "target", "point", "body", "peer" })
                Check(Field(links, field) == null && logs.Any(x => x.Contains("Follow." + field)), "missing / ambiguous target " + field);
            Check(Field(links, "lens") != null && Roots(broken).Skip(1).All(o => Field(o, "Ready") is true), "unrelated bindings");
        }
        Console.WriteLine("PASS  native object IDs / inactive twins / exact components / circular scripts / cloning / invalid references");
    }
}
