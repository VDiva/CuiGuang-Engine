using System.Reflection;
using CuiGuang.Core;
using CuiGuang.Editor;
using U = UnityEngine;

static class ReferenceChecks
{
    static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason);
    }

    public static void Run(string folder, List<string> logs)
    {
        const string followGuid = "11111111111111111111111111111111";
        const string buddyGuid = "22222222222222222222222222222222";
        var follow = Path.Combine(folder, "Follow.cs");
        var buddy = Path.Combine(folder, "Buddy.cs");
        File.WriteAllText(follow, """
            using UnityEngine;
            using UnityEngine.Serialization;

            public class Follow : MonoBehaviour
            {
                [SerializeField, FormerlySerializedAs("oldTarget")] private GameObject target;
                public Transform point;
                [HideInInspector] public BoxCollider exact;
                public Rigidbody body;
                public Buddy peer;
                public UnityEngine.UI.Text label;
                public GameObject external;
                public GameObject optional;
                public Camera lens;
                public bool Ready;
                void Awake()
                {
                    Ready = target && point == target.transform && point.parent == transform &&
                        !target.activeSelf && exact == target.GetComponents<BoxCollider>()[1] &&
                        exact.isTrigger && body == target.GetComponent<Rigidbody>() && body.mass == 7 &&
                        peer.gameObject == target && peer.owner == this && label.text == "UI";
                }
            }
            """);
        File.WriteAllText(buddy, """
            using UnityEngine;
            public class Buddy : MonoBehaviour { public Follow owner; }
            """);
        var compiled = GameCompiler.Compile([follow, buddy]);
        Check(compiled.Assembly != null, string.Join("\n", compiled.Issues.Select(i => i.Message)));
        using var library = new ScriptLibrary(compiled.Assembly!);

        // Two identically named children, one inactive. The later child has two
        // BoxColliders. Both scripts point forward/backward across the hierarchy.
        var source = Path.Combine(folder, "refs.unity");
        File.WriteAllText(source, """
            --- !u!1 &1
            GameObject:
              m_Name: Root
            --- !u!4 &2
            Transform:
              m_GameObject: {fileID: 1}
            --- !u!114 &3
            MonoBehaviour:
              m_GameObject: {fileID: 1}
              m_Script: {fileID: 11500000, guid: 11111111111111111111111111111111, type: 3}
              oldTarget: {fileID: 20}
              point: {fileID: 21}
              exact: {fileID: 23}
              body: {fileID: 24}
              peer: {fileID: 25}
              label: {fileID: 26}
              optional: {fileID: 0}
            --- !u!1 &10
            GameObject:
              m_Name: Twin
            --- !u!4 &11
            Transform:
              m_GameObject: {fileID: 10}
              m_Father: {fileID: 2}
            --- !u!1 &20
            GameObject:
              m_Name: Twin
              m_IsActive: 0
            --- !u!4 &21
            Transform:
              m_GameObject: {fileID: 20}
              m_Father: {fileID: 2}
            --- !u!65 &22
            BoxCollider:
              m_GameObject: {fileID: 20}
            --- !u!65 &23
            BoxCollider:
              m_GameObject: {fileID: 20}
              m_IsTrigger: 1
            --- !u!54 &24
            Rigidbody:
              m_GameObject: {fileID: 20}
              m_Mass: 7
            --- !u!114 &25
            MonoBehaviour:
              m_GameObject: {fileID: 20}
              m_Script: {fileID: 11500000, guid: 22222222222222222222222222222222, type: 3}
              owner: {fileID: 3}
            --- !u!114 &26
            MonoBehaviour:
              m_GameObject: {fileID: 20}
              m_Text: UI
            """);
        var imported = UnityImport.Read(source, new Dictionary<string,string> { [followGuid] = follow, [buddyGuid] = buddy });
        var root = imported.Scene.Objects.Single(o => o.Name == "Root");
        var spec = root.Get<ScriptComponent>()!;
        Check(spec.Fields["optional"] == "null", "fileID 0");
        Check(typeof(Component).GetProperty("ScriptId")!.SetMethod?.IsPublic == false, "runtime ID in inspector");
        var camera = imported.Scene.Objects.Single(o => o.Source == World.Camera);
        spec.Fields["external"] = ScriptLibrary.Serialize(camera);
        spec.Fields["lens"] = ScriptLibrary.Reference(camera);
        var prefabPath = Path.Combine(folder, "refs.cgprefab");
        PrefabAsset.Save(imported.Scene, root, prefabPath);
        var asset = PrefabAsset.Load(new ProjectAsset("refs", prefabPath, false, 0, 0));

        var scene = imported.Scene.Clone();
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
        var saved = Path.Combine(folder, "refs.cgscene");
        SceneFile.Save(scene, saved);
        var active = SceneFile.Load(saved);
        static object? Field(GameObject owner, string name)
        {
            var view = U.GameObject.Wrap(owner).GetComponent<U.MonoBehaviour>()!;
            return view.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!.GetValue(view);
        }
        static GameObject[] Roots(Scene s) => s.Objects.Where(o => o.Get<ScriptComponent>()?.ClassName == "Follow").ToArray();
        logs.Clear();
        using (var play = new PlaySession(active))
        {
            play.Start(library);
            var loaded = Roots(active);
            var dynamicCopy = U.Object.Instantiate(U.GameObject.Wrap(loaded[0]));
            Check(loaded.Length == 4 && Roots(active).Length == 5, "runtime spawn");
            foreach (var owner in Roots(active))
            {
                Check(Field(owner, "Ready") is true && Field(owner, "optional") == null, "references must be bound before Awake");
                Check(Field(owner, "lens") == U.Camera.main && Field(owner, "external") == U.Camera.main!.gameObject, "external references");
                Check(ScriptLibrary.Serialize(Field(owner, "exact")) == owner.Get<ScriptComponent>()!.Fields["exact"], "component serialization");
            }
            Check(logs.Count == 0, "valid references should not emit errors");
            var victim = (U.GameObject)Field(dynamicCopy.Raw, "target")!;
            U.Object.Destroy(victim);
            play.Step(.02f);
            Check(!victim && (U.GameObject)Field(loaded[0], "target")!, "destroy should invalidate only the copied target");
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
        Console.WriteLine("PASS  Unity fileID / inactive twins / exact components / circular scripts / cloning / invalid references");
    }
}
