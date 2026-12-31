using CuiGuang;
using CuiGuang.Core;

// These three project types run inside the reloadable ScriptLibrary. Keep their
// traces on the prefab so the host can inspect them even after script teardown.
public sealed class UiProbePlugin : IGamePlugin
{
    public void OnLoad(Scene scene) { }
    public void OnFrame(float dt)
    {
        if (Input.GetKeyDown("B")) _ = UiManager.OpenUi<UiProbePanel>();
        if (Input.GetKeyDown("R")) _ = UiManager.OpenUi<UiSelfClosingPanel>();
    }
    public void OnUnload() { }
}

[UiMode(UiLayer.Popup, "Assets/SelfClosing.prefab")]
public sealed class UiSelfClosingPanel : UiActor { }

public sealed class UiCloseOnStart : Behaviour
{
    void Start() => UiManager.RemoveUi<UiSelfClosingPanel>();
}

[UiMode(UiLayer.Normal, "Assets/Panel.prefab")]
public sealed class UiProbePanel : UiActor
{
    HudComponent trace = null!;
    public override void Start()
    {
        trace = gameObject.Get<HudComponent>()!;
        trace.Text += "start ";
    }
    public override void Open(object[] objects) => trace.Text += "open ";
    public override void OnClose() => trace.Text += "close ";
    public override void OnDestroy() => trace.Text += "destroy";
}

public sealed class UiProbeChild : Behaviour
{
    HudComponent Trace => gameObject.Get<HudComponent>()!;
    void Awake() => Trace.Text += "awake ";
    void OnEnable() => Trace.Text += "enable ";
    void Start() => Trace.Text += "start ";
    void Update() => gameObject.Position += System.Numerics.Vector3.UnitX;
    void OnDisable() => Trace.Text += "disable ";
    void OnDestroy() => Trace.Text += "destroy";
}

static class UiScriptChecks
{
    static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException(label);
    }

    public static void Run(string temp)
    {
        var db = ProjectDatabase.Create(Path.Combine(temp, "UiScripts"));
        var tree = new Scene();
        var panel = new GameObject("Panel");
        var child = new GameObject("PanelChild");
        panel.Add(new HudComponent { Text = "" });
        child.Add(new HudComponent { Text = "" });
        child.Add(new ScriptComponent { ClassName = nameof(UiProbeChild) });
        tree.Objects.AddRange([panel, child]);
        Check(tree.Reparent(child, panel, false), "UI prefab fixture");
        PrefabAsset.Save(tree, panel, Path.Combine(db.AssetRoot, "Panel.prefab"));
        panel.Add(new ScriptComponent { ClassName = nameof(UiCloseOnStart) });
        PrefabAsset.Save(tree, panel, Path.Combine(db.AssetRoot, "SelfClosing.prefab"));
        SceneFile.Save(World.Create(false), Path.Combine(db.AssetRoot, "Next.cgs"));
        db.Refresh();

        var bytes = File.ReadAllBytes(typeof(UiScriptChecks).Assembly.Location);
        using var scripts = new ScriptLibrary(bytes);
        using var reload = new ScriptLibrary(bytes);
        using var game = new PlaySession(World.Create(false));
        game.Start(scripts, db.Root);

        GameObject Open()
        {
            Input.Sample(["B"], default, []);
            game.Step(.01f);
            Input.Sample([], default, []);
            long deadline = Environment.TickCount64 + 5000;
            while (game.Find("PanelChild")?.ActiveInHierarchy != true)
            {
                if (Environment.TickCount64 >= deadline) throw new TimeoutException("UI prefab did not open");
                game.Step(.01f);
                Thread.Sleep(1);
            }
            game.Step(.01f);
            return game.Scene.Objects.Single(o => o.Name == "PanelChild");
        }

        var first = Open();
        var root = first.Parent!;
        var actorTrace = root.Get<HudComponent>()!;
        var childTrace = first.Get<HudComponent>()!;
        Check(actorTrace.Text == "start open " && childTrace.Text == "awake enable start " &&
            first.Position.X > 0, "UI prefab did not attach and start its child script");

        SceneManager.LoadScene("Next");
        game.Step(.01f);
        Check(SceneManager.GetActiveScene().name == "Next" && game.Find("PanelChild") == first &&
            !first.ActiveInHierarchy && actorTrace.Text == "start open close " &&
            childTrace.Text == "awake enable start disable ", "Scene change must hide and retain the UI tree");
        var frozen = first.Position;
        game.Step(.01f);
        Check(first.Position == frozen, "Hidden child script continued updating");
        Check(Open() == first && first.Parent == root && first.Position.X > frozen.X &&
            actorTrace.Text == "start open close open " && childTrace.Text == "awake enable start disable enable ",
            "Reopening must resume the same child script without a second Awake or Start");

        game.Scripts.Bind(game.Scene, reload);
        Check(!game.Scene.Objects.Contains(root) && game.Find("PanelChild") == null &&
            actorTrace.Text == "start open close open close destroy" &&
            childTrace.Text == "awake enable start disable enable disable destroy",
            "Hot reload must destroy the old panel and child script exactly once");
        var second = Open();
        Check(second != first && second.Parent != root && second.Position.X > 0 &&
            second.Get<HudComponent>()!.Text == "awake enable start " &&
            second.Parent!.Get<HudComponent>()!.Text == "start open ", "Reloaded UI must create a fresh prefab");
        bool opened = false;
        UiManager.OnUiOpened += name => opened |= name == nameof(UiSelfClosingPanel);
        Input.Sample(["R"], default, []);
        game.Step(0);
        Input.Sample([], default, []);
        long deadline = Environment.TickCount64 + 5000;
        while (!opened && Environment.TickCount64 < deadline)
        {
            game.Step(.01f);
            Thread.Sleep(1);
        }
        Check(opened && game.Scene.Objects.Single(o => o.Name == "PanelChild") == second,
            "Removing a prefab from its first Start must skip detached child scripts");
        Console.WriteLine("PASS  UI prefab child scripts / scene hide and reopen / script reload");
    }
}
