using System.IO;
using CuiGuang.Core;
using CuiGuang.Updates;

namespace CuiGuang.Editor;

internal static class GameExport
{
    // Building must neither replace the live script library nor opt the project into hot reload.
    public static Task<string> BuildAsync(string folder, Scene snapshot, string? root, string[] sources,
        Action<GameCompiler.Issue[]> diagnostics, string platform = "Windows") => Task.Run(async () =>
    {
        var scripts = Compile(snapshot,root,sources,diagnostics);
        var output = platform != "Windows"
            ? await PortableGameBuilder.Write(folder,snapshot,root,scripts,platform)
            : GameBuilder.WriteGame(folder, snapshot, await GameBuilder.FindPlayer(), scripts, root);
        if (root != null)
        {
            try { Runtime.ReleaseReview.RecordOutput(root,platform,output); }
            catch (Exception e) { CuiGuang.Debug.Log("体积记录未保存 · "+e.GetBaseException().Message); }
        }
        return output;
    });

    public static Task<PublishedUpdate> ExportDeltaAsync(string folder, Scene snapshot, string root, string[] sources,
        Action<GameCompiler.Issue[]> diagnostics, string baseline) => Task.Run(() =>
    {
        var destination = GameBuilder.PrepareOutput(folder,snapshot,root);
        var scripts = Compile(snapshot,root,sources,diagnostics);
        return UpdatePublisher.PublishDelta(root,destination,baseline,snapshot,scripts);
    });

    internal static byte[]? Compile(Scene snapshot,string? root,string[] sources,Action<GameCompiler.Issue[]> diagnostics)
    {
        if (!string.IsNullOrWhiteSpace(root))
            sources = sources.Where(path => Runtime.RuntimeAssets.IsGameScript(root,path)).ToArray();
        var result = GameCompiler.Compile(sources,forExport:true,projectRoot:root);
        if (result.Issues.Length != 0) diagnostics(result.Issues);
        if (sources.Length > 0 && result.Assembly == null)
            throw new InvalidDataException("脚本编译失败，请检查控制台。\n" + result.Issues.FirstOrDefault()?.Message);
        using var compiled = result.Assembly == null ? null : new ScriptLibrary(result.Assembly);
        Runtime.RuntimeAssets.ValidateScripts(snapshot,root,compiled);
        return result.Assembly;
    }
}
