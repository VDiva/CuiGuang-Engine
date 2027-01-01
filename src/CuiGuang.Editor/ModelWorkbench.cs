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
        LaunchModelStudio(db, null, path);
    }

    ProjectDatabase? workbenchProject;
    System.Threading.Channels.Channel<string>? modelJobs;

    void PrepareModelHost()
    {
        if (workbenchProject == project && modelJobs != null) return;
        modelJobs?.Writer.TryComplete();
        modelJobs = null;
        workbenchProject = null;
        if (project == null || AssetHostConnected || !ModelStudioAvailable || args.Contains("--check")) return;
        workbenchProject = project;
        modelJobs = System.Threading.Channels.Channel.CreateBounded<string>(32);
        _ = RunModelHost(project, modelJobs);
    }

    void LaunchModelStudio(ProjectDatabase db, ProjectAsset? item, string? createPath = null)
    {
        var path = ProjectDatabase.Inside(db.AssetRoot, createPath ?? item!.Path);
        if (AssetHostConnected)
        {
            // The parent Studio already owns a warm workbench for this project.
            SendAssetHost((createPath == null ? "openModel:" : "createFbx:") + path);
            return;
        }
        PrepareModelHost();
        var job = System.Text.Json.JsonSerializer.Serialize(new { op = createPath == null ? "model" : "create", path });
        if (workbenchProject != db || modelJobs?.Writer.TryWrite(job) != true)
            throw new IOException("模型工作台忙碌或未就绪，请稍后重试。");
    }

    async Task RunModelHost(ProjectDatabase db, System.Threading.Channels.Channel<string> jobs)
    {
        try
        {
            string bridge = modelBridge!;
            bool dll = bridge.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
            var start = new ProcessStartInfo(dll ? GameBuilder.DotnetHost() : bridge)
            {
                WorkingDirectory = Path.GetDirectoryName(bridge)!, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8,
                RedirectStandardInput = true, StandardInputEncoding = new UTF8Encoding(false)
            };
            if (dll) start.ArgumentList.Add(bridge);
            start.ArgumentList.Add("--model-host");
            start.ArgumentList.Add(db.Root);
            using var process = await Task.Run(() => Process.Start(start)) ?? throw new IOException("模型工作台启动失败。");
            var pump = Task.Run(async () =>
            {
                using var input = process.StandardInput;
                await foreach (var job in jobs.Reader.ReadAllAsync())
                {
                    AllowSetForegroundWindow((uint)process.Id);
                    await input.WriteLineAsync(job);
                }
            });
            while (await process.StandardOutput.ReadLineAsync() is { } line)
            {
                if (closingWorkspace || project != db || modelJobs != jobs) continue;
                if (line.StartsWith("error:")) Log("模型工作台  ·  " + line[6..]);
                else if (line is "saved" or "rigSettings" || line.StartsWith("rigResult:"))
                    ProjectAction(() => SyncProject(false));
                else if (line.StartsWith("created:"))
                    ProjectAction(() =>
                    {
                        SyncProject(false);
                        var created = db.At(line[8..]) ?? throw new IOException("项目未能识别新建的 FBX 模型。");
                        RevealCreatedAsset(created);
                        Log("已创建模型  ·  " + created.Name);
                    });
            }
            jobs.Writer.TryComplete();
            await pump;
            await process.WaitForExitAsync();
            if (process.ExitCode != 0) throw new IOException("模型工作台异常退出，请重新打开。");
        }
        catch (Exception ex)
        {
            if (!closingWorkspace && project == db) Log("模型工作台  ·  " + ex.GetBaseException().Message);
        }
        finally
        {
            jobs.Writer.TryComplete();
            if (modelJobs == jobs) modelJobs = null;
        }
    }
}
