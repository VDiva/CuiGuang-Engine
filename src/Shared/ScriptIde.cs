using System.Diagnostics;
using System.IO;

namespace CuiGuang.Editor;

/// <summary>Both editor shells use the same workspace, runtime and source location.</summary>
internal static class ScriptIde
{
    // Settings alone must not create an IDE workspace or replace a hand-edited project.
    internal static void RefreshProject(string root)
    {
        if (!File.Exists(Path.Combine(root,"CuiGuang.Game.csproj"))) return;
        try { GameCompiler.CreateIdeProject(root); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        { CuiGuang.Debug.Log("已保存项目设置，C# 工程同步失败。 " + error.Message); }
    }

    public static string? Open(string? projectRoot, string scriptFile, int line = 0)
    {
        string file = Path.GetFullPath(scriptFile);
        if (!Path.GetExtension(file).Equals(".cs",StringComparison.OrdinalIgnoreCase) || !File.Exists(file))
            throw new FileNotFoundException("找不到 C# 源文件。",file);
        string? root = FindRoot(projectRoot,file);
        return Start(root,file,line);
    }

    public static string? OpenProject(string projectRoot)
    {
        if (string.IsNullOrWhiteSpace(projectRoot)) throw new InvalidOperationException("请先打开游戏项目。");
        return Start(Path.GetFullPath(projectRoot),null,0);
    }

    internal static string? FindRoot(string? root, string file)
    {
        // Directly opened scenes may have a project folder without an active manifest.
        // Never associate a diagnostic from some other project with the current one.
        if (!string.IsNullOrEmpty(root) && file.StartsWith(Path.Combine(Path.GetFullPath(root),"Assets") +
            Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            return Path.GetFullPath(root);
        for (var dir=Directory.GetParent(file); dir!=null; dir=dir.Parent)
            if (dir.Name.Equals("Assets",StringComparison.OrdinalIgnoreCase) && dir.Parent is {} parent &&
                parent.EnumerateFiles("*.cgproject").Any()) return parent.FullName;
        return null;
    }

    static string? Start(string? root, string? file, int line)
    {
        string? project = root == null ? null : GameCompiler.CreateIdeProject(root);
        var (editor,notice) = ResolveEditor(EditorPreferences.Load().ScriptEditor,ScriptEditor.EnvironmentPath,ScriptEditor.Detect());
        var info = Command(editor,project,file,line);
        using var child = Process.Start(info) ?? throw new InvalidOperationException("无法启动脚本编辑器。");
        if (Path.GetFileName(editor).Equals("notepad.exe",StringComparison.OrdinalIgnoreCase))
            return "已用记事本打开脚本。可在「编辑 → 首选项 → 脚本编辑器」选择 C# IDE。";
        if (notice != null) return notice;
        if (project == null) return "此脚本不在游戏项目的 Assets 中，已单独打开。";
        return null;
    }

    internal static (string Editor, string? Notice) ResolveEditor(string? preferred, string? configured,
        IEnumerable<ScriptEditor> installed)
    {
        if (!string.IsNullOrEmpty(configured))
        {
            if (!ScriptEditor.IsExecutable(configured))
                throw new FileNotFoundException("请将 CUIGUANG_SCRIPT_EDITOR 设为编辑器 .exe 的绝对路径。");
            return (configured,null);
        }
        if (ScriptEditor.IsExecutable(preferred)) return (preferred!,null);
        if (installed.FirstOrDefault() is { } automatic)
            return (automatic.Executable,string.IsNullOrEmpty(preferred) ? null :
                $"找不到首选的脚本编辑器，已改用 {automatic.Name}。请在首选项中重新选择。");
        return (Path.Combine(Environment.SystemDirectory,"notepad.exe"),null);
    }

    // Keep paths as literal argv entries, including spaces and shell metacharacters.
    internal static ProcessStartInfo Command(string editor, string? project, string? file, int line)
    {
        var start = new ProcessStartInfo(editor) { UseShellExecute=false };
        var args = start.ArgumentList;
        string name = Path.GetFileName(editor).ToLowerInvariant();
        if (project != null)
        {
            string root = Path.GetDirectoryName(project)!;
            start.WorkingDirectory = root;
            ConfigureSdk(start);
        }
        switch (name)
        {
            case "code.exe": case "code - insiders.exe": case "codium.exe": case "vscodium.exe": case "cursor.exe":
                // Supplying the folder also lets Code reuse a window for that folder.
                // --reuse-window could replace an unrelated workspace.
                if (project != null) args.Add(start.WorkingDirectory);
                if (file != null)
                {
                    args.Add("--goto");
                    args.Add(file + ":" + Math.Max(1,line));
                }
                break;
            case "rider64.exe": case "rider.exe":
                if (project != null) args.Add(project);
                if (file != null)
                {
                    if (line>0) { args.Add("--line"); args.Add(line.ToString()); }
                    args.Add(file);
                }
                break;
            case "devenv.exe":
                if (project != null) args.Add(project);
                if (file != null)
                {
                    if (project == null) args.Add("/Edit");
                    args.Add(file);
                    if (line>0) { args.Add("/Command"); args.Add("Edit.GoTo "+line); }
                }
                break;
            default:
                if (file == null && name=="notepad.exe")
                    throw new InvalidOperationException("已生成 C# 工程，请在「编辑 → 首选项 → 脚本编辑器」选择 C# IDE 后再打开。");
                args.Add(file ?? project!);
                break;
        }
        return start;
    }

    static void ConfigureSdk(ProcessStartInfo start)
    {
        // A self-contained Studio runtime cannot substitute for a developer SDK.
        // Only adjust the IDE's environment, leaving the user's PATH untouched.
        string path = start.Environment["PATH"] ?? "";
        var current = path.Split(Path.PathSeparator).FirstOrDefault(dir =>
            Path.IsPathFullyQualified(dir) && File.Exists(Path.Combine(dir,"dotnet.exe")));
        string? sdk = GameBuilder.HasSdk(current) ? current : Path.GetDirectoryName(GameBuilder.DotnetHost());
        if (string.IsNullOrEmpty(sdk)) return;
        start.Environment["DOTNET_ROOT"] = sdk;
        if (current!=sdk) start.Environment["PATH"] = sdk + Path.PathSeparator + path;
    }
}
