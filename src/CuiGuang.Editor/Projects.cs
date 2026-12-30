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
    readonly DispatcherTimer projectBackups = new() { Interval = TimeSpan.FromSeconds(90) };
    FileSystemWatcher? projectWatcher;
    ProjectAsset[] scriptIndex = [];
    string? activeSceneId;
    Scene? lastBackupEdit;
    bool writingBackup;

    void ProjectStartup()
    {
        if (args.Contains("--check")) return;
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
        projectBackups.Start();
        if (args.FirstOrDefault(a => a.EndsWith(".cgproject", StringComparison.OrdinalIgnoreCase)) is { } projectPath)
            ProjectAction(() => SwitchProject(projectPath));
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
                if (e is RenamedEventArgs rename)
                    try { db.TrackExternalRename(rename.OldFullPath, rename.FullPath); }
                    catch (Exception ex) { Log("未能同步资源标识  ·  " + ex.Message); }
                projectUpdates.Stop();
                projectUpdates.Start();
            });
        }
        watcher.Created += Changed; watcher.Changed += Changed; watcher.Deleted += Changed; watcher.Renamed += Changed;
        watcher.Error += (_, _) => Dispatcher.BeginInvoke(() => { if (projectWatcher == watcher) projectUpdates.Start(); });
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

    void SyncProject(bool force = true)
    {
        if (project == null) return;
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
        if (!CanDiscard()) return;
        var next = path == null ? null : create ? ProjectDatabase.Create(path) : ProjectDatabase.Open(path);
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
        project = next; activeFolder = activeSceneId = null; lastBackupEdit = null;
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
        if (next != null) BrowseFolder(next.AssetRoot);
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
        if (backups.Length == 0) { Log("还没有备份。编辑场景后每 90 秒自动备份。"); return; }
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
            ("打开项目…", "", ChooseProject)];
        foreach (var path in recentProjects.Where(path => !string.Equals(path, project?.ProjectFile, StringComparison.OrdinalIgnoreCase)).Take(4))
            actions.Add((Path.GetFileNameWithoutExtension(path), "最近", () => ProjectAction(() => SwitchProject(path))));
        if (project != null) actions.AddRange([
            ("浏览 Assets", "", () => { ShowPane(Pane.Project); BrowseFolder(project.AssetRoot); }),
            ("导入资源…", "", ImportAssets), ("新建 C# 脚本…", "", NewScript), ("将所选对象保存为预制体…", "", SavePrefab),
            ("刷新资源", "", () => ProjectAction(() => SyncProject())),
            ("立即备份场景", "", BackupScene), ("从备份恢复…", "", () => ProjectAction(RestoreBackupMenu)),
            ("项目回收站…", "", () => ProjectAction(RestoreTrashMenu)),
            ("关闭当前项目", "", () => ProjectAction(() => SwitchProject(null)))]);
        Menu(anchor, actions.ToArray());
    }
}
