using CuiGuang;
using CuiGuang.Core;

static class TweenChecks
{
    static void Check(bool result, string message)
    {
        if (!result) throw new Exception(message);
    }

    static bool Near(float a, float b) => Math.Abs(a - b) < 1e-4f;

    internal static void Run(List<string> logs)
    {
        foreach (var ease in Enum.GetValues<Ease>())
        {
            Check(Easing.Evaluate(ease, 0) == 0 && Easing.Evaluate(ease, 1) == 1, "ease endpoints " + ease);
            for (int i = 1; i < 100; i++)
                Check(float.IsFinite(Easing.Evaluate(ease, i / 100f)), "ease domain " + ease);
        }
        Check(Easing.Evaluate(Ease.OutBack, .6f) > 1 && Near(Easing.Evaluate(Ease.OutQuad, .5f), .75f),
            "overshoot and default quadratic easing");
        Timing();
        Sequences();
        Controls(logs);
        Console.WriteLine("PASS  tween timing / easing / sequences / controls / callback isolation");
    }

    static void Timing()
    {
        using var play = new PlaySession(new Scene());
        play.Start();
        float x = 0, y = 0;
        var trace = new List<string>();
        var tween = DOTween.To(() => x, v => x = v, 4f, .1f).SetRelative().SetDelay(.05f)
            .SetLoops(2, LoopType.Yoyo).SetAutoKill(false).OnStart(() => trace.Add("start"))
            .OnStepComplete(() => trace.Add("step")).OnComplete(() => trace.Add("done"));
        var curve = new AnimationCurve();
        curve.Put(new(0, 0, CurveMode.Linear));
        curve.Put(new(.5f, .3f));
        curve.Put(new(1, 1));
        DOTween.To(() => y, v => y = v, 10f, .2f).SetUpdate(true).SetEase(curve);
        play.Paused = true;
        play.Step(.1f);
        Check(Near(y, 3) && trace.Count == 0, "independent time while paused");
        play.Paused = false;
        Time.timeScale = 0;
        play.Step(.1f);
        Check(y == 10 && trace.Count == 0, "independent time at zero time scale");
        Time.timeScale = .5f;
        play.Step(.05f);
        x = 8;
        play.Step(.05f);
        Check(x == 8 && trace.SequenceEqual(["start"]), "delay uses scaled time and late start value");
        Time.timeScale = 1;
        play.Step(.05f);
        Check(Near(x, 11), "relative quadratic tween");
        play.Step(.1f);
        Check(Near(x, 11) && trace.SequenceEqual(["start", "step"]), "carry excess time through yoyo");
        play.Step(.05f);
        Check(x == 8 && trace.SequenceEqual(["start", "step", "step", "done"]) &&
              tween.IsComplete() && tween.IsActive() && !tween.IsPlaying(), "finish retained tween");
        tween.Restart();
        play.Step(.1f);
        Check(Near(x, 11) && tween.IsPlaying(), "restart replays delay");
        tween.Rewind();
        Check(x == 8 && !tween.IsPlaying(), "rewind to captured value");
        tween.Kill(true);
        Check(tween.IsComplete() && !tween.IsActive() && DOTween.TotalActiveTweens() == 0, "forced completion");
    }

    static void Sequences()
    {
        using var play = new PlaySession(new Scene());
        play.Start();
        float x = 0, y = 0;
        var trace = new List<string>();
        Tweener Move(float end) => DOTween.To(() => x, v => x = v, end, .02f).SetEase(Ease.Linear);
        var first = Move(10).OnComplete(() => trace.Add("first"));
        var chain = DOTween.Sequence().Append(first)
            .Join(DOTween.To(() => y, v => y = v, 5, .04f).SetEase(Ease.Linear))
            .AppendInterval(.01f)
            .AppendCallback(() => { trace.Add("gap"); x = 12; })
            .Append(DOTween.Sequence().Append(Move(20).SetDelay(.01f)))
            .InsertCallback(.02f, () => trace.Add(Near(x, 10) && Near(y, 2.5f) ? "middle" : "wrong"))
            .OnComplete(() => trace.Add("end"));
        Check(Near(chain.Duration(), .08f) && DOTween.TotalActiveTweens() == 1, "only advance the parent clock");
        play.Step(.07f);
        Check(Near(x, 16) && Near(y, 5) && trace.SequenceEqual(["first", "middle", "gap"]), "ordered boundary sampling");
        play.Step(.01f);
        Check(x == 20 && trace.Last() == "end" && !first.IsActive() && !chain.IsActive(), "nested sequence finish");

        x = 0;
        var repeat = DOTween.Sequence().Append(Move(3)).Append(Move(6)).SetLoops(2, LoopType.Yoyo);
        play.Step(.05f);
        Check(Near(x, 4.5f), "reverse visits last clip first");
        play.Step(.03f);
        Check(x == 0 && repeat.IsComplete(), "sequence yoyo rewind");
        int laps = 0;
        DOTween.Sequence().Append(Move(3)).AppendCallback(() => laps++).Append(Move(6)).SetLoops(-1);
        play.Step(.09f);
        Check(laps == 2 && Near(x, 1.5f), "multiple sequence loops in a single frame");
        DOTween.KillAll();
        Check(DOTween.TotalActiveTweens() == 0, "kill infinite loop");
        int marks = 0;
        DOTween.Sequence().AppendInterval(.1f).AppendInterval(.2f).AppendCallback(() => marks++)
            .InsertCallback(.3f, () => marks++).Complete();
        Check(marks == 2, "near-coincident final callbacks both fire");
        x = 0;
        List<float> readings = [];
        DOTween.Sequence().Append(Move(10)).InsertCallback(.01f, () => readings.Add(x))
            .SetLoops(2, LoopType.Yoyo).Complete();
        Check(readings.SequenceEqual([5f, 5f]), "markers observe sampled values in both directions");
    }

    static void Controls(List<string> logs)
    {
        var actor = new GameObject("actor");
        var transform = new Transform(actor);
        using var play = new PlaySession(new Scene { Objects = { actor } });
        play.Start();
        var group = DOTween.Sequence().Append(transform.DOMoveX(2, .1f)).SetId("move");
        Check(new Transform(actor).DOPause() == 1 && !group.IsPlaying(), "wrapper-independent sequence controls");
        Check(DOTween.Play("move") == 1 && DOTween.IsTweening(actor), "target and id lookup");
        int kills = 0;
        group.OnKill(() => kills++);
        play.Step(.05f);
        play.Scene.RemoveObject(actor);
        play.Step(.05f);
        Check(kills == 1 && !group.IsComplete() && Near(actor.Position.X, 1.5f), "removed child cancels the group");

        logs.Clear();
        float value = 0;
        var bad = DOTween.To(() => 0f, _ => throw new Exception("bad setter"), 1, .1f);
        Tween? sibling = null;
        DOTween.Sequence().AppendCallback(() =>
        {
            sibling!.Kill();
            DOTween.To(() => value, v => value = v, 5, 0);
        });
        sibling = DOTween.To(() => value, v => value = v, 9, .1f);
        play.Step(.1f);
        Check(!bad.IsActive() && logs.Any(l => l.Contains("bad setter")) && value == 0 &&
            DOTween.TotalActiveTweens() == 1, "failure isolation and callback mutations");
        play.Step(.01f);
        Check(value == 5 && DOTween.TotalActiveTweens() == 0, "callback-created work waits for next tick");
        var cancelled = DOTween.To(() => value, v => value = v, 10, .1f);
        cancelled.OnUpdate(() => cancelled.Kill());
        play.Step(.1f);
        Check(!cancelled.IsActive() && !cancelled.IsComplete(), "cancel on final update does not signal completion");

        Tween? reentrant = null;
        reentrant = DOTween.To(() => value, v => { value = v; reentrant!.Restart(); }, 20, .1f);
        play.Step(.05f);
        reentrant.Rewind();
        Check(value == 10 && !reentrant.IsPlaying(), "rewind is safe if a change handler also requests restart");
    }
}
