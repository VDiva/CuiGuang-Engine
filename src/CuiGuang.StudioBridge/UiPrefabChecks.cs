using System.Text.Json;
using CuiGuang.Core;
using CuiGuang.Editor;
using CuiGuang.Runtime;

namespace CuiGuang.StudioBridge;

static partial class Program
{
    static void CheckUiPrefabs(string folder)
    {
        var doc = new StudioDocument();
        doc.CreateProject(folder);
        var camera = new FlyCamera();
        void Change(string op, object data) => doc.Change(op, JsonSerializer.SerializeToElement(data), camera);
        string assets = Path.Combine(doc.ProjectRoot, "Assets");
        string directory = Path.Combine(assets, "Prefabs");
        string path = Path.Combine(directory, "NewPanel.prefab");
        var (generated, business) = UiPrefabScripts.Output(doc.ProjectRoot, "NewPanel");
        Change("createAsset", new { type = "uiPrefab", directory, name = "NewPanel", id = -1 });
        if (doc.Dirty || doc.CanUndo || !File.Exists(path + ".meta") || !File.Exists(business) ||
            !File.ReadAllText(generated).Contains("TextTitle"))
            throw new InvalidDataException("UI prefab creation, scripts or scene history.");

        Change("instantiate", new { path });
        var root = doc.Object;
        var view = root.Children.Single(o => o.Name == "View");
        if (root.UiClass != "NewPanel" || root.Get<CanvasComponent>() == null || !root.Children.Any(o => o.Name == "Bg") ||
            view.Children.Single(o => o.Name == "Title").Get<HudComponent>()?.Kind != HudKind.Label ||
            view.Children.Single(o => o.Name == "Close").Get<HudComponent>()?.Kind != HudKind.Button)
            throw new InvalidDataException("UI prefab marker or template hierarchy.");
        void Apply() => Change("applyPrefab", new { id = doc.Scene.Objects.IndexOf(root), confirmed = true });
        int parent = doc.Scene.Objects.IndexOf(view);
        Change("create", new { shape = "tmpText", parent, initialName = "Title" });
        Change("create", new { shape = "tmpText", parent, initialName = "Caption" });
        int caption = doc.Selected;
        Apply();
        string bindings = File.ReadAllText(generated);
        if (!bindings.Contains("TextTitle_2") || !bindings.Contains("TextCaption"))
            throw new InvalidDataException("Adding UI controls did not regenerate distinct bindings.");

        File.AppendAllText(business, """

            public partial class NewPanel
            {
                [RuntimeInitializeOnLoadMethod]
                static void ShowPanel() => _ = UiManager.OpenUi<NewPanel>();
                public override void Awake()
                {
                    if (GameObjectTitle.Get<HudComponent>() != TextTitle) throw new Exception("Title binding");
                    TextTitle.Text = "first";
                    TextTitle_2.Text = "second";
                    ButtonClose.Text = "ready";
                }
            }
            """);
        string custom = File.ReadAllText(business);
        Change("rename", new { id = caption, name = "Subtitle" });
        Apply();
        bindings = File.ReadAllText(generated);
        if (bindings.Contains("TextCaption") || !bindings.Contains("TextSubtitle"))
            throw new InvalidDataException("Stale UI bindings after rename.");
        Change("delete", new { id = caption });
        Apply();
        if (File.ReadAllText(generated).Contains("TextSubtitle") || File.ReadAllText(business) != custom)
            throw new InvalidDataException("UI removal failed or overwrote user code.");
        File.SetLastWriteTimeUtc(generated, DateTime.UtcNow.AddMinutes(-1));
        var stamp = File.GetLastWriteTimeUtc(generated);
        if (UiPrefabScripts.Sync(doc.ProjectRoot) != 0 || File.GetLastWriteTimeUtc(generated) != stamp ||
            File.ReadAllText(business) != custom)
            throw new InvalidDataException("Unchanged UI prefab rewrote its scripts.");

        // External saves and directory moves arrive through the same debounced watcher used by Studio.
        var updated = new TaskCompletionSource();
        using (var watcher = new LinkedAssetWatcher(doc.ProjectRoot, (paths, structural, _) =>
        {
            try
            {
                if (LinkedAssetWatcher.SyncUiChanges(doc.ProjectRoot, paths, structural) > 0)
                    updated.TrySetResult();
            }
            catch (Exception ex) { updated.TrySetException(ex); }
        }))
        {
            var moved = Path.Combine(assets, "界面");
            Directory.Move(directory, moved);
            path = Path.Combine(moved, "NewPanel.prefab");
            updated.Task.WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult();
            updated = new TaskCompletionSource();
            var prefab = PrefabAsset.Load(new ProjectAsset("", path, false, 0, 0));
            SceneObjectFactory.Create(prefab.Tree, "toggle", prefab.Root).Name = "选 项!";
            PrefabAsset.Save(prefab.Tree, prefab.Root, path);
            updated.Task.WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult();
        }
        if (!File.ReadAllText(generated).Contains("Toggle选项") || File.ReadAllText(business) != custom)
            throw new InvalidDataException("External edits did not update the UI script.");
        Console.WriteLine("PASS UI prefab external save, directory move and automatic regeneration");

        var result = GameCompiler.Compile(RuntimeAssets.GameScripts(doc.ProjectRoot));
        if (result.Assembly == null) throw new InvalidDataException(string.Join(" / ", result.Issues.Select(i => i.Message)));
        using var scripts = new ScriptLibrary(result.Assembly);
        using var game = new PlaySession(StudioDocument.Blank());
        game.Start(scripts, doc.ProjectRoot);
        long deadline = Environment.TickCount64 + 5000;
        while (game.Find("Close") == null)
        {
            if (Environment.TickCount64 >= deadline) throw new TimeoutException("UiManager failed to open NewPanel.");
            game.Step(.01f);
            Thread.Sleep(1);
        }
        var titles = game.Scene.Objects.Where(o => o.Name == "Title").Select(o => o.Get<HudComponent>()?.Text);
        if (!titles.SequenceEqual(["first", "second"]) || game.Find("Close")?.Get<HudComponent>()?.Text != "ready")
            throw new InvalidDataException("Generated bindings were not available in Awake or aliased duplicate names.");
        Console.WriteLine("PASS UI prefab creation, automatic bindings, preserved scripts and UiManager Awake");
    }
}
