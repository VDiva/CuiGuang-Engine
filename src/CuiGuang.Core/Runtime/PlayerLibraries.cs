using CuiGuang.Core;

namespace CuiGuang.Runtime;

/// <summary>External runtime files shared by the Windows player and PlayKit exports.</summary>
public static class PlayerLibraries
{
    public static void CopyTo(string template, string destination)
    {
        string native = Path.Combine(template, NativeEngine.Library + ".dll");
        if (File.Exists(native)) File.Copy(native, Path.Combine(destination, Path.GetFileName(native)));

        string vlc = Path.Combine(template, "libvlc");
        if (!Directory.Exists(vlc)) return; // Older player templates have no media runtime.
        string source = Path.Combine(vlc, "win-x64");
        string plugins = Path.Combine(source, "plugins");
        string target = Path.Combine(destination, "libvlc", "win-x64");
        static void CheckPath(string path)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException($"播放器的 LibVLC 目录和文件不能使用链接：{path}");
        }
        CheckPath(vlc);
        CheckPath(source);
        CheckPath(plugins);
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint
        };
        var modules = Directory.GetFiles(plugins, "*.dll", options);
        if (modules.Length == 0) throw new InvalidDataException("播放器缺少 LibVLC 插件。");
        Directory.CreateDirectory(target);
        foreach (string name in new[] { "libvlc.dll", "libvlccore.dll", "LGPL-2.1.txt" })
        {
            string file = Path.Combine(source, name);
            CheckPath(file);
            File.Copy(file, Path.Combine(target, name));
        }
        foreach (string file in modules)
        {
            string output = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            File.Copy(file, output);
        }
    }
}
