using System.Diagnostics;
using System.IO;
using System.Text;
using CuiGuang.Core;

namespace CuiGuang.Editor;

partial class Studio
{
    // FBX can be edited through Studio's converter. Placement and thumbnails
    // still use ProjectAsset.IsModel, the formats understood by ModelLoader.
    static bool IsWorkbenchModel(ProjectAsset item) => item.IsModel || item.Extension == ".fbx";

    static readonly string? modelBridge = FindModelBridge();
    static bool ModelStudioAvailable => File.Exists(modelBridge);

    static string? FindModelBridge()
    {
        // Resolve only relative to the editor installation or source checkout.
        // The working directory can belong to the project currently being edited.
        var home = new DirectoryInfo(AppContext.BaseDirectory);
        IEnumerable<string> BuildFolders()
        {
            // dotnet build --artifacts-path .../bin/CuiGuang.Editor/release
            if (home.Parent?.Name == "CuiGuang.Editor" && home.Parent.Parent is { } bin)
                yield return Path.Combine(bin.FullName, "CuiGuang.StudioBridge", home.Name);
            if (GameBuilder.SourceRoot() is not { } source) yield break;
            string build = Path.Combine(source, "src", "CuiGuang.StudioBridge", "bin");
            if (home.Name == "net10.0-windows" && home.Parent != null)
                yield return Path.Combine(build, home.Parent.Name, home.Name);
            yield return Path.Combine(build, "Release", "net10.0-windows");
            yield return Path.Combine(build, "Debug", "net10.0-windows");
        }
        if (home.Parent != null)
        {
            var installed = Path.Combine(home.Parent.FullName, "bridge", "CuiGuang.StudioBridge.exe");
            if (File.Exists(installed)) return installed;
            if (File.Exists(Path.ChangeExtension(installed, ".dll"))) return Path.ChangeExtension(installed, ".dll");
        }
        // Source builds may be using a per-user SDK without a registered apphost.
        foreach (string directory in BuildFolders())
        {
            var assembly = Path.Combine(directory, "CuiGuang.StudioBridge.dll");
            if (File.Exists(assembly)) return assembly;
            if (File.Exists(Path.ChangeExtension(assembly, ".exe"))) return Path.ChangeExtension(assembly, ".exe");
        }
        return null;
    }

    void RequestFbx(string? folder)
    {
        if (project == null) ProjectHub(true);
        if (project is not { } db) return;
        folder ??= CurrentFolder;
        string proposed = Path.GetFileNameWithoutExtension(db.Destination(folder, "新建模型.fbx", true));
        if (ProjectNamePrompt("新建 FBX 模型", proposed, ".fbx") is not { } name) return;
        while (name.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        name = ProjectDatabase.ValidName(name);
        string path = db.Destination(folder, name + ".fbx");
        if (Path.Exists(path) || Path.Exists(path + ".meta")) throw new IOException("已有同名资源，请换一个名称。");
        _ = LaunchModelStudio(db, null, path);
    }

    async Task LaunchModelStudio(ProjectDatabase db, ProjectAsset? item, string? createPath = null)
    {
        try
        {
            string bridge = modelBridge ?? throw new FileNotFoundException("当前安装未包含模型工作台。");
            bool dll = bridge.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
            var start = new ProcessStartInfo(dll ? GameBuilder.DotnetHost() : bridge)
            {
                WorkingDirectory = Path.GetDirectoryName(bridge)!, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8,
                RedirectStandardError = true, StandardErrorEncoding = Encoding.UTF8
            };
            if (dll) start.ArgumentList.Add(bridge);
            start.ArgumentList.Add(createPath == null ? "--model-studio" : "--create-fbx");
            start.ArgumentList.Add(db.Root);
            if (createPath == null) start.ArgumentList.Add(ProjectDatabase.Inside(db.AssetRoot, item!.Path));
            else
            {
                start.ArgumentList.Add(Path.GetDirectoryName(createPath)!);
                start.ArgumentList.Add(Path.GetFileNameWithoutExtension(createPath));
            }
            using var process = Process.Start(start) ?? throw new IOException("模型工作台启动失败。");
            var error = process.StandardError.ReadToEndAsync();
            while (await process.StandardOutput.ReadLineAsync() is { } line)
            {
                // A model window may outlive this project. Drain its output but
                // only update the browser for the original project instance.
                if (closingWorkspace || project != db) continue;
                if (line == "saved") ProjectAction(() => SyncProject(false));
                else if (createPath != null && line.Equals("created:" + createPath, StringComparison.OrdinalIgnoreCase))
                    ProjectAction(() =>
                    {
                        SyncProject(false);
                        var created = db.At(createPath) ?? throw new IOException("项目未能识别新建的 FBX 模型。");
                        RevealCreatedAsset(created);
                        Log("已创建模型  ·  " + created.Name);
                    });
            }
            await process.WaitForExitAsync();
            string detail = (await error).Trim();
            if (process.ExitCode != 0)
                throw new IOException(detail.Length > 0 ? detail : "模型工作台未能正常运行，请检查 Studio 安装。");
        }
        catch (Exception ex)
        {
            if (closingWorkspace || project != db) return;
            if (item != null && db.Find(item.Id) is { } current)
                ProjectAction(() => OpenResourcePage(current));
            Report(ex);
        }
    }
}
