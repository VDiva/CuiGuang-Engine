using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using CuiGuang.Core;

namespace CuiGuang.Editor;

// Native projects are only read and written by the user's installed Spine editor.
// Exchange JSON and PNGs remain usable even if the command line conversion fails.
internal static class RigSpineProject
{
    static string ConvertProject(params string[] args)
    {
        string exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Spine", "Spine.com");
        if (!File.Exists(exe))
            throw new InvalidDataException("未找到 Program Files\\Spine\\Spine.com。请安装并激活 Spine 4.2 / 4.3，或使用 JSON 交换。");
        var start = new ProcessStartInfo(exe)
        {
            WorkingDirectory = Path.GetDirectoryName(exe)!, UseShellExecute = false, CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden, RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.ArgumentList.Add("--hide-license");
        foreach (string arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException("无法启动 Spine。");
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        if (!process.WaitForExit(24000))
        {
            if (!process.HasExited) process.Kill(true);
            throw new IOException("Spine 转换超时。请确认本机 Spine 可以离线正常启动。");
        }
        errors.GetAwaiter().GetResult();
        string log = output.GetAwaiter().GetResult();
        if (process.ExitCode != 0)
        {
            var details = string.Join(" ", log.Split('\n').Where(line => line.StartsWith("ERROR:") || line.StartsWith("Cause:"))
                .Where(line => !line.Contains('@') && !line.Contains("license", StringComparison.OrdinalIgnoreCase))
                .Select(line => line.Trim()).Take(3));
            throw new IOException($"Spine 转换失败 ({process.ExitCode})。请检查版本、贴图路径和激活状态。{details}");
        }
        return log;
    }

    static string ProjectFile(string root, string path)
    {
        string assets = ProjectDatabase.Inside(root, Path.Combine(root, "Assets"));
        if (!Path.GetExtension(path).Equals(".spine", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请选择 .spine 工程。");
        return ProjectDatabase.Inside(assets, path);
    }

    static T ReadProject<T>(string path, Func<string,T> read, string? input)
    {
        var scratch = Path.Combine(Path.GetDirectoryName(path)!, "SpineTemp" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            string[] export = ["-i", path, "-o", scratch, "-e", "json"];
            if (input == null) ConvertProject(export);
            else ConvertProject(["-i", input, "-o", path, "-r", .. export]);
            var files = Directory.GetFiles(scratch, "*.json");
            if (files.Length != 1)
                throw new InvalidDataException("未能从 Spine 导出单个骨架。多骨架工程请在 Spine 里分别导出 JSON。");
            var file = ProjectDatabase.Inside(scratch, files[0]);
            if (new FileInfo(file).Length > 16 * 1024 * 1024) throw new InvalidDataException("Spine JSON 超过 16 MiB。");
            return read(file);
        }
        finally
        {
            foreach (string file in Directory.GetFiles(scratch, "*.json")) File.Delete(ProjectDatabase.Inside(scratch, file));
            if (!Directory.EnumerateFileSystemEntries(scratch).Any()) Directory.Delete(scratch);
        }
    }

    internal static Rig2D Import(string projectRoot, string path, out string[] warnings, string? imagesDirectory = null)
    {
        path = ProjectFile(projectRoot, path);
        if (!File.Exists(path)) throw new FileNotFoundException("找不到 Spine 工程。");
        string[] notes = [];
        var result = ReadProject(path, json =>
        {
            if (imagesDirectory == null)
            {
                using var data = JsonDocument.Parse(File.ReadAllBytes(json));
                string relative = data.RootElement.TryGetProperty("skeleton", out var header) &&
                    header.TryGetProperty("images", out var folder) ? folder.GetString() ?? "" : "";
                if (Path.IsPathRooted(relative) || relative.Contains(':'))
                    throw new InvalidDataException("Spine 贴图为绝对路径。请将 PNG 复制到 Assets 并指定贴图目录。");
                imagesDirectory = Path.Combine(Path.GetDirectoryName(path)!, relative);
            }
            string images = ProjectDatabase.Inside(Path.Combine(projectRoot, "Assets"), imagesDirectory, true);
            return RigSpine.Import(projectRoot, json, out notes, images);
        }, input: null);
        warnings = notes;
        return result;
    }

    internal static string[] Export(Rig2D rig, string projectRoot, string path)
    {
        path = ProjectFile(projectRoot, path);
        if (Path.Exists(path) || Path.Exists(path + ".meta")) throw new IOException("导出不会覆盖现有工程，请更换名称。");
        var version = Regex.Match(ConvertProject("--version"), @"\bSpine 4\.([23])\.\d+");
        if (!version.Success) throw new InvalidDataException("原生工程导出需要 Spine 4.2 或 4.3，请检查默认启动版本或使用 JSON 导出。");
        string input = Path.ChangeExtension(path, ".json");
        string[] warnings = RigSpine.Export(rig, projectRoot, input, version.Groups[1].Value == "3");
        // -r appends to an existing project. Never pass the destination to Spine.
        string staging = Path.Combine(Path.GetDirectoryName(path)!, Guid.NewGuid().ToString("N") + ".spine");
        try
        {
            ReadProject(staging, json =>
            {
                var check = RigSpine.Import(projectRoot, json, out _, Path.ChangeExtension(path, ".images"));
                if (rig.Bones.Any(b => check.BoneIndex(b.Name) < 0) || rig.Slots.Count != check.Slots.Count ||
                    rig.Ik.Any(ik => !check.Ik.Any(k => k.Name == ik.Name && k.Target == ik.Target && k.Bones.SequenceEqual(ik.Bones))) ||
                    rig.Slots.Any(s => !check.Slots.Any(t => t.Name == s.Name && t.Mesh?.Vertices.Count == s.Mesh?.Vertices.Count)) ||
                    rig.Clips.Any(c => !check.Clips.Any(t => t.Name == c.Name)))
                    throw new InvalidDataException("Spine 回读时丢失骨骼、约束、动作或网格，请核对同名 JSON。");
                return true;
            }, input);
            File.Move(staging, path, false);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or InvalidOperationException)
        {
            throw new IOException($"未生成原生工程，已保留 {Path.GetFileName(input)} 和 PNG。{ex.Message}", ex);
        }
        finally { File.Delete(staging); }
        return warnings;
    }
}
