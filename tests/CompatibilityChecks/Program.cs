using CuiGuang.Core;
using CuiGuang.Editor;
using U = UnityEngine;
using N = System.Numerics;

static void Check(bool ok, string reason)
{
    if (!ok) throw new Exception(reason);
}

var dir = Directory.CreateTempSubdirectory("cg-compat-");
List<string> logs = [];
CuiGuang.Debug.Sink = logs.Add;
try
{
    string Source(string name, string content)
    {
        string file = Path.Combine(dir.FullName, name + ".cs");
        File.WriteAllText(file,content);
        return file;
    }
    var legacy = Source("Legacy", """
        public class Legacy : Behaviour
        {
            public Vector3 Offset = Vector3.UnitY;
            void OnEnable() => Debug.Log("old-enabled");
            void Start() => Debug.Log("old-start");
            void OnTriggerEnter(GameObject other) => Debug.Log("old-trigger-"+other.Name);
        }
        """);
    var migrated = Source("Hero", """
        using UnityEngine;
        using UnityEngine.Serialization;
        using System.Collections;
        using System;
        namespace Game
        {
            [AddComponentMenu("Game/Hero")]
            public class Hero : MonoBehaviour
            {
                [SerializeField, FormerlySerializedAs("oldSpeed")] private float speed = 5;
                [SerializeField] private Vector3 shift;
                [SerializeField] bool canMove;
                [SerializeField] string id = "unset";
                [SerializeField] float invalid = 17;
                [HideInInspector] public int secret = 5;
                [NonSerialized] public int skip = 4;
                public readonly int constant = 9;
                [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
                static void Init() => Debug.Log("runtime-init");
                void Awake() => Debug.Log($"awake-{speed}-{shift.y}-{secret}-{skip}-{canMove}");
                void OnEnable() => Debug.Log("enabled");
                IEnumerator Start()
                {
                    Debug.Log("start");
                    gameObject.AddComponent<UnityEngine.UI.Text>().text = id + "/" + invalid;
                    var cancel = StartCoroutine(Cancel());
                    StopCoroutine(cancel);
                    yield return null;
                    Debug.Log("resumed");
                    yield return Child();
                    yield return new WaitUntil(()=>Time.frameCount >= 3);
                    Debug.Log("finished");
                }
                IEnumerator Child()
                {
                    yield return new WaitForSeconds(.01f);
                    Debug.Log("child");
                }
                IEnumerator Cancel()
                {
                    try { yield return null; Debug.Log("unexpected"); }
                    finally { Debug.Log("disposed"); }
                }
                void Update()
                {
                    if (canMove && Input.GetKeyDown(KeyCode.D) && Input.GetMouseButton(0))
                        transform.Translate(Vector3.right * speed * Time.deltaTime, Space.World);
                    if (Input.GetKeyUp(KeyCode.D)) Debug.Log("released");
                }
                void FixedUpdate() { if (Time.deltaTime != Time.fixedDeltaTime) Debug.Log("wrong-dt"); }
                void OnTriggerEnter(Collider other) => Debug.Log("enter-"+other.name);
                void OnTriggerStay(Collider other) => Debug.Log("stay-"+other.name);
                void OnTriggerExit(Collider other) => Debug.Log("exit-"+other.name);
                void OnCollisionEnter(Collision other) => Debug.Log("collision-"+other.gameObject.name);
                void OnCollisionStay() => Debug.Log("resting");
                void OnCollisionExit() => Debug.Log("separated");
                void OnDisable() => Debug.Log("disabled");
                void OnApplicationQuit() => Debug.Log("quit");
                void OnDestroy() => Debug.Log("destroyed");
            }
            public class Spawn : MonoBehaviour
            {
                void Awake() => Debug.Log("spawn-awake");
                void OnEnable() => Debug.Log("spawn-enabled");
                void OnDisable() => Debug.Log("spawn-disabled");
                void OnDestroy() => Debug.Log("spawn-destroyed");
            }
            public class Creator : MonoBehaviour
            {
                void Start()
                {
                    var go = new GameObject("child");
                    go.SetActive(false);
                    go.transform.SetParent(transform, false);
                    var item = go.AddComponent<Spawn>();
                    if (item == go.GetComponent<Spawn>()) Debug.Log("same");
                    go.SetActive(true);
                    var clone = Instantiate(go, Vector3.right, Quaternion.identity);
                    Destroy(clone);
                    Destroy(go,.04f);
                }
            }
        }
        """);
    var c = GameCompiler.Compile([legacy, migrated]);
    Check(c.Assembly != null, string.Join("\n",c.Issues.Select(i=>i.Message)));
    using var library = new ScriptLibrary(c.Assembly!);
    var scene = new Scene();
    var hero = new GameObject("Hero");
    scene.Objects.Add(hero);
    var script = hero.Add(new ScriptComponent { ClassName = "Hero",
        Fields = new() { ["oldSpeed"]="6",["secret"]="8",["skip"]="11",["canMove"]="1",["id"]="00127",["invalid"]="9e999",
            ["shift"]=ScriptLibrary.Serialize(new N.Vector3(1,2,3)) } });
    var fields = library.Inspect(script).ToArray();
    Check(fields.Length==5 && fields.Any(x=>x.Name=="shift" && x.Value is N.Vector3 {Y:2f}), "Inspector fields");
    Check(logs.Single().Contains("Hero.invalid"), "Invalid field fallback diagnostics");
    logs.Clear();
    hero.Add(new ScriptComponent { ClassName = "Legacy" });
    hero.Add(new ColliderComponent { Size = N.Vector3.One });
    hero.Add(new RigidBodyComponent { Drag=0, Gravity=false });
    var target = new GameObject("area");
    var shape = target.Add(new ColliderComponent { Trigger=true, Static=true, Size = new(3) });
    scene.Objects.Add(target);
    var maker = new GameObject("maker") {Enabled=false};
    maker.Add(new ScriptComponent { ClassName="Creator" });
    scene.Objects.Add(maker);
    var lens = new GameObject("camera") { Source = World.Camera };
    scene.Objects.Add(lens);
    using (var game = new PlaySession(scene))
    {
        game.Start(library);
        Check(U.Camera.main is { } cam && cam.gameObject.Raw == lens &&
            cam.gameObject.GetComponent<U.Camera>() == cam && MathF.Abs(cam.fieldOfView - 52) < .001f, "Camera mapping");
        Check(logs.Where(x=>!x.Contains("Hero.invalid")).Take(5).SequenceEqual(new[]{"runtime-init","awake-6-2-8-4-True","enabled","old-enabled","start"}), "Start order");
        Check(hero.Get<HudComponent>()?.Text=="00127/17" && U.GameObject.Wrap(hero).GetComponent<TMPro.TMP_Text>()?.text=="00127/17",
            "Numeric-looking ID, malformed float, UI and TMP label binding");
        Check(logs.Contains("disposed") && !logs.Contains("resumed"), "Coroutine launch and cancellation");
        const float dt = CuiGuang.Time.fixedDeltaTime;
        CuiGuang.Input.Sample(["D","Mouse0"]);
        game.Step(dt);
        Check(Math.Abs(hero.Position.X-.1f)<1e-5f && logs.Contains("resumed"), "Input and movement");
        Check(logs.Contains("enter-area") && logs.Contains("old-trigger-area"), "Trigger payload");
        CuiGuang.Input.Sample([]);
        game.Step(dt);
        Check(logs.Contains("stay-area") && logs.Contains("released") && logs.Contains("child"),"Trigger stay and child coroutine");
        target.Position=new(10,0,0);
        game.Step(dt);
        Check(logs.Contains("exit-area") && logs.Contains("finished"),"Trigger exit and predicate");
        shape.Trigger=false;
        target.Position=new(0,-2,0);
        game.Step(dt); game.Step(dt);
        target.Position=new(0,-4,0);
        game.Step(dt);
        Check(logs.Contains("collision-area") && logs.Contains("resting") && logs.Contains("separated"),"Collision phases");
        var wrapper=U.GameObject.Wrap(hero);
        Check(wrapper.GetComponent<U.Rigidbody>() != null && wrapper.GetComponent<U.BoxCollider>() != null, "Adapters");
        wrapper.SetActive(false); wrapper.SetActive(true);
        Check(logs.Count(x=>x=="start")==1 && logs.Count(x=>x=="enabled")==2,"Active toggles");
        U.GameObject.Wrap(maker).SetActive(true);
        game.Step(dt);
        Check(logs.Contains("same") && logs.Count(x=>x=="spawn-awake")==2 && logs.Contains("spawn-destroyed"),"Spawn/clone");
        for (int i=0;i<4;i++) game.Step(dt);
        Check(logs.Count(x=>x=="spawn-destroyed")==2 && game.Find("child")==null, "Delayed destroy");
        var parent=new U.GameObject("parent"); parent.transform.position = new(3,4,5);
        var body=new U.GameObject("body"); body.transform.SetParent(parent.transform,false);
        body.transform.localRotation = U.Quaternion.Euler(15,35,45);
        body.transform.localPosition = new(1,2,3);
        Check(parent.transform.Find("body/")==body.transform && body.transform.position==new U.Vector3(4,6,8),"Parenting");
        var point = new U.Vector3(.2f,.7f,4);
        Check(body.transform.InverseTransformPoint(body.transform.TransformPoint(point))==point,"Matrix round trip");
        var before=body.transform.position; body.transform.SetParent(null);
        Check(body.transform.position==before, "Preserve world");
        Check(!logs.Contains("unexpected") && !logs.Contains("wrong-dt"), "Wrong callback");
    }
    Check(logs.TakeLast(3).SequenceEqual(new[]{"quit","disabled","destroyed"}),"Shutdown callbacks");
    Console.WriteLine("PASS  mixed compiler / inspector / lifecycle / input / coroutines / contacts / hierarchy / dynamic scripts");
    ReferenceChecks.Run(dir.FullName, logs);
    RequirementChecks.Run(dir.FullName, logs);
    EventChecks.Run(dir.FullName, logs);
    DataChecks.Run(dir.FullName, logs);
}
catch { Console.Error.WriteLine(string.Join(" | ",logs)); throw; }
finally { CuiGuang.Debug.Sink = null; dir.Delete(true); }
