using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CuiGuang.Core;
using CuiGuang.Rendering;

namespace CuiGuang.StudioBridge;

// One renderer, one thread. Only commands and compact scene metadata cross the pipe.
// The D3D swap chain targets the native viewport directly, never streaming pixels to Rust.
static partial class Program
{
    static readonly object replyLock = new();

    static string EncodeReply(object data, ulong? reqId)
    {
        // Batch inspector updates can span hundreds of nodes. Attach the ID
        // before serialization instead of materializing and rewriting a DOM.
        if (data is StudioDocument.NodeReply update)
            return JsonSerializer.Serialize(reqId == null ? update : update with { reqId = reqId });
        if (reqId is { } id && JsonSerializer.SerializeToNode(data) is JsonObject obj)
        {
            obj["reqId"] = id;
            return obj.ToJsonString();
        }
        return JsonSerializer.Serialize(data);
    }

    static void Reply(object data, ulong? reqId = null)
    {
        string line = EncodeReply(data,reqId);
        lock (replyLock)
        {
            Console.Out.WriteLine(line);
            Console.Out.Flush();
        }
    }

    static int Main(string[] args)
    {
        if (args is ["--pick-color", var handle, var initial, "rgb" or "argb"] &&
            nint.TryParse(handle, CultureInfo.InvariantCulture, out var owner))
        {
            var color = SettingsHost.PickColor(owner, initial, args[3] == "argb", preview => Reply(new { preview }));
            Reply(color == null ? new { ok = false } : new { ok = true, color });
            return 0;
        }
        if (args is ["--mcp"]) return McpServer.RunAsync().GetAwaiter().GetResult();
        if (args is ["--model-studio", ..] or ["--check-model-studio", ..] or ["--create-fbx", ..] or ["--mcp-workbench",_,_,_])
            return Modeling.ModelStudio.Run(args);
        CuiGuang.Gameplay.AdventureDemo.Register();
        Console.InputEncoding = Console.OutputEncoding = new UTF8Encoding(false);
        if (args is ["--model-host", var modelRoot]) return Modeling.ModelHost.Run(modelRoot);
        if (args is ["--thumbnail-worker"]) return ThumbnailWorker.Run();
        if (args is ["--model-inspector"]) return Modeling.ModelInspectorWorker.Run();
        if (args is ["--model-rig", _, _] or ["--check-model-rig", _])
            return Modeling.ModelRigWindow.Run(args);
        if (args is ["--check-model-inspector"])
        {
            Modeling.ModelInspection.Check();
            Modeling.ModelInspectorWorker.Check();
            return 0;
        }
        if (args is ["--scene-performance", var sceneFile])
        {
            try { Reply(StudioDocument.InspectFile(sceneFile)); return 0; }
            catch (Exception ex) { Reply(new {ok=false,message=ex.GetBaseException().Message}); return 1; }
        }
        if (args is ["--review-game", var projectPath, var targetName])
        {
            try
            {
                var doc = new StudioDocument();
                doc.Open(projectPath);
                var root = doc.ProjectRoot.Length==0 ? null : doc.ProjectRoot;
                var current=doc.ExplicitProject
                    ? ProjectSettings.ResolveScene(root,ProjectSettings.Load(root).StartScene,doc.Scene) : doc.Scene;
                var report=Runtime.ReleaseReview.Scan(current,root,targetName);
                Reply(new {ok=true, report, text=report.Report()});
                return 0;
            }
            catch (Exception ex) { Reply(new {ok=false,message=ex.GetBaseException().Message}); return 1; }
        }
        if (args is ["--export-game", var input, var platform, var destination])
        {
            try
            {
                var document = new StudioDocument();
                document.Open(input);
                var root = document.ProjectRoot.Length == 0 ? null : document.ProjectRoot;
                if (document.ExplicitProject)
                {
                    Editor.ProjectTables.Sync(root!);
                    Editor.UiPrefabScripts.Sync(root!);
                }
                var scene = document.ExplicitProject
                    ? ProjectSettings.ResolveScene(root,ProjectSettings.Load(root).StartScene,document.Scene) : document.Scene;
                string[] scripts = document.ExplicitProject ? Runtime.RuntimeAssets.GameScripts(root!) : [];
                var target = Editor.GameExport.BuildAsync(destination,scene,root,scripts,
                    diagnostics => { foreach (var issue in diagnostics) Console.Error.WriteLine(issue.Message); },platform)
                    .GetAwaiter().GetResult();
                Reply(new {ok=true,path=target});
                return 0;
            }
            catch(Exception ex) { Reply(new { ok=false,message=ex.GetBaseException().Message }); return 1; }
        }
        if (args is ["--create-project", ..])
        {
            try
            {
                if (args.Length is not (3 or 4)) throw new ArgumentException("请指定项目目录、2d 或 3d 模板，还可指定渲染管线。");
                var preset = args.Length == 4 ? ProjectStarter.ParsePipeline(args[3]) : RenderPipelinePreset.BuiltIn;
                var document = new StudioDocument();
                document.CreateProject(args[1],args[2],preset);
                Reply(new { ok=true, path=document.ProjectFile });
                return 0;
            }
            catch (Exception error)
            {
                Reply(new { ok=false, message=error.GetBaseException().Message });
                return 1;
            }
        }
        if (args is ["--gpui-shaders", var source, var output])
        {
            GpuiShaders.Build(source, output);
            return 0;
        }
        if (args is ["--edit-bench"]) return BenchmarkEditReplies();
        if (args is ["--check-document", var folder]) return CheckDocument(folder);
        if (args is ["--check-director"]) { CheckDirector(); return 0; }
        if(args is ["--check-variant-storage",var sourceFile,var compactFile]) { CheckVariantStorage(sourceFile,compactFile); return 0; }
        if (args is ["--check-shot-output",var shotFolder]) { CheckShotOutput(shotFolder); return 0; }
        if (args is ["--render-shots",_,_] or ["--render-shots",_,_,"--warp"])
            return RenderShots(args[1],args[2],args.Length==4);
        if (args is ["--check-selection", var selectionFolder]) return CheckSelectionEdits(selectionFolder);
        if (args is ["--check-workspaces", var scenes]) return CheckWorkspaces(scenes);
        if (args is ["--check-blueprints"]) return CheckBlueprintDebug();
        if (args is ["--check-mcp-tools"]) return CheckMcpTools();
        if (args is ["--check-assets", var scratch]) return CheckResources(scratch,true);
        if (args is ["--check-links", var linkFolder]) { CheckLinkedAssets(linkFolder); return 0; }
        if (args is ["--check-organizer", var assetFolder]) return CheckOrganizer(assetFolder);
        bool checkFlight = args is ["--viewport", _, "--check-flight"];
        if ((!checkFlight && args is not ["--viewport", _]) || !nint.TryParse(args[1], CultureInfo.InvariantCulture, out nint hwnd))
            return 2;

        try
        {
            using var studio = new Viewport(hwnd,checkFlight);
            using var commands = new BlockingCollection<(string Text,double Received,McpSession.Request? Mcp)>(128);
            using var mcp = new McpSession(request => commands.TryAdd(("",studio.Clock,request)));
            mcp.Refresh();
            _ = Task.Run(() =>
            {
                try { while (Console.ReadLine() is { } line) commands.Add((line,studio.Clock,null)); }
                finally { commands.CompleteAdding(); }
            });
            while (!commands.IsCompleted)
            {
                // Coalesce a burst of edits or pointer movement into a single render.
                if (commands.TryTake(out var line, studio.CommandTimeout))
                {
                    int batch = 0;
                    do
                    {
                        double begin=studio.Profiling ? studio.Clock : -1;
                        if (line.Mcp is { } request)
                        {
                            request.Execute(studio.Mcp, line.Received);
                            if (begin>=0) studio.ProfileCommand("MCP",begin);
                            continue;
                        }
                        ulong? reqId = null;
                        try
                        {
                            using var message = JsonDocument.Parse(line.Text);
                            if (message.RootElement.TryGetProperty("reqId", out var idNode) && idNode.TryGetUInt64(out var parsedId))
                                reqId = parsedId;
                            studio.Handle(message.RootElement, line.Received, reqId);
                            if (begin>=0) studio.ProfileCommand(message.RootElement.GetProperty("op").GetString()??"?",begin);
                            if (message.RootElement.GetProperty("op").ValueEquals("dialog")) mcp.Refresh();
                        }
                        catch (Exception e) { Reply(new { kind = "error", message = e.GetBaseException().Message }, reqId); }
                    } while (++batch < 64 && commands.TryTake(out line));
                }
                studio.Draw();
            }
            return 0;
        }
        catch (Exception e)
        {
            Reply(new { kind = "error", fatal = true, message = e.GetBaseException().Message });
            return 1;
        }
    }

}

