using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

partial class Studio
{
    async Task CheckDocuments(string dir)
    {
        void Require(bool ok, string reason)
        {
            if (!ok) throw new InvalidOperationException(reason);
        }
        void Trace(string message) => File.AppendAllText(Path.Combine(dir, "documents.log"), message + Environment.NewLine);
        async Task Capture(string name)
        {
            UpdateLayout();
            await Task.Delay(100);
            UpdateLayout();
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)ActualWidth, (int)ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(this); WritePng(bitmap, Path.Combine(dir, name + ".png"));
        }
        SwitchProject(Path.Combine(dir, "AssetsCheck" + Guid.NewGuid().ToString("N")[..5]), true);
        var db = project!;
        string folder = db.Folder("资源演练");
        BrowseFolder(folder);
        var popup = projectBody.ContextMenu;
        var menu = (MenuItem)popup.Items[0];
        var options = menu.Items.OfType<MenuItem>().SelectMany(m => m.HasItems ? m.Items.OfType<MenuItem>() : new[] { m }).ToList();
        Require(options.Select(m => m.InputGestureText).Order().SequenceEqual(assetKinds.Select(k => k.Extension).Order()), "Missing creation menu entries");
        popup.PlacementTarget = projectBody;
        popup.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
        popup.IsOpen = true; popup.UpdateLayout();
        await Task.Delay(80);
        menu.IsSubmenuOpen = true;
        await Task.Delay(250);
        var submenu = (System.Windows.Controls.Primitives.Popup)menu.Template.FindName("PART_Popup", menu);
        Trace($"menu {popup.IsOpen}/{menu.IsLoaded}/{menu.IsSubmenuOpen}/{submenu.IsOpen}  item {options[0].IsVisible}/{options[0].ActualWidth}");
        Require(submenu.IsOpen && options[0].IsVisible && options[0].ActualWidth > 0, "Creation submenu did not render");
        var group = menu.Items.OfType<MenuItem>().First(m => m.HasItems);
        group.IsSubmenuOpen = true;
        await Task.Delay(100);
        Require(((MenuItem)group.Items[0]).IsVisible, "Nested category did not render");
        popup.IsOpen = false;
        var files = new Dictionary<string,ProjectAsset>();
        foreach (var kind in assetKinds)
        {
            Trace("create " + kind.Extension);
            files[kind.Extension] = CreateResourceFile(folder, kind.Extension == ".cs" ? "PlayerController" : kind.Label,
                kind.Extension, p => CreateAsset(kind, p, kind.Extension == ".cgmi" ? files[".cgmat"] : null));
        }
        UseResource(files[".cgs"]);
        CreateShape("立方体");
        var actor = selected;
        OpenBuiltinModel(primitives[0]);
        Require(activePage?.Place != null, "Built-in model preview");
        ClosePages(documents, false);
        OpenBuiltinMaterial(palette[0]);
        Require(activePage?.Extension == ".cgmat" && !activePage.Page.Dirty(), "Built-in material copy");
        ClosePages(documents, false);
        OpenProfiler(); Require(activePage == profiler && profiler != null, "Profiler tab"); ClosePages(documents, false);
        BrowseFolder(folder);
        foreach (var kind in assetKinds.Where(k => k.Extension != ".cgs"))
        {
            var file = files[kind.Extension];
            Trace("open " + file.Name);
            var before = scene.Objects.Count;
            var tile = tiles.Children.OfType<Button>().First(b => b.Tag is ProjectAsset a && a.Id == file.Id);
            tile.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = Control.MouseDoubleClickEvent });
            Require(activePage?.Asset?.Id == file.Id, "Double click " + file.Name);
            var doc = activePage!;
            UseResource(file);
            Require(doc == activePage && documents.Count == 1 && before == scene.Objects.Count && actor == selected, "Open mutated scene or duplicated " + file.Name);
            UpdateLayout();
            if (file.Extension is ".cgmat" or ".cgbp" or ".cgui" or ".cgfx" or ".cgplay" or ".prefab" or ".cs" or ".cgworld" or ".xlsx" or ".cg2d")
                await Capture("asset-" + file.Extension[1..]);
            Require(doc.Writable, "Read-only new resource " + file.Name);
            Require(!doc.Page.Dirty(), "Opened dirty " + file.Name);
            Trace("save " + file.Name);
            Require(SaveDocument(doc) && !doc.Page.Dirty(), "Save " + file.Name);
            ClosePage(doc, false);
            file = files[kind.Extension] = db.Find(file.Id)!;
            UseResource(file); UpdateLayout(); ClosePage(activePage!, false);
            Require(desktop.IsVisible && activePage == null, "Scene restore");
        }
        Trace("split and dock");
        var script = files[".cs"];
        UseResource(script);
        File.AppendAllText(script.Path, "// changed externally");
        bool conflict = false;
        try { FileForUpdate(activePage!); }
        catch (IOException) { conflict = true; }
        Require(conflict && File.ReadAllText(script.Path).EndsWith("externally"), "Unprotected external file change");
        ClosePages(documents, false);
        UseResource(files[".cgbp"]); var first = activePage!;
        UseResource(files[".cgmat"]); var second = activePage!;
        SplitPage(first); Require(partner == first && activePage == second, "Split");
        ToggleDrawer(); await Capture("split");
        Require(drawerBody.Child == panels[Pane.Project].Body, "Missing drawer");
        FloatPage(first); Require(first.Floating != null, "Undock");
        FloatPage(first); Require(activePage == first && first.Floating == null, "Redock");
        var moved = db.Move(files[".cgbp"], folder, "重命名蓝图.cgbp"); SyncProject();
        Require(SaveDocument(first) && first.Asset!.Path == moved.Path, "Move/save by GUID");
        files[".cgbp"] = first.Asset!;
        UseResource(files[".cgtimeline"]); await Capture("timeline-drawer");
        ClosePages(documents, false);
        Require(drawerBody.Child == null && desktop.IsVisible, "Drawer release");
        Trace("links");
        foreach (var kind in assetKinds.Where(k => k.Place && k.Extension is not (".cs" or ".cganim" or ".cgworld" or ".prefab")))
        {
            Trace("apply " + kind.Label);
            var file = files[kind.Extension];
            ApplyToScene(file, actor);
            Require(ReferencesAsset(actor, file), "Missing reference " + file.Name);
        }
        UseResource(files[".cgmat"]); Require(SaveDocument(activePage!), "Parent material refresh");
        ClosePages(documents, false);
        OpenLogicGraph(actor);
        Require(activePage?.Asset?.Id == moved.Id, "Expected linked blueprint tab");
        ClosePages(documents, false);
        var testScene = Path.Combine(dir, "links.cgs");
        SceneFile.Save(scene, testScene);
        var disk = SceneFile.Load(testScene);
        Require(disk.Objects.Any(o => o.AssetLinks.Count >= 8 && ReferencesAsset(o, moved)), "Lost links in scene");
        ApplyToScene(files[".prefab"], actor);
        Require(selected != actor && selected.PrefabId == files[".prefab"].Id, "Spawn prefab");
        OpenTimeline();
        Require(activePage?.Owner == selected, "Inline component editing");
        var extracted = CreateResourceFile(folder, "导出轨道", ".cgtimeline", activePage!.Page.Save);
        Require(TimelineAsset.Load(extracted.Path) != null, "Extract inline timeline");
        ClosePages(documents, false);
        Trace("component self-checks");
        CheckLogicAssets(Path.Combine(dir, "logic"));
        CheckPlayAssets(dir);
        CheckCreativeTools(); CheckWorldTools(); CheckLogicGraph();
        Require(documents.Count == 0 && scene.Objects.Contains(actor), "Scene control state");
        Trace("PASS " + assetKinds.Length + " types");
    }

    async Task CheckAssetSample(string dir)
    {
        var sample = args.Single(a => a.EndsWith(".cgproject", StringComparison.OrdinalIgnoreCase));
        SwitchProject(sample);
        var db = project!;
        if (!assetKinds.All(kind => db.Items.Any(i => i.Extension == kind.Extension))) throw new InvalidDataException("示例缺少资源。");
        var block = scene.Objects.Single(x => x.AssetLinks.ContainsKey(".cgbp"));
        Select(block); FocusObject();
        var issues = CuiGuang.Runtime.ProjectAudit.Scan(scene, filePath, db.Root, db.Items.ToArray());
        if (issues.Any(row => row.Level == CuiGuang.Runtime.Finding.Error))
            throw new InvalidDataException(string.Join(" / ", issues.Where(row => row.Level == CuiGuang.Runtime.Finding.Error)));
        async Task Capture(string name)
        {
            UpdateLayout();
            await Task.Delay(600);
            var image = new System.Windows.Media.Imaging.RenderTargetBitmap((int)ActualWidth,(int)ActualHeight,96,96,PixelFormats.Pbgra32);
            image.Render(this); WritePng(image,Path.Combine(dir, name + ".png"));
        }
        await Capture("asset-library");
        OpenLogicGraph(block);
        var blueprint = activePage!;
        OpenMaterialGraph();
        ToggleDrawer();
        SplitPage(blueprint);
        await Capture("asset-editors");
        ClosePages(documents);
        File.WriteAllText(Path.Combine(dir, "sample.txt"), $"PASS {assetKinds.Length} types, {issues.Count} findings, no errors");
    }

    // A small working project for the downloadable editor. Generate it in an
    // empty directory so a rebuild never modifies somebody's edited sample.
    void CreateResourceSample(string dir)
    {
        var output = Path.Combine(dir, "AssetStudio");
        SwitchProject(output, true);
        var db = project!;
        var paths = new Dictionary<string,ProjectAsset>();
        var names = new Dictionary<string,string>
        {
            [".cs"] = "MoveActor", [".cgmat"] = "01 棋盘格", [".cgmi"] = "02 湖蓝色实例",
            [".cgbp"] = "03 按键加分", [".cgui"] = "04 计分界面", [".cgtimeline"] = "05 镜头轨道",
            [".cgfx"] = "06 粒子发射器", [".prefab"] = "07 方块预制体", [".cg2d"] = "08 星灯群岛",
            [".cgworld"] = "09 山谷草图"
        };
        foreach (var kind in assetKinds.Where(k => k.Extension != ".cgs"))
        {
            var ext = kind.Extension;
            string folder = names.ContainsKey(ext) && ext != ".cs" ? db.AssetRoot : db.Folder(ext == ".cs" ? "Scripts" : kind.Group);
            var file = db.Destination(folder, names.GetValueOrDefault(ext, kind.Label) + ext);
            if (ext == ".cgmi")
                new MaterialInstanceAsset { ParentId = paths[".cgmat"].Id, Tint = new(.36f,.86f,1,1), Metallic = .65f }.Save(file);
            else CreateAsset(kind, file);
            db.Refresh();
            paths[ext] = db.At(file)!;
        }
        var block = World.Primitive("立方体"); block.Name = "棋盘格方块";
        var ball = World.Primitive("球体"); ball.Name = "湖蓝色材质球";
        block.Position = new(-1.25f, .7f, 0); ball.Position = new(1.25f, .7f, 0);
        scene.Objects.AddRange([block, ball]);
        ApplyLinked(paths[".cgmat"], block); ApplyLinked(paths[".cgmi"], ball);
        ApplyLinked(paths[".cgbp"], block);
        ApplyLinked(paths[".cgui"], block);
        ApplyLinked(paths[".cgfx"], ball);
        SceneFile.Save(scene, filePath!);
        var saved = SceneFile.Load(filePath!);
        if (saved.Objects.Count(o => o.AssetLinks.Count > 0) != 2 || !paths.Values.All(x => File.Exists(x.Path)))
            throw new InvalidOperationException("资源示例验证失败");
    }
}
