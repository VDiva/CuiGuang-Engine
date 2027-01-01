using System.Diagnostics;
using System.Text;

namespace CuiGuang.Art;

internal static class Blender
{
    static string? Find()
    {
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Blender Foundation");
        if (!Directory.Exists(dir)) return null;
        return Directory.GetDirectories(dir, "Blender *").OrderDescending().Select(d => Path.Combine(d, "blender.exe")).FirstOrDefault(File.Exists);
    }

    public static void Convert(Scratch job, string? executable, string source, string target)
    {
        if ((Path.GetExtension(source).ToLowerInvariant(), Path.GetExtension(target).ToLowerInvariant()) is
            not ((".blend", ".glb") or (".glb", ".blend")))
            throw new ArgumentException("该适配器仅用于 .blend 工程交换。");
        string? blender = string.IsNullOrWhiteSpace(executable) ? Find() : executable;
        if (blender == null || !File.Exists(blender) || !Path.IsPathRooted(blender) || !Path.GetFileName(blender).Equals("blender.exe", StringComparison.OrdinalIgnoreCase))
            throw new FileNotFoundException("读写 .blend 工程需要选择本机 blender.exe。也可直接使用 GLB 或 FBX。");
        var script = job.File("bridge.py");
        if (!File.Exists(script))
        {
            using var resource = typeof(Blender).Assembly.GetManifestResourceStream("CuiGuang.Art.blender_bridge.py")!;
            using var output = File.Open(script, FileMode.CreateNew);
            resource.CopyTo(output);
        }
        var start = new ProcessStartInfo(blender)
        {
            CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(script)!,
            RedirectStandardError = true, RedirectStandardOutput = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            ArgumentList = { "--background", "--factory-startup", "--disable-autoexec", "--python-exit-code", "5",
                "--python", script, "--", source, target }
        };
        using var process = Process.Start(start) ?? throw new IOException("无法启动 Blender。");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(180000))
        {
            process.Kill(true); process.WaitForExit();
            throw new TimeoutException("Blender 转换超过三分钟。");
        }
        if (process.ExitCode == 0 && File.Exists(target) && new FileInfo(target).Length > 0) return;
        var log = stdout.Result + "\n" + stderr.Result;
        throw new InvalidDataException("Blender 转换失败，请检查静态模型。\n" + log[Math.Max(0, log.Length - 1500)..]);
    }
}
