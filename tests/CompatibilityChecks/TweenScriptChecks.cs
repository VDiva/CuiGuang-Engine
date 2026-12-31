using CuiGuang;
using CuiGuang.Core;
using CuiGuang.Editor;

static class TweenScriptChecks
{
    internal static void Run(string folder, List<string> logs)
    {
        string file = Path.Combine(folder, "TweenProbe.cs");
        File.WriteAllText(file, """
            public class TweenProbe : Behaviour
            {
                float value;
                IEnumerator Start()
                {
                    transform.DOMoveX(99f, 1f).Pause().OnKill(() => Debug.Log("paused"));
                    DOTween.To(() => value, x => value = x, 1f, .1f).SetLink(gameObject)
                        .SetDelay(1f).OnKill(() => Debug.Log("delayed"));
                    Tween move = transform.DOMoveX(4f, .1f).SetEase(Ease.Linear)
                        .OnComplete(() => Debug.Log("complete"));
                    yield return move.WaitForCompletion();
                    Debug.Log("resume-" + transform.position.X);
                    Destroy(gameObject);
                }
                void Update() => Debug.Log("update-" + transform.position.X);
                void LateUpdate() => Debug.Log("late-" + transform.position.X);
            }
            """);
        var compiled = GameCompiler.Compile([file]);
        if (compiled.Assembly == null) throw new Exception(string.Join("\n", compiled.Issues.Select(i => i.Message)));
        using var library = new ScriptLibrary(compiled.Assembly);
        var actor = new GameObject("probe");
        actor.Add(new ScriptComponent { ClassName = "TweenProbe" });
        using var play = new PlaySession(new Scene { Objects = { actor } });
        logs.Clear();
        play.Start(library);
        play.Step(.05f);
        if (!logs.SequenceEqual(["update-0", "late-2"]) || DOTween.TotalActiveTweens() != 3)
            throw new Exception("Tween step must run between Update and LateUpdate");
        logs.Clear();
        play.Step(.05f);
        if (!logs.Take(4).SequenceEqual(["update-2", "complete", "resume-4", "late-4"]))
            throw new Exception("WaitForCompletion must resume before LateUpdate on the completion frame");
        if (play.Scene.Objects.Contains(actor) || DOTween.TotalActiveTweens() != 0 ||
            !logs.Skip(4).Order().SequenceEqual(["delayed", "paused"]))
            throw new Exception("Destroy must kill delayed and paused tweens at the end of the same frame");
        Console.WriteLine("PASS  tween script imports / frame order / coroutine / linked destruction");
    }
}
