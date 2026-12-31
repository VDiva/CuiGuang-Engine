using CuiGuang.Core;
using CuiGuang.Editor;
using UnityEngine.Events;
using U = UnityEngine;

static class EventChecks
{
    static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason);
    }

    public static void Run(string folder, List<string> logs)
    {
        var signal = new UnityEvent();
        List<string> trace = [];
        bool nested = false;
        UnityAction second = () => trace.Add("second");
        void First()
        {
            trace.Add("first");
            if (nested) return;
            nested = true;
            signal.RemoveListener(second);
            signal.AddListener(() => trace.Add("added"));
            signal.Invoke();
        }
        signal.AddListener(First);
        signal.AddListener(second);
        signal.AddListener(second);
        signal.Invoke();
        Check(trace.SequenceEqual(new[] { "first", "first", "added", "second" }), "event snapshots and duplicate subscription");

        int total = 0;
        var one = new UnityEvent<int>();
        var two = new UnityEvent<string,int>();
        var three = new UnityEvent<int,int,int>();
        var four = new UnityEvent<string,int,bool,float>();
        one.AddListener(x => { total += x; one.RemoveAllListeners(); });
        one.AddListener(x => total += x * 2);
        one.Invoke(2);
        one.Invoke(2);
        two.AddListener((s, n) => total += s.Length * n);
        two.Invoke("AB", 5);
        three.AddListener((a, b, c) => total += a * b + c);
        three.Invoke(2, 4, 1);
        UnityAction<string,int,bool,float> listener = (s, n, ok, factor) =>
            total += ok ? (int)(s.Length * n * factor) : 0;
        four.AddListener(listener);
        four.Invoke("ABC", 5, true, 2);
        four.RemoveListener(listener);
        four.Invoke("ABC", 5, true, 2);
        Check(total == 55, "typed UnityEvents 1 through 4");

        string file = Path.Combine(folder, "ClickController.cs");
        File.WriteAllText(file, """
            using UnityEngine;
            using UnityEngine.Events;
            using UnityEngine.UI;
            public class ClickController : MonoBehaviour
            {
                [SerializeField] Button action;
                void OnEnable() => action.onClick.AddListener(Clicked);
                void OnDisable() => action.onClick.RemoveListener(Clicked);
                void Clicked() => Debug.Log("controller");
                public void Other() => Debug.Log("other");
            }
            """);
        var compiled = GameCompiler.Compile([file]);
        Check(compiled.Assembly != null, string.Join("\n", compiled.Issues.Select(i => i.Message)));
        using var library = new ScriptLibrary(compiled.Assembly!);
        var scene = new Scene();
        var owner = new GameObject("UI");
        var hud = owner.Add(new HudComponent { Kind = HudKind.Button, Click = GameAction.AddScore });
        var actor = new GameObject("Controller");
        actor.Add(new ScriptComponent { ClassName = "ClickController", Fields = new() { ["action"] = ScriptLibrary.Reference(hud) } });
        scene.Objects.AddRange([actor, owner]);
        logs.Clear();
        using var play = new PlaySession(scene);
        play.Start(library);
        var button = U.GameObject.Wrap(owner).GetComponent<U.UI.Button>()!;
        var script = U.GameObject.Wrap(actor).GetComponent<U.MonoBehaviour>()!;
        Check(play.ClickHud(owner, hud) && play.Score == 1 && logs.SequenceEqual(new[] { "controller" }), "HUD action and click");
        button.interactable = false;
        Check(!play.ClickHud(owner, hud), "non-interactable button");
        button.interactable = true;
        button.enabled = false;
        Check(!play.ClickHud(owner, hud), "disabled button");
        button.enabled = true;
        button.gameObject.SetActive(false);
        Check(!play.ClickHud(owner, hud), "inactive button");
        button.gameObject.SetActive(true);
        script.enabled = false;
        Check(play.ClickHud(owner, hud) && play.Score == 2 && logs.Count == 1, "unsubscribe on disable");
        script.enabled = true;
        button.onClick.AddListener((UnityAction)Delegate.CreateDelegate(typeof(UnityAction), script, "Other"));
        Check(play.ClickHud(owner, hud) && logs.SequenceEqual(new[] { "controller", "controller", "other" }), "resubscribe on enable");
        U.Object.Destroy(script);
        play.Step(.02f);
        Check(play.ClickHud(owner, hud) && play.Score == 4 && logs.Count == 3, "skip destroyed callback targets");
        var dynamicButton = new U.GameObject("Runtime").AddComponent<U.UI.Button>();
        dynamicButton.onClick.AddListener(() => logs.Add("runtime"));
        Check(play.ClickHud(dynamicButton.gameObject.Raw, dynamicButton.gameObject.Raw.Get<HudComponent>()!)
            && logs.Last() == "runtime", "dynamic button route");
        Console.WriteLine("PASS  UnityEvents 0..4 / edit during dispatch / Button click / disable and destroy");
    }
}
