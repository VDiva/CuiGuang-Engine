using CuiGuang.Core;
using CuiGuang.Updates;

namespace CuiGuang.Editor;

partial class Studio
{
    void LoadDemo()
    {
        if (!CanDiscard()) return;
        ReplaceScene(GameDemo.Create(),null);
        Select(scene.Objects.Single(o=>o.Name == "玩家"));
        Log("拾光试炼  ·  Ctrl+P 开始，WASD 移动，空格跳跃，收集六个星芒");
    }
    void OpenCodeProject()
    {
        if (project == null) { ProjectMenu(null); return; }
        ProjectAction(() =>
        {
            if (documents.Find(d => d.Extension == ".cs" && d.Page.Dirty()) is { } draft)
            {
                ActivatePage(draft);
                Log("请先保存内置编辑器中的修改，再打开 C# 工程  ·  " + draft.Name);
                return;
            }
            var notice = ScriptIde.OpenProject(project.Root);
            if (!string.IsNullOrWhiteSpace(notice)) Log(notice);
        });
    }
    static Task<string> FindPlayer() => GameBuilder.FindPlayer();
    static string WriteGame(string folder, Scene data, string player, byte[]? scripts, string? root) =>
        GameBuilder.WriteGame(folder,data,player,scripts,root);

    void ExportGame() => OpenSettings(SettingsPage.Build);

    void OpenSettings(SettingsPage page)
    {
        if (playing) { Log("停止运行后可打开设置和导出游戏。"); return; }
        ProjectAction(() =>
        {
            var source = project;
            var current = scene;
            void CheckProject()
            {
                if (project != source || scene != current)
                    throw new InvalidOperationException("项目或场景已切换，请重新打开构建设置。");
            }
            Task<string> Build(string folder, string choice, string platform)
            {
                CheckProject();
                return BuildGameAsync(folder, choice, platform);
            }
            Task<PublishedUpdate> Delta(string folder,string choice,string baseline)
            {
                CheckProject();
                if (source == null) throw new InvalidOperationException("请先打开游戏项目。");
                return ExportSceneAsync(choice,(snapshot,sources) => GameExport.ExportDeltaAsync(folder,snapshot,
                    source.Root,sources,ReportBuildIssues,baseline));
            }
            var dialog = new StudioSettingsWindow(ProjectRoot, scene.Name, filePath, page, Build, exportDelta: Delta,
                usedLayers: scene.Objects.Select(o => o.Layer).Distinct().ToArray(),currentScene:current) { Owner = this };
            bool savedSettings=dialog.ShowDialog()==true;
            if (savedSettings && dialog.PendingLighting is {} baked)
            {
                CheckProject();
                Remember();
                LightBaker.Apply(scene,baked);
                RefreshAll();
            }
            ApplyProjectSettings(ProjectRendering.LoadSettings(ProjectRoot));
            SyncNumbers();
            if (page == SettingsPage.Preferences) ApplyPreferences(EditorPreferences.Load());
            if (page is SettingsPage.Project or SettingsPage.Layers or SettingsPage.Preferences && dialog.ResultMessage.Length != 0)
                Log(dialog.ResultMessage);
        });
    }

    bool building;
    void ReportBuildIssues(GameCompiler.Issue[] issues) => Dispatcher.Invoke(() => LogScriptIssues(issues));

    Task<string> BuildGameAsync(string folder,string sceneChoice,string platform = "Windows")
    {
        var root = ProjectRoot;
        return ExportSceneAsync(sceneChoice,
            (snapshot,sources) => GameExport.BuildAsync(folder,snapshot,root,sources,ReportBuildIssues,platform));
    }

    async Task<T> ExportSceneAsync<T>(string sceneChoice,Func<Scene,string[],Task<T>> export)
    {
        if (building || playing) throw new InvalidOperationException("请先结束运行或等待本次构建完成。");
        building = true;
        try
        {
            // Build in isolation. A one-time build should not authorize automatic script reloads.
            string[] sources = project == null ? [] : PrepareScriptSources(project).Select(item => item.Path).ToArray();
            var current = scene.Clone();
            var root = ProjectRoot;
            Log("正在导出  ·  " + (sceneChoice.Length == 0 ? current.Name : sceneChoice));
            var snapshot = await Task.Run(() => ProjectSettings.ResolveScene(root, sceneChoice, current));
            var destination = await export(snapshot,sources);
            Log(destination is PublishedUpdate release ? "已导出热更新增量包  ·  " + release.Directory : "已构建  ·  " + destination);
            return destination;
        }
        catch (Exception ex)
        {
            Log("构建失败  ·  " + ex.GetBaseException().Message);
            throw;
        }
        finally { building = false; }
    }
}
