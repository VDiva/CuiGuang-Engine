using CuiGuang;
using CuiGuang.Core;
using CuiGuang.Runtime;

static class UiManagerChecks
{
    sealed class Shell : UiActor { }

    [UiMode(UiLayer.Normal, "Assets/Bag.cgui", AutoDestroyDelaySeconds = .15f)]
    sealed class Bag : UiActor
    {
        public int Starts, Opens, Closes, Destroys;
        public string? Data;
        public override void Start() => Starts++;
        public override void Open(object[] objects)
        {
            Opens++;
            Data = objects.FirstOrDefault() as string;
            gameObject.Get<HudComponent>()!.Text = Data ?? "";
        }
        public override void OnClose() => Closes++;
        public override void OnDestroy() => Destroys++;
    }

    [UiMode(UiLayer.Normal, "Bag", Permanent = true)]
    sealed class Home : UiActor { }

    [UiMode(UiLayer.Popup, "Bag", Modal = true, AutoDestroyDelaySeconds = 0)]
    sealed class Confirm : UiActor { }

    [UiMode(UiLayer.Control, "Bag")]
    sealed class Overlay : UiActor { }

    [UiMode(UiLayer.Popup, "Bag")]
    sealed class Failed : UiActor
    {
        public override void Open(object[] objects) => throw new InvalidOperationException("bad UI");
    }

    sealed class Missing : UiActor { }

    [UiMode(UiLayer.Normal, "Bag", AutoDestroyDelaySeconds = 0)]
    sealed class Reopen : UiActor
    {
        public bool Again = true;
        public override void OnClose()
        {
            if (Again) _ = UiManager.OpenUi<Reopen>();
            Again = false;
        }
    }

    static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException(label);
    }

    public static void Run(string temp)
    {
        var db = ProjectDatabase.Create(Path.Combine(temp, "UiManager"));
        string FileIn(string name) => Path.Combine(db.AssetRoot, name);
        new HudAsset([new HudComponent { Kind = HudKind.Button, Text = "背包" }]).Save(FileIn("Bag.cgui"));
        var tree = new Scene();
        var shell = new GameObject("Shell");
        shell.Add(new RectTransformComponent());
        shell.Add(new CanvasComponent());
        var camera = new GameObject("UICamera");
        camera.Add(new CameraComponent());
        tree.Objects.AddRange([shell, camera]);
        Check(tree.Reparent(camera, shell, false), "root prefab setup");
        PrefabAsset.Save(tree, shell, FileIn("Shell.prefab"));
        SceneFile.Save(World.Create(true), FileIn("Next.cgs"));
        db.Refresh();
        var scene = World.Create(true);
        using var game = new PlaySession(scene);
        game.Start(projectRoot: db.Root);
        int baseline = scene.Objects.Count;
        void Pump(Task task)
        {
            long deadline = Environment.TickCount64 + 5000;
            while (!task.IsCompleted)
            {
                if (Environment.TickCount64 >= deadline) throw new TimeoutException("UI request");
                game.Step(0);
                Thread.Sleep(1);
            }
            task.GetAwaiter().GetResult();
        }
        T Open<T>() where T : UiActor
        {
            var task = UiManager.OpenUi<T>();
            Pump(task);
            return task.Result ?? throw new InvalidOperationException(typeof(T).Name);
        }

        var pauses = new List<bool>();
        var opened = new List<string>();
        UiManager.OnGameplayPauseChanged += pauses.Add;
        UiManager.OnUiOpened += opened.Add;
        var ready = UiManager.InitAsync(new Shell());
        var first = UiManager.OpenUi<Bag>(["first"]);
        var second = UiManager.OpenUi<Bag>(["second"]);
        Pump(Task.WhenAll(ready, first, second));
        var bag = first.Result!;
        Check(bag == second.Result && bag is { Starts: 1, Opens: 1, Data: "first" } &&
            UiManager.GetUi<Bag>() == bag && UiManager.IsShowUi<Bag>(), "coalesce by type, first arguments win");
        Check(UiManager.Root is { Persistent: true } && UiManager.GetCamera()?.Name == "UICamera" &&
            bag.gameObject.Parent == UiManager.GetTransform(UiLayer.Normal).Owner &&
            bag.gameObject.Parent.Parent == UiManager.Root, "custom UI root, child camera and layer");
        Check(Resources.Load<HudAsset>("Bag")!.Elements[0].Text == "背包" && !game.Paused &&
            UiManager.IsCanPlay() && UiManager.IsCanPlay(bag) && opened.SequenceEqual(["Bag"]), "template isolation and events");

        var home = Open<Home>();
        Check(!UiManager.IsCanPlay() && !UiManager.IsCanPlay(bag), "two normal windows");
        Check(UiManager.OpenUi(bag.GetIndex(), ["latest"]).Result == bag && bag.Data == "latest" &&
            UiManager.GetLayer(bag.gameObject) > UiManager.GetLayer(home.gameObject), "reopen by index raises cached window");
        UiManager.Back();
        Check(!UiManager.IsShowUi<Bag>() && UiManager.IsOpenUi<Bag>() && bag.Closes == 1 &&
            UiManager.IsShowUi<Home>() && pauses.SequenceEqual([true]), "back hides most recently opened");
        UiManager.HideUi(typeof(Home));
        game.Paused = true;
        game.Step(.1f);
        Check(Open<Bag>() == bag, "reopen while paused");
        game.Step(.1f);
        Check(bag.Opens == 3 && bag.Starts == 1 && UiManager.IsShowUi<Bag>(), "reopen cancels expiry");
        UiManager.HideUi(bag.Index);
        game.Step(.16f);
        Check(!scene.Objects.Contains(bag.gameObject) && !UiManager.IsOpenUi<Bag>() && bag.Destroys == 1 && bag.Closes == 2 &&
            UiManager.OpenUi(bag.Index).Result == null && pauses.SequenceEqual([true, false, true, false]), "unscaled expiry, close once");
        Check(UiManager.GetUi<Home>() == home && !UiManager.IsShowUi<Home>(), "permanent window stays cached");
        game.Paused = false;

        var cancel = UiManager.OpenUi<Bag>();
        UiManager.HideUi<Bag>();
        var retry = UiManager.OpenUi<Bag>();
        Pump(retry);
        Check(cancel.Result == null && retry.Result != null && retry.Result != bag, "cancel pending, retry safely");
        var confirm = Open<Confirm>();
        Check(!UiInput.Allows(retry.Result!.gameObject, false) && UiInput.Allows(confirm.gameObject),
            "modal blocks lower keyboard navigation");
        confirm.CloseUi();
        Check(!UiManager.IsOpenUi<Confirm>() && UiInput.Allows(retry.Result.gameObject), "immediate expiry");
        var queued = UiManager.OpenUi<Overlay>();
        SceneManager.LoadScene("Next");
        game.Step(0);
        Check(queued.Result == null && !UiManager.IsShowUi<Bag>() && !UiManager.IsOpenUi<Overlay>(), "scene cancels pending opens");
        UiManager.DefaultAutoDestroyDelaySeconds = -1;
        var overlay = Open<Overlay>();
        UiManager.HideAllUi();
        game.Step(70);
        Check(UiManager.GetUi<Overlay>() == overlay && UiManager.GetUi<Home>() == home, "disable global expiry");
        UiManager.RemoveAllUi(unloadMemory: true);
        Check(!UiManager.IsOpenUi<Home>() && !UiManager.IsOpenUi<Overlay>() && Resources.CachedCount == 1,
            "release shared HUD template without flushing root or other assets");

        int count = scene.Objects.Count;
        var failed = UiManager.OpenUi<Failed>();
        var missing = UiManager.OpenUi<Missing>();
        Pump(Task.WhenAll(failed, missing));
        Check(failed.Result == null && missing.Result == null && scene.Objects.Count == count &&
            !UiManager.IsOpenUi<Failed>(), "failed opens leave no orphan window");
        var reopened = Open<Reopen>();
        UiManager.HideUi<Reopen>();
        Check(UiManager.GetUi<Reopen>() == reopened && UiManager.IsShowUi<Reopen>(),
            "OnClose can reopen without the old hide destroying the new activation");
        UiManager.HideUi<Reopen>();
        Check(!UiManager.IsOpenUi<Reopen>(), "ordinary close after reentry");
        var old = Open<Bag>();
        var layer = old.gameObject.Parent!;
        Check(scene.RemoveTree(layer) && !UiManager.IsOpenUi<Bag>(), "drop stale window after external removal");
        var replacement = Open<Bag>();
        Check(replacement != old && replacement.gameObject.Parent != layer &&
            scene.Objects.Contains(replacement.gameObject.Parent!), "rebuild deleted layer");
        var nextRoot = UiManager.InitAsync(new Shell());
        Pump(nextRoot);
        Check(!UiManager.IsOpenUi<Bag>() && !scene.Objects.Contains(replacement.gameObject) &&
            scene.Objects.Count(o => o.Name == "Shell") == 1, "replace custom root and release its previous tree");
        string? message = null;
        UiManager.TipsHandler = text => { message = text; return Task.CompletedTask; };
        UiManager.ShowTips("拾取成功").GetAwaiter().GetResult();
        var pending = UiManager.OpenUi<Bag>();
        game.Dispose();
        Check(message == "拾取成功" && pending.Result == null && scene.Objects.Count == baseline &&
            UiManager.TipsHandler == null && UiManager.Root == null && UiManager.DefaultAutoDestroyDelaySeconds == 60,
            "session clears requests, root, handlers and defaults");
        Console.WriteLine("PASS  UI root / singleton / stack / pause / timers / invalidation / failures / cleanup");
    }
}
