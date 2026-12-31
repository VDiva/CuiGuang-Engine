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
    string? ProjectRoot => project?.Root;
    string ProjectSceneDirectory => project == null ? "" : Path.Combine(project.AssetRoot, "Scenes");
    string RecentFile => Path.Combine(Path.GetDirectoryName(LayoutFile)!, "projects.json");
    readonly List<string> recentProjects = [];
    readonly DispatcherTimer projectUpdates = new() { Interval = TimeSpan.FromMilliseconds(420) };
    readonly DispatcherTimer projectBackups = new();
    EditorPreferences preferences = new();
    FileSystemWatcher? projectWatcher;
    bool tablesChanged;
    ProjectAsset[] scriptIndex = [];
    string? activeSceneId;
    Scene? lastBackupEdit;
    bool writingBackup;

    sealed record StartupAsset(ProjectDatabase Project, ProjectAsset Item);

    static StartupAsset? RequestedAsset(string[] args)
    {
        if (!args.Contains("--edit-asset")) return null;
        if (args.Where(a => a is not ("--check" or "--warp")).ToArray() is not [var manifest, "--edit-asset", var path]
            || !manifest.EndsWith(".cgproject", StringComparison.OrdinalIgnoreCase) || !Path.IsPathFullyQualified(path))
            throw new ArgumentException("请使用 项目.cgproject --edit-asset 资源绝对路径。");
        // Resolve against the project's index, which excludes symlinks, sidecars and
        // temporary files. Never open an arbitrary file supplied by a second process.
        var db = ProjectDatabase.Open(manifest);
        if (db.At(path) is not { IsFolder: false } item)
            throw new InvalidDataException("请选择当前项目 Assets 下已识别的资源文件。");
        return new(db, item);
    }

    void ProjectStartup(StartupAsset? requested)
    {
        if (args.Contains("--check"))
        {
            if (requested != null) LoadProject(requested.Project);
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
            try { SyncProject(false); }
            catch (Exception ex) { Log("资源扫描失败，可手动刷新  ·  " + ex.Message); }
        };
        projectBackups.Tick += (_, _) =>
        {
            if (!playing && dirty && project != null && (lastBackupEdit == null ||
                !past.TryPeek(out var last) || last.scene != lastBackupEdit)) BackupScene();
        };
        ApplyPreferences(EditorPreferences.Load(), startup: true);
        if (requested != null) LoadProject(requested.Project);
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
        UpdateToolbar();
    }

    void ProjectShutdown()
    {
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
                if (e is RenamedEventArgs rename)
                    try { db.TrackExternalRename(rename.OldFullPath, rename.FullPath); }
                    catch (Exception ex) { Log("未能同步资源标识  ·  " + ex.Message); }
                projectUpdates.Stop();
                projectUpdates.Start();
            });
        }
        watcher.Created += Changed; watcher.Changed += Changed; watcher.Deleted += Changed; watcher.Renamed += Changed;
        watcher.Error += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (projectWatcher != watcher) return;
            tablesChanged = true;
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
            project.Refresh();
            if (project.At(filePath) is not { Extension: ".cgs" } entry) return;
            activeSceneId = entry.Id;
            project.RememberScene(filePath);
            RebuildAssets();
        }
        catch (Exception ex) { Log("最近场景记录失败  ·  " + ex.Message); }
    }

    ProjectAsset[] ProjectScripts() => project?.Items.Where(item => item.Extension == ".cs")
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

    void SyncProject(bool force = true)
    {
        if (project == null) return;
        if (force || tablesChanged) ImportTables(project);
        bool changed = project.Refresh();
        var scripts = ProjectScripts();
        if (!scripts.SequenceEqual(scriptIndex))
        {
            scriptIndex = scripts;
            ScriptsChanged();
        }
        if (!changed && !force) return;
        if (activeSceneId != null && filePath != null)
        {
            filePath = project.Find(activeSceneId)?.Path;
            if (filePath == null)
            {
                activeSceneId = null; dirty = true;
                UpdateToolbar(); Log("当前场景文件已移走，请另存为新场景。");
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
    }

    void ChooseProject()
    {
        var dialog = new OpenFileDialog { Title = "打开淬光项目", Filter = "淬光项目 (*.cgproject)|*.cgproject" };
        if (dialog.ShowDialog(this) == true) ProjectAction(() => SwitchProject(dialog.FileName));
    }

    void SwitchProject(string? path, bool create = false, bool garden = false)
    {
        if (!CanDiscard(true)) return;
        var next = path == null ? null : create ? ProjectDatabase.Create(path) : ProjectDatabase.Open(path);
        LoadProject(next, create, garden);
    }

    void LoadProject(ProjectDatabase? next, bool create = false, bool garden = false)
    {
        Scene initial;
        string? startPath = null;
        if (next == null) initial = World.Create();
        else if (create)
        {
            initial = World.Create(garden);
            if (!garden) initial.Name = "主场景";
            startPath = next.Destination(next.Folder("Scenes"), initial.Name + ".cgs");
            SceneFile.Save(initial, startPath);
            next.Refresh(); next.RememberScene(startPath);
        }
        else
        {
            startPath = next.LastScene()?.Path ?? next.Items.FirstOrDefault(a => a.Extension == ".cgs")?.Path;
            try { initial = startPath == null ? World.Create(false) : SceneFile.Load(startPath); }
            catch (Exception ex)
            {
                Log("默认场景读取失败，可从项目菜单恢复备份  ·  " + ex.Message);
                startPath = null; initial = World.Create(false);
            }
        }
        ClosePages(documents, false);
        project = next; activeFolder = activeSceneId = null; lastBackupEdit = null;
        if (next != null) { ImportTables(next); next.Refresh(); }
        resourceCache.Clear(); scriptIndex = ProjectScripts();
        try { WatchProject(); }
        catch (Exception ex) { Log("请使用手动刷新  ·  " + ex.Message); }
        if (next != null)
        {
            recentProjects.RemoveAll(p => string.Equals(p, next.ProjectFile, StringComparison.OrdinalIgnoreCase));
            recentProjects.Insert(0, next.ProjectFile);
            SaveRecent();
        }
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
            ("导入 Unity 工程副本…", "", ImportUnityProject), ("打开 Unity 场景或预制体…", "", OpenUnity),
            ("框架控制台", "", OpenFramework)];
        var sample = new[] { AppContext.BaseDirectory, Environment.CurrentDirectory }
            .Select(dir => Path.Combine(dir, "Samples", "AssetStudio", "AssetStudio.cgproject")).FirstOrDefault(File.Exists);
        if (sample != null) actions.Add(("打开资源编辑示例", "AssetStudio", () => ProjectAction(() => SwitchProject(sample))));
        foreach (var path in recentProjects.Where(path => !string.Equals(path, project?.ProjectFile, StringComparison.OrdinalIgnoreCase)).Take(4))
            actions.Add((Path.GetFileNameWithoutExtension(path), "最近", () => ProjectAction(() => SwitchProject(path))));
        if (project != null) actions.AddRange([
            ("浏览 Assets", "", () => { ShowPane(Pane.Project); BrowseFolder(project.AssetRoot); }),
            ("新建资源…", "", AddAssetMenu), ("导入资源…", "", ImportAssets), ("将所选对象保存为预制体…", "", SavePrefab),
            ("刷新资源", "", () => ProjectAction(() => SyncProject())),
            ("立即备份场景", "", BackupScene), ("从备份恢复…", "", () => ProjectAction(RestoreBackupMenu)),
            ("项目回收站…", "", () => ProjectAction(RestoreTrashMenu)),
            ("关闭当前项目", "", () => ProjectAction(() => SwitchProject(null)))]);
        Menu(anchor, actions.ToArray());
    }
}
