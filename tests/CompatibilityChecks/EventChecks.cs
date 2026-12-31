using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using CuiGuang;
using CuiGuang.Core;
using CuiGuang.Editor;

static class EventChecks
{
    static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason);
    }

    public static void Run(string folder, List<string> logs)
    {
        string file = Path.Combine(folder, "ClickController.cs");
        File.WriteAllText(file, """
            public class ClickController : Behaviour
            {
                [Serialize] HudComponent action;
                float speed = 1;
                void Update() => transform.Translate(Vector3.UnitX * speed * Time.deltaTime);
                void OnEnable() => action.Clicked += Clicked;
                void OnDisable() => action.Clicked -= Clicked;
                void Clicked() => Debug.Log("controller");
                void Start()
                {
                    // These intentionally stay subscribed to exercise cleanup on hot reload.
                    action.Clicked += Other;
                    Input.CursorLockChanged += OnLock;
                    SceneManager.sceneLoaded += (scene, mode) => Debug.Log(scene.name);
                    PlaySession.Current.SceneChanged += () => Debug.Log("changed");
                    GetComponent<VideoPlayerComponent>().OnPrepared += Other;
                    DOTween.To(() => speed, value => speed = value, 2f, 10f).Pause().OnKill(Other);
                }
                static void OnLock(bool locked) => Debug.Log("lock");
                public void Other() => Debug.Log("other");
            }
            """);
        var compiled = GameCompiler.Compile([file]);
        Check(compiled.Assembly != null && compiled.Symbols is {Length:>0}, string.Join("\n", compiled.Issues.Select(i => i.Message)));
        var scene = new Scene();
        var owner = new GameObject("UI");
        var hud = owner.Add(new HudComponent { Kind = HudKind.Button, Click = GameAction.AddScore });
        var actor = new GameObject("Controller");
        actor.Add(new VideoPlayerComponent());
        actor.Add(new ScriptComponent { ClassName = "ClickController", Fields = new() { ["action"] = ScriptLibrary.Reference(hud) } });
        scene.Objects.AddRange([actor, owner]);
        logs.Clear();
        int host = 0;
        hud.Clicked += () => host++;
        using var play = new PlaySession(scene);
        var weak = TestReload(play,compiled,owner,hud,actor,logs);
        for (int i=0;i<12 && weak.IsAlive;i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
        Check(!weak.IsAlive, "old script assembly still reachable after hot reload");
        Check(play.ClickHud(owner,hud) && host==4 && play.Score==4 && logs.Count==5, "host callback preserved and script callbacks released");
        Input.CursorLocked = true;
        Check(logs.Count==5,"cursor callbacks survived unload");
        Input.CursorLocked = false;
        var trace = new List<string>();
        Action second = () => trace.Add("second");
        bool nested = false;
        void First()
        {
            trace.Add("first");
            if (nested) return;
            nested = true;
            hud.Clicked -= second;
            hud.Clicked += () => trace.Add("added");
            play.ClickHud(owner,hud);
        }
        hud.Clicked += First;
        hud.Clicked += second;
        play.ClickHud(owner,hud);
        Check(trace.SequenceEqual(["first","first","added","second"]), "event snapshots during nested callbacks");
        var edit = (HudComponent)UiWidgets.Create("InputField")!;
        var toggle = (HudComponent)UiWidgets.Create("Toggle")!;
        var slider = (HudComponent)UiWidgets.Create("Slider")!;
        owner.Add(edit); owner.Add(toggle); owner.Add(slider);
        edit.Widget!.CharacterLimit = 3;
        slider.Widget!.Max = 10;
        slider.Widget.WholeNumbers = true;
        float value = 0;
        bool active = false;
        string? ended = null;
        edit.EditEnded += text=>ended=text;
        slider.SliderChanged += x=>value=x;
        toggle.ToggleChanged += x=>active=x;
        Check(UiInput.Activate(play,owner,edit),"keyboard focus");
        UiInput.TextInput = "字😀x";
        play.Step(.016f);
        Check(edit.Text=="字😀","committed input and surrogate pair limit");
        UiInput.TextInput = "\b甲";
        play.Step(.016f);
        Check(UiInput.Activate(play,owner,toggle) && active && ended=="字甲","toggle and focus loss");
        Check(UiInput.Activate(play,owner,slider,.67f) && value==7,"slider change");
        Console.WriteLine("PASS  click, nested dispatch, native controls, focused text, hot reload and collectible assembly release");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference TestReload(PlaySession play, GameCompiler.Result compiled, GameObject owner, HudComponent hud,
        GameObject actor, List<string> logs)
    {
        using var library = new ScriptLibrary(compiled.Assembly!,compiled.Symbols);
        play.Start(library);
        Check(play.Scripts.EcsStats.MotionComponents == 1, "Missing motion field reader before reload");
        var script = actor.GetComponent<Behaviour>()!;
        var weak = new WeakReference(AssemblyLoadContext.GetLoadContext(script.GetType().Assembly)!);
        Check(play.ClickHud(owner,hud) && play.Score==1 && logs.SequenceEqual(["controller","other"]), "HUD action and click");
        hud.Interactable = false;
        Check(!play.ClickHud(owner,hud), "non-interactable button");
        hud.Interactable = true;
        hud.Enabled = false;
        Check(!play.ClickHud(owner,hud), "disabled button");
        hud.Enabled = true;
        owner.Enabled = false;
        Check(!play.ClickHud(owner,hud), "inactive button");
        owner.Enabled = true;
        actor.Enabled = false;
        play.Step(.02f);
        Check(play.ClickHud(owner,hud) && logs.SequenceEqual(["controller","other","other"]), "unsubscribe on disable");
        actor.Enabled = true;
        play.Step(.02f);
        Check(play.ClickHud(owner,hud) && logs.SequenceEqual(["controller","other","other","other","controller"]), "resubscribe on enable");
        Check(DOTween.TotalActiveTweens() == 1, "paused script tween missing before reload");
        play.Scripts.Bind(play.Scene,null);
        Check(DOTween.TotalActiveTweens() == 0 && logs.Count == 5, "reload must release old tweens silently");
        return weak;
    }
}
