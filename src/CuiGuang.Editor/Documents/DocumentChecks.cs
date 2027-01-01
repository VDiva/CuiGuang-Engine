using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

partial class Studio
{
    static ProjectDatabase CreateMaterialProject()
    {
        var db = ProjectDatabase.Create(Path.GetFullPath($"work/check/Material-{Guid.NewGuid():N}"));
        string path = Path.Combine(db.AssetRoot, "金属 & 涂层.cgmat");
        var surface = MaterialAsset.Create();
        surface.Save(path);
        db.Refresh();
        var id = db.At(path)!.Id;
        new MaterialInstanceAsset { ParentId = id }.Save(Path.Combine(db.AssetRoot, "涂层实例.cgmi"));
        var world = World.CreateEditorScene();
        var block = World.Primitive("立方体");
        surface.Apply(block, id);
        world.Objects.Add(block);
        SceneFile.Save(world, Path.Combine(db.AssetRoot, "测试场景.cgs"));
        db.Refresh();
        return db;
    }

    static StartupAsset CreateMaterialCheck()
    {
        var db = CreateMaterialProject();
        string[] launch = [db.ProjectFile, "--edit-asset", db.Items.Single(i => i.Extension == ".cgmat").Path];
        if (TryForwardMaterial(launch)) throw new InvalidOperationException("测试项目重复。");
        return RequestedAsset(launch)!;
    }

    async Task CheckAssetHost()
    {
        var db = project!;
        var file = db.Items.Single(a => a.Extension == ".cgmat");
        var instance = db.Items.Single(a => a.Extension == ".cgmi");
        void Request(string path) => OpenHostedAsset(System.Text.Json.JsonSerializer.Serialize(new { path }));
        if (IsVisible || !AssetHostConnected || loadedScene != null || sceneRenderer != null || timer.IsRunning)
            throw new InvalidOperationException("预热时不应显示窗口、启动渲染或加载场景。");
        try { Request(db.ProjectFile); throw new InvalidOperationException("不应接受 Assets 之外的文件。"); }
        catch (IOException) { }
        Request(file.Path);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var first = activePage!;
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        WindowState = WindowState.Minimized;
        Request(file.Path);
        if (WindowState == WindowState.Minimized || !IsVisible || activePage != first || documents.Count != 1)
            throw new InvalidOperationException("重复打开资源应还原并激活原窗口。");
        Close();
        if (IsVisible || timer.IsRunning || documentTimer.IsEnabled || projectBackups.IsEnabled || closingWorkspace)
            throw new InvalidOperationException("关闭后应隐藏并暂停工作台。");
        Request(file.Path);
        if (activePage != first || !first.Frame.IsVisible || new System.Windows.Interop.WindowInteropHelper(this).Handle != hwnd)
            throw new InvalidOperationException("重新打开资源未复用窗口或标签。");
        ((GraphPanel)first.Page.Content).ReplaceGraph(GraphPanel.Patina());
        Request(instance.Path);
        Request(file.Path);
        if (activePage != first || documents.Count != 2 || !first.Page.Dirty())
            throw new InvalidOperationException("切换资源时丢失了编辑中的草稿。");
        Close(); // --check simulates declining to save.
        Request(file.Path);
        if (activePage == first || activePage!.Page.Dirty() || loadedScene != null || sceneRenderer != null)
            throw new InvalidOperationException("放弃的草稿不应被复用，也不应提前加载场景。");
        Close();
        var sheet = Path.Combine(db.AssetRoot, "资源 表.csv");
        CreateSheetAsset(sheet);
        Request(sheet);
        if (activePage?.Asset?.Path != sheet || documents.Count != 3 || loadedScene != null || sceneRenderer != null)
            throw new InvalidOperationException("工作台应在同一窗口打开新资源并延迟加载场景。");
        var window = Path.Combine(db.AssetRoot, "PanelCheck.prefab");
        UiPrefabScripts.Create(db.Root,window);
        Request(window);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        if (activePage?.Page.Content.Tag is not UiPrefabDesigner designer || loadedScene != null)
            throw new InvalidOperationException("UI 预制体应在独立画布打开。");
        designer.Exercise();
        UpdateLayout();
        var snapshot = new System.Windows.Media.Imaging.RenderTargetBitmap((int)ActualWidth, (int)ActualHeight, 96, 96, PixelFormats.Pbgra32);
        snapshot.Render(this);
        WritePng(snapshot,Path.GetFullPath("work/check/ui-designer.png"));
        if (!SaveDocument(activePage) || !File.ReadAllText(UiPrefabScripts.Output(db.Root,"PanelCheck").Code).Contains("DemoToggle"))
            throw new InvalidOperationException("界面设计器保存或自动绑定失败。");
        UiPrefabDesigner.VerifySaved(PrefabAsset.Load(project!.At(window)!));
        string character = Path.Combine(db.AssetRoot, "星灯.cgrig2d");
        CreateAssetFile(character);
        Request(character);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var tab = activePage!;
        var initial = tab.Page;
        if (initial.Content is not PlayViewport { Child: RigEditor } || initial.Dirty())
            throw new InvalidOperationException("2D 骨骼角色未在工作台内打开。");
        Rig2D.Blank().Save(character);
        SyncProject(false);
        if (tab.Page == initial || tab.Page.Dirty() || !SaveDocument(tab) || Rig2D.Load(character).Bones.Count != 1)
            throw new InvalidOperationException("工作台未同步外部骨骼修改。");
        assetHostProject = null;
    }

    async Task CheckMaterialStartup()
    {
        var db = project!;
        var material = activePage!;
        var instance = db.Items.Single(a => a.Extension == ".cgmi");
        var file = material.Asset!;
        if (material.Page.Content is not GraphPanel graph || !material.Frame.IsVisible)
            throw new InvalidOperationException("材质页未显示。");
        graph.ReplaceGraph(GraphPanel.Patina());
        Task<bool> Forward(ProjectAsset item) =>
            Task.Run(() => TryForwardMaterial([db.ProjectFile, "--edit-asset", item.Path]));
        if (!await Forward(instance) || activePage?.Asset != instance || !await Forward(file)
            || activePage != material || documents.Count != 2 || !material.Page.Dirty())
            throw new InvalidOperationException("复用窗口时未保留材质草稿。");
        if (loadedScene != null || sceneRenderer != null || tiles.Children.Count != 0)
            throw new InvalidOperationException("材质启动时提前创建了场景或浏览器。");
        if (!SaveDocument(material) || !dirty || activePage != material || sceneRenderer != null ||
            loadedScene?.Objects.Single(o => o.MaterialId == file.Id).MaterialSlots[0].Orm == null)
            throw new InvalidOperationException("保存材质没有更新原场景的关联对象。");
        ToggleDrawer();
        if (!tiles.Children.OfType<Button>().Any(b => b.Tag is ProjectAsset a && a.Id == file.Id))
            throw new InvalidOperationException("首次展开内容浏览器没有显示材质。");
        ActivatePage(null);
        UpdateLayout();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        if (!desktop.IsVisible || sceneRenderer == null || !scene.Objects.Contains(selected) || !dirty)
            throw new InvalidOperationException("切回场景后丢失关联修改或未恢复视口。");
    }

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
        var expected = assetKinds.Append(uiPrefab).Select(k => k.Extension);
        if (ModelStudioAvailable) expected = expected.Append(".fbx");
        Require(options.Select(m => m.InputGestureText).Order().SequenceEqual(expected.Order()), "Missing creation menu entries");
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
        Trace("create and sync UI prefab");
        var panel = CreateFromTemplate(folder, "NewPanel", uiPrefab);
        var ui = PrefabAsset.Load(panel);
        var (bindings, logic) = UiPrefabScripts.Output(db.Root, "NewPanel");
        Require(CurrentFolder == folder && currentTile?.Tag is ProjectAsset tileAsset && tileAsset.Id == panel.Id,
            "New UI prefab was not selected");
        Require(ui.Root.UiClass == "NewPanel" && scriptIndex.Any(a => a.Path == bindings) && scriptIndex.Any(a => a.Path == logic),
            "Missing UI prefab scripts");
        File.AppendAllText(logic, "// preserve manual edits");
        ui.Tree.Objects.Single(o => o.Name == "Title").Name = "InventoryTitle";
        PrefabAsset.Save(ui.Tree, ui.Root, panel.Path);
        SyncProject(false);
        Require(File.ReadAllText(bindings).Contains("GameObjectInventoryTitle") && File.ReadAllText(logic).EndsWith("manual edits"),
            "External UI prefab edit did not update bindings or overwrote game code");
        UseResource(db.Find(panel.Id)!);
        Require(activePage?.Asset?.Id == panel.Id && SaveDocument(activePage) && PrefabAsset.Load(panel).Root.UiClass == "NewPanel",
            "UI prefab editing lost its class");
        ClosePage(activePage!, false);
        var files = new Dictionary<string,ProjectAsset>();
        foreach (var kind in assetKinds)
        {
            Trace("create " + kind.Extension);
            files[kind.Extension] = CreateFromTemplate(folder, kind.Extension == ".cs" ? "PlayerController" : kind.Label,
                kind, kind.Extension == ".cgmi" ? files[".cgmat"] : null);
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
            if (file.Extension is ".cgmat" or ".cgmi" or ".cgbp" or ".cgstate" or ".cgui" or ".cgfx" or ".cgplay" or ".prefab" or ".cs" or ".cgworld" or ".xlsx" or ".cg2d")
                await Capture("asset-" + file.Extension[1..]);
            Require(doc.Writable, "Read-only new resource " + file.Name);
            Require(!doc.Page.Dirty(), "Opened dirty " + file.Name);
            if (doc.Page.Content is GraphPanel material)
            {
                material.ReplaceGraph(GraphPanel.Patina());
                Require(doc.Page.Dirty(), "Apply multi-channel preset");
                await Capture("patina");
                doc.Page.Undo!();
                Require(!doc.Page.Dirty(), "Undo multi-channel preset");
                material.ReplaceGraph(GraphPanel.GlazedBricks());
                await Capture("glazed-bricks");
                doc.Page.Undo!();
                Require(!doc.Page.Dirty(), "Undo masked material preset");
            }
            if (doc.Page.Content is PlayViewport { Child: ContentControl { Content: PlayKit.Effects.EffectsPanel effect } })
            {
                effect.ShowPreset(6);
                Require(doc.Page.Dirty(), "Apply motion module preset");
                await Capture("helix");
                doc.Page.Undo!();
                Require(!doc.Page.Dirty(), "Undo motion module preset");
                effect.ShowPreset(7);
                await Capture("fountain");
                doc.Page.Undo!();
                Require(!doc.Page.Dirty(), "Undo fountain preset");
            }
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
