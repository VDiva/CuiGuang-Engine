using CuiGuang.Core;
using CuiGuang.Editor;
using FrameWork;
using SM = UnityEngine.SceneManagement.SceneManager;
using Mode = UnityEngine.SceneManagement.LoadSceneMode;
using U = UnityEngine;

static void Check(bool ok,string label)
{
    if (!ok) throw new Exception(label);
    Console.WriteLine("PASS " + label);
}

static bool Rejected(Action action)
{
    try { action(); return false; }
    catch (Exception error) when (error is InvalidDataException or FileNotFoundException) { return true; }
}

static void CheckPlayerExport(DirectoryInfo temp)
{
    string template = temp.CreateSubdirectory("Player").FullName;
    string player = Path.Combine(template, "CuiGuang.Player.exe");
    string native = NativeEngine.Library + ".dll";
    File.WriteAllText(player, "template");
    File.WriteAllText(Path.Combine(template, native), "native");
    string Export() => GameBuilder.WriteGame(Path.Combine(temp.FullName,"Build"), World.Create(false), player, null, null);
    string legacy = Export();
    Check(File.ReadAllText(Path.Combine(legacy,native)) == "native" && !Directory.Exists(Path.Combine(legacy,"libvlc")),
        "legacy player template without LibVLC");

    string vlc = Path.Combine(template, "libvlc", "win-x64");
    Directory.CreateDirectory(Path.Combine(vlc,"plugins","codec"));
    string[] required = ["libvlc.dll", "libvlccore.dll", "LGPL-2.1.txt", "plugins/codec/test.dll"];
    foreach (var file in required) File.WriteAllText(Path.Combine(vlc,file), file);
    File.WriteAllText(Path.Combine(vlc,"extra.dll"), "ignore");
    File.WriteAllText(Path.Combine(vlc,"plugins","plugins.dat"), "ignore");
    string exported = Path.Combine(Export(), "libvlc", "win-x64");
    Check(Directory.GetFiles(exported,"*",SearchOption.AllDirectories).Length == required.Length &&
        required.All(file => File.ReadAllText(Path.Combine(exported,file)) == file),
        "LibVLC exports libraries, plugin subdirectories and license only");
    File.Delete(Path.Combine(vlc,"LGPL-2.1.txt"));
    Check(Rejected(() => Export()), "incomplete LibVLC template blocks export");
}

var temp = Directory.CreateTempSubdirectory("cg-scenes-");
var root = temp.FullName;
var assets = temp.CreateSubdirectory("Assets");
var levels = assets.CreateSubdirectory("Levels");
List<string> log = [];
CuiGuang.Debug.Sink = log.Add;
try
{
    CheckPlayerExport(temp);
    string script = Path.Combine(assets.FullName,"Level.cs");
    File.WriteAllText(script, """
        using UnityEngine;
        using UnityEngine.SceneManagement;
        using System.Collections;
        public class Level : MonoBehaviour
        {
            int ticks;
            void Awake()
            {
                Debug.Log("awake-" + name);
                if (name == "Keep")
                {
                    DontDestroyOnLoad(this);
                    SceneManager.sceneLoaded += Loaded;
                }
                if (name == "C") FrameWork.ABMrg.RegisterSceneInitialization(() =>
                {
                    Debug.Log("initialized");
                    return System.Threading.Tasks.Task.CompletedTask;
                });
            }
            void Loaded(Scene scene, LoadSceneMode mode) => Debug.Log("loaded-" + scene.name);
            void OnEnable() => Debug.Log("enable-" + name);
            void Start() => Debug.Log("start-" + name);
            void Update() { if (name == "Keep") Debug.Log("tick-" + (++ticks)); }
            void OnDisable() => Debug.Log("disable-" + name);
            void OnDestroy() => Debug.Log("destroy-" + name);
        }
        """);
    var compiled = GameCompiler.Compile([script]);
    if (compiled.Assembly == null) throw new Exception(string.Join("\n",compiled.Issues.Select(e=>e.Message)));
    using var library = new ScriptLibrary(compiled.Assembly!);
    string Make(string name, float camera)
    {
        var scene = World.Create(false);
        scene.Name = name;
        scene.Objects[0].Position = new(camera,0,4);
        var node = new GameObject(name);
        node.Add(new ScriptComponent { ClassName = "Level" });
        scene.Objects.Add(node);
        if (name == "A")
        {
            var keeper = new GameObject("Keep");
            keeper.Add(new ScriptComponent { ClassName = "Level" });
            scene.Objects.Add(keeper);
            var child = new GameObject("Child");
            scene.Objects.Add(child);
            scene.Reparent(child,keeper);
        }
        if (name == "B")
        {
            File.WriteAllBytes(Path.Combine(assets.FullName,"audio.wav"), [0,1]);
            node.Add(new AudioSourceComponent { File="Assets/audio.wav" });
        }
        if (name == "C") node.Add(new PickupComponent { Points=3 });
        string file = Path.Combine(levels.FullName,name + ".cgs");
        SceneFile.Save(scene,file);
        return file;
    }
    string launch = Make("A",1);
    Make("B",2);
    Make("C",3);
    var editor = assets.CreateSubdirectory("Editor");
    File.WriteAllBytes(Path.Combine(editor.FullName,"Ignore.cgs"),[1]);
    var resources = assets.CreateSubdirectory("Resources").FullName;
    File.WriteAllText(Path.Combine(resources,"data.asset"),"{\"type\":\"Game.Ability\",\"fields\":{\"power\":2}}");
    File.WriteAllText(Path.Combine(resources,"raw.asset"),"%YAML 1.1");
    File.WriteAllText(Path.Combine(resources,"other.asset"),"{\"type\":42,\"fields\":[]}");
    var current = SceneFile.Load(launch);
    Check(ProjectSettings.Load(root) == new ProjectSettings() && ProjectSettings.Load(null) == new ProjectSettings() &&
        !Directory.Exists(Path.Combine(root,"ProjectSettings")) && ProjectSettings.ResolveScene(null,"",current) == current,
        "legacy projects and loose scenes use defaults without writing files");
    Check(ProjectSettings.Scenes(root).SequenceEqual(["Assets/Levels/A.cgs","Assets/Levels/B.cgs","Assets/Levels/C.cgs"]),
        "start scene choices match the runtime catalog");
    var settings = new ProjectSettings
    {
        ProductName="场景测试", CompanyName="淬光", Version="2.0-beta", StartScene="Assets/Levels/B.cgs",
        Width=1280, Height=720, Fullscreen=true, Resizable=false, FrameRate=30, Shadows=false, RenderHeight=720
    };
    settings.Save(root);
    Check(ProjectSettings.Load(root) == settings && ProjectSettings.ResolveScene(root,settings.StartScene,current).Name == "B" &&
        current.Name == "A","settings round-trip and independent startup scene selection");
    Check(Rejected(() => (settings with { Width=0 }).Save(root)) &&
        Rejected(() => (settings with { FrameRate=15 }).Save(root)) &&
        Rejected(() => (settings with { StartScene="Assets/Editor/Ignore.cgs" }).Save(root)) &&
        Rejected(() => ProjectSettings.ResolveScene(root,launch,current)) &&
        Rejected(() => ProjectSettings.ResolveScene(root,"Assets/Levels/../Levels/A.cgs",current)) &&
        ProjectSettings.Load(root) == settings,"invalid settings and non-catalog scenes leave saved defaults intact");
    string second = Path.Combine(root,settings.StartScene);
    File.Move(second,second+".moved");
    Check(ProjectSettings.Load(root) == settings && Rejected(() => settings.Save(root)) &&
        Rejected(() => ProjectSettings.ResolveScene(root,settings.StartScene,current)),
        "a moved startup scene can be corrected without silently changing the build");
    File.Move(second+".moved",second);
    string target = GameBuilder.WriteGame(Path.Combine(root,"Build"),current,Environment.ProcessPath!,compiled.Assembly,root);
    Check(ProjectSettings.Load(target) == settings with { StartScene="" } && ProjectSettings.Load(root) == settings &&
        File.ReadAllText(Path.Combine(target,"Game.scene")) == "Assets/Levels/A.cgs",
        "player receives window and graphics settings while the selected snapshot overrides the project default");
    Check(File.Exists(Path.Combine(target,"Assets","Levels","C.cgs")) &&
        File.Exists(Path.Combine(target,"Assets","audio.wav")) && File.Exists(Path.Combine(target,"Assets","Resources","data.asset")) &&
        !File.Exists(Path.Combine(target,"Assets","Resources","raw.asset")) && !File.Exists(Path.Combine(target,"Assets","Resources","other.asset")) &&
        !File.Exists(Path.Combine(target,"Assets","Editor","Ignore.cgs")) && !File.Exists(Path.Combine(target,"Assets","Level.cs")),
        "export scenes, secondary audio and Resource assets without editor data or source");
    using (var play = new PlaySession(SceneFile.Load(Path.Combine(target,"Game.cgs")).Clone()))
    {
        play.Start(library,target);
        Check(U.Application.productName == settings.ProductName && U.Application.companyName == settings.CompanyName &&
            U.Application.version == settings.Version,"scripts can read exported player identity");
        void TickUntil(Func<bool> ready)
        {
            for(int i=0; i<3000 && !ready(); ++i) { play.Step(.02f); Thread.Sleep(1); }
            Check(ready(),"operation completed");
        }
        Check(SM.sceneCountInBuildSettings == 3 && SM.GetActiveScene().path == "Assets/Levels/A.cgs" &&
            log.IndexOf("loaded-A") >= 0 && log.IndexOf("loaded-A") < log.IndexOf("start-A"),"startup path and lifecycle");
        var old = SM.GetActiveScene();
        var keeper = U.GameObject.Find("Keep")!;
        var child = U.GameObject.Find("Child")!;
        var victim = U.GameObject.Find("A")!;
        int changes=0, callbacks=0;
        play.SceneChanged += () => changes++;
        SM.sceneUnloaded += scene => log.Add("unloaded-" + scene.name);
        SM.activeSceneChanged += (previous,next) => log.Add(previous.name + ">" + next.name);
        var op = SM.LoadSceneAsync("Assets/Levels/B.unity");
        op.allowSceneActivation = false;
        op.completed += _ => callbacks++;
        TickUntil(() => op.progress >= .9f);
        play.Step(.02f);
        Check(!op.isDone && SM.GetActiveScene() == old && victim,"activation barrier");
        op.allowSceneActivation = true;
        TickUntil(() => op.isDone);
        Check(op.error == null && op.progress == 1 && callbacks == 1 && changes == 1 && SM.GetActiveScene().name=="B" &&
            !old.isLoaded && keeper && child && !victim && play.Find("A") == null, "replace and persist complete object tree");
        Check(log.Contains("disable-A") && log.Contains("destroy-A") && log.Contains("unloaded-A") && log.Contains("A>B") &&
            log.IndexOf("enable-B") < log.IndexOf("loaded-B") && log.IndexOf("loaded-B") < log.IndexOf("start-B") &&
            log.Count(s=>s=="awake-Keep")==1 && log.Contains("tick-2"),"script callbacks and persistent instance continuity");

        SM.LoadScene("C",Mode.Additive);
        play.Step(.02f);
        var c = SM.GetSceneByName("C");
        Check(SM.sceneCount == 2 && c.isLoaded && SM.GetActiveScene().name == "B" && play.Goal==3 &&
            c.GetRootGameObjects().Any(o => o.name=="C") && U.GameObject.Find("C")!.scene==c &&
            SM.SetActiveScene(c) && play.Scene.Objects.Single(o=>o.Source==World.Camera).Position.X==3, "additive ownership and active camera");
        var unload = SM.UnloadSceneAsync(c);
        play.Step(.02f);
        Check(unload.isDone && !c.IsValid() && SM.sceneCount==1 && SM.GetActiveScene().name=="B" && play.Find("C")==null && play.Goal==0 &&
            play.Scene.Objects.Single(o=>o.Source==World.Camera).Position.X==2, "unload active additive scene");
        List<float> progress = [];
        bool done=false, failed=false;
        bool stale=false;
        ABMrg.LoadSceneAsync("A",call:()=>stale=true);
        play.Step(.02f);
        var gate = new TaskCompletionSource();
        ABMrg.SceneLoading = _ => gate.Task;
        ABMrg.SceneLoaded = name => log.Add("ab-" + name);
        ABMrg.SceneLoadingFinished = name => log.Add("finish-" + name);
        ABMrg.LoadSceneAsync("C",progress.Add,()=>done=true,_=>failed=true);
        play.Step(.02f);
        Check(!done && progress.SequenceEqual(new[]{0f}),"framework async gate");
        gate.SetResult();
        TickUntil(()=>done || failed);
        Check(done && !stale && !failed && !log.Contains("B>A") && progress[0] == 0 && progress[^1] == 1 && progress.Contains(.9f) &&
            log.IndexOf("initialized") > log.LastIndexOf("start-C") && log.Contains("ab-C") && log.Contains("finish-C"),
            "ABMrg progress and initialization after Start");
        ABMrg.LoadSceneAsync("../outside",failure:_=>failed=true);
        play.Step(.02f);
        Check(failed && SM.GetActiveScene().name=="C","bad path leaves current scene untouched");
        File.WriteAllBytes(Path.Combine(target,"Assets","Levels","B.cgs"),[1,2,3]);
        var bad = SM.LoadSceneAsync(1);
        TickUntil(()=>bad.isDone);
        Check(bad.error != null && SM.GetActiveScene().name=="C","decode failure rolls back");
    }
    Check(SM.sceneCount == 0 && !SM.GetActiveScene().IsValid(),"session teardown");
}
catch { Console.WriteLine(string.Join(" | ",log.Take(60))); throw; }
finally { CuiGuang.Debug.Sink = null; temp.Delete(true); }
