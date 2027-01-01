using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using CuiGuang.Core;
using Microsoft.Win32;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

partial class Studio
{
    ProjectDatabase? project;
    RenderPipelineAsset? renderPipeline;
    PhysicsLayers physicsLayers = new();
    string? ProjectRoot => project?.Root;
    string ProjectSceneDirectory => project == null ? "" : Path.Combine(project.AssetRoot, "Scenes");
    string RecentFile => Path.Combine(Path.GetDirectoryName(LayoutFile)!, "projects.json");
    readonly List<string> recentProjects = [];
    readonly DispatcherTimer projectUpdates = new() { Interval = TimeSpan.FromMilliseconds(420) };
    readonly DispatcherTimer projectBackups = new();
    EditorPreferences preferences = new();
    FileSystemWatcher? projectWatcher;
    bool tablesChanged;
    HashSet<ProjectAsset>? prefabIndex;
    ProjectAsset[] scriptIndex = [];
    string? activeSceneId;
    Scene? lastBackupEdit;
    bool writingBackup;

    sealed record StartupAsset(ProjectDatabase Project, ProjectAsset Item, ProjectAsset? AnimationSource)
    {
        public bool IsMaterial => Item.Extension is ".cgmat" or ".cgmi";
    }

    static StartupAsset? RequestedAsset(string[] args)
    {
        if (!args.Contains("--edit-asset")) return null;
        var options = args.Where(a => a is not ("--check" or "--warp")).ToArray();
        if (options is not [var manifest, "--edit-asset", var path, .. var extra]
            || extra is not ([] or ["--animation-source", _])
            || !manifest.EndsWith(".cgproject", StringComparison.OrdinalIgnoreCase) || !Path.IsPathFullyQualified(path))
            throw new ArgumentException("请使用 项目.cgproject --edit-asset 资源绝对路径。");
        // Resolve against the project's index, which excludes symlinks, sidecars and
        // temporary files. Never open an arbitrary file supplied by a second process.
        var db = ProjectDatabase.Open(manifest);
        if (db.At(path) is not { IsFolder: false } item)
            throw new InvalidDataException("请选择当前项目 Assets 下已识别的资源文件。");
        var source = extra.Length == 2 && item.Extension == ".cgstate" ? db.Find(extra[1]) : null;
        return new(db, item, source is { Extension: ".glb" or ".gltf" or ".cganim" } ? source : null);
    }

    void ProjectStartup(StartupAsset? requested)
    {
        if (args.Contains("--check"))
        {
            if (assetHostProject != null) OpenAssetProject(assetHostProject);
            else if (requested != null) OpenStartupProject(requested);
            return;
        }
        try
        {
            if (File.Exists(RecentFile))
                recentProjects.AddRange((JsonSerializer.Deserialize<string[]>(File.ReadAllText(RecentFile)) ?? [])
                    .Where(path => !string.IsNullOrWhiteSpace(path)).Distinct(StringComparer.OrdinalIgnoreCase).Take(12));
        }
        catch (Exception ex) { Log("最近项目列表读取失败  ·  " + ex.Message); }
        projectUpdates.Tick += (_, _) =>
        {
            projectUpdates.Stop();
            if (AssetHostConnected && !IsVisible) { assetHostNeedsRefresh = true; return; }
            try { SyncProject(false); }
            catch (Exception ex) { Log("资源扫描失败，可手动刷新  ·  " + ex.Message); }
        };
        projectBackups.Tick += (_, _) =>
        {
            if (!playing && dirty && project != null && (lastBackupEdit == null ||
                !past.TryPeek(out var last) || last.scene != lastBackupEdit)) BackupScene();
        };
        ApplyPreferences(EditorPreferences.Load(), startup: true);
        if (assetHostProject != null) OpenAssetProject(assetHostProject);
        else if (requested != null) OpenStartupProject(requested);
        else if (args.FirstOrDefault(a => a.EndsWith(".cgproject", StringComparison.OrdinalIgnoreCase)) is { } projectPath)
            ProjectAction(() => SwitchProject(projectPath));
    }

    void ApplyPreferences(EditorPreferences next, bool startup = false)
    {
        if (!startup && next == preferences) return;
        if (startup || next.AutoBackup != preferences.AutoBackup || next.BackupSeconds != preferences.BackupSeconds)
        {
            projectBackups.Interval = TimeSpan.FromSeconds(next.BackupSeconds);
            projectBackups.IsEnabled = next.AutoBackup;
        }
        // Keep temporary toolbar overrides when changing unrelated defaults.
        if (startup || next.Grid != preferences.Grid) showGrid = next.Grid;
        if (startup || next.Snap != preferences.Snap) snapEnabled = next.Snap;
        if (startup || next.MoveStep != preferences.MoveStep) gridStep = next.MoveStep;
        if (startup || next.RotateStep != preferences.RotateStep) angleStep = next.RotateStep;
        if (startup || next.ScaleStep != preferences.ScaleStep) scaleStep = next.ScaleStep;
        preferences = next;
        RefreshTransformControls();
        if (loadedScene != null) UpdateToolbar();
    }

    void ProjectShutdown()
    {
        artRetry.Stop();
        referenceGraph?.Shutdown();
        projectUpdates.Stop();
        projectBackups.Stop();
        projectWatcher?.Dispose(); projectWatcher = null;
    }

    void ProjectAction(Action action)
    {
        try { action(); }
        catch (Exception ex) { Report(ex); }
    }

    void SaveRecent()
    {
        if (args.Contains("--check")) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(RecentFile)!);
            var temp = RecentFile + "." + Environment.ProcessId + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(recentProjects.Take(12)));
            File.Move(temp, RecentFile, true);
        }
        catch (Exception ex) { Log("最近项目列表保存失败  ·  " + ex.Message); }
    }

    void WatchProject()
    {
        projectUpdates.Stop();
        ResetArtTracking();
        projectWatcher?.Dispose(); projectWatcher = null;
        if (project == null || args.Contains("--check")) return;
        var db = project;
        var watcher = projectWatcher = new FileSystemWatcher(db.AssetRoot)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName | NotifyFilters.DirectoryName
        };
        void Changed(object sender, FileSystemEventArgs e)
        {
            if (e.FullPath.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) return;
            Dispatcher.BeginInvoke(() =>
            {
                if (projectWatcher != watcher) return;
                if (ProjectTables.InFolder(db.Root, e.FullPath) ||
                    e is RenamedEventArgs moved && ProjectTables.InFolder(db.Root, moved.OldFullPath))
                    tablesChanged = true;
                if (e.FullPath.EndsWith(".meta", StringComparison.OrdinalIgnoreCase))
                    db.InvalidateSidecar(e.FullPath[..^5]);
                else if (e is RenamedEventArgs rename)
                    db.QueueExternalRename(rename.OldFullPath, rename.FullPath);
                projectUpdates.Stop();
                projectUpdates.Start();
            });
        }
        watcher.Created += Changed; watcher.Changed += Changed; watcher.Deleted += Changed; watcher.Renamed += Changed;
        watcher.Error += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (projectWatcher != watcher) return;
            tablesChanged = true;
            prefabIndex = null;
            projectUpdates.Start();
        });
        watcher.EnableRaisingEvents = true;
    }

    void TrackSceneFile()
    {
        activeSceneId = null; lastBackupEdit = null;
        if (project == null || filePath == null) return;
        try
        {
            if (!Path.GetFullPath(filePath).StartsWith(project.AssetRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || project.RefreshFile(filePath) is not { Extension: ".cgs" } entry) return;
            activeSceneId = entry.Id;
            project.RememberScene(filePath);
            RebuildAssets();
        }
        catch (Exception ex) { Log("最近场景记录失败  ·  " + ex.Message); }
    }

    ProjectAsset[] ProjectScripts() => project?.Items.Where(item => !item.IsFolder && item.Extension == ".cs" &&
        Runtime.RuntimeAssets.IsGameScript(project.Root,item.Path))
        .OrderBy(item => item.Path, StringComparer.OrdinalIgnoreCase).ToArray() ?? [];

    void ImportTables(ProjectDatabase db)
    {
        tablesChanged = false;
        try
        {
            int count = ProjectTables.Sync(db.Root);
            if (count > 0) Log($"已更新 {count} 张配置表及 C# 查询代码。");
        }
        catch (Exception ex) { Log("Assets/Xlsx  ·  " + ex.GetBaseException().Message); }
    }

    static HashSet<ProjectAsset> ProjectPrefabs(ProjectDatabase db) =>
        [.. db.Items.Where(item => item.Extension == ".prefab")];

    bool ImportUiPrefabs(ProjectDatabase db)
    {
        try
        {
            int count = UiPrefabScripts.Sync(db.Root);
            if (count > 0) Log($"已更新 {count} 项 UI 预制体代码。");
            return count > 0;
        }
        catch (Exception ex)
        {
            Log("UI 预制体代码同步失败  ·  " + ex.GetBaseException().Message);
            return false;
        }
    }

    void RefreshProject()
    {
        prefabIndex = null;
        SyncProject();
    }

    void SyncProject(bool force = true, string? generatedPrefab = null)
    {
        if (project == null) return;
        if (force || tablesChanged) ImportTables(project);
        bool changed = project.Refresh();
        // Compare the indexed files, including moves of whole folders. Ignore watcher
        // notifications for our own generated scripts and prefab saves already indexed.
        if (generatedPrefab != null && project.At(generatedPrefab) is { } created) prefabIndex?.Add(created);
        var prefabs = ProjectPrefabs(project);
        if ((prefabIndex == null || !prefabIndex.SetEquals(prefabs)) && ImportUiPrefabs(project))
            changed |= project.Refresh();
        prefabIndex = prefabs;
        var scripts = ProjectScripts();
        if (!scripts.SequenceEqual(scriptIndex))
        {
            scriptIndex = scripts;
            ScriptsChanged();
        }
        if (!changed && !force) { SyncExternalArt(); return; }
        if (activeSceneId != null && filePath != null)
        {
            filePath = project.Find(activeSceneId)?.Path;
            loadedScene?.SetDocumentPath(filePath);
            if (filePath == null)
            {
                activeSceneId = null;
                if (loadedScene != null)
                {
                    dirty = true;
                    UpdateToolbar(); Log("当前场景文件已移走，请另存为新场景。");
                }
            }
        }
        if (activeFolder != null && project.Find(activeFolder) == null) activeFolder = null;
        if (resourceCache.Keys.Any(key => key.Extension == ".cgmat" && project.Find(key.Id) != key))
        {
            foreach (var instance in resourceCache.Keys.Where(key => key.Extension == ".cgmi").ToArray())
            {
                resourceCache.Remove(instance);
                thumbnails.Remove(instance);
            }
        }
        foreach (var key in resourceCache.Keys.Where(key => project.Find(key.Id) != key).ToArray())
        {
            resourceCache.Remove(key);
            thumbnails.Remove(key);
        }
        RebuildAssets();
        if (!force) SyncExternalArt();
    }

    void ChooseProject()
    {
        var dialog = new OpenFileDialog { Title = "打开淬光项目", Filter = "淬光项目 (*.cgproject)|*.cgproject" };
        if (dialog.ShowDialog(this) == true) ProjectAction(() => SwitchProject(dialog.FileName));
    }

    void SwitchProject(string? path, bool create = false, bool garden = false,
        RenderPipelinePreset preset = RenderPipelinePreset.BuiltIn)
    {
        if (!CanDiscard(true)) return;
        var next = path == null ? null : create ? ProjectDatabase.Create(path) : ProjectDatabase.Open(path);
        if (create && next != null && preset != RenderPipelinePreset.BuiltIn)
            new ProjectSettings { RenderPipeline = RenderPipelineAsset.ForPreset(preset) }.Save(next.Root);
        LoadProject(next, create, garden);
    }

    static ProjectAsset? InitialScene(ProjectDatabase db) =>
        db.LastScene() ?? db.Items.FirstOrDefault(a => a.Extension == ".cgs");

    Scene ReadInitialScene(ref string? path)
    {
        if (path != null)
        {
            try { return SceneFile.Load(path); }
            catch (Exception ex)
            {
                Log("默认场景读取失败，可从项目菜单恢复备份  ·  " + ex.Message);
                path = null;
            }
        }
        return World.CreateEditorScene(false);
    }

    void OpenStartupProject(StartupAsset request)
    {
        if (!request.IsMaterial) { LoadProject(request.Project); return; }
        OpenAssetProject(request.Project);
        Log("已打开材质  ·  " + request.Item.Name);
    }

    // The database is already indexed. Leave the scene, viewport, table import
    // and content tiles deferred until an editor or the scene tab needs them.
    void OpenAssetProject(ProjectDatabase db)
    {
        project = db;
        var initial = InitialScene(project);
        filePath = initial?.Path;
        activeSceneId = initial?.Id;
        deferredDesktop = true;
        tablesChanged = true;
        assetsPending = true;
        assetPage = project.Name == "AssetStudio" ? 0 : FolderPage;
        AttachProject();
        sceneTitle.Text = SceneLabel + "     ·     " + project.Name;
    }

    Scene LoadDeferredScene()
    {
        loadedScene = ReadInitialScene(ref filePath);
        if (filePath == null) activeSceneId = null;
        selected = loadedScene.Objects.FirstOrDefault(o => o.Name == "朱漆山门") ?? Light;
        RevealSelected();
        camera.Match(MainCamera);
        return loadedScene;
    }

    void ApplyProjectSettings(ProjectSettings? settings)
    {
        renderPipeline = settings?.RenderPipeline;
        physicsLayers = settings?.PhysicsLayers ?? new();
    }

    void AttachProject()
    {
        ApplyProjectSettings(ProjectRendering.LoadSettings(ProjectRoot));
        prefabIndex = deferredDesktop || project == null ? null : ProjectPrefabs(project);
        scriptIndex = ProjectScripts();
        try { WatchProject(); }
        catch (Exception ex) { Log("请使用手动刷新  ·  " + ex.Message); }
        if (!AssetHostConnected || IsVisible) RememberProject();
    }

    void RememberProject()
    {
        if (project == null) return;
        recentProjects.RemoveAll(p => string.Equals(p, project.ProjectFile, StringComparison.OrdinalIgnoreCase));
        recentProjects.Insert(0, project.ProjectFile);
        SaveRecent();
    }

    void LoadProject(ProjectDatabase? next, bool create = false, bool garden = false)
    {
        Scene initial;
        string? startPath = null;
        if (next == null) initial = Garden.Create();
        else if (create)
        {
            initial = garden ? Garden.Create() : World.CreateEditorScene();
            if (!garden) initial.Name = "主场景";
            startPath = next.Destination(next.Folder("Scenes"), initial.Name + ".cgs");
            SceneFile.Save(initial, startPath);
            next.Refresh(); next.RememberScene(startPath);
        }
        else
        {
            startPath = InitialScene(next)?.Path;
            initial = ReadInitialScene(ref startPath);
        }
        deferredDesktop = false;
        ClosePages(documents, false);
        referenceGraph?.Reset();
        StopMaterialSession();
        project = next; activeFolder = activeSceneId = null; lastBackupEdit = null;
        UpdateAssetHostProject(next);
        if (next != null) { ImportTables(next); ImportUiPrefabs(next); next.Refresh(); }
        resourceCache.Clear();
        AttachProject();
        PrepareModelHost();
        ReplaceScene(initial, startPath);
        ProjectChanged();
        ShowPane(Pane.Project);
        if (next?.Name == "AssetStudio") Browse(0);
        else if (next != null) BrowseFolder(next.AssetRoot);
        Log(next == null ? "已关闭项目" : "当前项目  ·  " + next.Name);
    }

    bool StoreImportedModel(string path, GameObject obj)
    {
        if (project == null) return false;
        var entry = project.Import(path, ChosenFolder("Models"));
        obj.AssetId = entry.Id;
        var template = obj.Clone();
        template.Position = default;
        resourceCache[entry] = template;
        return true;
    }

    async void BackupScene()
    {
        var db = project;
        if (db == null || playing || writingBackup) return;
        writingBackup = true;
        try
        {
            var snapshot = scene.Clone();
            var last = past.TryPeek(out var marker) ? marker.scene : null;
            var current = scene;
            string backup = await Task.Run(() => db.Backup(snapshot));
            if (project == db && scene == current)
            {
                lastBackupEdit = last;
                Log($"已备份「{snapshot.Name}」  ·  {File.GetLastWriteTime(backup):HH:mm:ss}");
            }
        }
        catch (Exception ex) { Log("场景备份失败  ·  " + ex.Message); }
        finally { writingBackup = false; }
    }

    void RestoreBackupMenu()
    {
        if (project == null) return;
        var backups = project.Backups().ToArray();
        if (backups.Length == 0)
        {
            Log(preferences.AutoBackup ? $"还没有备份。编辑场景后每 {preferences.BackupSeconds} 秒检查一次修改。"
                : "还没有备份。可立即备份，或在「编辑 → 首选项」开启自动备份。");
            return;
        }
        void Restore(string path) => ProjectAction(() =>
        {
            var recovered = SceneFile.Load(path);
            if (!CanDiscard()) return;
            ReplaceScene(recovered, null);
            dirty = true; UpdateToolbar();
            Log("已从备份恢复，请另存为新场景  ·  " + recovered.Name);
        });
        Menu(null, backups.Select(p => (File.GetLastWriteTime(p).ToString("yyyy-MM-dd   HH:mm:ss"),
            $"{new FileInfo(p).Length / 1024:N0} KB", (Action)(() => Restore(p)))).ToArray());
    }

    void RestoreTrashMenu()
    {
        if (project == null) return;
        var entries = project.TrashEntries().ToArray();
        if (entries.Length == 0) { Log("回收站为空"); return; }
        void Restore(ProjectDatabase.RemovedAsset item) => ProjectAction(() =>
        {
            var restored = project.Restore(item);
            SyncProject();
            BrowseFolder(Path.GetDirectoryName(restored.Path)!);
            Log("已还原  ·  " + restored.Name);
        });
        Menu(null, entries.Select(e => (e.RelativePath, "还原", (Action)(() => Restore(e)))).ToArray());
    }

    void ProjectMenu(FrameworkElement? anchor)
    {
        List<(string, string, Action)> actions = [
            ("项目管理器…", "", () => ProjectHub()), ("创建项目…", "", () => ProjectHub(true)),
            ("打开项目…", "", ChooseProject),
            ("资源控制台", "", OpenAssetConsole)];
        var sample = new[] { AppContext.BaseDirectory, Environment.CurrentDirectory }
            .Select(dir => Path.Combine(dir, "Samples", "AssetStudio", "AssetStudio.cgproject")).FirstOrDefault(File.Exists);
        if (sample != null) actions.Add(("打开资源编辑示例", "AssetStudio", () => ProjectAction(() => SwitchProject(sample))));
        foreach (var path in recentProjects.Where(path => !string.Equals(path, project?.ProjectFile, StringComparison.OrdinalIgnoreCase)).Take(4))
            actions.Add((Path.GetFileNameWithoutExtension(path), "最近", () => ProjectAction(() => SwitchProject(path))));
        if (project != null) actions.AddRange([
            ("浏览 Assets", "", () => { ShowPane(Pane.Project); BrowseFolder(project.AssetRoot); }),
            ("新建资源…", "", AddAssetMenu), ("导入资源…", "", ImportAssets), ("将所选对象保存为预制体…", "", SavePrefab),
            ("刷新资源", "", () => ProjectAction(RefreshProject)),
            ("立即备份场景", "", BackupScene), ("从备份恢复…", "", () => ProjectAction(RestoreBackupMenu)),
            ("项目回收站…", "", () => ProjectAction(RestoreTrashMenu)),
            ("关闭当前项目", "", () => ProjectAction(() => SwitchProject(null)))]);
        Menu(anchor, actions.ToArray());
    }
}
