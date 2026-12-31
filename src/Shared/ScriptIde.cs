using System.Diagnostics;
using System.IO;

namespace CuiGuang.Editor;

/// <summary>Both editor shells use the same workspace, runtime and source location.</summary>
internal static class ScriptIde
{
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
        string editor = ResolveEditor();
        var info = Command(editor,project,file,line);
        using var child = Process.Start(info) ?? throw new InvalidOperationException("无法启动脚本编辑器。");
        if (Path.GetFileName(editor).Equals("notepad.exe",StringComparison.OrdinalIgnoreCase))
            return "已用记事本打开脚本。代码补全需要安装 VS Code 和 C# 扩展，或指定 C# IDE。";
        if (project == null) return "此脚本不在游戏项目的 Assets 中，已单独打开。";
        return null;
    }

    static string ResolveEditor()
    {
        if (Environment.GetEnvironmentVariable("CUIGUANG_SCRIPT_EDITOR") is { Length: >0 } configured)
        {
            if (!Path.IsPathFullyQualified(configured) || !File.Exists(configured) ||
                !Path.GetExtension(configured).Equals(".exe",StringComparison.OrdinalIgnoreCase))
                throw new FileNotFoundException("请将 CUIGUANG_SCRIPT_EDITOR 设为编辑器 .exe 的绝对路径。");
            return configured;
        }
        string programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        foreach (string dir in new[] {Path.Combine(local,"Programs"),programs,
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)})
        {
            string code = Path.Combine(dir,"Microsoft VS Code","Code.exe");
            if (Path.IsPathFullyQualified(code) && File.Exists(code)) return code;
        }
        string jetbrains = Path.Combine(programs,"JetBrains");
        if (Directory.Exists(jetbrains))
            foreach (string dir in Directory.EnumerateDirectories(jetbrains,"*Rider*").OrderDescending())
            {
                string rider=Path.Combine(dir,"bin","rider64.exe");
                if (File.Exists(rider)) return rider;
            }
        foreach (string year in new[] {"18","2022"})
        foreach (string edition in new[] {"Enterprise","Professional","Community"})
        {
            string vs=Path.Combine(programs,"Microsoft Visual Studio",year,edition,"Common7","IDE","devenv.exe");
            if (File.Exists(vs)) return vs;
        }
        return Path.Combine(Environment.SystemDirectory,"notepad.exe");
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
            case "code.exe": case "code - insiders.exe": case "codium.exe": case "cursor.exe":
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
                    throw new InvalidOperationException("已生成 C# 工程，请安装 VS Code 或指定 C# IDE 后再打开。");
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
        string[] defaults = [Environment.GetEnvironmentVariable("DOTNET_ROOT") ?? "",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".dotnet"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"dotnet")];
        static bool IsSdk(string dir) => Path.IsPathFullyQualified(dir) && File.Exists(Path.Combine(dir,"dotnet.exe")) &&
            Directory.Exists(Path.Combine(dir,"sdk"));
        var current = path.Split(Path.PathSeparator).FirstOrDefault(IsSdk);
        string? sdk = current ?? defaults.FirstOrDefault(IsSdk);
        if (sdk==null) return;
        start.Environment["DOTNET_ROOT"] = sdk;
        if (current==null) start.Environment["PATH"] = sdk + Path.PathSeparator + path;
    }
}
