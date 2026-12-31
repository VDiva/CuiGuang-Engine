using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

partial class Studio
{
    ScriptLibrary? scripts;
    byte[]? scriptBytes;
    int compileEpoch;
    bool trusted, compilationFailed;
    ProjectAsset[] compiledIndex = [];
    void ProjectChanged()
    {
        compileEpoch++;
        scripts?.Dispose(); scripts = null; scriptBytes = null;
        trusted = compilationFailed = false; compiledIndex = [];
        if (scriptIndex.Length > 0) Log($"发现 {scriptIndex.Length} 个 C# 文件，使用「开发 → 编译脚本」启用");
        RebuildInspector();
    }
    void ScriptsChanged()
    {
        if (trusted) _ = CompileScripts();
        else Log("脚本已更改  ·  点击「开发 → 编译脚本」启用");
    }
    bool TrustScripts()
    {
        if (trusted) return true;
        if (project == null || args.Contains("--check")) return false;
        trusted = MessageBox.Show(this, $"在本次打开期间，允许编译、加载并自动重载项目「{project.Name}」中的全部 C# 脚本和插件？\n\n脚本能访问本机文件及网络。只允许你信任的代码。", "启用项目脚本", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
        return trusted;
    }
    void LogScriptIssues(GameCompiler.Issue[] issues)
    {
        ShowPane(Pane.Console);
        foreach (var issue in issues.Reverse())
        {
            Log($"{Path.GetFileName(issue.File)} ({issue.Line})  {issue.Message}");
            if (console.Children[0] is TextBlock label)
            {
                label.Foreground = B("#FF947A"); label.ToolTip = "双击定位代码"; label.Cursor = Cursors.Hand;
                label.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2) EditScript(issue.File, issue.Line); };
            }
        }
    }

    async Task<bool> CompileScripts()
    {
        var db = project;
        if (db == null) { Log("先通过「项目」创建或打开项目"); return false; }
        if (!TrustScripts()) return false;
        int job = ++compileEpoch;
        try
        {
            ProjectTables.Sync(db.Root);
            db.Refresh();
            var current = ProjectScripts();
            scriptIndex = current;
            var files = current.Select(x => x.Path).ToArray();
            Log($"正在编译  ·  {files.Length} 个源文件");
            var result = await Task.Run(() => GameCompiler.Compile(files));
            if (job != compileEpoch || project != db || closingWorkspace) return false;
            if (result.Issues.Length != 0)
            {
                compilationFailed = true;
                LogScriptIssues(result.Issues);
                Log(scripts != null ? "编译失败，保留上次成功版本" : "编译失败，请双击控制台错误定位");
                return false;
            }
            var fresh = result.Assembly == null ? null : new ScriptLibrary(result.Assembly);
            session?.Scripts.Bind(scene, fresh);
            scripts?.Dispose(); scripts = fresh; scriptBytes = result.Assembly;
            compiledIndex = current; compilationFailed = false;
            RebuildInspector();
            Log($"{(playing ? "脚本已重载" : "编译完成")}  ·  {scripts?.Classes.Count() ?? 0} 个行为  ·  {scripts?.Plugins.Count() ?? 0} 个插件");
            return true;
        }
        catch (Exception ex)
        {
            if (job == compileEpoch) { compilationFailed = true; Log("编译错误  ·  " + ex.GetBaseException().Message); }
            return false;
        }
    }
    void PlayWithScripts()
    {
        if (playing || project == null) { TogglePlay(); return; }
        try
        {
            ProjectTables.Sync(project.Root);
            project.Refresh();
            if (ProjectScripts().SequenceEqual(compiledIndex) && !compilationFailed) { TogglePlay(); return; }
            CompileAndPlay();
        }
        catch (Exception ex) { Report(ex); }
    }
    async void CompileAndPlay()
    {
        if (await CompileScripts() && !playing) TogglePlay();
        else if (compilationFailed && scripts != null && !playing &&
            MessageBox.Show(this, "本次编译失败。使用上一次成功的脚本预览？", "淬光引擎", MessageBoxButton.YesNo) == MessageBoxResult.Yes) TogglePlay();
    }
    void NewScript()
    {
        if (project == null) ProjectHub(true);
        if (project != null) RequestResource(AssetKindOf(".cs")!, ChosenFolder("Scripts"));
    }
    void WriteNewScript(string file)
    {
        var name = Path.GetFileNameWithoutExtension(file);
        if (!Microsoft.CodeAnalysis.CSharp.SyntaxFacts.IsValidIdentifier(name) ||
            Microsoft.CodeAnalysis.CSharp.SyntaxFacts.GetKeywordKind(name) != Microsoft.CodeAnalysis.CSharp.SyntaxKind.None)
            throw new InvalidDataException("请使用合法的 C# 类名，如 PlayerController。");
        using (var output = new StreamWriter(new FileStream(file, FileMode.CreateNew, FileAccess.Write)))
            output.WriteLine($$"""
                using CuiGuang;
                using System.Numerics;

                public class {{name}} : Behaviour
                {
                    public float Speed = 5f;
                    void Start() => Debug.Log("游戏开始");
                    void Update()
                    {
                        var direction = new Vector3(Input.GetAxis("Horizontal"), 0, -Input.GetAxis("Vertical"));
                        if (direction.LengthSquared() > 1) direction = Vector3.Normalize(direction);
                        transform.Translate(direction * Speed * Time.deltaTime);
                    }
                }
                """);
        // Project generation is optional here. A successfully written script must
        // still be indexed and attached if the IDE metadata cannot be updated.
        try { GameCompiler.CreateIdeProject(project!.Root); }
        catch (Exception ex) { Log("脚本已创建，C# 工程同步失败  ·  " + ex.GetBaseException().Message); }
    }
    void AttachScript(string path, GameObject owner)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        var full = scripts?.Classes.FirstOrDefault(x => x.Split('.').Last() == name) ?? name;
        RegisterComponent(owner, new ScriptComponent { AssetPath = project?.At(path)?.Id ?? "", ClassName = full });
        if (!trusted) _ = CompileScripts();
    }
    void EditScript(string? file, int line = 0)
    {
        ProjectAction(() =>
        {
            var db = project;
            if (db == null || db.At(file) is not { IsFolder: false, Extension: ".cs" } entry || !File.Exists(entry.Path))
            {
                Log("在当前项目中找不到该脚本，请刷新资源。");
                return;
            }
            var open = documents.Find(d => d.Asset?.Id == entry.Id);
            if (open?.Page.Dirty() == true)
            {
                OpenResourcePage(entry, line);
                Log("内置编辑器中有未保存的修改  ·  保存后可用 IDE 打开 " + entry.Name);
                return;
            }
            // Unattended document tests exercise the built-in page without launching an external process.
            if (args.Contains("--check")) { OpenResourcePage(entry, line); return; }
            string? notice;
            try { notice = ScriptIde.Open(db.Root, entry.Path, line); }
            catch (Exception ex)
            {
                Log("外部 IDE 打开失败，改用内置编辑器  ·  " + ex.GetBaseException().Message);
                OpenResourcePage(entry, line);
                return;
            }
            // Retire the saved copy only after the hand-off so an external save
            // cannot leave a stale built-in tab for the same file.
            if (open != null && !open.Page.Dirty()) ClosePage(open, false);
            if (!string.IsNullOrWhiteSpace(notice)) Log(notice);
        });
    }
}
