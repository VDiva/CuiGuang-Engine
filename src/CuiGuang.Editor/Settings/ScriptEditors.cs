using System.IO;
using System.Security;
using Microsoft.Win32;

namespace CuiGuang.Editor;

internal sealed record ScriptEditor(string Name, string Executable)
{
    internal static string? EnvironmentPath => Environment.GetEnvironmentVariable("CUIGUANG_SCRIPT_EDITOR");

    internal static bool IsExecutable(string? path) => !string.IsNullOrEmpty(path) &&
        Path.IsPathFullyQualified(path) && Path.GetExtension(path).Equals(".exe",StringComparison.OrdinalIgnoreCase) &&
        File.Exists(path);

    // Keep discovery lazy. Opening a script in auto mode only needs the first installed IDE.
    internal static IEnumerable<ScriptEditor> Detect() => Candidates()
        .Where(editor => IsExecutable(editor.Executable))
        .DistinctBy(editor => editor.Executable,StringComparer.OrdinalIgnoreCase);

    static IEnumerable<ScriptEditor> Candidates()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string programs = Path.Combine(local,"Programs");
        string[] roots = [programs, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)];

        IEnumerable<ScriptEditor> Code(string name, string folder, string exe)
        {
            foreach (var root in roots) yield return new(name,Path.Combine(root,folder,exe));
            foreach (var path in AppPaths(exe)) yield return new(name,path);
        }
        foreach (var editor in Code("Visual Studio Code","Microsoft VS Code","Code.exe")) yield return editor;

        var toolbox = Path.Combine(local,"JetBrains","Toolbox","apps","Rider");
        var riders = roots.SelectMany(root => Folders(Path.Combine(root,"JetBrains"),"*Rider*"))
            .Concat(Folders(programs,"*Rider*"))
            .Concat(Folders(toolbox,"ch-*").SelectMany(channel => Folders(channel,"*")))
            .Concat(RegisteredRiders());
        foreach (var folder in riders.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
            if (!name.Contains("Rider",StringComparison.OrdinalIgnoreCase)) name = "JetBrains Rider " + name;
            yield return new(name,Path.Combine(folder,"bin","rider64.exe"));
            yield return new(name,Path.Combine(folder,"bin","rider.exe"));
        }
        foreach (var path in AppPaths("rider64.exe").Concat(AppPaths("rider.exe")))
            yield return new("JetBrains Rider",path);

        foreach (var version in new[] { "18", "2022" })
        foreach (var edition in new[] { "Enterprise", "Professional", "Community", "Preview" })
        foreach (var root in roots)
        {
            string year = version == "18" ? "2026" : version;
            yield return new($"Visual Studio {edition} {year}",
                Path.Combine(root,"Microsoft Visual Studio",version,edition,"Common7","IDE","devenv.exe"));
        }
        foreach (var path in AppPaths("devenv.exe")) yield return new("Visual Studio",path);

        foreach (var editor in Code("VS Code Insiders","Microsoft VS Code Insiders","Code - Insiders.exe")
            .Concat(Code("VSCodium","VSCodium","VSCodium.exe"))
            .Concat(Code("Cursor","cursor","Cursor.exe"))) yield return editor;
    }

    static string[] Folders(string root, string pattern)
    {
        if (!Path.IsPathFullyQualified(root) || !Directory.Exists(root)) return [];
        try { return Directory.GetDirectories(root,pattern).OrderDescending(StringComparer.OrdinalIgnoreCase).ToArray(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException) { return []; }
    }

    const string CurrentVersion = @"SOFTWARE\Microsoft\Windows\CurrentVersion";
    static IEnumerable<string> AppPaths(string exe)
    {
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            string? path;
            try
            {
                using var key = hive.OpenSubKey($@"{CurrentVersion}\App Paths\{exe}");
                path = (key?.GetValue(null) as string)?.Trim().Trim('"');
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException) { continue; }
            if (path != null && Path.GetFileName(path).Equals(exe,StringComparison.OrdinalIgnoreCase)) yield return path;
        }
    }

    static IEnumerable<string> RegisteredRiders()
    {
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            var folders = new List<string>();
            try
            {
                using var apps = hive.OpenSubKey($@"{CurrentVersion}\Uninstall");
                if (apps == null) continue;
                foreach (var name in apps.GetSubKeyNames().OrderDescending(StringComparer.OrdinalIgnoreCase))
                {
                    if (!name.StartsWith("JetBrains Rider",StringComparison.OrdinalIgnoreCase)) continue;
                    using var key = apps.OpenSubKey(name);
                    if (key?.GetValue("InstallLocation") is string folder && Path.IsPathFullyQualified(folder))
                        folders.Add(folder);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException) { }
            foreach (var folder in folders) yield return folder;
        }
    }
}
