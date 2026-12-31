using CuiGuang.Core;
using CuiGuang.Editor;
using CuiGuang;
using N = System.Numerics;

static void Check(bool ok, string reason)
{
    if (!ok) throw new Exception(reason);
}

var dir = Directory.CreateTempSubdirectory("cg-native-");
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
    var triggerProbe = Source("TriggerProbe", """
        public class TriggerProbe : Behaviour
        {
            public Vector3 Offset = Vector3.UnitY;
            void OnEnable() => Debug.Log("probe-enabled");
            void Start() => Debug.Log("probe-start");
            void OnTriggerEnter(GameObject other) => Debug.Log("probe-trigger-"+other.Name);
        }
        """);
    var heroFile = Source("Hero", """
        using System.Collections;
        using System;
        namespace Game
        {
            [AddComponentMenu("Game/Hero")]
            public class Hero : Behaviour
            {
                [Serialize, FormerlySerializedAs("oldSpeed")] private float speed = 5;
                [Serialize] private Vector3 shift;
                [Serialize] bool canMove;
                [Serialize] string id = "unset";
                [Serialize] float invalid = 17;
                [HideInInspector] public int secret = 5;
                [NonSerialized] public int skip = 4;
                public readonly int constant = 9;
                [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
                static void Init() => Debug.Log("runtime-init");
                void Awake() => Debug.Log($"awake-{speed}-{shift.Y}-{secret}-{skip}-{canMove}");
                void OnEnable() => Debug.Log("enabled");
                IEnumerator Start()
                {
                    Debug.Log("start");
                    gameObject.AddComponent<HudComponent>().Text = id + "/" + invalid;
                    var cancel = StartCoroutine(Cancel());
                    StopCoroutine(cancel);
                    StartCoroutine(CancelDuringFixedUpdate(StartCoroutine(Cancel())));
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
                IEnumerator CancelDuringFixedUpdate(Coroutine other)
                {
                    yield return new WaitForFixedUpdate();
                    StopCoroutine(other);
                    yield return new WaitForFixedUpdate();
                    Debug.Log("second-fixed");
                    yield return new WaitForEndOfFrame();
                    Debug.Log("end-frame");
                }
                void Update()
                {
                    if (canMove && Input.GetKeyDown(KeyCode.D) && Input.GetMouseButton(0))
                        transform.Translate(Vector3.UnitX * speed * Time.deltaTime);
                    if (Input.GetKeyUp(KeyCode.D)) Debug.Log("released");
                }
                void FixedUpdate() { if (Time.deltaTime != Time.fixedDeltaTime) Debug.Log("wrong-dt"); }
                void OnTriggerEnter(GameObject other) => Debug.Log("enter-"+other.Name);
                void OnTriggerStay(GameObject other) => Debug.Log("stay-"+other.Name);
                void OnTriggerExit(GameObject other) => Debug.Log("exit-"+other.Name);
                void OnCollisionEnter(Collision other) => Debug.Log("collision-"+other.Other.Name);
                void OnCollisionStay() => Debug.Log("resting");
                void OnCollisionExit() => Debug.Log("separated");
                void OnDisable() => Debug.Log("disabled");
                void OnApplicationQuit() => Debug.Log("quit");
                void OnDestroy() => Debug.Log("destroyed");
            }
            public class Spawn : Behaviour
            {
                void Awake() => Debug.Log("spawn-awake");
                void OnEnable() => Debug.Log("spawn-enabled");
                void OnDisable() => Debug.Log("spawn-disabled");
                void OnDestroy() => Debug.Log("spawn-destroyed");
            }
            public class Creator : Behaviour
            {
                void Start()
                {
                    var go = new GameObject("child") { Enabled=false };
                    scene.AddObject(go);
                    scene.Reparent(go,gameObject,false);
                    var item = go.AddComponent<Spawn>();
                    if (item != null && item == go.GetComponent<Spawn>()) Debug.Log("same");
                    go.Enabled = true;
                    var clone = Instantiate(go);
                    clone.Position = Vector3.UnitX;
                    Destroy(clone);
                    Destroy(go,.04f);
                }
            }
        }
        """);
    var c = GameCompiler.Compile([triggerProbe, heroFile]);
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
    hero.Add(new ScriptComponent { ClassName = "TriggerProbe" });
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
        Check(World.FindMainCamera(scene) == lens, "Camera mapping");
        Check(logs.Where(x=>!x.Contains("Hero.invalid")).Take(5).SequenceEqual(new[]{"runtime-init","awake-6-2-8-4-True","enabled","probe-enabled","start"}), "Start order");
        Check(hero.Get<HudComponent>()?.Text=="00127/17",
            "Numeric-looking ID, malformed float, native label binding");
        Check(logs.Contains("disposed") && !logs.Contains("resumed"), "Coroutine launch and cancellation");
        const float dt = CuiGuang.Time.fixedDeltaTime;
        CuiGuang.Input.Sample(["D","Mouse0"]);
        game.Step(dt);
        Check(Math.Abs(hero.Position.X-.1f)<1e-5f && logs.Contains("resumed"), "Input and movement");
        Check(logs.Contains("enter-area") && logs.Contains("probe-trigger-area"), "Trigger payload");
        Check(!logs.Contains("second-fixed") && logs.Count(x => x == "disposed") == 2, "Double resume during cancellation");
        CuiGuang.Input.Sample([]);
        game.Step(dt);
        Check(logs.Contains("stay-area") && logs.Contains("released") && logs.Contains("child"),"Trigger stay and child coroutine");
        Check(logs.Contains("second-fixed") && logs.Contains("end-frame"), "Fixed and end-of-frame resume");
        target.Position=new(10,0,0);
        game.Step(dt);
        Check(logs.Contains("exit-area") && logs.Contains("finished"),"Trigger exit and predicate");
        shape.Trigger=false;
        // Give both solvers a small overlap instead of relying on exact face contact at rest.
        target.Position=new(0,-1.99f,0);
        game.Step(dt); game.Step(dt);
        target.Position=new(0,-4,0);
        game.Step(dt);
        Check(logs.Contains("collision-area") && logs.Contains("resting") && logs.Contains("separated"),"Collision phases");
        Check(hero.GetComponent<RigidBodyComponent>() != null && hero.GetComponent<ColliderComponent>() != null, "Native components");
        hero.Enabled = false; game.Step(dt);
        hero.Enabled = true; game.Step(dt);
        Check(logs.Count(x=>x=="start")==1 && logs.Count(x=>x=="enabled")==2,"Active toggles");
        maker.Enabled=true;
        game.Step(dt);
        Check(logs.Contains("same") && logs.Count(x=>x=="spawn-awake")==2 && logs.Contains("spawn-destroyed"),"Spawn/clone");
        for (int i=0;i<4;i++) game.Step(dt);
        Check(logs.Count(x=>x=="spawn-destroyed")==2 && game.Find("child")==null, "Delayed destroy");
        var parent = new GameObject("parent") { Position = new(3,4,5) };
        var body = new GameObject("body") { Rotation = new(15,35,45), Position = new(1,2,3) };
        scene.AddObject(parent); scene.AddObject(body);
        Check(scene.Reparent(body,parent,false) && parent.Children.Single()==body && body.WorldPosition==new N.Vector3(4,6,8),"Parenting");
        var point = new N.Vector3(.2f,.7f,4);
        Check(N.Matrix4x4.Invert(body.World,out var inverse) &&
            N.Vector3.Distance(N.Vector3.Transform(N.Vector3.Transform(point,body.World),inverse),point)<1e-4f,"Matrix round trip");
        var before=body.WorldPosition;
        Check(scene.Reparent(body,null) && body.WorldPosition == before, "Preserve world");
        Check(!logs.Contains("unexpected") && !logs.Contains("wrong-dt"), "Wrong callback");
    }
    Check(logs.TakeLast(3).SequenceEqual(new[]{"quit","disabled","destroyed"}),"Shutdown callbacks");
    Console.WriteLine("PASS  native compiler / inspector / lifecycle / input / coroutines / contacts / hierarchy / dynamic scripts");
    BehaviourEcsChecks.Run(dir.FullName, logs);
    BehaviourEcsChecks.Motion(dir.FullName);
    BehaviourBatchChecks.Run(dir.FullName, logs);
    ReferenceChecks.Run(dir.FullName, logs);
    RequirementChecks.Run(dir.FullName, logs);
    EventChecks.Run(dir.FullName, logs);
    ScrollViewChecks.Run();
    UiLayoutChecks.Run();
    TweenScriptChecks.Run(dir.FullName, logs);
    TweenChecks.Run(logs);
    TweenShortcutChecks.Run();
    DataChecks.Run(dir.FullName, logs);
    RuntimePhysicsChecks.Run(dir.FullName);
    TwoDChecks.Run(dir.FullName, logs);
    ActionMotorChecks.Run();
    CameraRigChecks.Run(dir.FullName);
}
catch { Console.Error.WriteLine(string.Join(" | ",logs)); throw; }
finally { CuiGuang.Debug.Sink = null; dir.Delete(true); }
