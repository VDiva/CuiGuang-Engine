using CuiGuang;
using CuiGuang.Core;

static class UiTransitionChecks
{
    [UiMode(UiLayer.Popup, "Assets/Dialog.prefab")]
    public sealed class Dialog : UiActor
    {
        public int Closes;
        public override void OnClose() => Closes++;
    }

    [UiMode(UiLayer.Popup, "Assets/Plain.cgui")]
    public sealed class Plain : UiActor { }

    static void Check(bool valid, string label)
    {
        if (!valid) throw new InvalidOperationException(label);
    }

    public static void Run(string temp)
    {
        string root = Path.Combine(temp, "UiAnimation");
        string assets = Directory.CreateDirectory(Path.Combine(root, "Assets")).FullName;
        var tree = new Scene();
        var panel = new GameObject("Dialog");
        var bg = new GameObject("Bg");
        var view = new GameObject("View") { Scale = new(2, 3, 4) };
        bg.Add(new UiControllerComponent { Kind = UiControllerKind.CanvasGroup, Alpha = .6f });
        view.Add(new UiControllerComponent { Kind = UiControllerKind.CanvasGroup, Alpha = .8f });
        tree.Objects.AddRange([panel, bg, view]);
        Check(tree.Reparent(bg, panel, false) && tree.Reparent(view, panel, false), "Dialog hierarchy");
        PrefabAsset.Save(tree, panel, Path.Combine(assets, "Dialog.prefab"));
        new HudAsset([new HudComponent()]).Save(Path.Combine(assets, "Plain.cgui"));

        using var game = new PlaySession(new Scene());
        game.Start(projectRoot: root);
        T Open<T>() where T : UiActor
        {
            var task = UiManager.OpenUi<T>();
            long deadline = Environment.TickCount64 + 5000;
            while (!task.IsCompleted)
            {
                if (Environment.TickCount64 >= deadline) throw new TimeoutException(typeof(T).Name);
                game.Step(0);
                Thread.Sleep(1);
            }
            return task.GetAwaiter().GetResult() ?? throw new InvalidOperationException(typeof(T).Name);
        }

        Time.timeScale = 0;
        try
        {
            var dialog = Open<Dialog>();
            var body = dialog.gameObject.Children.Single(o => o.Name == "View");
            var content = body.Get<UiControllerComponent>()!;
            var backdrop = dialog.gameObject.Children.Single(o => o.Name == "Bg").Get<UiControllerComponent>()!;
            Check(Math.Abs(body.Scale.X - 1.8f) < .001f && body.Scale.Z == 4 && content.Alpha == 0 &&
                backdrop.Alpha == 0, "Initial dialog pose");
            game.Step(.12f);
            Check(body.Scale.X > 2 && content.Alpha is > .7f and < .8f && backdrop.Alpha is > .5f and < .6f,
                "Unscaled overshoot and independent fade durations");
            game.Step(.12f);
            Check(body.Scale == view.Scale && content.Alpha == .8f && backdrop.Alpha == .6f, "Restore authored pose");
            dialog.CloseUi();
            game.Step(.07f);
            Check(UiManager.IsShowUi<Dialog>() && body.Scale.X is > 1.9f and < 2 && content.Alpha < .2f,
                "Keep dialog visible during exit");
            Check(Open<Dialog>() == dialog, "Reopening uses the same instance");
            game.Step(.23f);
            Check(UiManager.IsShowUi<Dialog>() && dialog.Closes == 0, "Reopening cancels stale completion");
            dialog.CloseUi();
            dialog.CloseUi();
            game.Step(.15f);
            Check(!UiManager.IsShowUi<Dialog>() && dialog.Closes == 1 && body.Scale == view.Scale &&
                content.Alpha == .8f && backdrop.Alpha == .6f, "Close once and reset the cached instance");
            Open<Plain>().CloseUi();
            Check(!UiManager.IsShowUi<Plain>(), "No Bg or View closes immediately");
        }
        finally { Time.timeScale = 1; }
        Console.WriteLine("PASS  UI transitions, unscaled timing, re-open and immediate close");
    }
}
